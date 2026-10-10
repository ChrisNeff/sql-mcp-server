using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SqlMcpServer;

var builder = Host.CreateApplicationBuilder(args);

// stdout carries the MCP protocol. Anything else written there corrupts it.
builder.Logging.ClearProviders();
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);

builder.Services.Configure<SqlMcpOptions>(builder.Configuration.GetSection("SqlMcp"));
builder.Services.AddSingleton<SchemaCatalog>();
builder.Services.AddSingleton<QueryRunner>();

builder.Services
    .AddMcpServer()
    .WithStdioServerTransport()
    .WithTools<SqlTools>();

await builder.Build().RunAsync();
