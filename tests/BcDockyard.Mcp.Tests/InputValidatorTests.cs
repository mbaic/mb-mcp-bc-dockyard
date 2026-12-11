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

        var result = InputValidator.ValidateSelection(store, false, null, "bcdev", null, false, out var selection);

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

        var unknown = InputValidator.ValidateSelection(store, false, "nope", "bcdev", null, false, out _);
        clock.Advance(TimeSpan.FromMinutes(11));
        var expired = InputValidator.ValidateSelection(store, false, snapshot.SelectionId, "bcdev", null, false, out _);

        Assert.Contains("unknown", unknown.Error);
        Assert.Contains("expired", expired.Error);
        Assert.Contains("list_containers", expired.Error);
    }

    [Fact]
    public void Single_tool_needs_a_container_and_rejects_the_multi_parameters()
    {
        var (store, snapshot) = Snapshot();

        Assert.False(InputValidator.ValidateSelection(store, false, snapshot.SelectionId, null, null, false, out _).IsValid);
        Assert.False(InputValidator.ValidateSelection(store, false, snapshot.SelectionId, "bcdev", new[] { "bctest" }, false, out _).IsValid);
        Assert.False(InputValidator.ValidateSelection(store, false, snapshot.SelectionId, "bcdev", null, true, out _).IsValid);
    }

    [Fact]
    public void Multi_tool_needs_exactly_one_of_containers_or_all()
    {
        var (store, snapshot) = Snapshot();

        Assert.False(InputValidator.ValidateSelection(store, true, snapshot.SelectionId, null, null, false, out _).IsValid);
        Assert.False(InputValidator.ValidateSelection(store, true, snapshot.SelectionId, null, new[] { "bcdev" }, true, out _).IsValid);
        Assert.True(InputValidator.ValidateSelection(store, true, snapshot.SelectionId, null, null, true, out _).IsValid);
        Assert.True(InputValidator.ValidateSelection(store, true, snapshot.SelectionId, null, new[] { "bcdev" }, false, out _).IsValid);
    }

    [Fact]
    public void Duplicates_and_more_than_20_names_are_rejected()
    {
        var names = Enumerable.Range(1, 25).Select(i => "bc" + i).ToArray();
        var (store, snapshot) = Snapshot(names);

        var duplicate = InputValidator.ValidateSelection(store, true, snapshot.SelectionId, null, new[] { "bc1", "BC1" }, false, out _);
        var tooMany = InputValidator.ValidateSelection(store, true, snapshot.SelectionId, null, names.Take(21).ToArray(), false, out _);

        Assert.Contains("more than once", duplicate.Error);
        Assert.Contains("At most 20", tooMany.Error);
    }

    [Fact]
    public void Name_outside_the_snapshot_is_rejected_and_the_available_list_is_shown()
    {
        var (store, snapshot) = Snapshot();

        var result = InputValidator.ValidateSelection(store, false, snapshot.SelectionId, "other", null, false, out _);

        Assert.False(result.IsValid);
        Assert.Contains("not in the list", result.Error);
        Assert.Contains("1. bcdev", result.Error);
    }

    [Fact]
    public void Numbers_are_never_identifiers()
    {
        var (store, snapshot) = Snapshot();

        var result = InputValidator.ValidateSelection(store, false, snapshot.SelectionId, "2", null, false, out _);

        Assert.False(result.IsValid);
    }

    [Fact]
    public void Requested_names_are_checked_against_the_snapshot_and_returned_in_canonical_case()
    {
        var (store, snapshot) = Snapshot();

        var ok = InputValidator.ValidateSelection(store, false, snapshot.SelectionId, "BCTEST", null, false, out var selection);
        var unknown = InputValidator.ValidateSelection(store, false, snapshot.SelectionId, "other", null, false, out _);

        Assert.True(ok.IsValid);
        Assert.Equal(new[] { "bctest" }, selection!.Containers);
        Assert.Equal(SelectionMethod.Snapshot, selection.Method);
        Assert.False(unknown.IsValid);
        Assert.Contains("not in the list", unknown.Error);
    }

    [Fact]
    public void All_resolves_to_the_snapshot_and_is_reported()
    {
        var (store, snapshot) = Snapshot();

        var result = InputValidator.ValidateSelection(store, true, snapshot.SelectionId, null, null, true, out var selection);

        Assert.True(result.IsValid);
        Assert.True(selection!.ResolvedFromAll);
        Assert.Equal(3, selection.Containers.Count);
    }

    [Fact]
    public void Containers_that_vanished_are_rejected()
    {
        var gone = InputValidator.EnsureStillExist(new[] { "bcdev", "bctest" }, new[] { "BCDEV" });

        Assert.False(gone.IsValid);
        Assert.Contains("bctest", gone.Error);
        Assert.True(InputValidator.EnsureStillExist(new[] { "bcdev" }, new[] { "BCDEV" }).IsValid);
    }

    [Fact]
    public void App_ids_are_validated_lower_cased_and_de_duplicated()
    {
        var result = InputValidator.ValidateAppIds("appIds", new[] { "AAAAAAAA-0000-0000-0000-000000000001", "aaaaaaaa-0000-0000-0000-000000000001", "bbbbbbbb-0000-0000-0000-000000000002" }, out var ids);

        Assert.True(result.IsValid);
        Assert.Equal(new[] { "aaaaaaaa-0000-0000-0000-000000000001", "bbbbbbbb-0000-0000-0000-000000000002" }, ids);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-guid")]
    [InlineData("aaaaaaaa-0000-0000-0000-00000000000g")]
    [InlineData("{aaaaaaaa-0000-0000-0000-000000000001}")]
    public void Bad_app_ids_are_rejected(string? value)
    {
        var list = value is null ? null : (value.Length == 0 ? Array.Empty<string>() : new[] { value });

        Assert.False(InputValidator.ValidateAppIds("appIds", list, out _).IsValid);
    }

    [Theory]
    [InlineData(@"C:\Apps", true)]
    [InlineData(@"d:\apps\my app\build", true)]
    [InlineData(@"C:\", true)]
    [InlineData(@"Apps", false)]
    [InlineData(@"\\server\share", false)]
    [InlineData(@"\\?\C:\Apps", false)]
    [InlineData(@"C:Apps", false)]
    [InlineData(@"C:\Apps\..\x", false)]
    [InlineData(@"C:\Apps\.\x", false)]
    [InlineData(@"C:\Apps\a:b", false)]
    [InlineData("C:\\Apps\\a\nb", false)]
    [InlineData(@"C:\Apps\a*", false)]
    [InlineData(null, false)]
    public void Folder_paths_must_be_absolute_local_paths(string? path, bool valid)
    {
        Assert.Equal(valid, InputValidator.ValidateFolderPath("folderPath", path).IsValid);
    }

    [Fact]
    public void Plan_ids_are_32_lower_case_hex_characters()
    {
        Assert.True(InputValidator.IsValidPlanId(new string('a', 32)));
        Assert.False(InputValidator.IsValidPlanId(new string('A', 32)));
        Assert.False(InputValidator.IsValidPlanId(new string('a', 31)));
        Assert.False(InputValidator.IsValidPlanId(null));
    }
}
