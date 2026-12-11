using System.Text.RegularExpressions;

namespace BcDockyard.Mcp.Tests;

/// <summary>docs/requirements.md sections 1 and 2: nothing writes to stdout except the MCP SDK, and no excluded operation exists.</summary>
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
    public void Every_BCDOCKYARD_setting_named_in_the_source_is_one_ServerOptions_reads()
    {
        // A wrong name in an error hint (BCDOCKYARD_DATA_DIR instead of _JOB_TIMEOUT_SECONDS) sends the user to a setting that does not exist.
        var root = Path.GetFullPath(Path.Combine(ServerSourceRoot(), ".."));
        var read = Regex.Matches(File.ReadAllText(Path.Combine(ServerSourceRoot(), "Options", "ServerOptions.cs")), "\"(BCDOCKYARD_[A-Z_]+)\"")
            .Select(m => m.Groups[1].Value).ToHashSet(); // string literals only: a name in a comment is not read
        var sep = Path.DirectorySeparatorChar;
        var files = Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".ps1", StringComparison.Ordinal) || f.EndsWith(".psm1", StringComparison.Ordinal))
                        && !f.Contains($"{sep}obj{sep}") && !f.Contains($"{sep}bin{sep}"));

        foreach (var file in files)
        {
            foreach (Match match in Regex.Matches(File.ReadAllText(file), @"BCDOCKYARD_[A-Z_]+"))
            {
                Assert.True(read.Contains(match.Value), $"{Path.GetFileName(file)} names {match.Value}, which ServerOptions does not read.");
            }
        }
    }

    [Fact]
    public void PowerShell_ValidatePattern_regexes_equal_the_server_validators()
    {
        // Defence in depth is deliberate, but the copies must not drift apart (M5).
        var allowed = new HashSet<string>
        {
            BcDockyard.Mcp.Validation.InputValidator.NamePattern,
            BcDockyard.Mcp.Validation.InputValidator.TenantPattern,
            BcDockyard.Mcp.Validation.InputValidator.AppIdPattern,
        };
        var moduleRoot = Path.GetFullPath(Path.Combine(ServerSourceRoot(), "..", "BcDockyard"));
        var found = 0;
        foreach (var file in Directory.EnumerateFiles(moduleRoot, "*.ps1", SearchOption.AllDirectories))
        {
            foreach (Match match in Regex.Matches(File.ReadAllText(file), @"ValidatePattern\('([^']+)'\)"))
            {
                found++;
                Assert.True(allowed.Contains(match.Groups[1].Value), $"{Path.GetFileName(file)}: ValidatePattern '{match.Groups[1].Value}' is not a server validator pattern.");
            }
        }

        Assert.True(found > 0);
    }

    [Fact]
    public void Server_code_never_builds_a_command_line_string()
    {
        foreach (var file in Directory.EnumerateFiles(ServerSourceRoot(), "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")))
        {
            Assert.DoesNotMatch(@"\.Arguments\s*=", File.ReadAllText(file)); // ArgumentList only (docs/requirements.md section 5.2)
        }
    }

    [Fact]
    public void Every_child_process_gets_an_explicit_working_directory()
    {
        // The inherited working directory is the client's (often an untrusted workspace): DLL and binary planting.
        foreach (var file in Directory.EnumerateFiles(ServerSourceRoot(), "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")))
        {
            var text = File.ReadAllText(file);
            var starts = Regex.Matches(text, @"new\s+ProcessStartInfo\s*\(").Count;
            var directories = Regex.Matches(text, @"WorkingDirectory\s*=").Count;
            Assert.True(starts == directories, $"{Path.GetFileName(file)}: {starts} ProcessStartInfo, {directories} WorkingDirectory.");
        }
    }
}
