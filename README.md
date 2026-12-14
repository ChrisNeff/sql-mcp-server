# SQL MCP Server

A C# [Model Context Protocol](https://modelcontextprotocol.io/) server that gives an MCP host (Claude Code, Pi) read-only access to the PetClinic domain in SQL Server. Forked from the [aiengfoundry article](https://aiengfoundry.com/articles/build-mcp-server-csharp-sql-server/) sample.

Article: [Build an MCP Server in C# That Safely Queries SQL Server](https://aiengfoundry.com/articles/build-mcp-server-csharp-sql-server/)

.NET 10 · ModelContextProtocol 2.2.0 · Microsoft.Data.SqlClient · SQL Server 2025

## Tools (PetClinic domain, read-only)

The model never writes SQL. Each tool runs one fixed, parameterized query as the read-only `agent_reader` database user, so a prompt can only change parameter values.

| Tool | Use case | What it does |
|---|---|---|
| `find_owners` | UC-001 | Owners by last-name prefix and/or city (max 25) |
| `get_owner_profile` | UC-003 | One owner with pets and the 20 most recent visits |
| `list_vets` | UC-008 | Vets with specialties, optionally filtered by specialty |

Writes (register owner, log visit) are intentionally not exposed.

## Layout

```text
src/SqlMcpServer       the MCP server (stdio by default, --http for streamable HTTP)
db/                    petclinic-setup.sql + setup-petclinic.ps1 (least-privilege login and user)
tests/PetClinicSmoke   MCP client that runs 21 checks over stdio or HTTP
```

## Prerequisites

- .NET 10 SDK
- Podman with a running SQL Server 2025 container named `sql2025` (`podman start sql2025`)
- The PetClinic database seeded in that container (`db/petclinic-setup.sql`)
- An MCP host: Claude Code or Pi

## Run

1. Seed the PetClinic database in SQL Server (Podman container `sql2025`), then run `.\db\setup-petclinic.ps1`. It creates the `mcp_server` login (CONNECT + IMPERSONATE only) and the `agent_reader` user, and stores the connection string and an HTTP API key in `dotnet user-secrets`.
2. Build and smoke test:

```bash
dotnet build
dotnet run --project tests/PetClinicSmoke -- stdio <full path>/src/SqlMcpServer/bin/Debug/net10.0/SqlMcpServer.dll

# HTTP: dotnet src/SqlMcpServer/bin/Debug/net10.0/SqlMcpServer.dll --http   (http://127.0.0.1:5280/mcp)
dotnet run --project tests/PetClinicSmoke -- http http://127.0.0.1:5280/mcp <Http:ApiKey>
```

Configuration comes from user-secrets or environment variables: `SqlMcp__ConnectionString` (required), `SqlMcp__AgentUser` (default `agent_reader`), `SqlMcp__CommandTimeoutSeconds`, and for `--http` `Http__ApiKey`, `Http__Url`, `Http__RequestsPerMinute`.

## Register with Claude Code and Pi

Run these from the repo folder. Replace the DLL path with yours. Secrets stay in `dotnet user-secrets`, so neither host config holds a password. Rebuild (`dotnet build`) after code changes and restart the host.

```powershell
# Claude Code: local scope, this directory only. Add --scope project to write a shareable .mcp.json
claude mcp add petclinic -- dotnet C:\Dev\ChrisNeff\sql-mcp-server\src\SqlMcpServer\bin\Debug\net10.0\SqlMcpServer.dll
claude mcp list

# Pi: project config in .pi/mcp.json, read only after you trust the project
pi mcp add petclinic --local --description "Read-only PetClinic data: find owners, owner profiles, vets" -- dotnet C:\Dev\ChrisNeff\sql-mcp-server\src\SqlMcpServer\bin\Debug\net10.0\SqlMcpServer.dll
pi mcp list
```

Try it: "Find owners named Franklin", "Show the profile for owner 1", "Which vets specialize in radiology?". Ask it to change an owner and it should say it has no tool for that. With the container stopped, a tool call returns an error and the next call works once the container is back.

For user-level use in every project, publish a Release build (`dotnet publish -c Release -o publish`) and register with `--scope user` (Claude Code) or without `--local` (Pi). See [docs/registration-plan.md](docs/registration-plan.md).

## HTTP security and where the secrets live

The `--http` transport has four guards, in order: a rate limit (60 requests a minute), a `Host` check (only `127.0.0.1`, `localhost`, `[::1]`; otherwise 403), an `Origin` check (a browser `Origin` header is rejected with 403 unless listed in `Http:AllowedOrigins`), and a bearer API key (401 if wrong). After 5 bad keys in a minute from one IP (`Http:MaxFailedAuthPerMinute`) the server answers 429 even to a valid key until the minute passes or the server restarts. On loopback every local process shares one IP, so the lockout is shared. It binds to `127.0.0.1` only. Add TLS before binding anywhere else.

**Where the secret is stored** (`dotnet user-secrets`, plain-text JSON, keyed by the `UserSecretsId` in `SqlMcpServer.csproj`):

| OS | File |
|---|---|
| Windows | `%APPDATA%\Microsoft\UserSecrets\00f96ca1-8443-4b47-ae2b-b9a17f2b3e04\secrets.json` |
| macOS / Linux | `~/.microsoft/usersecrets/00f96ca1-8443-4b47-ae2b-b9a17f2b3e04/secrets.json` |

It holds `SqlMcp:ConnectionString` and `Http:ApiKey`. Or list them with `dotnet user-secrets list --project src/SqlMcpServer`. Re-running `db/setup-petclinic.ps1` rotates both. If you registered the HTTP endpoint in Claude Code with `--header`, the key is also in `~/.claude.json`.

**Check it with curl** (start the server first: `dotnet src/SqlMcpServer/bin/Debug/net10.0/SqlMcpServer.dll --http`). Set `KEY` to the `Http:ApiKey` value; the `-w` flag prints just the status code.

```bash
URL=http://127.0.0.1:5280/mcp
BODY='{"jsonrpc":"2.0","id":1,"method":"tools/list"}'
H=(-H "Content-Type: application/json" -H "Accept: application/json, text/event-stream")

curl -s -o /dev/null -w "no key:        %{http_code}  (want 401)\n" "${H[@]}" -d "$BODY" $URL
curl -s -o /dev/null -w "wrong key:     %{http_code}  (want 401)\n" "${H[@]}" -H "Authorization: Bearer wrong-wrong-wrong-wrong-wrong" -d "$BODY" $URL
curl -s -o /dev/null -w "foreign Host:  %{http_code}  (want 403)\n" "${H[@]}" -H "Host: evil.example" -H "Authorization: Bearer $KEY" -d "$BODY" $URL
curl -s -o /dev/null -w "browser Origin:%{http_code}  (want 403)\n" "${H[@]}" -H "Origin: http://evil.example" -H "Authorization: Bearer $KEY" -d "$BODY" $URL
curl -s -o /dev/null -w "valid key:     %{http_code}  (want 200)\n" "${H[@]}" -H "Authorization: Bearer $KEY" -d "$BODY" $URL
curl -s "${H[@]}" -H "Authorization: Bearer $KEY" -d "$BODY" $URL    # prints the three tools
```

On Windows PowerShell use `curl.exe` (plain `curl` is an alias for `Invoke-WebRequest`) or run the block in Git Bash. For the lockout, send the wrong-key line 5 more times, then the valid-key line should return 429. Restart the server to clear it. The smoke suite runs the same checks: `dotnet run --project tests/PetClinicSmoke -- http $URL $KEY [lockout]`. Run `lockout` last.

## Design notes: CLI or MCP?

A CLI is the cheaper interface when an agent can already do the job in a shell. This server is MCP because a CLI would give the model more than it should have:

- **Least privilege.** The host never holds a SQL login. A `sqlcmd` call from Bash would need credentials in the agent's reach and would allow free-form SQL, including writes. Here each tool runs one fixed, parameterized query as the read-only `agent_reader` user.
- **Typed, bounded output.** Results are JSON with capped rows (25 owners, 20 visits) and clear error messages ("No owner with id 5. Use find_owners to look one up."), so the model can recover on its own.
- **Discoverable.** Tool names, descriptions and parameters are in the schema, so the model needs no prompt hints.

What would stay a CLI: ad-hoc exploration, schema changes and database setup. Those are `sqlcmd` and `db/setup-petclinic.ps1`, run by a human.

Microsoft's own SQL MCP Server (part of Data API builder) takes the opposite approach: seven generic CRUD tools generated from a config file. See [comparison/README.md](comparison/README.md) for a side-by-side of the two designs and measured tool calls and token use on the same PetClinic prompts.

## Status

The 21 smoke checks pass over stdio and HTTP (a missing or wrong API key returns 401, checked by hand) against a local SQL Server 2025 container with the least-privilege `mcp_server` login. The earlier generic `list_tables` / `describe_table` / `run_query` tools and their ScriptDom validator are on `main` and `petclinic-local`, not on this branch.
