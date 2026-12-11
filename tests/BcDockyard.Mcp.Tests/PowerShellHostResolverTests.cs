using BcDockyard.Mcp.Hosting;
using BcDockyard.Mcp.PowerShell;
using BcDockyard.Mcp.Tests.Support;

namespace BcDockyard.Mcp.Tests;

public class PowerShellHostResolverTests
{
    private sealed class FakeLauncher : IProcessLauncher
    {
        public ProcessOutput Output { get; set; } = new(0, "noise\n" + PowerShellHostResolver.BchOkMarker + " 6.1.21\n", string.Empty, false);

        public List<(string Executable, IReadOnlyList<string> Arguments)> Calls { get; } = new();

        public Task<ProcessOutput> RunAsync(string executable, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
        {
            Calls.Add((executable, arguments));
            return Task.FromResult(Output);
        }
    }

    // The resolver only needs an existing file; the launcher is fake.
    private static string ExistingFile()
    {
        var path = Path.Combine(TestPaths.NewTempDirectory(), "powershell.exe");
        File.WriteAllText(path, "not an executable");
        return path;
    }

    [Fact]
    public async Task A_host_that_loads_BcContainerHelper_is_accepted_and_the_loaded_version_is_reported()
    {
        var launcher = new FakeLauncher();
        var path = ExistingFile();

        var result = await new PowerShellHostResolver(launcher).ResolveAsync(path, CancellationToken.None);

        Assert.Equal(path, result.Host.Path);
        Assert.Equal("6.1.21", result.BcContainerHelperVersion);
        Assert.Single(launcher.Calls);
    }

    [Fact]
    public async Task The_probe_uses_the_same_policy_arguments_as_the_runner()
    {
        // On Windows 11 the default policy of Windows PowerShell is Restricted: a probe without Bypass would fail where
        // the runner works (C6).
        var launcher = new FakeLauncher();

        await new PowerShellHostResolver(launcher).ResolveAsync(ExistingFile(), CancellationToken.None);

        var arguments = launcher.Calls[0].Arguments;
        Assert.Equal(new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command" }, arguments.Take(6));
        Assert.Contains("Import-Module BcContainerHelper", arguments[6], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Constrained_language_mode_gets_its_own_message()
    {
        var launcher = new FakeLauncher { Output = new ProcessOutput(4, PowerShellHostResolver.ConstrainedMarker + "\n", string.Empty, false) };

        var ex = await Assert.ThrowsAsync<PowerShellHostException>(() =>
            new PowerShellHostResolver(launcher).ResolveAsync(ExistingFile(), CancellationToken.None));

        Assert.Contains("Constrained Language Mode", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, "")]
    [InlineData(0, "no marker here")]
    public async Task A_host_that_cannot_load_BcContainerHelper_is_refused_without_telling_the_agent_to_install_it(int exitCode, string stdout)
    {
        var launcher = new FakeLauncher { Output = new ProcessOutput(exitCode, stdout, "module not found", false) };

        var ex = await Assert.ThrowsAsync<PowerShellHostException>(() =>
            new PowerShellHostResolver(launcher).ResolveAsync(ExistingFile(), CancellationToken.None));

        Assert.Contains("BcContainerHelper does not load", ex.Message, StringComparison.Ordinal);
        Assert.Contains("do not install modules yourself", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Install-Module", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_timed_out_probe_is_refused()
    {
        var launcher = new FakeLauncher { Output = new ProcessOutput(-1, string.Empty, "timed out after 90 s", true) };

        await Assert.ThrowsAsync<PowerShellHostException>(() =>
            new PowerShellHostResolver(launcher).ResolveAsync(ExistingFile(), CancellationToken.None));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("C:\\no\\such\\powershell.exe")]
    public async Task A_missing_host_is_refused_without_probing(string? path)
    {
        var launcher = new FakeLauncher();

        var ex = await Assert.ThrowsAsync<PowerShellHostException>(() =>
            new PowerShellHostResolver(launcher).ResolveAsync(path, CancellationToken.None));

        Assert.Contains("Windows PowerShell 5.1 was not found", ex.Message, StringComparison.Ordinal);
        Assert.Empty(launcher.Calls);
    }

    [Fact]
    public void The_tested_BcContainerHelper_version_is_the_one_CI_pins()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, ".github", "pins.psd1")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        var pins = File.ReadAllText(Path.Combine(dir!.FullName, ".github", "pins.psd1"));
        Assert.Matches($@"BcContainerHelper\s*=\s*'{System.Text.RegularExpressions.Regex.Escape(ServerInfo.TestedBcContainerHelper)}'", pins);
    }
}
