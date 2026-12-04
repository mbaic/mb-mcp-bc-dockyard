using BcDockyard.Mcp.Options;
using BcDockyard.Mcp.PowerShell;

namespace BcDockyard.Mcp.Tests;

public class PowerShellHostResolverTests
{
    private sealed class FakeLauncher : IProcessLauncher
    {
        public Dictionary<string, string> Versions { get; } = new();

        public HashSet<string> BcLoads { get; } = new();

        public List<string> Calls { get; } = new();

        public Task<ProcessOutput> RunAsync(string executable, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
        {
            lock (Calls)
            {
                Calls.Add(executable + " " + string.Join(' ', arguments));
            }

            if (!Versions.TryGetValue(executable, out var version))
            {
                return Task.FromResult(new ProcessOutput(-1, string.Empty, "not found", false));
            }

            if (arguments.Any(a => a.Contains("Import-Module", StringComparison.Ordinal)))
            {
                return Task.FromResult(BcLoads.Contains(executable)
                    ? new ProcessOutput(0, "noise\n" + PowerShellHostResolver.BchOkMarker + "\n", string.Empty, false)
                    : new ProcessOutput(1, string.Empty, "module not found", false));
            }

            return Task.FromResult(new ProcessOutput(0, version + "\r\n", string.Empty, false));
        }
    }

    private const string Win = "C:\\Windows\\System32\\WindowsPowerShell\\v1.0\\powershell.exe";

    [Theory]
    [InlineData("7.6.1", true, 7, 6, 1, false)]
    [InlineData("7.7.0-preview.3", true, 7, 7, 0, true)]
    [InlineData("5.1.26100.1", true, 5, 1, 26100, false)]
    [InlineData("garbage", false, 0, 0, 0, false)]
    [InlineData("", false, 0, 0, 0, false)]
    public void Versions_are_parsed(string text, bool ok, int major, int minor, int build, bool preview)
    {
        var parsed = PowerShellHostResolver.TryParseVersion(text, out var version, out var isPreview);

        Assert.Equal(ok, parsed);
        if (ok)
        {
            Assert.Equal((major, minor, build), (version.Major, version.Minor, version.Build));
            Assert.Equal(preview, isPreview);
        }
    }

    [Fact]
    public async Task Picks_the_highest_stable_pwsh_that_loads_BcContainerHelper_and_keeps_5_1_as_fallback()
    {
        var launcher = new FakeLauncher();
        launcher.Versions["pwsh-old"] = "7.6.0";
        launcher.Versions["pwsh-new"] = "7.6.4";
        launcher.Versions["pwsh-preview"] = "7.7.0-preview.3";
        launcher.Versions[Win] = "5.1.26100.1";
        foreach (var host in new[] { "pwsh-old", "pwsh-new", "pwsh-preview", Win })
        {
            launcher.BcLoads.Add(host);
        }

        var result = await new PowerShellHostResolver(launcher).ResolveAsync(
            PowerShellMode.Auto, new[] { "pwsh-old", "pwsh-new", "pwsh-preview" }, Win, CancellationToken.None);

        Assert.Equal("pwsh-new", result.Primary!.Path);
        Assert.Equal("pwsh 7.6.4", result.Primary.Display);
        Assert.Equal(Win, result.Fallback!.Path);
        Assert.Equal("powershell 5.1", result.Fallback.Display);
        Assert.Contains(result.Diagnostics, d => d.Contains("preview", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Rejects_pwsh_older_than_7_6_and_falls_back_to_5_1()
    {
        var launcher = new FakeLauncher();
        launcher.Versions["pwsh"] = "7.5.4";
        launcher.Versions[Win] = "5.1.1";
        launcher.BcLoads.Add("pwsh");
        launcher.BcLoads.Add(Win);

        var result = await new PowerShellHostResolver(launcher).ResolveAsync(PowerShellMode.Auto, new[] { "pwsh" }, Win, CancellationToken.None);

        Assert.Equal(PowerShellHost.WindowsKind, result.Primary!.Kind);
        Assert.Null(result.Fallback);
        Assert.Contains(result.Diagnostics, d => d.Contains("7.6 or later", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Falls_back_to_5_1_when_pwsh_cannot_load_BcContainerHelper()
    {
        var launcher = new FakeLauncher();
        launcher.Versions["pwsh"] = "7.6.1";
        launcher.Versions[Win] = "5.1.1";
        launcher.BcLoads.Add(Win);

        var result = await new PowerShellHostResolver(launcher).ResolveAsync(PowerShellMode.Auto, new[] { "pwsh" }, Win, CancellationToken.None);

        Assert.Equal(PowerShellHost.WindowsKind, result.Primary!.Kind);
        Assert.Contains(result.Diagnostics, d => d.Contains("BcContainerHelper does not load in pwsh", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Falls_back_to_5_1_when_pwsh_is_missing()
    {
        var launcher = new FakeLauncher();
        launcher.Versions[Win] = "5.1.1";
        launcher.BcLoads.Add(Win);

        var result = await new PowerShellHostResolver(launcher).ResolveAsync(PowerShellMode.Auto, Array.Empty<string>(), Win, CancellationToken.None);

        Assert.Equal(PowerShellHost.WindowsKind, result.Primary!.Kind);
    }

    [Fact]
    public async Task Neither_host_usable_is_an_actionable_error()
    {
        var launcher = new FakeLauncher();
        launcher.Versions["pwsh"] = "7.6.1";

        var ex = await Assert.ThrowsAsync<PowerShellHostException>(() =>
            new PowerShellHostResolver(launcher).ResolveAsync(PowerShellMode.Auto, new[] { "pwsh" }, Win, CancellationToken.None));

        Assert.Contains("BcContainerHelper", ex.Message);
        Assert.Contains("Install", ex.Message);
    }

    [Fact]
    public async Task Pwsh_mode_never_considers_5_1_and_powershell_mode_never_considers_pwsh()
    {
        var launcher = new FakeLauncher();
        launcher.Versions["pwsh"] = "7.6.1";
        launcher.Versions[Win] = "5.1.1";
        launcher.BcLoads.Add("pwsh");
        launcher.BcLoads.Add(Win);
        var resolver = new PowerShellHostResolver(launcher);

        var pwsh = await resolver.ResolveAsync(PowerShellMode.Pwsh, new[] { "pwsh" }, Win, CancellationToken.None);
        var windows = await resolver.ResolveAsync(PowerShellMode.Powershell, new[] { "pwsh" }, Win, CancellationToken.None);

        Assert.Equal("pwsh", pwsh.Primary!.Path);
        Assert.Null(pwsh.Fallback);
        Assert.Equal(Win, windows.Primary!.Path);
        Assert.Null(windows.Fallback);
        // One version check and one module check per host, and only in the mode that asked for it.
        Assert.Equal(2, launcher.Calls.Count(c => c.StartsWith(Win, StringComparison.Ordinal)));
        Assert.Equal(2, launcher.Calls.Count(c => c.StartsWith("pwsh ", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Pwsh_mode_without_pwsh_fails()
    {
        var launcher = new FakeLauncher();
        launcher.Versions[Win] = "5.1.1";
        launcher.BcLoads.Add(Win);

        await Assert.ThrowsAsync<PowerShellHostException>(() =>
            new PowerShellHostResolver(launcher).ResolveAsync(PowerShellMode.Pwsh, Array.Empty<string>(), Win, CancellationToken.None));
    }

    [Fact]
    public void An_explicit_path_is_the_only_candidate()
    {
        var candidates = PowerShellHostResolver.DiscoverPwshCandidates("C:\\x\\pwsh.exe", "C:\\other", "C:\\Program Files");

        Assert.Equal(new[] { "C:\\x\\pwsh.exe" }, candidates);
    }
}
