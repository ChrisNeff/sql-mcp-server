using System.ComponentModel;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace SqlMcpServer;

/// <summary>
/// PetClinic domain tools. The model never writes SQL: each tool runs one fixed, parameterized query
/// as the read-only agent user (see AgentSession), so a prompt can only change parameter values.
/// </summary>
[McpServerToolType]
public sealed class PetClinicTools(IOptions<SqlMcpOptions> options, ILogger<PetClinicTools> logger)
{
    private const int MaxOwners = 25;
    private const int MaxVisits = 20;

    [McpServerTool(Name = "find_owners", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Finds pet owners by last-name prefix and/or city (UC-001). Provide at least one filter. " +
                 "Returns up to 25 owners with id, name, city and telephone; use get_owner_profile with the id for pets and visits.")]
    public async Task<string> FindOwners(
        [Description("Start of the owner's last name, for example 'Dav'. Case-insensitive.")] string? lastName = null,
        [Description("Exact city name, for example 'Madison'.")] string? city = null,
        [Description("Maximum owners to return, 1-25. Default 10.")] int limit = 10,
        CancellationToken ct = default)
    {
        lastName = lastName?.Trim();
        city = city?.Trim();
        if (string.IsNullOrEmpty(lastName) && string.IsNullOrEmpty(city))
            throw new McpException("Provide lastName and/or city.");
        limit = Math.Clamp(limit, 1, MaxOwners);

        await using var session = await AgentSession.OpenAsync(options.Value, ct);
        await using var cmd = Command(session, """
            SELECT TOP (@limit) Id, FirstName, LastName, City, Telephone
            FROM dbo.Owners
            WHERE (@last IS NULL OR LastName LIKE @last ESCAPE '\')
              AND (@city IS NULL OR City = @city)
            ORDER BY LastName, FirstName, Id;
            """);
        cmd.Parameters.AddWithValue("@limit", limit);
        cmd.Parameters.AddWithValue("@last", string.IsNullOrEmpty(lastName) ? DBNull.Value : EscapeLike(lastName) + "%");
        cmd.Parameters.AddWithValue("@city", string.IsNullOrEmpty(city) ? DBNull.Value : city);

        var owners = new List<object>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            owners.Add(new
            {
                id = reader.GetInt32(0),
                firstName = reader.GetString(1),
                lastName = reader.GetString(2),
                city = reader.GetString(3),
                telephone = reader.GetString(4),
            });
        logger.LogInformation("find_owners returned {Count} owners", owners.Count);
        return JsonSerializer.Serialize(new { count = owners.Count, owners, mayHaveMore = owners.Count == limit });
    }

    [McpServerTool(Name = "get_owner_profile", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Returns one owner's contact details, their pets (name, type, birth date) and the 20 most recent visits " +
                 "across those pets (UC-003). Get the ownerId from find_owners.")]
    public async Task<string> GetOwnerProfile(
        [Description("Owner id from find_owners")] int ownerId,
        CancellationToken ct = default)
    {
        await using var session = await AgentSession.OpenAsync(options.Value, ct);
        await using var cmd = Command(session, $"""
            SELECT Id, FirstName, LastName, Address, City, Telephone FROM dbo.Owners WHERE Id = @id;

            SELECT p.Id, p.Name, p.BirthDate, t.Name AS PetType
            FROM dbo.Pets p JOIN dbo.PetTypes t ON t.Id = p.PetTypeId
            WHERE p.OwnerId = @id
            ORDER BY p.Name, p.Id;

            SELECT TOP ({MaxVisits}) v.Id, v.PetId, p.Name AS PetName, v.VisitDate, v.Description
            FROM dbo.Visits v JOIN dbo.Pets p ON p.Id = v.PetId
            WHERE p.OwnerId = @id
            ORDER BY v.VisitDate DESC, v.Id DESC;
            """);
        cmd.Parameters.AddWithValue("@id", ownerId);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            throw new McpException($"No owner with id {ownerId}. Use find_owners to look one up.");
        var owner = new
        {
            id = reader.GetInt32(0),
            firstName = reader.GetString(1),
            lastName = reader.GetString(2),
            address = reader.GetString(3),
            city = reader.GetString(4),
            telephone = reader.GetString(5),
        };

        await reader.NextResultAsync(ct);
        var pets = new List<object>();
        while (await reader.ReadAsync(ct))
            pets.Add(new { id = reader.GetInt32(0), name = reader.GetString(1), birthDate = DateOnly.FromDateTime(reader.GetDateTime(2)), type = reader.GetString(3) });

        await reader.NextResultAsync(ct);
        var visits = new List<object>();
        while (await reader.ReadAsync(ct))
            visits.Add(new
            {
                id = reader.GetInt32(0),
                petId = reader.GetInt32(1),
                petName = reader.GetString(2),
                date = DateOnly.FromDateTime(reader.GetDateTime(3)),
                description = reader.GetString(4),
            });

        return JsonSerializer.Serialize(new { owner, pets, recentVisits = visits });
    }

    [McpServerTool(Name = "list_vets", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Lists the clinic's veterinarians with their specialties (UC-008). Optionally filter by one specialty name, " +
                 "for example 'radiology' or 'surgery'. An empty specialty returns every vet.")]
    public async Task<string> ListVets(
        [Description("Exact specialty name, case-insensitive. Omit for all vets.")] string? specialty = null,
        CancellationToken ct = default)
    {
        specialty = specialty?.Trim();
        await using var session = await AgentSession.OpenAsync(options.Value, ct);
        await using var cmd = Command(session, """
            SELECT v.Id, v.FirstName, v.LastName, s.Name AS Specialty
            FROM dbo.Vets v
            LEFT JOIN dbo.VetSpecialties vs ON vs.VetId = v.Id
            LEFT JOIN dbo.Specialties s ON s.Id = vs.SpecialtyId
            WHERE @spec IS NULL OR EXISTS (
                SELECT 1 FROM dbo.VetSpecialties vs2 JOIN dbo.Specialties s2 ON s2.Id = vs2.SpecialtyId
                WHERE vs2.VetId = v.Id AND s2.Name = @spec)
            ORDER BY v.LastName, v.FirstName, v.Id, s.Name;
            """);
        cmd.Parameters.AddWithValue("@spec", string.IsNullOrEmpty(specialty) ? DBNull.Value : specialty);

        var vets = new List<(int Id, string First, string Last, List<string> Specialties)>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var id = reader.GetInt32(0);
            if (vets.Count == 0 || vets[^1].Id != id)
                vets.Add((id, reader.GetString(1), reader.GetString(2), []));
            if (!reader.IsDBNull(3)) vets[^1].Specialties.Add(reader.GetString(3));
        }
        if (specialty is { Length: > 0 } && vets.Count == 0)
            throw new McpException($"No vets with specialty '{specialty}'. Call list_vets with no specialty to see all vets and their specialties.");
        return JsonSerializer.Serialize(new
        {
            count = vets.Count,
            vets = vets.Select(v => new { id = v.Id, firstName = v.First, lastName = v.Last, specialties = v.Specialties }),
        });
    }

    private SqlCommand Command(AgentSession session, string sql)
    {
        var cmd = session.Connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.CommandTimeout = options.Value.CommandTimeoutSeconds;
        return cmd;
    }

    private static string EscapeLike(string value) =>
        value.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_").Replace("[", @"\[");
}
