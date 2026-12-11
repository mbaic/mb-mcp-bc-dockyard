using ModelContextProtocol.Client;

namespace BcDockyard.Mcp.Tests.Support;

/// <summary>Starts the real server (BcDockyard.Mcp.dll) as a child process over stdio, with the fake runner as the "module".</summary>
public sealed class ServerHarness : IAsyncDisposable
{
    private ServerHarness(McpClient client, List<string> stderr, IReadOnlyDictionary<string, string?> environment)
    {
        Client = client;
        StdErr = stderr;
        EnvironmentUsed = environment;
    }

    public IReadOnlyDictionary<string, string?> EnvironmentUsed { get; }

    public string DataPath => EnvironmentUsed["BCDOCKYARD_TESTONLY_DATA_PATH"]!;

    public McpClient Client { get; }

    public List<string> StdErr { get; }

    public static string ServerDll => Path.Combine(AppContext.BaseDirectory, "BcDockyard.Mcp.dll");

    /// <summary>
    /// Environment of a server instance. A stub BcContainerHelper module on PSModulePath lets the real start-up self-check
    /// (Import-Module BcContainerHelper) pass without BcContainerHelper or Docker.
    /// </summary>
    public static Dictionary<string, string?> Environment(string scenario, Action<Dictionary<string, string?>>? configure = null)
    {
        var stubRoot = TestPaths.NewTempDirectory();
        var stub = Path.Combine(stubRoot, "BcContainerHelper");
        Directory.CreateDirectory(stub);
        File.WriteAllText(Path.Combine(stub, "BcContainerHelper.psm1"), "function Get-BcContainers { }\n");

        var variables = new Dictionary<string, string?>
        {
            ["BCDOCKYARD_TESTONLY_MODULE_PATH"] = TestPaths.FakeModule,
            ["BCDOCKYARD_TESTONLY_DATA_PATH"] = TestPaths.NewTempDirectory(),
            ["BCDOCKYARD_DOCKER_PATH"] = TestPaths.FakeDocker,
            ["BCDOCKYARD_TESTONLY_JOB_WAIT_SECONDS"] = "0", // job tools return at once unless a test asks to wait
            ["BCDOCKYARD_TESTONLY_POWERSHELL_PATH"] = TestPaths.PowerShell,
            ["BCDOCKYARD_LOG_LEVEL"] = "Debug",
            ["BCD_FAKE"] = scenario,
            ["PSModulePath"] = stubRoot + Path.PathSeparator + System.Environment.GetEnvironmentVariable("PSModulePath"),
        };
        configure?.Invoke(variables);
        return variables;
    }

    public static async Task<ServerHarness> StartAsync(string scenario, Action<Dictionary<string, string?>>? configure = null, McpClientOptions? clientOptions = null)
    {
        var stderr = new List<string>();
        var env = Environment(scenario, configure);
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "bc-dockyard-test",
            Command = "dotnet",
            Arguments = new[] { ServerDll },
            EnvironmentVariables = env,
            StandardErrorLines = line =>
            {
                lock (stderr)
                {
                    stderr.Add(line);
                }
            },
        });

        var client = await McpClient.CreateAsync(transport, clientOptions);
        return new ServerHarness(client, stderr, env);
    }

    public ValueTask DisposeAsync() => Client.DisposeAsync();
}
