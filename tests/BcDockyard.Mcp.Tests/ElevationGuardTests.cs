using BcDockyard.Mcp.Options;
using BcDockyard.Mcp.Security;

namespace BcDockyard.Mcp.Tests;

/// <summary>W1: an elevated server would turn any user-level write to the module folder into administrator code execution.</summary>
public class ElevationGuardTests
{
    private static string? NoVariables(string name) => null;

    [Fact]
    public void An_elevated_Windows_server_refuses_to_start()
    {
        Assert.True(ElevationGuard.ShouldRefuse(NoVariables, isWindows: true, isElevated: () => true));
    }

    [Fact]
    public void A_normal_Windows_server_and_other_platforms_start()
    {
        Assert.False(ElevationGuard.ShouldRefuse(NoVariables, isWindows: true, isElevated: () => false));
        Assert.False(ElevationGuard.ShouldRefuse(NoVariables, isWindows: false, isElevated: () => true));
    }

    [Fact]
    public void Unrelated_variables_never_skip_the_check()
    {
        // The old escape hatch's name and a plausible new one: only the compile-time test hook may skip (D60).
        string? Variables(string name) => name is "BCDOCKYARD_POWERSHELL" or "BCDOCKYARD_ALLOW_ELEVATED" ? "1" : null;

        Assert.True(ElevationGuard.ShouldRefuse(Variables, isWindows: true, isElevated: () => true));
    }

    [Fact]
    public void Only_a_test_build_lets_the_test_host_variable_skip_the_check()
    {
        string? Variables(string name) => name == "BCDOCKYARD_TESTONLY_POWERSHELL_PATH" ? "C:\\x\\host.exe" : null;

        var refused = ElevationGuard.ShouldRefuse(Variables, isWindows: true, isElevated: () => true);

        // Release builds do not contain the variable at all (Test-ToolPackage.ps1 checks the packed DLL), so there the answer is "refuse".
        Assert.Equal(!ServerOptions.TestHooksCompiledIn, refused);
    }

    [Fact]
    public void The_elevation_check_is_not_asked_when_the_platform_is_not_Windows()
    {
        var asked = false;

        Assert.False(ElevationGuard.ShouldRefuse(NoVariables, isWindows: false, isElevated: () => asked = true));
        Assert.False(asked);
    }
}
