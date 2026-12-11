using System.Diagnostics;
using BcDockyard.Mcp.PowerShell;

namespace BcDockyard.Mcp.Tests;

/// <summary>N2: the Windows PowerShell 5.1 child must not see PowerShell 7's module folders.</summary>
public class ChildEnvironmentTests
{
    private const char Sep = ';';

    [Fact]
    public void PowerShell_7_module_folders_are_removed_and_every_other_entry_keeps_its_place()
    {
        // The usual value when the client was started from a pwsh 7 terminal: PS7 folders first, then the Windows PowerShell ones.
        var ps7 = new[] { @"C:\Users\me\Documents\PowerShell\Modules", @"C:\Program Files\PowerShell\Modules", @"C:\Program Files\PowerShell\7\Modules" };
        var stub = @"C:\Temp\stub-modules";
        var value = string.Join(Sep, new[] { stub, ps7[0], ps7[1], ps7[2], @"C:\Users\me\Documents\WindowsPowerShell\Modules", @"C:\Windows\system32\WindowsPowerShell\v1.0\Modules" });

        var cleaned = ChildEnvironment.RemoveFolders(value, ps7);

        Assert.Equal(
            string.Join(Sep, new[] { stub, @"C:\Users\me\Documents\WindowsPowerShell\Modules", @"C:\Windows\system32\WindowsPowerShell\v1.0\Modules" }),
            cleaned);
    }

    [Fact]
    public void Case_and_a_trailing_separator_do_not_hide_a_PowerShell_7_folder()
    {
        var cleaned = ChildEnvironment.RemoveFolders(@"c:\program files\powershell\7\modules\" + Sep + @"D:\keep", new[] { @"C:\Program Files\PowerShell\7\Modules" });

        Assert.Equal(@"D:\keep", cleaned);
    }

    [Fact]
    public void An_empty_or_missing_value_stays_empty()
    {
        Assert.Equal(string.Empty, ChildEnvironment.RemoveFolders(null, new[] { "x" }));
        Assert.Equal(string.Empty, ChildEnvironment.RemoveFolders(string.Empty, new[] { "x" }));
    }

    [Fact]
    public void The_start_info_of_the_child_loses_the_PowerShell_7_folders_of_this_machine()
    {
        var info = new ProcessStartInfo("powershell.exe");
        var ps7 = ChildEnvironment.PowerShell7ModuleFolders();
        info.Environment["PSModulePath"] = string.Join(Sep, ps7.Prepend(@"C:\Temp\stub-modules"));

        ChildEnvironment.RemovePowerShell7Modules(info);

        Assert.Equal(@"C:\Temp\stub-modules", info.Environment["PSModulePath"]);
    }

    [Fact]
    public void The_PowerShell_7_folders_are_the_three_documented_ones()
    {
        var folders = ChildEnvironment.PowerShell7ModuleFolders();

        Assert.Equal(3, folders.Count);
        Assert.All(folders, f => Assert.Contains("PowerShell", f, StringComparison.Ordinal));
        Assert.Contains(folders, f => f.EndsWith(Path.Combine("PowerShell", "7", "Modules"), StringComparison.Ordinal));
    }
}
