using System.Management;
using XiControl.Diagnostics;

namespace XiControl.SystemIntegration;

/// <summary>
/// Lightweight startup compatibility check for the required Bitland motherboard WMI interface
/// (<c>root\wmi:MiCommonInterface</c>), mirroring:
/// <c>Get-CimClass -Namespace root/wmi -ClassName MiCommonInterface</c>.
/// </summary>
public static class HardwareCompatibility
{
    public const string WmiNamespace = @"root\wmi";
    public const string WmiClassName = "MiCommonInterface";

    /// <summary>
    /// Returns <see langword="true"/> when the <c>MiCommonInterface</c> WMI class exists in <c>root\wmi</c>.
    /// </summary>
    public static bool IsSupported()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                WmiNamespace,
                $"SELECT * FROM meta_class WHERE __CLASS = '{WmiClassName}'");
            using var results = searcher.Get();
            foreach (var _ in results)
                return true;

            return false;
        }
        catch (ManagementException ex) when (ex.ErrorCode is ManagementStatus.NotFound or ManagementStatus.InvalidClass or ManagementStatus.InvalidNamespace)
        {
            AppLog.Write($"HardwareCompatibility: {WmiNamespace}:{WmiClassName} not found ({ex.ErrorCode}).");
            return false;
        }
        catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.AccessDenied)
        {
            // Do not falsely block supported laptops when the unelevated GUI token cannot query root\wmi metadata.
            AppLog.Write($"HardwareCompatibility: access denied querying {WmiNamespace}:{WmiClassName}; continuing startup.");
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            AppLog.Write($"HardwareCompatibility: unauthorized querying {WmiNamespace}:{WmiClassName}; continuing startup.");
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Ex("HardwareCompatibility.IsSupported", ex);
            return false;
        }
    }
}
