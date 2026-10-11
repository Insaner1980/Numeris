using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Numeris.Mcp;

if (args.Length != 2 || args[0] != "--database" || !Path.IsPathFullyQualified(args[1]))
{
    Console.Error.WriteLine("Usage: Numeris.Mcp --database <absolute path to numeris.db>");
    return 1;
}

// Discovery and startup do not open the database. Only a tool invocation does.
var builder = Host.CreateApplicationBuilder();
builder.Logging.ClearProviders();
builder.Services.AddSingleton(new NumerisReader(args[1]));
builder.Services.AddMcpServer(options =>
{
    options.ServerInstructions = AccessPolicy.Instructions;
}).WithStdioServerTransport().WithTools<NumerisTools>();
await builder.Build().RunAsync();
return 0;
