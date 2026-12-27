using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using MiManager.Installer.Core;

namespace MiManager.Installer;

internal static class ElevatedWorker
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static async Task<InstallerResult> RunElevatedAsync(
        WorkerRequest request,
        InstallerLogger localLogger,
        IProgress<InstallerProgress>? progress,
        CancellationToken ct)
    {
        string pipeName = $"MiManagerSetup-{Guid.NewGuid():N}";
        string reqPath = Path.Combine(Path.GetTempPath(), $"MiManagerSetup-Req-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(reqPath, JsonSerializer.Serialize(request, JsonOpts), Encoding.UTF8, ct);

        try
        {
            var security = new PipeSecurity();
            var currentSid = WindowsIdentity.GetCurrent().User;
            if (currentSid is not null)
                security.AddAccessRule(new PipeAccessRule(currentSid, PipeAccessRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                PipeAccessRights.FullControl,
                AccessControlType.Allow));

            using var pipe = NamedPipeServerStreamAcl.Create(
                pipeName,
                PipeDirection.In,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous,
                0,
                0,
                security);

            string selfExe = Environment.ProcessPath
                ?? throw new InvalidOperationException("Cannot resolve setup executable path.");

            localLogger.Info("Requesting administrator privileges (UAC) for system-level changes...");

            Process? workerProc = null;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = selfExe,
                    Arguments = $"--worker --pipe \"{pipeName}\" --request \"{reqPath}\"",
                    UseShellExecute = true,
                    Verb = "runas"
                };
                workerProc = Process.Start(psi);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                localLogger.Warn("Administrator elevation prompt was cancelled by the user.");
                return new InstallerResult
                {
                    Success = false,
                    ErrorCode = InstallerErrorCode.ElevationCancelled,
                    Title = "Administrator permission cancelled",
                    Message = "The User Account Control (UAC) prompt was declined. Approve elevation to complete this operation, or select a user-writable folder where possible.",
                    ExitCode = 1223,
                    IsRecoverable = true
                };
            }

            if (workerProc is null)
            {
                return new InstallerResult
                {
                    Success = false,
                    ErrorCode = InstallerErrorCode.UnexpectedError,
                    Title = "Failed to start elevated worker",
                    Message = "The elevated setup worker process could not be started.",
                    IsRecoverable = true
                };
            }

            using (workerProc)
            {
                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                connectCts.CancelAfter(TimeSpan.FromSeconds(20));

                try
                {
                    await pipe.WaitForConnectionAsync(connectCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    if (!workerProc.HasExited)
                        try { workerProc.Kill(true); } catch { }
                    return new InstallerResult
                    {
                        Success = false,
                        ErrorCode = InstallerErrorCode.UnexpectedError,
                        Title = "Elevated worker timed out",
                        Message = "The elevated setup worker did not connect in time.",
                        IsRecoverable = true
                    };
                }

                InstallerResult? finalResult = null;
                using var reader = new StreamReader(pipe, Encoding.UTF8);

                using var cancelReg = ct.Register(() =>
                {
                    try
                    {
                        if (!workerProc.HasExited)
                            workerProc.Kill(true);
                    }
                    catch { }
                });

                while (!ct.IsCancellationRequested)
                {
                    string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                    if (line is null) break;

                    WorkerMessage? msg;
                    try { msg = JsonSerializer.Deserialize<WorkerMessage>(line, JsonOpts); }
                    catch { continue; }
                    if (msg is null) continue;

                    switch (msg.Kind)
                    {
                        case "log":
                            var lvl = Enum.TryParse<LogLevel>(msg.Level, true, out var parsedLvl) ? parsedLvl : LogLevel.Info;
                            localLogger.AppendRaw(new InstallerLogEntry(
                                msg.Timestamp ?? DateTimeOffset.UtcNow,
                                lvl,
                                msg.Message ?? ""));
                            break;
                        case "progress":
                            progress?.Report(new InstallerProgress(
                                msg.Stage ?? "",
                                msg.Message ?? "",
                                msg.Percent ?? -1));
                            break;
                        case "result":
                            finalResult = msg.Result;
                            break;
                    }
                }

                await workerProc.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                if (finalResult is not null)
                    return finalResult;

                return new InstallerResult
                {
                    Success = false,
                    ErrorCode = InstallerErrorCode.UnexpectedError,
                    Title = "Elevated worker ended unexpectedly",
                    Message = $"The elevated worker exited with code {workerProc.ExitCode} without returning a final status.",
                    ExitCode = workerProc.ExitCode,
                    IsRecoverable = true
                };
            }
        }
        catch (OperationCanceledException)
        {
            return new InstallerResult
            {
                Success = false,
                ErrorCode = InstallerErrorCode.OperationCancelled,
                Title = "Operation cancelled",
                Message = "The operation was cancelled by the user.",
                IsRecoverable = true
            };
        }
        finally
        {
            try { File.Delete(reqPath); } catch { }
        }
    }

    public static async Task<int> ExecuteServerAsync(string pipeName, string requestPath)
    {
        var logger = new InstallerLogger();
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(10000).ConfigureAwait(false);
            using var writer = new StreamWriter(pipe, Encoding.UTF8) { AutoFlush = true };
            var writeLock = new object();

            void Send(WorkerMessage m)
            {
                string json = JsonSerializer.Serialize(m, JsonOpts);
                lock (writeLock)
                {
                    try { writer.WriteLine(json); } catch { }
                }
            }

            logger.LogAdded += entry => Send(new WorkerMessage
            {
                Kind = "log",
                Timestamp = entry.Timestamp,
                Level = entry.Level.ToString(),
                Message = entry.Message
            });

            string reqJson = await File.ReadAllTextAsync(requestPath).ConfigureAwait(false);
            var req = JsonSerializer.Deserialize<WorkerRequest>(reqJson, JsonOpts)
                ?? throw new InvalidOperationException("Invalid worker request payload.");

            var orchestrator = InstallOrchestrator.CreateDefault(typeof(ElevatedWorker).Assembly, logger);
            var progress = new Progress<InstallerProgress>(p => Send(new WorkerMessage
            {
                Kind = "progress",
                Stage = p.Stage,
                Message = p.Detail,
                Percent = p.Percent
            }));

            InstallerResult result = req.Operation switch
            {
                InstallerOperation.Install => await orchestrator.InstallAsync(new InstallOptions
                {
                    TargetDirectory = req.TargetDirectory ?? PathValidator.DefaultInstallDirectory,
                    AlreadyInstalledMode = req.AlreadyInstalledMode,
                    CleanUserConfig = req.CleanUserConfig,
                    SetupExecutablePath = req.SetupExecutablePath,
                    User = req.User
                }, progress).ConfigureAwait(false),

                InstallerOperation.Repair => await orchestrator.RepairAsync(new RepairOptions
                {
                    TargetDirectory = req.TargetDirectory,
                    SetupExecutablePath = req.SetupExecutablePath,
                    User = req.User
                }, progress).ConfigureAwait(false),

                InstallerOperation.FactoryReset => await orchestrator.FactoryResetAsync(new FactoryResetOptions
                {
                    InstallDirectory = req.TargetDirectory,
                    User = req.User
                }, progress).ConfigureAwait(false),

                InstallerOperation.Uninstall => await orchestrator.UninstallAsync(new UninstallOptions
                {
                    InstallDirectory = req.TargetDirectory,
                    RemoveUserConfiguration = req.RemoveUserConfiguration,
                    DeferSelfDeletion = req.DeferSelfDeletion,
                    User = req.User
                }, progress).ConfigureAwait(false),

                _ => throw new InvalidOperationException($"Unsupported worker operation: {req.Operation}")
            };

            Send(new WorkerMessage { Kind = "result", Result = result });
            return result.Success ? 0 : 1;
        }
        catch (Exception ex)
        {
            logger.Error("Worker crashed.", ex);
            return 1;
        }
    }
}
