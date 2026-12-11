namespace BcDockyard.Mcp.Hosting;

/// <summary>Facts about what this build was tested with.</summary>
public static class ServerInfo
{
    /// <summary>
    /// The only BcContainerHelper version CI tests against; a test keeps it equal to BcContainerHelper in .github/pins.psd1.
    /// The startup check warns on stderr when the machine has another version.
    /// </summary>
    public const string TestedBcContainerHelper = "6.1.21";
}
