using System.Text.Json;
using BcDockyard.Mcp.Options;
using BcDockyard.Mcp.PowerShell;
using BcDockyard.Mcp.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;

namespace BcDockyard.Mcp.Tests;

/// <summary>Fallback rules of plan section 7.6, with a fake executor (no processes).</summary>
public class PowerShellRunnerPolicyTests
{
    private static readonly PowerShellHost Pwsh = new(PowerShellHost.PwshKind, "pwsh", "7.6.1");
    private static readonly PowerShellHost Win = new(PowerShellHost.WindowsKind, "powershell.exe", "5.1");
    private static readonly IReadOnlyDictionary<string, object?> NoParameters = new Dictionary<string, object?>();

    private sealed class FakeExecutor : IHostExecutor
    {
        public List<PowerShellHost> Calls { get; } = new();

        public Func<PowerShellHost, PowerShellResult> Behavior { get; set; } = _ => new PowerShellResult { Ok = true };

        public Task<PowerShellResult> ExecuteAsync(PowerShellHost host, string operation, IReadOnlyDictionary<string, object?> parameters, TimeSpan timeout, CancellationToken cancellationToken)
        {
            Calls.Add(host);
            return Task.FromResult(Behavior(host));
        }
    }

    private sealed class Hosts : IPowerShellHostSource
    {
        public HostResolution Resolution { get; init; } = new(Pwsh, Win, Array.Empty<string>());

        public Task<HostResolution> GetAsync(CancellationToken cancellationToken) => Task.FromResult(Resolution);
    }

    private static (PowerShellRunner Runner, FakeExecutor Executor) Create(PowerShellMode mode = PowerShellMode.Auto, HostResolution? resolution = null)
    {
        var executor = new FakeExecutor();
        var runner = new PowerShellRunner(TestPaths.Options(v => v["BCDOCKYARD_POWERSHELL"] = mode.ToString().ToLowerInvariant()), new Hosts { Resolution = resolution ?? new(Pwsh, Win, Array.Empty<string>()) }, executor, NullLogger<PowerShellRunner>.Instance);
        return (runner, executor);
    }

    private static Task<PowerShellResult> Run(PowerShellRunner runner, bool readOnly, string op = "list_apps") =>
        runner.RunAsync(op, NoParameters, readOnly, TimeSpan.FromSeconds(5), CancellationToken.None);

    [Fact]
    public async Task Success_on_pwsh_reports_the_host_and_does_not_fall_back()
    {
        var (runner, executor) = Create();

        var result = await Run(runner, true);

        Assert.True(result.Ok);
        Assert.Equal("pwsh 7.6.1", result.PsHost);
        Assert.False(result.FellBack);
        Assert.Equal(new[] { Pwsh }, executor.Calls);
    }

    [Fact]
    public async Task Read_only_failure_on_pwsh_is_retried_once_on_5_1_with_a_warning()
    {
        var (runner, executor) = Create();
        executor.Behavior = host => host.IsPwsh
            ? PowerShellResult.Failure("first line\nsecond line")
            : new PowerShellResult { Ok = true, Warnings = new[] { "runner warning" } };

        var result = await Run(runner, true);

        Assert.True(result.Ok);
        Assert.True(result.FellBack);
        Assert.Equal("powershell 5.1", result.PsHost);
        Assert.Equal(new[] { Pwsh, Win }, executor.Calls);
        Assert.Contains("fell back to Windows PowerShell 5.1: first line", result.Warnings);
        Assert.Contains("runner warning", result.Warnings);
    }

    [Fact]
    public async Task Retry_that_also_fails_returns_the_5_1_failure_and_is_not_retried_again()
    {
        var (runner, executor) = Create();
        executor.Behavior = host => PowerShellResult.Failure("fails on " + host.Kind);

        var result = await Run(runner, true);

        Assert.False(result.Ok);
        Assert.True(result.FellBack);
        Assert.Equal("fails on powershell", result.ErrorMessage);
        Assert.Equal(2, executor.Calls.Count);
    }

    [Fact]
    public async Task State_changing_failure_is_never_retried_and_gets_the_hint()
    {
        var (runner, executor) = Create();
        executor.Behavior = _ => PowerShellResult.Failure("stop failed");

        var result = await Run(runner, false, "stop_container");

        Assert.False(result.Ok);
        Assert.False(result.FellBack);
        Assert.Equal(new[] { Pwsh }, executor.Calls);
        Assert.Equal(FallbackPolicy.StateChangingHint, result.Hint);
        Assert.Contains("BCDOCKYARD_POWERSHELL=powershell", result.Hint);
    }

    [Fact]
    public async Task A_hint_from_the_runner_is_kept()
    {
        var (runner, executor) = Create();
        executor.Behavior = _ => PowerShellResult.Failure("denied", "Run Check-BcContainerHelperPermissions -Fix");

        var result = await Run(runner, false, "stop_container");

        Assert.Equal("Run Check-BcContainerHelperPermissions -Fix", result.Hint);
    }

    [Fact]
    public async Task Timeouts_and_cancellation_are_not_retried()
    {
        var (runner, executor) = Create();
        executor.Behavior = _ => new PowerShellResult { Ok = false, TimedOut = true, ErrorMessage = "timed out after 5 s" };

        var result = await Run(runner, true);

        Assert.True(result.TimedOut);
        Assert.Single(executor.Calls);
    }

    [Theory]
    [InlineData(PowerShellMode.Pwsh)]
    [InlineData(PowerShellMode.Powershell)]
    public async Task Fixed_modes_never_fall_back(PowerShellMode mode)
    {
        var host = mode == PowerShellMode.Pwsh ? Pwsh : Win;
        var (runner, executor) = Create(mode, new HostResolution(host, null, Array.Empty<string>()));
        executor.Behavior = _ => PowerShellResult.Failure("nope");

        var result = await Run(runner, true);

        Assert.False(result.Ok);
        Assert.False(result.FellBack);
        Assert.Single(executor.Calls);
    }

    [Fact]
    public async Task Three_fallbacks_in_a_row_switch_read_only_calls_to_5_1()
    {
        var (runner, executor) = Create();
        executor.Behavior = host => host.IsPwsh ? PowerShellResult.Failure("pwsh broken") : new PowerShellResult { Ok = true };

        for (var i = 0; i < FallbackPolicy.SwitchAfter; i++)
        {
            await Run(runner, true);
        }

        executor.Calls.Clear();
        var next = await Run(runner, true);

        Assert.Equal(new[] { Win }, executor.Calls); // straight to 5.1, one process start
        Assert.Equal("powershell 5.1", next.PsHost);
        Assert.False(next.FellBack);

        executor.Calls.Clear();
        await Run(runner, false, "stop_container");
        Assert.Equal(new[] { Pwsh }, executor.Calls); // state-changing calls keep their host
    }

    [Fact]
    public async Task A_success_on_pwsh_resets_the_consecutive_count()
    {
        var (runner, executor) = Create();
        var failPwsh = true;
        executor.Behavior = host => host.IsPwsh && failPwsh ? PowerShellResult.Failure("x") : new PowerShellResult { Ok = true };

        await Run(runner, true);
        await Run(runner, true);
        failPwsh = false;
        await Run(runner, true);
        failPwsh = true;
        await Run(runner, true);
        await Run(runner, true);
        executor.Calls.Clear();
        await Run(runner, true);

        Assert.Equal(Pwsh, executor.Calls[0]); // only two in a row after the reset: still starts on pwsh
    }

    [Fact]
    public async Task Host_resolution_failure_is_a_failed_result_not_an_exception()
    {
        var executor = new FakeExecutor();
        var runner = new PowerShellRunner(TestPaths.Options(), new FailingHosts(), executor, NullLogger<PowerShellRunner>.Instance);

        var result = await Run(runner, true);

        Assert.False(result.Ok);
        Assert.Contains("No usable PowerShell host", result.ErrorMessage);
        Assert.NotNull(result.Hint);
        Assert.Empty(executor.Calls);
    }

    private sealed class FailingHosts : IPowerShellHostSource
    {
        public Task<HostResolution> GetAsync(CancellationToken cancellationToken) =>
            Task.FromException<HostResolution>(new PowerShellHostException("No usable PowerShell host (mode 'auto'): nothing found."));
    }

    [Fact]
    public void Fallback_policy_exposes_the_switch_state()
    {
        var policy = new FallbackPolicy(PowerShellMode.Auto, Pwsh, Win);

        Assert.False(policy.ReadOnlyDefaultIsFallback);
        Assert.False(policy.Record("op", true, false));
        Assert.False(policy.Record("op", true, false));
        Assert.True(policy.Record("op", true, false));
        Assert.True(policy.ReadOnlyDefaultIsFallback);
        Assert.Equal(Win, policy.FirstHost(true));
        Assert.Equal(Pwsh, policy.FirstHost(false));
    }
}
