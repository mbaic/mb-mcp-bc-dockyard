using System.Text.RegularExpressions;
using BcDockyard.Mcp.Plans;
using BcDockyard.Mcp.Tests.Support;

namespace BcDockyard.Mcp.Tests;

/// <summary>
/// skills/bc-dockyard/SKILL.md must match the server: valid frontmatter, every tool and parameter it names exists, result fields
/// and environment variables it names appear in the source, and every registered tool is covered.
/// </summary>
public class SkillDocumentTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "BcDockyard.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static string SkillPath() => Path.Combine(RepoRoot(), "skills", "bc-dockyard", "SKILL.md");

    private static string ReadSkill() => File.ReadAllText(SkillPath()).Replace("\r\n", "\n");

    private static IEnumerable<string> BacktickTokens(string text) =>
        Regex.Matches(text, "`([^`\n]+)`").Select(m => m.Groups[1].Value.Trim());

    [Fact]
    public void Frontmatter_follows_the_agent_skill_format_and_the_file_stays_short()
    {
        var text = ReadSkill();

        Assert.StartsWith("---\n", text);
        var end = text.IndexOf("\n---\n", 4, StringComparison.Ordinal);
        Assert.True(end > 0, "frontmatter is not closed");
        var front = text[4..end].Split('\n').Select(l => l.Split(':', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0].Trim(), p => p[1].Trim());

        // VS Code: name lowercase letters, digits, hyphens, max 64, equals the folder name; description max 1024.
        Assert.Equal("bc-dockyard", front["name"]);
        Assert.Matches("^[a-z0-9-]{1,64}$", front["name"]);
        Assert.Equal("bc-dockyard", new DirectoryInfo(Path.GetDirectoryName(SkillPath())!).Name);
        Assert.InRange(front["description"].Length, 100, 1024);
        Assert.DoesNotContain("<", front["description"]);
        Assert.DoesNotContain(">", front["description"]);

        // Anthropic skill authoring guidance: the description is in the third person and says what the skill does and when to use it.
        Assert.False(front["description"].StartsWith("Use", StringComparison.OrdinalIgnoreCase), "description must say what the skill does first, in the third person");
        Assert.Contains("Use when", front["description"]);

        // The skill is installed on its own (plugin, ~/.claude/skills): it must not point at repository files it does not ship with.
        Assert.DoesNotMatch(@"(?<![\w/])docs/|README\.md|reference/", text);
        Assert.True(text.Split('\n').Length <= 250, "SKILL.md must stay within about 250 lines");
    }

    [Fact]
    public void The_skill_never_ships_a_runnable_script()
    {
        // K1: the update recipe once put elevated, destructive commands into the agent's context. The skill may name commands
        // in order to forbid them, but it must not contain a code block that could be run.
        var text = ReadSkill();

        Assert.DoesNotMatch(@"```\s*(powershell|pwsh|ps1|bash|sh|cmd)\b", text);
        Assert.DoesNotContain("Remove-Item -", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_skill_states_the_safety_rules_the_server_enforces()
    {
        // N11: these sentences are what keeps an agent from working around a control; a rewrite must not drop them.
        var text = ReadSkill();

        // never elevated: the server refuses (W1), so the agent must not suggest it
        Assert.Contains("never suggest running VS Code, Copilot or a terminal as administrator", text, StringComparison.Ordinal);
        Assert.Contains("bc-dockyard refuses to run elevated", text, StringComparison.Ordinal);
        Assert.Contains("Never run it yourself", text, StringComparison.Ordinal);

        // what -Fix grants, said before the user is asked to run it
        Assert.Contains("`Check-BcContainerHelperPermissions -Fix`", text, StringComparison.Ordinal);
        Assert.Contains("Docker and hosts-file access, which equals administrator rights", text, StringComparison.Ordinal);

        // form retries are capped: once for the selection form, once more for the confirmation form, then stop
        Assert.Contains("call the tool again once", text, StringComparison.Ordinal);
        Assert.Contains("call the apply tool once more to show the form again; if it fails again, stop", text, StringComparison.Ordinal);

        // one container per state change, and a selectionId works once
        Assert.Contains("restart_container", text, StringComparison.Ordinal);
        Assert.Contains("take exactly one `container`: for two containers, call a changing tool twice, with one choice each time", text, StringComparison.Ordinal);
        Assert.Contains("a `selectionId` works once", text, StringComparison.Ordinal);

        // the BcContainerHelper update steps are named by their guide, not by a repository path (SKILL.md ships on its own)
        Assert.Contains("BcContainerHelper: install, update, revert", text, StringComparison.Ordinal);
        Assert.DoesNotContain("README on the release page", text, StringComparison.Ordinal);
    }

    [PowerShellFact]
    public async Task Every_tool_and_parameter_in_the_skill_exists_and_every_tool_is_covered()
    {
        await using var server = await ServerHarness.StartAsync("list");
        var tools = (await server.Client.ListToolsAsync()).ToDictionary(
            t => t.Name,
            t => t.JsonSchema.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToHashSet());
        var allParameters = tools.Values.SelectMany(p => p).ToHashSet();
        var text = ReadSkill();
        var tokens = BacktickTokens(text).ToList();
        var sources = string.Join('\n', Directory.EnumerateFiles(Path.Combine(RepoRoot(), "src"), "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".cs") || f.EndsWith(".ps1")) && !f.Contains("/obj/") && !f.Contains("/bin/") && !f.Contains("\\obj\\") && !f.Contains("\\bin\\"))
            .Select(File.ReadAllText));

        // 1. every snake_case token is a registered tool, and every registered tool is named
        foreach (var token in tokens.Where(t => Regex.IsMatch(t, "^[a-z]+(_[a-z]+)+$")))
        {
            Assert.True(tools.ContainsKey(token), $"SKILL.md names the tool '{token}', which the server does not register.");
        }

        foreach (var name in tools.Keys)
        {
            Assert.Contains($"`{name}`", text);
        }

        // 2. in the request-to-tool table, every parameter belongs to a tool of the same row
        var rows = text.Split('\n').Where(l => l.StartsWith("| ") && Regex.IsMatch(l, @"`[a-z]+(_[a-z]+)+`")).ToList();
        Assert.True(rows.Count >= 10, "request-to-tool table not found");
        foreach (var row in rows)
        {
            var cells = row.Split('|').Select(c => c.Trim()).ToArray();
            var rowTools = BacktickTokens(cells[2]).Where(tools.ContainsKey).ToList();
            var rowParameters = rowTools.SelectMany(t => tools[t]).ToHashSet();
            foreach (var parameter in BacktickTokens(cells[3]).Where(t => Regex.IsMatch(t, "^[a-z][A-Za-z]*$")))
            {
                Assert.True(rowParameters.Contains(parameter) || parameter == "selectionId", $"Row '{cells[1]}': '{parameter}' is not a parameter of {string.Join(", ", rowTools)}.");
            }
        }

        // 3. every other camelCase or snake-free identifier in backticks is a parameter somewhere or a result field in the source
        foreach (var token in tokens.Where(t => Regex.IsMatch(t, "^[a-z]+[A-Za-z]*[A-Z][A-Za-z]*$")))
        {
            Assert.True(allParameters.Contains(token) || sources.Contains($"\"{token}\""), $"SKILL.md names '{token}', which is neither a tool parameter nor a result field in the source.");
        }

        // 4. environment variables exist in the options
        foreach (var token in tokens.Where(t => t.StartsWith("BCDOCKYARD_", StringComparison.Ordinal)).Select(t => t.Split('=')[0]))
        {
            Assert.Contains($"\"{token}\"", sources);
        }

        // 5. limits quoted in the text
        Assert.Equal(TimeSpan.FromMinutes(10), PlanStore.Lifetime);
        Assert.Contains("10 minutes", text);
        Assert.Contains("1-2000", text);
        Assert.Contains("1-200", text);
    }
}
