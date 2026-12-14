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

## Design notes: CLI or MCP?

A CLI is the cheaper interface when an agent can already do the job in a shell. This server is MCP because a CLI would give the model more than it should have:

- **Least privilege.** The host never holds a SQL login. A `sqlcmd` call from Bash would need credentials in the agent's reach and would allow free-form SQL, including writes. Here each tool runs one fixed, parameterized query as the read-only `agent_reader` user.
- **Typed, bounded output.** Results are JSON with capped rows (25 owners, 20 visits) and clear error messages ("No owner with id 5. Use find_owners to look one up."), so the model can recover on its own.
- **Discoverable.** Tool names, descriptions and parameters are in the schema, so the model needs no prompt hints.

What would stay a CLI: ad-hoc exploration, schema changes and database setup. Those are `sqlcmd` and `db/setup-petclinic.ps1`, run by a human.

## Status

The 21 smoke checks pass over stdio and HTTP (a missing or wrong API key returns 401, checked by hand) against a local SQL Server 2025 container with the least-privilege `mcp_server` login. The earlier generic `list_tables` / `describe_table` / `run_query` tools and their ScriptDom validator are on `main` and `petclinic-local`, not on this branch.
