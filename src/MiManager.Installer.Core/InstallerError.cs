namespace MiManager.Installer.Core;

public enum InstallerErrorCode
{
    None = 0,
    InsufficientPermissions,
    ElevationCancelled,
    InvalidInstallDirectory,
    InsufficientDiskSpace,
    DependencyCheckFailed,
    DependencyInstallFailed,
    RebootRequired,
    ProcessStopFailed,
    FileOperationFailed,
    PayloadCorrupted,
    OperationCancelled,
    AlreadyInstalled,
    NotInstalled,
    UnexpectedError
}

/// <summary>
/// Structured, user-friendly installer failure that stops execution safely and carries exit codes
/// and recoverability metadata for retry UI and diagnostic logging.
/// </summary>
public sealed class InstallerException : Exception
{
    public InstallerErrorCode ErrorCode { get; }
    public string Title { get; }
    public int? ExitCode { get; }
    public bool IsRecoverable { get; }

    public InstallerException(
        InstallerErrorCode errorCode,
        string title,
        string message,
        int? exitCode = null,
        bool isRecoverable = false,
        Exception? innerException = null)
        : base(message, innerException)
    {
        ErrorCode = errorCode;
        Title = title;
        ExitCode = exitCode;
        IsRecoverable = isRecoverable;
    }
}

public sealed record InstallerResult
{
    public bool Success { get; init; }
    public bool RebootRequired { get; init; }
    public InstallerErrorCode ErrorCode { get; init; }
    public string Title { get; init; } = "";
    public string Message { get; init; } = "";
    public int? ExitCode { get; init; }
    public bool IsRecoverable { get; init; }
    public string? InstalledPath { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();

    public static InstallerResult Succeeded(
        string title,
        string message,
        string? installedPath = null,
        bool rebootRequired = false,
        IReadOnlyList<string>? warnings = null) => new()
        {
            Success = true,
            RebootRequired = rebootRequired,
            ErrorCode = rebootRequired ? InstallerErrorCode.RebootRequired : InstallerErrorCode.None,
            Title = title,
            Message = message,
            InstalledPath = installedPath,
            Warnings = warnings ?? Array.Empty<string>()
        };

    public static InstallerResult FromException(Exception ex)
    {
        if (ex is OperationCanceledException)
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

        if (ex is InstallerException ix)
        {
            return new InstallerResult
            {
                Success = false,
                RebootRequired = ix.ErrorCode == InstallerErrorCode.RebootRequired,
                ErrorCode = ix.ErrorCode,
                Title = ix.Title,
                Message = ix.Message,
                ExitCode = ix.ExitCode,
                IsRecoverable = ix.IsRecoverable
            };
        }

        if (ex is UnauthorizedAccessException)
        {
            return new InstallerResult
            {
                Success = false,
                ErrorCode = InstallerErrorCode.InsufficientPermissions,
                Title = "Administrator permission required",
                Message = ex.Message,
                ExitCode = 5,
                IsRecoverable = true
            };
        }

        return new InstallerResult
        {
            Success = false,
            ErrorCode = InstallerErrorCode.UnexpectedError,
            Title = "Unexpected installer error",
            Message = ex.Message,
            ExitCode = ex.HResult,
            IsRecoverable = true
        };
    }
}
