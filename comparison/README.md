# Custom server vs Data API builder SQL MCP Server

Same PetClinic database, same three use cases, both over stdio, driven by headless Claude Code with built-in tools disabled. Run on 2026-12-14.

- **custom**: this repo, 3 hand-written read-only domain tools, runs as `agent_reader` through impersonation.
- **dab**: Data API builder 2.1.7 `--mcp-stdio role:anonymous`, 7 read-only entities (`anonymous:read`) with entity and field descriptions, runs as a `dab_reader` login with SELECT on `dbo`.

## The two approaches

"SQL MCP Server" is a feature of Data API builder (DAB), Microsoft's open-source, self-hosted engine (DAB 1.7 and later, 2.x current). It is not built into the SQL Server engine; SQL Server 2025's own AI features are vectors, T-SQL model management and Copilot in SSMS. Sources: [SQL MCP Server overview](https://learn.microsoft.com/en-us/azure/data-api-builder/mcp/overview), [DML tools](https://learn.microsoft.com/en-us/azure/data-api-builder/mcp/data-manipulation-language-tools), [Introducing SQL MCP Server](https://devblogs.microsoft.com/azure-sql/introducing-sql-mcp-server/).

| | Custom server (this repo, C#) | SQL MCP Server (DAB) |
|---|---|---|
| **Design** | Hand-written domain tools: `find_owners`, `get_owner_profile`, `list_vets` | Generic tools generated from a JSON config; the same 7 for any schema |
| **Tools** | 3, named for the use cases (UC-001, 003, 008) | `describe_entities`, `create_record`, `read_records`, `update_record`, `delete_record`, `execute_entity`, `aggregate_records` |
| **Writes** | Not exposed at all, structurally | Present and enabled by default; restrict with entity permissions or per-tool toggles |
| **Query model** | Fixed, parameterized T-SQL written by hand; the model only supplies parameter values | Built-in query builder generates T-SQL deterministically ("NL2DAB"); NL2SQL is intentionally unsupported |
| **Access control** | Database level: `mcp_server` login impersonates the read-only `agent_reader` user | Application level: RBAC per entity, role and field, plus policies |
| **HTTP auth** | Static bearer key, Host and Origin checks, per-IP failed-auth lockout, rate limit | Entra ID or custom JWT, roles via `X-MS-API-ROLE`, On-Behalf-Of delegation (2.0); stdio uses a simulator provider |
| **Secrets** | `dotnet user-secrets` | Environment variables or Azure Key Vault in the config |
| **Operations** | Rate limit, basic logging | OpenTelemetry spans, App Insights and Log Analytics, health checks, level 1 and 2 caching |
| **Schema discovery** | Tool descriptions carry the context | `describe_entities` returns entity and field names and descriptions from the config; without descriptions the agent guesses column names |
| **Extending** | New C# tool plus a smoke test | `dab add` an entity plus a description; stored procedures can become named custom tools (2.0) |
| **Deployment** | A .NET process you host | A container image or the `dab` CLI; no code to maintain |
| **Databases** | SQL Server | SQL Server, Azure SQL, PostgreSQL, MySQL, Cosmos DB |

**Where the custom server is stronger:** a smaller attack surface (no create, update or delete tool to forget to disable), one call per use case with fewer tokens, and results shaped for the question (owner, pets and visits in one response).

**Where DAB is stronger:** identity (per-user roles, Entra, OBO), observability and caching, any schema without new code, and Microsoft maintains it.

**When to use which:** keep a custom server for a narrow, fixed, read-only surface or when the design reasoning is the point. Use DAB for production, many tables, user-level authorization, or when you need Entra and monitoring. A hybrid is possible: DAB custom tools over stored procedures that wrap the same fixed queries.

## Results

Three runs per cell (`--runs 3`). Raw data: `results/comparison.json`.

| | custom | dab |
|---|---|---|
| Tools exposed | 3 | 7 |
| `tools/list` size | 1,701 chars (~425 tokens) | 8,708 chars (~2,177 tokens) |

| Prompt | Server | Tool calls (3 runs) | Output tokens (avg) | Total tokens processed (avg) | Warm-cache cost (avg of runs 2-3) | Time (avg) |
|---|---|---|---|---|---|---|
| Full profile for owner 1 | custom | 1, 1, 1 | 245 | 12,662 | $0.0050 | 7.2 s |
| | dab | 5, 5, 5 | 517 | 40,928 | $0.0187 | 10.7 s |
| Find owners named Franklin | custom | 1, 1, 1 | 175 | 12,479 | $0.0038 | 8.0 s |
| | dab | 2, 2, 2 | 261 | 29,046 | $0.0118 | 8.7 s |
| Vets who specialize in radiology | custom | 1, 1, 1 | 243 | 12,657 | $0.0048 | 8.2 s |
| | dab | 4, 4, 4 | 422 | 50,279 | $0.0174 | 11.4 s |

Every answer, on both servers in all 18 runs, was correct and said the same thing. "Total tokens processed" is input + output + cache write + cache read as reported by Claude Code. Cost uses runs 2 and 3 only: run 1 of each cell pays a one-off prompt-cache write that makes it look 2 to 3x dearer, on either server.

## What it shows

- **Call pattern is deterministic.** The custom server took 1 tool call per question in every run. DAB took 2, 4 and 5 in every run: a `describe_entities` call first, then one `read_records` per table, with the model doing the joins (owner, pets, visits; vet, links, specialty).
- **Context.** DAB's tool definitions are about 5x larger up front, and its extra round trips re-read the growing conversation. Total tokens processed came out about 2.3x to 4.0x higher.
- **Cost and latency.** Warm-cache cost was 3.1x to 3.7x higher on DAB. Time was 1.1x to 1.5x slower.
- **Reading it:** a narrow, domain-shaped tool set is cheaper and more predictable for a fixed set of questions. DAB's generic surface is more flexible: the same config answers questions nobody wrote a tool for.

## Caveats

- Three runs per cell is better than one but still small. Runs of one cell were run back to back, so cache state is not independent.
- Owner 1 has no visits, so the "recent visits" join was only exercised as an empty result.
- DAB lists `create_record`, `update_record` and `delete_record` even though the entities are read-only (`anonymous:read`). I did not test what it returns if they are called.
- DAB relationships were left out because they need GraphQL enabled. With them DAB might need fewer calls. Not tried.
- Auth, rate limiting, telemetry and caching were not part of this comparison. DAB leads on those (Entra ID or custom JWT, OBO, OpenTelemetry, L1/L2 cache). See the README in the repo root for the custom server's guards.
- Token counts for tool definitions are chars / 4, an estimate. Run costs and token usage are as reported by Claude Code.

## Reproduce

```powershell
pwsh comparison/dab/setup-dab-login.ps1        # once; prompts for the sa password, writes comparison/dab/.env (gitignored)
dotnet tool restore --tool-manifest comparison/dab/dotnet-tools.json
python comparison/run_comparison.py --static-only   # free: tools/list size only
python comparison/run_comparison.py [--runs 3] [--model sonnet]   # real Claude calls, uses quota
```

`comparison/dab/dab-config.json` was generated with `dab init` and `dab add` / `dab update` (entities, descriptions, field metadata).
