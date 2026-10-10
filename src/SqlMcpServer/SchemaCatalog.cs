using Microsoft.Extensions.Options;

namespace SqlMcpServer;

public sealed record ColumnInfo(string Name, string DataType, bool Nullable);
public sealed record TableInfo(string Schema, string Name, IReadOnlyList<ColumnInfo> Columns)
{
    public string QualifiedName => $"{Schema}.{Name}";
}

/// <summary>The tables and columns the agent user can see, read while impersonating it.</summary>
public sealed class SchemaCatalog(IOptions<SqlMcpOptions> options)
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private IReadOnlyDictionary<string, TableInfo>? _tables;

    public async Task<IReadOnlyDictionary<string, TableInfo>> GetTablesAsync(CancellationToken ct)
    {
        if (_tables is not null) return _tables;
        await _lock.WaitAsync(ct);
        try
        {
            return _tables ??= await LoadAsync(ct);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<IReadOnlyDictionary<string, TableInfo>> LoadAsync(CancellationToken ct)
    {
        await using var session = await AgentSession.OpenAsync(options.Value, ct);
        await using var cmd = session.Connection.CreateCommand();
        // INFORMATION_SCHEMA only lists objects the current user has permissions on.
        cmd.CommandText = """
            SELECT c.TABLE_SCHEMA, c.TABLE_NAME, c.COLUMN_NAME, c.DATA_TYPE, c.IS_NULLABLE
            FROM INFORMATION_SCHEMA.COLUMNS c
            JOIN INFORMATION_SCHEMA.TABLES t
              ON t.TABLE_SCHEMA = c.TABLE_SCHEMA AND t.TABLE_NAME = c.TABLE_NAME
            WHERE t.TABLE_SCHEMA NOT IN ('sys', 'INFORMATION_SCHEMA')
            ORDER BY c.TABLE_SCHEMA, c.TABLE_NAME, c.ORDINAL_POSITION;
            """;
        var columns = new Dictionary<(string, string), List<ColumnInfo>>();
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                var key = (reader.GetString(0), reader.GetString(1));
                if (!columns.TryGetValue(key, out var list)) columns[key] = list = [];
                list.Add(new ColumnInfo(reader.GetString(2), reader.GetString(3), reader.GetString(4) == "YES"));
            }
        }
        return columns
            .Select(kv => new TableInfo(kv.Key.Item1, kv.Key.Item2, kv.Value))
            .ToDictionary(t => t.QualifiedName, StringComparer.OrdinalIgnoreCase);
    }
}
