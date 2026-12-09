using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SqlMcpServer;

// Two transports, same tools and same gate:
//   dotnet SqlMcpServer.dll           stdio (default): the host launches this process
//   dotnet SqlMcpServer.dll --http    streamable HTTP on Http:Url (default http://127.0.0.1:5280/mcp)
if (args.Contains("--http"))
    await RunHttpAsync(args.Where(a => a != "--http").ToArray());
else
    await RunStdioAsync(args);

static async Task RunStdioAsync(string[] args)
{
    var builder = Host.CreateApplicationBuilder(args);
    // Host defaults load user-secrets only in Development; hosts launch this in Production.
    builder.Configuration.AddUserSecrets(Assembly.GetExecutingAssembly(), optional: true);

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
}

static async Task RunHttpAsync(string[] args)
{
    var builder = WebApplication.CreateBuilder(args);
    builder.Configuration.AddUserSecrets(Assembly.GetExecutingAssembly(), optional: true);

    builder.Services.Configure<SqlMcpOptions>(builder.Configuration.GetSection("SqlMcp"));
    builder.Services.AddSingleton<SchemaCatalog>();
    builder.Services.AddSingleton<QueryRunner>();

    var apiKey = builder.Configuration["Http:ApiKey"];
    if (string.IsNullOrWhiteSpace(apiKey) || apiKey.Length < 24)
        throw new InvalidOperationException("Http:ApiKey (env Http__ApiKey) is required in --http mode and must be at least 24 characters.");
    var apiKeyBytes = Encoding.UTF8.GetBytes(apiKey);

    // The server is read-only and capped per query; this caps how often a model can ask.
    builder.Services.AddRateLimiter(o =>
    {
        o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(_ =>
            RateLimitPartition.GetFixedWindowLimiter("mcp", _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = builder.Configuration.GetValue("Http:RequestsPerMinute", 60),
                Window = TimeSpan.FromMinutes(1),
            }));
    });

    builder.Services
        .AddMcpServer()
        .WithHttpTransport(o => o.Stateless = true)   // no server-to-client features are used
        .WithTools<SqlTools>();

    var app = builder.Build();
    app.Urls.Add(builder.Configuration["Http:Url"] ?? "http://127.0.0.1:5280");

    app.UseRateLimiter();
    app.Use(async (ctx, next) =>
    {
        var header = ctx.Request.Headers.Authorization.ToString();
        var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..] : "";
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(token), apiKeyBytes))
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }
        await next();
    });
    app.MapMcp("/mcp");

    await app.RunAsync();
}
