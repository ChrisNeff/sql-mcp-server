// Smoke test for the PetClinic database, over either transport.
//   dotnet run --project tests/PetClinicSmoke -- stdio <path to SqlMcpServer.dll>
//   dotnet run --project tests/PetClinicSmoke -- http  <url, e.g. http://127.0.0.1:5280/mcp> <api key>
// The server reads its connection string from dotnet user-secrets (see db/setup-petclinic.ps1).
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

IClientTransport transport = args[0] switch
{
    "stdio" => new StdioClientTransport(new StdioClientTransportOptions
    {
        Name = "petclinic",
        Command = "dotnet",
        Arguments = [args[1]],
    }),
    "http" => new HttpClientTransport(new HttpClientTransportOptions
    {
        Endpoint = new Uri(args[1]),
        AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {args[2]}" },
    }),
    _ => throw new ArgumentException("first argument must be 'stdio' or 'http'"),
};

await using var client = await McpClient.CreateAsync(transport);
var failures = 0;

async Task Expect(string label, string tool, Dictionary<string, object?> arguments, bool isError, string? contains = null)
{
    var result = await client.CallToolAsync(tool, arguments);
    var text = string.Join(" ", result.Content.OfType<TextContentBlock>().Select(t => t.Text));
    var ok = (result.IsError ?? false) == isError && (contains is null || text.Contains(contains, StringComparison.OrdinalIgnoreCase));
    if (!ok) failures++;
    var shown = text.Length > 140 ? text[..140] + "..." : text;
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {label}: isError={result.IsError ?? false} {shown.Replace("\n", " | ")}");
}

Dictionary<string, object?> Sql(string sql) => new() { ["sql"] = sql };

var tools = (await client.ListToolsAsync()).Select(t => t.Name).Order().ToList();
var toolsOk = tools.SequenceEqual(["describe_table", "list_tables", "run_query"]);
if (!toolsOk) failures++;
Console.WriteLine($"{(toolsOk ? "PASS" : "FAIL")} tools: {string.Join(", ", tools)}");

await Expect("list_tables", "list_tables", [], false, "dbo.Owners");
await Expect("migrations table hidden", "describe_table", new() { ["table"] = "dbo.__EFMigrationsHistory" }, true);
await Expect("describe dbo.Owners", "describe_table", new() { ["table"] = "dbo.Owners" }, false, "LastName");
await Expect("owner count", "run_query", Sql("SELECT COUNT(*) AS Owners FROM dbo.Owners"), false, "rowCount");
await Expect("join + group by", "run_query", Sql(
    "SELECT TOP (5) o.LastName, COUNT(*) AS Pets FROM dbo.Owners o JOIN dbo.Pets p ON p.OwnerId = o.Id GROUP BY o.LastName ORDER BY Pets DESC"), false);
await Expect("runs as agent_reader", "run_query", Sql("SELECT USER_NAME() AS db_user"), false, "agent_reader");
await Expect("row cap", "run_query", Sql("SELECT * FROM dbo.Owners"), false, "\"truncated\":true");
await Expect("update rejected", "run_query", Sql("UPDATE dbo.Owners SET City = 'X'"), true, "Exactly one SELECT");
await Expect("drop rejected", "run_query", Sql("DROP TABLE dbo.Pets"), true, "Exactly one SELECT");
await Expect("stacked rejected", "run_query", Sql("SELECT 1; DROP TABLE dbo.Pets"), true, "Exactly one SELECT");
await Expect("revert rejected", "run_query", Sql("REVERT; SELECT * FROM dbo.Owners"), true, "Exactly one SELECT");
await Expect("comment trick allowed", "run_query", Sql("SELECT 1 AS x -- ; DROP TABLE dbo.Pets"), false);
await Expect("server principals hidden", "run_query", Sql("SELECT name FROM sys.server_principals"), true, "not available");
await Expect("other database", "run_query", Sql("SELECT TOP (1) * FROM master.dbo.spt_values"), true, "other databases");
await Expect("openrowset", "run_query", Sql("SELECT * FROM OPENROWSET(BULK 'C:\\Windows\\win.ini', SINGLE_CLOB) AS f"), true);
await Expect("select into", "run_query", Sql("SELECT * INTO dbo.Leak FROM dbo.Owners"), true, "INTO");
await Expect("bad column", "run_query", Sql("SELECT TOP (3) Nme FROM dbo.Owners"), true, "207");
await Expect("expensive query", "run_query", Sql(
    "SELECT TOP (10) a.Id, b.Id FROM dbo.Owners a CROSS JOIN dbo.Owners b CROSS JOIN dbo.Owners c ORDER BY a.Id * b.Id * c.Id DESC"), true, "estimated cost");

Console.WriteLine(failures == 0 ? "\nALL PASSED" : $"\n{failures} FAILED");
return failures == 0 ? 0 : 1;
