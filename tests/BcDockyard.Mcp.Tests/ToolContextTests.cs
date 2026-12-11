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

        public Task<PowerShellResult> RunAsync(string operation, IReadOnlyDictionary<string, object?> parameters, TimeSpan timeout, CancellationToken cancellationToken)
        {
            lock (Calls)
            {
                Calls.Add((operation, parameters.TryGetValue("Name", out var n) ? (string?)n ?? string.Empty : string.Empty));
            }

            using var doc = JsonDocument.Parse("""{"ok":true}""");
            return Task.FromResult(new PowerShellResult { Ok = true, Data = doc.RootElement.Clone() });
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

    private static string Text(CallToolResult r) => ((TextContentBlock)r.Content.Last()).Text;

    /// <summary>Fails the test if the user is asked: read-only calls without a selectionId never prompt (D53).</summary>
    private sealed class NeverAskPrompter : IUserChoicePrompter
    {
        public bool IsAvailable => true;

        public Task<PromptResult> AskAsync(SelectionSnapshot snapshot, IReadOnlyList<string> preselected, bool multi, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("A read-only call without a selectionId must not ask the user.");
    }

    [Fact]
    public async Task The_live_check_uses_the_lister_and_never_the_runner()
    {
        var (context, runner, lister, snapshot) = Create(new[] { "bcdev", "bctest" });

        var result = await context.RunMultiAsync(new NoPrompter(), "get_container_status", snapshot.SelectionId, new[] { "bcdev" }, false, n => new() { ["Name"] = n }, default);

        Assert.NotEqual(true, result.IsError);
        Assert.Equal(1, lister.Calls);
        Assert.Equal(new[] { ("get_container_status", "bcdev") }, runner.Calls); // one PowerShell call, no list_containers
    }

    [Fact]
    public async Task A_container_that_vanished_is_rejected_without_starting_PowerShell()
    {
        var (context, runner, _, snapshot) = Create(new[] { "bctest" });

        var result = await context.RunMultiAsync(new NoPrompter(), "get_container_status", snapshot.SelectionId, new[] { "bcdev" }, false, n => new() { ["Name"] = n }, default);

        Assert.True(result.IsError);
        Assert.Contains("no longer exist", Text(result));
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task When_docker_cannot_answer_the_early_check_is_skipped_and_the_module_decides()
    {
        var (context, runner, lister, snapshot) = Create(null);

        var result = await context.RunMultiAsync(new NoPrompter(), "get_container_status", snapshot.SelectionId, new[] { "bcdev" }, false, n => new() { ["Name"] = n }, default);

        Assert.NotEqual(true, result.IsError);
        Assert.Equal(1, lister.Calls);
        Assert.Single(runner.Calls);
    }

    [Fact]
    public async Task Validation_failures_never_reach_docker_or_PowerShell()
    {
        var (context, runner, lister, snapshot) = Create(new[] { "bcdev" });

        var result = await context.RunMultiAsync(new NoPrompter(), "get_container_status", snapshot.SelectionId, new[] { "bczzz" }, false, n => new() { ["Name"] = n }, default);

        Assert.True(result.IsError);
        Assert.Equal(0, lister.Calls);
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task A_read_only_call_without_selectionId_runs_the_named_container_from_the_live_list()
    {
        var (context, runner, lister, _) = Create(new[] { "bcdev", "bctest" });

        var result = await context.RunMultiAsync(new NeverAskPrompter(), "get_container_status", null, new[] { "BCTEST" }, false, n => new() { ["Name"] = n }, default);

        Assert.NotEqual(true, result.IsError);
        Assert.Equal(1, lister.Calls);
        Assert.Equal(new[] { ("get_container_status", "bctest") }, runner.Calls); // canonical name from the live list
    }

    [Fact]
    public async Task A_read_only_call_without_selectionId_rejects_an_unknown_name_without_starting_PowerShell()
    {
        var (context, runner, _, _) = Create(new[] { "bcdev" });

        var result = await context.RunMultiAsync(new NeverAskPrompter(), "get_container_status", null, new[] { "bcprod" }, false, n => new() { ["Name"] = n }, default);

        Assert.True(result.IsError);
        Assert.Contains("no Business Central container named 'bcprod'", Text(result));
        Assert.Contains("bcdev", Text(result));
        Assert.Empty(runner.Calls);
    }

    [Fact]
    public async Task A_read_only_call_without_selectionId_and_all_runs_every_live_container()
    {
        var (context, runner, _, _) = Create(new[] { "bcdev", "bctest", "bcprod" });

        var result = await context.RunMultiAsync(new NeverAskPrompter(), "get_container_status", null, null, true, n => new() { ["Name"] = n }, default);

        Assert.NotEqual(true, result.IsError);
        Assert.Equal(new[] { "bcdev", "bcprod", "bctest" }, runner.Calls.Select(c => c.Name).OrderBy(n => n));
        Assert.Contains("\"resolvedFromAll\":true", Text(result));
    }

    [Fact]
    public async Task Without_a_live_list_all_is_refused_and_named_containers_are_left_to_the_module()
    {
        var (context, runner, _, _) = Create(null);

        var all = await context.RunMultiAsync(new NeverAskPrompter(), "get_container_status", null, null, true, n => new() { ["Name"] = n }, default);
        var named = await context.RunMultiAsync(new NeverAskPrompter(), "get_container_status", null, new[] { "bcdev" }, false, n => new() { ["Name"] = n }, default);

        Assert.True(all.IsError);
        Assert.NotEqual(true, named.IsError);
        Assert.Equal(new[] { ("get_container_status", "bcdev") }, runner.Calls);
    }

    [Fact]
    public async Task A_read_only_call_without_selectionId_still_validates_names()
    {
        var (context, runner, lister, _) = Create(new[] { "bcdev" });

        var result = await context.RunMultiAsync(new NeverAskPrompter(), "get_container_status", null, new[] { "bad name;" }, false, n => new() { ["Name"] = n }, default);

        Assert.True(result.IsError);
        Assert.Equal(0, lister.Calls);
        Assert.Empty(runner.Calls);
    }
}
