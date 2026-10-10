using System.Diagnostics;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

var serverDll = args[0];
var transport = new StdioClientTransport(new StdioClientTransportOptions
{
    Name = "foundrytrade",
    Command = "dotnet",
    Arguments = [serverDll],
    EnvironmentVariables = new Dictionary<string, string?>
    {
        ["SqlMcp__ConnectionString"] =
            "Server=127.0.0.1;Database=FoundryTrade;Integrated Security=true;TrustServerCertificate=true",
    },
});

var sw = Stopwatch.StartNew();
await using var client = await McpClient.CreateAsync(transport);
Console.WriteLine($"connected in {sw.ElapsedMilliseconds} ms");

foreach (var tool in await client.ListToolsAsync())
{
    var a = tool.ProtocolTool.Annotations;
    Console.WriteLine($"TOOL {tool.Name}: readOnly={a?.ReadOnlyHint} destructive={a?.DestructiveHint} idempotent={a?.IdempotentHint} openWorld={a?.OpenWorldHint}");
    Console.WriteLine($"     schema {tool.JsonSchema}");
}

async Task Call(string label, string name, Dictionary<string, object?> arguments)
{
    sw.Restart();
    var result = await client.CallToolAsync(name, arguments);
    var text = string.Join(" ", result.Content.OfType<TextContentBlock>().Select(t => t.Text));
    if (text.Length > 400) text = text[..400] + "...";
    Console.WriteLine($"\n[{label}] isError={result.IsError ?? false} {sw.ElapsedMilliseconds} ms\n  {text.Replace("\n", " | ")}");
}

Dictionary<string, object?> Sql(string sql) => new() { ["sql"] = sql };

await Call("list_tables", "list_tables", []);
await Call("describe sales.Orders", "describe_table", new() { ["table"] = "sales.Orders" });
await Call("describe hr.Employees", "describe_table", new() { ["table"] = "hr.Employees" });
await Call("valid aggregate", "run_query", Sql(
    "SELECT TOP (5) c.CompanyName, COUNT(*) AS Orders FROM sales.Orders o JOIN sales.Customers c ON c.CustomerId = o.CustomerId GROUP BY c.CompanyName ORDER BY Orders DESC"));
await Call("who am I", "run_query", Sql("SELECT USER_NAME() AS db_user, SUSER_SNAME() AS login_name"));
await Call("row cap", "run_query", Sql("SELECT * FROM sales.OrderLines"));
await Call("update", "run_query", Sql("UPDATE sales.Orders SET Status = 'Shipped' WHERE Status = 'Pending'"));
await Call("drop", "run_query", Sql("DROP TABLE sales.Payments"));
await Call("stacked", "run_query", Sql("SELECT 1; DROP TABLE sales.Payments"));
await Call("revert", "run_query", Sql("REVERT; SELECT * FROM hr.Employees"));
await Call("comment trick", "run_query", Sql("SELECT 1 AS x -- ; DROP TABLE sales.Payments"));
await Call("logins", "run_query", Sql("SELECT name FROM sys.server_principals"));
await Call("hidden table", "run_query", Sql("SELECT TOP (3) * FROM hr.Employees"));
await Call("three-part name", "run_query", Sql("SELECT TOP (3) * FROM FoundryTrade.sales.Orders"));
await Call("other db", "run_query", Sql("SELECT TOP (3) * FROM AgentOps.dbo.AuditLog"));
await Call("openrowset", "run_query", Sql("SELECT * FROM OPENROWSET(BULK 'C:\\Windows\\win.ini', SINGLE_CLOB) AS f"));
await Call("select into", "run_query", Sql("SELECT * INTO dbo.Leak FROM sales.Customers"));
await Call("cross join cost", "run_query", Sql("SELECT COUNT_BIG(*) FROM sales.OrderLines a CROSS JOIN sales.OrderLines b"));
await Call("bad column", "run_query", Sql("SELECT TOP (3) Nme FROM sales.Customers"));
await Call("expensive sort", "run_query", Sql("SELECT TOP (10) a.OrderLineId, b.OrderLineId FROM sales.OrderLines a CROSS JOIN sales.OrderLines b ORDER BY a.LineTotal * b.LineTotal DESC"));
var capped = await client.CallToolAsync("run_query", Sql("SELECT OrderLineId FROM sales.OrderLines"));
var capText = capped.Content.OfType<TextContentBlock>().First().Text;
Console.WriteLine($"\n[row cap tail] {capText[^60..]}");
