using ModelContextProtocol.Server;

namespace BcDockyard.Mcp.Tests;

/// <summary>
/// Phase 0 checks that the pinned ModelContextProtocol SDK restores on every target framework and
/// still has the attribute defaults that docs/decisions.md relies on.
/// </summary>
public class SdkAssumptionsTests
{
    [Fact]
    public void ToolAttribute_defaults_are_unsafe_so_every_tool_must_set_annotations_explicitly()
    {
        var attribute = new McpServerToolAttribute();

        Assert.True(attribute.Destructive);
        Assert.True(attribute.OpenWorld);
        Assert.False(attribute.ReadOnly);
        Assert.False(attribute.Idempotent);
    }
}
