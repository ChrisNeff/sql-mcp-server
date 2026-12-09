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
tests/PetClinicSmoke   MCP client that runs 11 checks over stdio or HTTP
```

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

## Status

Smoke tests pass over stdio and HTTP against a local SQL Server 2025 container with the least-privilege `mcp_server` login. The earlier generic `list_tables` / `describe_table` / `run_query` tools and their ScriptDom validator are on `main` and `petclinic-local`, not on this branch.
