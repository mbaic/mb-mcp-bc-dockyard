using BcDockyard.Mcp.Hosting;
using BcDockyard.Mcp.Options;
using BcDockyard.Mcp.Security;
using Microsoft.Extensions.Hosting;

// Stdout belongs to the MCP SDK: nothing in this project writes to it. Diagnostics go to stderr.

// Never run elevated (W1); no setting or environment variable in a shipped build overrides this (D60).
if (ElevationGuard.ShouldRefuse(
        Environment.GetEnvironmentVariable,
        OperatingSystem.IsWindows(),
        ElevationGuard.IsElevated))
{
    await Console.Error.WriteLineAsync(
        "bc-dockyard does not run elevated. Start VS Code / Copilot without 'Run as administrator'. " +
        "Docker access for your normal account: see the README, 'Before you start'.");
    return 3;
}

ServerOptions options;
try
{
    options = ServerOptions.Load(
        Environment.GetEnvironmentVariable,
        AppContext.BaseDirectory,
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
}
catch (ServerOptionsException ex)
{
    await Console.Error.WriteLineAsync(ex.Message);
    return 2;
}

var builder = Host.CreateApplicationBuilder(args);
ServerComposition.Configure(builder, options);
await builder.Build().RunAsync();
return 0;
