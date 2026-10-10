# SQL MCP Server

A C# [Model Context Protocol](https://modelcontextprotocol.io/) server that lets an MCP host (Claude Desktop, VS Code, Claude Code) query SQL Server read-only, through the same gate as the [AI Database Agent](../ai-database-agent/).

Article: [Build an MCP Server in C# That Safely Queries SQL Server](https://aiengfoundry.com/articles/build-mcp-server-csharp-sql-server/)

.NET 10 · ModelContextProtocol 2.2.0 · Microsoft.Data.SqlClient · ScriptDom · SQL Server 2025

## Tools

| Tool | What it does |
|---|---|
| `list_tables` | Tables and views the read-only user can see |
| `describe_table` | Columns and types of one table |
| `run_query` | One `SELECT`: ScriptDom allow-list → estimated cost (`SHOWPLAN_XML`, limit 200) → run as `agent_reader`, 200-row cap, 15 s timeout |

## Layout

```text
src/SqlMcpServer      the stdio MCP server
tests/SmokeClient     MCP client that runs 20 benign and hostile calls; last output in smoke-test-output.txt
```

## Run

Needs the FoundryTrade database and `agent_reader` user from `ai-database-agent` (`database/setup.ps1`).

```bash
dotnet build
dotnet run --project tests/SmokeClient -- <full path>/src/SqlMcpServer/bin/Debug/net10.0/SqlMcpServer.dll
```

Configuration (environment variables): `SqlMcp__ConnectionString` (required), `SqlMcp__AgentUser` (default `agent_reader`), `SqlMcp__MaxRows`, `SqlMcp__CommandTimeoutSeconds`, `SqlMcp__MaxEstimatedCost`.

Host configuration for Claude Desktop, VS Code and Claude Code is in the article.

## Status

Tested 2026-10-10 through the SDK's stdio client against a local SQL Server 2025. Not yet run inside Claude Desktop, VS Code or Claude Code. Not yet tested with a least-privilege server login (`CONNECT` + `IMPERSONATE` only).
