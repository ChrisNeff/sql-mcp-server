using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace SqlMcpServer;

/// <summary>An open connection impersonating the read-only agent user until disposed.</summary>
public sealed partial class AgentSession : IAsyncDisposable
{
    private readonly byte[] _cookie;

    public SqlConnection Connection { get; }

    private AgentSession(SqlConnection connection, byte[] cookie)
    {
        Connection = connection;
        _cookie = cookie;
    }

    public static async Task<AgentSession> OpenAsync(SqlMcpOptions options, CancellationToken ct)
    {
        if (!SimpleIdentifier().IsMatch(options.AgentUser))
            throw new InvalidOperationException("SqlMcp:AgentUser must be a simple identifier.");

        var connection = new SqlConnection(options.ConnectionString);
        await connection.OpenAsync(ct);
        try
        {
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = $"""
                DECLARE @cookie varbinary(8000);
                EXECUTE AS USER = N'{options.AgentUser}' WITH COOKIE INTO @cookie;
                SELECT @cookie;
                """;
            var cookie = (byte[])(await cmd.ExecuteScalarAsync(ct))!;
            return new AgentSession(connection, cookie);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await using var cmd = Connection.CreateCommand();
            cmd.CommandText = "REVERT WITH COOKIE = @cookie;";
            cmd.Parameters.Add("@cookie", System.Data.SqlDbType.VarBinary, 8000).Value = _cookie;
            await cmd.ExecuteNonQueryAsync();
        }
        catch
        {
            // A pooled connection that is still impersonating must never be reused.
            SqlConnection.ClearPool(Connection);
        }
        await Connection.DisposeAsync();
    }

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]{0,127}$")]
    private static partial Regex SimpleIdentifier();
}
