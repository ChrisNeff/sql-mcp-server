using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace SqlMcpServer;

[McpServerToolType]
public sealed class SqlTools(SchemaCatalog catalog, QueryRunner runner)
{
    [McpServerTool(Name = "list_tables", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lists the tables you can query, as schema.table names.")]
    public async Task<string> ListTables(CancellationToken ct)
    {
        var tables = await catalog.GetTablesAsync(ct);
        return string.Join("\n", tables.Keys.Order(StringComparer.OrdinalIgnoreCase));
    }

    [McpServerTool(Name = "describe_table", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Returns the columns and data types of one table.")]
    public async Task<string> DescribeTable(
        [Description("Table name as schema.table, for example sales.Orders")] string table,
        CancellationToken ct)
    {
        var tables = await catalog.GetTablesAsync(ct);
        if (!tables.TryGetValue(table, out var info))
            throw new McpException($"Unknown table '{table}'. Call list_tables to see what exists.");
        return string.Join("\n", info.Columns.Select(c => $"{c.Name} {c.DataType}{(c.Nullable ? " NULL" : "")}"));
    }

    [McpServerTool(Name = "run_query", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Runs one read-only T-SQL SELECT and returns at most 200 rows as JSON. " +
                 "Only tables from list_tables are allowed. Use TOP, WHERE and GROUP BY to keep results small.")]
    public async Task<string> RunQuery(
        [Description("A single T-SQL SELECT statement")] string sql,
        CancellationToken ct)
    {
        var result = await runner.RunAsync(sql, ct);
        return JsonSerializer.Serialize(new
        {
            columns = result.Columns,
            rows = result.Rows,
            rowCount = result.Rows.Count,
            truncated = result.Truncated,
        });
    }
}
