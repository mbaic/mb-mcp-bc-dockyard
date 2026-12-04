using BcDockyard.Mcp.Options;
using BcDockyard.Mcp.PowerShell;

namespace BcDockyard.Mcp.Tests.Support;

public static class TestPaths
{
    /// <summary>Folder with the fake runner (Invoke-BcDockyardOperation.ps1) and a dummy BcDockyard.psd1.</summary>
    public static string FakeModule => Path.Combine(AppContext.BaseDirectory, "Fixtures", "fake-module");

    /// <summary>First stable PowerShell 7 found (any version); tests that run the real child process need one.</summary>
    public static string? Pwsh =>
        PowerShellHostResolver.DiscoverPwshCandidates(null, Environment.GetEnvironmentVariable("PATH"), Environment.GetEnvironmentVariable("ProgramFiles")).FirstOrDefault();

    public static string NewTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "bcd-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    public static ServerOptions Options(Action<Dictionary<string, string?>>? configure = null, string? dataPath = null)
    {
        var variables = new Dictionary<string, string?>
        {
            ["BCDOCKYARD_MODULE_PATH"] = FakeModule,
            ["BCDOCKYARD_DATA_PATH"] = dataPath ?? NewTempDirectory(),
            // Tests never talk to a real docker: the early container check is skipped and the (fake) runner decides.
            ["BCDOCKYARD_DOCKER_PATH"] = Path.Combine(Path.GetTempPath(), "bcd-no-docker", "docker.exe"),
        };
        configure?.Invoke(variables);
        return ServerOptions.Load(name => variables.TryGetValue(name, out var v) ? v : null, AppContext.BaseDirectory, Path.GetTempPath());
    }
}

/// <summary>[Fact] that is skipped (reported as such) when no PowerShell 7 is installed on the machine.</summary>
public sealed class PwshFactAttribute : FactAttribute
{
    public PwshFactAttribute()
    {
        if (TestPaths.Pwsh is null)
        {
            Skip = "PowerShell 7 (pwsh) is not installed on this machine.";
        }
    }
}
