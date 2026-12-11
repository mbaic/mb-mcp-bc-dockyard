using BcDockyard.Mcp.Options;
using BcDockyard.Mcp.PowerShell;

namespace BcDockyard.Mcp.Tests.Support;

public static class TestPaths
{
    /// <summary>Folder with the fake runner (Invoke-BcDockyardOperation.ps1) and a dummy BcDockyard.psd1.</summary>
    public static string FakeModule => Path.Combine(AppContext.BaseDirectory, "Fixtures", "fake-module");

    /// <summary>
    /// The PowerShell the tests run the child process with: the system Windows PowerShell 5.1 on Windows (what the product
    /// uses, D59), else the first pwsh on an absolute PATH entry (developer machines without Windows). Null when neither exists.
    /// </summary>
    public static string? PowerShell { get; } = FindPowerShell();

    private static string? FindPowerShell()
    {
        var windows = PowerShellHostResolver.WindowsPowerShellPath();
        if (windows is not null && File.Exists(windows))
        {
            return windows;
        }

        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (Path.IsPathFullyQualified(directory))
            {
                var candidate = Path.Combine(directory, OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private static readonly Lazy<string> FakeDockerFile = new(() =>
    {
        // An existing file that is not an executable: docker "exists" for configuration purposes, but starting it fails, so
        // the early container check reports "unknown" and no real docker is ever used by tests.
        var path = Path.Combine(NewTempDirectory(), OperatingSystem.IsWindows() ? "docker.exe" : "docker");
        File.WriteAllText(path, "not an executable");
        return path;
    });

    public static string FakeDocker => FakeDockerFile.Value;

    /// <summary>
    /// Reads a file that the server may be appending to right now. File.ReadAllLines asks for FileShare.Read, which fails
    /// while a writer has the file open (the "file in use" flake of the audit tests).
    /// </summary>
    public static string[] ReadAllLinesShared(string path) => ReadAllTextShared(path).Split('\n', StringSplitOptions.RemoveEmptyEntries);

    public static string ReadAllTextShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static string NewTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "bcd-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>The same options with another parallelism (a fixed value in the product, D60).</summary>
    public static ServerOptions WithMaxParallel(ServerOptions o, int maxParallel) => new()
    {
        PowerShellPath = o.PowerShellPath,
        ModulePath = o.ModulePath,
        DockerPath = o.DockerPath,
        Timeout = o.Timeout,
        JobTimeout = o.JobTimeout,
        MaxParallel = maxParallel,
        LogLevel = o.LogLevel,
        JobWait = o.JobWait,
        DataPath = o.DataPath,
    };

    public static ServerOptions Options(Action<Dictionary<string, string?>>? configure = null, string? dataPath = null)
    {
        var variables = new Dictionary<string, string?>
        {
            ["BCDOCKYARD_TESTONLY_MODULE_PATH"] = FakeModule,
            ["BCDOCKYARD_TESTONLY_DATA_PATH"] = dataPath ?? NewTempDirectory(),
            // Tests never talk to a real docker: the early container check is skipped and the (fake) runner decides.
            ["BCDOCKYARD_DOCKER_PATH"] = FakeDocker,
        };
        configure?.Invoke(variables);
        return ServerOptions.Load(name => variables.TryGetValue(name, out var v) ? v : null, AppContext.BaseDirectory, Path.GetTempPath());
    }
}

/// <summary>[Fact] that is skipped (reported as such) when the machine has no PowerShell to run the child process with.</summary>
public sealed class PowerShellFactAttribute : FactAttribute
{
    public PowerShellFactAttribute()
    {
        if (TestPaths.PowerShell is null)
        {
            Skip = "No PowerShell (Windows PowerShell 5.1 or pwsh) was found on this machine.";
        }
    }
}
