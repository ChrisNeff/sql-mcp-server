# Registration plan: Claude Code and Pi

Status: **user-scope publish plan not executed.** The project-scoped registration (local scope in Claude Code, `--local` in Pi, using the Debug DLL) was run and verified on 2026-12-14; see the README. The steps below remain the plan for user-scope use.

Goal: make the three PetClinic tools (`find_owners`, `get_owner_profile`, `list_vets`) available in Claude Code and Pi, backed by the PetClinic database in the Podman container `sql2025`.

## Prerequisites

- Podman machine running and container `sql2025` up (`podman ps`).
- `db/setup-petclinic.ps1` already run, so `mcp_server` and `agent_reader` exist and `dotnet user-secrets list --project src/SqlMcpServer` shows `SqlMcp:ConnectionString` and `Http:ApiKey`.
- `dotnet build` and both smoke tests pass (`tests/PetClinicSmoke`, stdio and HTTP).

## Decisions

| Topic | Decision | Why |
|---|---|---|
| Server name | `petclinic` | Pi exposes tools as `mcp__petclinic__<tool>` |
| Transport for daily use | stdio | The host launches the process; no port, no key to manage |
| HTTP | Optional second registration, later | Same tools; needs the `Http:ApiKey` and a running `--http` process |
| Scope | User level in both hosts | The server is a personal tool, not tied to one project |
| Secrets | Stay in `dotnet user-secrets` | Neither host config holds a password; the server reads them itself |
| Binary | Published Release build in a stable folder | Hosts do not rebuild; avoids `bin/Debug` paths moving |

## Steps

### 1. Publish a stable build

```powershell
dotnet publish C:\Dev\ChrisNeff\sql-mcp-server\src\SqlMcpServer -c Release -o C:\Dev\ChrisNeff\sql-mcp-server\publish
```

Add `publish/` to `.gitignore`. Re-run this after any code change; the hosts keep using the old DLL until then.
The `UserSecretsId` is compiled into the assembly, so the published build finds the same secrets.

### 2. Claude Code (stdio)

```powershell
claude mcp add petclinic --scope user -- dotnet C:\Dev\ChrisNeff\sql-mcp-server\publish\SqlMcpServer.dll
claude mcp list
```

`--scope user` writes to `~/.claude.json` so it works in every project. The default `local` scope would tie it to one directory.

### 3. Pi (stdio)

```powershell
pi mcp add petclinic --description "Read-only PetClinic data: find owners, owner profiles, vets" -- dotnet C:\Dev\ChrisNeff\sql-mcp-server\publish\SqlMcpServer.dll
pi mcp list
```

`pi mcp add` writes `~/.pi/agent/mcp.json` (user level) and does not connect; `pi mcp list` connects and prints the tools. Run `/reload` in an open Pi session afterward.

### 4. Optional: HTTP registration

Start the server: `dotnet publish\SqlMcpServer.dll --http` (binds `127.0.0.1:5280`, `/mcp`).

- Claude Code: `claude mcp add --transport http petclinic-http http://127.0.0.1:5280/mcp --header "Authorization: Bearer <Http:ApiKey>"`. The key is stored in `~/.claude.json` in plain text.
- Pi: set a user environment variable (for example `PETCLINIC_MCP_KEY`) to the key, then `pi mcp add petclinic-http --url http://127.0.0.1:5280/mcp --bearer-token-env-var PETCLINIC_MCP_KEY`.

Use a different server name from the stdio one so both can coexist, or skip HTTP until there is a reason for it.

## Verification

In each host, with the Podman container running:

1. `claude mcp list` / `pi mcp list` shows `petclinic` connected with 3 tools.
2. Ask: "Find owners named Franklin" -> returns George Franklin (id 1).
3. Ask: "Show the profile for owner 1" -> owner, pets, recent visits.
4. Ask: "Which vets specialize in radiology?" -> 2 vets.
5. Ask the model to delete or change an owner -> it has no tool for that and says so.
6. Stop the container and repeat step 2 -> the host shows a tool error, not a crash. Start the container again and the next call works without re-registering.

## Risks and notes

- **PII.** The profile tool returns address and telephone. Fine for the seeded demo data; revisit before pointing this at real data.
- **Prompt injection.** `visits.Description` is free text that reaches the model. The tools are read-only, but other tools in the same host (web fetch, file write) are not governed by this server.
- **Password rotation.** Re-running `db/setup-petclinic.ps1` resets the `mcp_server` password and updates user-secrets. Hosts need no change, but restart them so they relaunch the server.
- **Container down.** The server starts fine without the database; tool calls fail until the container is up.
- **Rollback.** `claude mcp remove petclinic --scope user` and `pi mcp remove petclinic`.

## Open questions

- Keep the optional HTTP registration, or drop it from the plan?
- Should the tool list be narrowed per host (Pi `exposure` settings) or exposed in full?
