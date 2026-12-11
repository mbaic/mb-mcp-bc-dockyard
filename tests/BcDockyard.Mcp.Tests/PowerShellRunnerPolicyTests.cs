using BcDockyard.Mcp.PowerShell;

namespace BcDockyard.Mcp.Tests;

/// <summary>The runner: one checked host, no retry (D59), with a fake executor (no processes).</summary>
public class PowerShellRunnerPolicyTests
{
    private static readonly PowerShellHost Host = new("powershell.exe");
    private static readonly IReadOnlyDictionary<string, object?> NoParameters = new Dictionary<string, object?>();

    private sealed class FakeExecutor : IHostExecutor
    {
        public List<PowerShellHost> Calls { get; } = new();

        public Func<PowerShellResult> Behavior { get; set; } = () => new PowerShellResult { Ok = true };

        public Task<PowerShellResult> ExecuteAsync(PowerShellHost host, string operation, IReadOnlyDictionary<string, object?> parameters, TimeSpan timeout, CancellationToken cancellationToken)
        {
            Calls.Add(host);
            return Task.FromResult(Behavior());
        }
    }

    private sealed class Hosts : IPowerShellHostSource
    {
        public Task<HostResolution> GetAsync(CancellationToken cancellationToken) => Task.FromResult(new HostResolution(Host, "6.1.21"));
    }

    private sealed class FailingHosts : IPowerShellHostSource
    {
        public Task<HostResolution> GetAsync(CancellationToken cancellationToken) =>
            Task.FromException<HostResolution>(new PowerShellHostException("No usable PowerShell host: nothing found."));
    }

    private static Task<PowerShellResult> Run(PowerShellRunner runner) =>
        runner.RunAsync("list_apps", NoParameters, TimeSpan.FromSeconds(5), CancellationToken.None);

    [Fact]
    public async Task A_call_runs_once_on_the_checked_host()
    {
        var executor = new FakeExecutor();

        var result = await Run(new PowerShellRunner(new Hosts(), executor));

        Assert.True(result.Ok);
        Assert.Equal(new[] { Host }, executor.Calls);
    }

    [Fact]
    public async Task A_failed_call_is_never_retried()
    {
        // A retry could repeat a stop or restart, and a domain error such as "container not running" would only fail again.
        var executor = new FakeExecutor { Behavior = () => PowerShellResult.Failure("boom") };

        var result = await Run(new PowerShellRunner(new Hosts(), executor));

        Assert.False(result.Ok);
        Assert.Equal("boom", result.ErrorMessage);
        Assert.Single(executor.Calls);
    }

    [Fact]
    public async Task No_usable_host_is_an_actionable_failure_and_nothing_runs()
    {
        var executor = new FakeExecutor();

        var result = await Run(new PowerShellRunner(new FailingHosts(), executor));

        Assert.False(result.Ok);
        Assert.Contains("No usable PowerShell host", result.ErrorMessage);
        Assert.NotNull(result.Hint);
        Assert.Empty(executor.Calls);
    }

    [Fact]
    public async Task Cancellation_while_waiting_for_the_host_is_reported_as_cancelled()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var runner = new PowerShellRunner(new NeverReadyHosts(), new FakeExecutor());

        var result = await runner.RunAsync("list_apps", NoParameters, TimeSpan.FromSeconds(5), cts.Token);

        Assert.True(result.Cancelled);
    }

    private sealed class NeverReadyHosts : IPowerShellHostSource
    {
        public Task<HostResolution> GetAsync(CancellationToken cancellationToken) => Task.FromCanceled<HostResolution>(cancellationToken);
    }
}
