using BcDockyard.Mcp.Hosting;
using BcDockyard.Mcp.Options;
using Microsoft.Extensions.Hosting;

// Stdout belongs to the MCP SDK: nothing in this project writes to it. Diagnostics go to stderr.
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
