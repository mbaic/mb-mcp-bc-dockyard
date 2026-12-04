using System.Text.Json;
using BcDockyard.Mcp.PowerShell;
using BcDockyard.Mcp.Selection;
using BcDockyard.Mcp.Tests.Support;
using BcDockyard.Mcp.Tools;
using ModelContextProtocol.Protocol;

namespace BcDockyard.Mcp.Tests;

/// <summary>The container existence check must not start PowerShell (owner decision, D31).</summary>
public class ToolContextTests
{
    private sealed class CountingRunner : IPowerShellRunner
    {
        public List<(string Operation, string Name)> Calls { get; } = new();

        public Task<PowerShellResult> RunAsync(string operation, IReadOnlyDictionary<string, object?> parameters, bool isReadOnly, TimeSpan timeout, CancellationToken cancellationToken)
        {
            lock (Calls)
            {
                Calls.Add((operation, parameters.TryGetValue("Name", out var n) ? (string?)n ?? string.Empty : string.Empty));
            }

            using var doc = JsonDocument.Parse("""{"ok":true}""");
            return Task.FromResult(new PowerShellResult { Ok = true, Data = doc.RootElement.Clone(), PsHost = "pwsh 7.6.1" });
        }
    }

    private sealed class FakeLister : IContainerLister
    {
        public IReadOnlyList<string>? Names { get; init; }

        public int Calls;

        public Task<IReadOnlyList<string>?> ListNamesAsync(CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(Names);
        }
    }

    private static (ToolContext Context, CountingRunner Runner, FakeLister Lister, SelectionSnapshot Snapshot) Create(IReadOnlyList<string>? live)
    {
        var store = new SelectionStore(new ManualTimeProvider());
        var snapshot = store.Create(new[] { "bcdev", "bctest" });
        var runner = new CountingRunner();
        var lister = new FakeLister { Names = live };
        return (new ToolContext(TestPaths.Options(), runner, new ContainerSelectionService(store), lister), runner, lister, snapshot);
    }

    private static string Text(CallToolResult r) => ((TextContentBlock)Assert.Single(r.Content)).Text;

    [Fact]
    public async Task The_live_check_uses_the_lister_and_never_the_runner()
    {
        var (context, runner, lister, snapshot) = Create(new[] { "bcdev", "bctest" });

        var result = await context.RunMultiAsync(new NoPrompter(), "get_container_status", snapshot.SelectionId, new[] { "bcdev" }, false, "1", n => new() { ["Name"] = n }, default);

        Assert.NotEqual(true, result.IsError);
        Assert.Equal(1, lister.Calls);
        Assert.Equal(new[] { ("get_container_status", "bcdev") }, runner.Calls); // one PowerShell call, no list_containers
    }

    [Fact]
    public async Task A_container_that_vanished_is_rejected_without_starting_PowerShell()
    {
        var (context, runner, _, snapshot) = Create(new[] { "bctest" });

        var result = await context.RunMultiAsync(new NoPrompter(), "get_container_status", snapshot.SelectionId, new[] { "bcdev" }, false, "1", n => new() { ["Name"] = n }, default);

        Assert.True(result.IsError);
        Assert.Contains("no longer exist", Text(result));
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task When_docker_cannot_answer_the_early_check_is_skipped_and_the_module_decides()
    {
        var (context, runner, lister, snapshot) = Create(null);

        var result = await context.RunMultiAsync(new NoPrompter(), "get_container_status", snapshot.SelectionId, new[] { "bcdev" }, false, "1", n => new() { ["Name"] = n }, default);

        Assert.NotEqual(true, result.IsError);
        Assert.Equal(1, lister.Calls);
        Assert.Single(runner.Calls);
    }

    [Fact]
    public async Task Validation_failures_never_reach_docker_or_PowerShell()
    {
        var (context, runner, lister, snapshot) = Create(new[] { "bcdev" });

        var result = await context.RunMultiAsync(new NoPrompter(), "get_container_status", snapshot.SelectionId, new[] { "bcdev" }, false, "2", n => new() { ["Name"] = n }, default);

        Assert.True(result.IsError);
        Assert.Equal(0, lister.Calls);
        Assert.Empty(runner.Calls);
    }
}
