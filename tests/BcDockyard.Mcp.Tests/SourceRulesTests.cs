using System.Text.RegularExpressions;

namespace BcDockyard.Mcp.Tests;

/// <summary>Plan section 4 and 12: nothing writes to stdout except the MCP SDK, and no excluded operation exists.</summary>
public class SourceRulesTests
{
    private static string ServerSourceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "BcDockyard.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "src", "BcDockyard.Mcp");
    }

    [Fact]
    public void Server_code_never_writes_to_stdout()
    {
        var forbidden = new Regex(@"Console\s*\.\s*(Write|WriteLine|Out|OpenStandardOutput|SetOut)\b|\bprintf\b", RegexOptions.CultureInvariant);
        var files = Directory.EnumerateFiles(ServerSourceRoot(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .ToList();

        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            Assert.False(forbidden.IsMatch(File.ReadAllText(file)), $"{Path.GetFileName(file)} writes to stdout; stdout belongs to the MCP SDK.");
        }
    }

    [Fact]
    public void Server_code_never_builds_a_command_line_string()
    {
        foreach (var file in Directory.EnumerateFiles(ServerSourceRoot(), "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")))
        {
            Assert.DoesNotMatch(@"\.Arguments\s*=", File.ReadAllText(file)); // ArgumentList only (plan section 13.2)
        }
    }
}
