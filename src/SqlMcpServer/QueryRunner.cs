using System.Globalization;
using System.Xml.Linq;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol;

namespace SqlMcpServer;

public sealed record QueryResult(IReadOnlyList<string> Columns, IReadOnlyList<object?[]> Rows, bool Truncated, double EstimatedCost);

public sealed class QueryRunner(IOptions<SqlMcpOptions> options, SchemaCatalog catalog, ILogger<QueryRunner> logger)
{
    private readonly SqlMcpOptions _options = options.Value;

    public async Task<QueryResult> RunAsync(string sql, CancellationToken ct)
    {
        var tables = await catalog.GetTablesAsync(ct);
        var problems = SqlValidator.Validate(sql, new HashSet<string>(tables.Keys, StringComparer.OrdinalIgnoreCase));
        if (problems.Count > 0)
        {
            logger.LogWarning("Rejected query: {Problems} SQL: {Sql}", string.Join(" | ", problems), sql);
            throw new McpException("Query rejected: " + string.Join(" ", problems));
        }

        await using var session = await AgentSession.OpenAsync(_options, ct);

        var cost = await EstimateCostAsync(session.Connection, sql, ct);
        if (cost > _options.MaxEstimatedCost)
            throw new McpException(
                $"Query rejected: estimated cost {cost:F1} is above the limit of {_options.MaxEstimatedCost}. Filter or aggregate more.");

        await using var cmd = session.Connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.CommandTimeout = _options.CommandTimeoutSeconds;
        try
        {
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToList();
            var rows = new List<object?[]>();
            var truncated = false;
            while (await reader.ReadAsync(ct))
            {
                if (rows.Count == _options.MaxRows) { truncated = true; break; }
                var row = new object?[reader.FieldCount];
                reader.GetValues(row);
                rows.Add(row.Select(v => v is DBNull ? null : v).ToArray());
            }
            logger.LogInformation("Ran query: {Rows} rows, cost {Cost}", rows.Count, cost);
            return new QueryResult(columns, rows, truncated, cost);
        }
        catch (SqlException ex)
        {
            // Errors the model can act on (bad column, conversion, timeout) go back as tool errors.
            throw new McpException($"SQL Server error {ex.Number}: {ex.Message}");
        }
    }

    private static async Task<double> EstimateCostAsync(SqlConnection connection, string sql, CancellationToken ct)
    {
        await using var on = connection.CreateCommand();
        on.CommandText = "SET SHOWPLAN_XML ON;";
        await on.ExecuteNonQueryAsync(ct);
        try
        {
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = sql; // compiled, not executed
            var plan = XDocument.Parse((string)(await cmd.ExecuteScalarAsync(ct))!);
            return plan.Descendants()
                .Where(e => e.Name.LocalName == "StmtSimple")
                .Sum(e => double.Parse(e.Attribute("StatementSubTreeCost")?.Value ?? "0", CultureInfo.InvariantCulture));
        }
        catch (SqlException ex)
        {
            throw new McpException($"SQL Server error {ex.Number}: {ex.Message}");
        }
        finally
        {
            await using var off = connection.CreateCommand();
            off.CommandText = "SET SHOWPLAN_XML OFF;";
            await off.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }
}
