using BcDockyard.Mcp.Hosting;

namespace BcDockyard.Mcp.Tests;

public class ServerInstructionsTests
{
    [Fact]
    public void Only_the_read_only_tools_may_take_several_containers_and_every_state_change_takes_one()
    {
        // N3: the instructions reach every client at start-up and must not contradict the tool descriptions (one container).
        var text = ServerComposition.Instructions;

        var several = text.Split('.').Single(sentence => sentence.Contains("Several containers or all", StringComparison.Ordinal));
        Assert.Contains("status, logs, event log and apps", several, StringComparison.Ordinal);
        Assert.DoesNotContain("restart", several, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("stop", several, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Restart, stop, preview, install and uninstall take one container, and a selectionId works once", text, StringComparison.Ordinal);
    }
}
