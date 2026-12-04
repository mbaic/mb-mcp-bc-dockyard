using BcDockyard.Mcp.Selection;
using BcDockyard.Mcp.Tests.Support;
using BcDockyard.Mcp.Validation;

namespace BcDockyard.Mcp.Tests;

public class InputValidatorTests
{
    private static (SelectionStore Store, SelectionSnapshot Snapshot) Snapshot(params string[] names)
    {
        var store = new SelectionStore(new ManualTimeProvider());
        return (store, store.Create(names.Length == 0 ? new[] { "bcdev", "bctest", "bcprod" } : names));
    }

    [Theory]
    [InlineData("bcdev", true)]
    [InlineData("BC-1.test_2", true)]
    [InlineData("1abc", true)]
    [InlineData("", false)]
    [InlineData("-bad", false)]
    [InlineData("has space", false)]
    [InlineData("semi;colon", false)]
    [InlineData("a`b", false)]
    public void Container_names_follow_the_module_pattern(string name, bool valid)
    {
        Assert.Equal(valid, InputValidator.IsValidName(name));
    }

    [Fact]
    public void Names_longer_than_64_characters_are_rejected()
    {
        Assert.True(InputValidator.IsValidName(new string('a', 64)));
        Assert.False(InputValidator.IsValidName(new string('a', 65)));
    }

    [Theory]
    [InlineData("default", true)]
    [InlineData("t-1_x", true)]
    [InlineData("a b", false)]
    [InlineData("", false)]
    public void Tenants_follow_the_module_pattern(string tenant, bool valid)
    {
        Assert.Equal(valid, InputValidator.IsValidTenant(tenant));
    }

    [Fact]
    public void Ranges_are_inclusive_and_the_message_names_the_parameter()
    {
        Assert.True(InputValidator.ValidateRange("lines", 1, 1, 2000).IsValid);
        Assert.True(InputValidator.ValidateRange("lines", 2000, 1, 2000).IsValid);
        var bad = InputValidator.ValidateRange("lines", 2001, 1, 2000);
        Assert.False(bad.IsValid);
        Assert.Contains("lines", bad.Error);
    }

    [Fact]
    public void Missing_selectionId_is_rejected_with_the_rule()
    {
        var (store, _) = Snapshot();

        var result = InputValidator.ValidateSelection(store, false, null, "bcdev", null, false, "1", false, out var selection);

        Assert.False(result.IsValid);
        Assert.Null(selection);
        Assert.Contains("list_containers", result.Error);
    }

    [Fact]
    public void Unknown_and_expired_selectionId_are_rejected()
    {
        var clock = new ManualTimeProvider();
        var store = new SelectionStore(clock);
        var snapshot = store.Create(new[] { "bcdev" });

        var unknown = InputValidator.ValidateSelection(store, false, "nope", "bcdev", null, false, "bcdev", false, out _);
        clock.Advance(TimeSpan.FromMinutes(11));
        var expired = InputValidator.ValidateSelection(store, false, snapshot.SelectionId, "bcdev", null, false, "bcdev", false, out _);

        Assert.Contains("unknown", unknown.Error);
        Assert.Contains("expired", expired.Error);
        Assert.Contains("list_containers", expired.Error);
    }

    [Fact]
    public void Single_tool_needs_a_container_and_rejects_the_multi_parameters()
    {
        var (store, snapshot) = Snapshot();

        Assert.False(InputValidator.ValidateSelection(store, false, snapshot.SelectionId, null, null, false, "1", false, out _).IsValid);
        Assert.False(InputValidator.ValidateSelection(store, false, snapshot.SelectionId, "bcdev", new[] { "bctest" }, false, "1", false, out _).IsValid);
        Assert.False(InputValidator.ValidateSelection(store, false, snapshot.SelectionId, "bcdev", null, true, "1", false, out _).IsValid);
    }

    [Fact]
    public void Multi_tool_needs_exactly_one_of_containers_or_all()
    {
        var (store, snapshot) = Snapshot();

        Assert.False(InputValidator.ValidateSelection(store, true, snapshot.SelectionId, null, null, false, "all", false, out _).IsValid);
        Assert.False(InputValidator.ValidateSelection(store, true, snapshot.SelectionId, null, new[] { "bcdev" }, true, "all", false, out _).IsValid);
        Assert.True(InputValidator.ValidateSelection(store, true, snapshot.SelectionId, null, null, true, "all", false, out _).IsValid);
        Assert.True(InputValidator.ValidateSelection(store, true, snapshot.SelectionId, null, new[] { "bcdev" }, false, "1", false, out _).IsValid);
    }

    [Fact]
    public void Duplicates_and_more_than_20_names_are_rejected()
    {
        var names = Enumerable.Range(1, 25).Select(i => "bc" + i).ToArray();
        var (store, snapshot) = Snapshot(names);

        var duplicate = InputValidator.ValidateSelection(store, true, snapshot.SelectionId, null, new[] { "bc1", "BC1" }, false, "1", false, out _);
        var tooMany = InputValidator.ValidateSelection(store, true, snapshot.SelectionId, null, names.Take(21).ToArray(), false, "all", false, out _);

        Assert.Contains("more than once", duplicate.Error);
        Assert.Contains("At most 20", tooMany.Error);
    }

    [Fact]
    public void Name_outside_the_snapshot_is_rejected_and_the_available_list_is_shown()
    {
        var (store, snapshot) = Snapshot();

        var result = InputValidator.ValidateSelection(store, false, snapshot.SelectionId, "other", null, false, "other", false, out _);

        Assert.False(result.IsValid);
        Assert.Contains("not in the list", result.Error);
        Assert.Contains("1. bcdev", result.Error);
    }

    [Fact]
    public void Numbers_are_never_identifiers()
    {
        var (store, snapshot) = Snapshot();

        var result = InputValidator.ValidateSelection(store, false, snapshot.SelectionId, "2", null, false, "2", false, out _);

        Assert.False(result.IsValid);
    }

    [Fact]
    public void Without_elicitation_userChoice_is_required_and_must_match_exactly()
    {
        var (store, snapshot) = Snapshot();

        var missing = InputValidator.ValidateSelection(store, false, snapshot.SelectionId, "bctest", null, false, null, false, out _);
        var mismatch = InputValidator.ValidateSelection(store, false, snapshot.SelectionId, "bctest", null, false, "1", false, out _);
        var match = InputValidator.ValidateSelection(store, false, snapshot.SelectionId, "bctest", null, false, "2", false, out var selection);

        Assert.Contains("userChoice", missing.Error);
        Assert.Contains("selects bcdev", mismatch.Error);
        Assert.True(match.IsValid);
        Assert.Equal(new[] { "bctest" }, selection!.Containers);
        Assert.Equal(SelectionMethod.UserChoice, selection.Method);
    }

    [Fact]
    public void Multi_choice_must_equal_the_requested_set_regardless_of_order()
    {
        var (store, snapshot) = Snapshot();

        var ok = InputValidator.ValidateSelection(store, true, snapshot.SelectionId, null, new[] { "bctest", "bcdev" }, false, "1 and 2", false, out _);
        var narrower = InputValidator.ValidateSelection(store, true, snapshot.SelectionId, null, new[] { "bctest", "bcdev" }, false, "1", false, out _);
        var wider = InputValidator.ValidateSelection(store, true, snapshot.SelectionId, null, new[] { "bcdev" }, false, "all", false, out _);

        Assert.True(ok.IsValid);
        Assert.False(narrower.IsValid);
        Assert.False(wider.IsValid);
    }

    [Fact]
    public void All_resolves_to_the_snapshot_and_is_reported()
    {
        var (store, snapshot) = Snapshot();

        var result = InputValidator.ValidateSelection(store, true, snapshot.SelectionId, null, null, true, "all", false, out var selection);

        Assert.True(result.IsValid);
        Assert.True(selection!.ResolvedFromAll);
        Assert.Equal(3, selection.Containers.Count);
    }

    [Fact]
    public void With_elicitation_userChoice_is_not_needed_here()
    {
        var (store, snapshot) = Snapshot();

        var result = InputValidator.ValidateSelection(store, false, snapshot.SelectionId, "bcdev", null, false, null, true, out var selection);

        Assert.True(result.IsValid);
        Assert.Equal(SelectionMethod.Elicitation, selection!.Method);
    }

    [Fact]
    public void Containers_that_vanished_are_rejected()
    {
        var gone = InputValidator.EnsureStillExist(new[] { "bcdev", "bctest" }, new[] { "BCDEV" });

        Assert.False(gone.IsValid);
        Assert.Contains("bctest", gone.Error);
        Assert.True(InputValidator.EnsureStillExist(new[] { "bcdev" }, new[] { "BCDEV" }).IsValid);
    }
}
