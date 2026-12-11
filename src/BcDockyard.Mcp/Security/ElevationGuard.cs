using System.Security.Principal;

namespace BcDockyard.Mcp.Security;

/// <summary>
/// Decides whether the server must refuse to start. An elevated server would turn any user-level write to the module folder
/// into administrator code execution (W1), so no setting and no environment variable in a shipped build can skip this.
/// </summary>
public static class ElevationGuard
{
    /// <summary>True when the process runs with the administrator role (an elevated token; a UAC-filtered admin is not).</summary>
    public static bool IsElevated() =>
        OperatingSystem.IsWindows() && new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    public static bool ShouldRefuse(Func<string, string?> getVariable, bool isWindows, Func<bool> isElevated)
    {
        ArgumentNullException.ThrowIfNull(getVariable);
        ArgumentNullException.ThrowIfNull(isElevated);
#if TEST_HOOKS
        // Test builds only: CI runners are elevated and the tests substitute the PowerShell host (D60).
        if (!string.IsNullOrEmpty(getVariable("BCDOCKYARD_TESTONLY_POWERSHELL_PATH")))
        {
            return false;
        }
#endif
        return isWindows && isElevated();
    }
}
