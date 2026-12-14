"""Compare the custom C# MCP server with Data API builder's SQL MCP Server on the same PetClinic prompts.

For each server it measures:
  1. tools/list size (what every session pays up front), over raw stdio JSON-RPC
  2. a real headless Claude Code run per prompt: tool calls, turns, token usage, cost

Run from anywhere:  python comparison/run_comparison.py [--runs 1] [--model sonnet] [--static-only]
Needs: claude CLI logged in, dotnet, the PetClinic container up, comparison/dab/.env (setup-dab-login.ps1).
Claude runs are real model calls and use your Claude quota.
"""
import argparse, json, os, subprocess, sys, time
from pathlib import Path

HERE = Path(__file__).resolve().parent
DAB_DIR = HERE / "dab"
RESULTS = HERE / "results"

SERVERS = {
    "custom": {"config": HERE / "mcp-custom.json", "cwd": HERE.parent},
    "dab": {"config": HERE / "mcp-dab.json", "cwd": DAB_DIR},
}
PROMPTS = {
    "owner_profile": "Show me the full profile for owner 1: contact details, their pets, and recent visits.",
    "find_owner": "Find owners named Franklin.",
    "vets_radiology": "Which vets specialize in radiology?",
}
SYSTEM = "You are a clinic assistant. Use only the available MCP tools to answer. Be brief."


def spawn(name):
    if name == "dab" and not (DAB_DIR / ".env").exists():
        sys.exit("comparison/dab/.env is missing. Run: pwsh comparison/dab/setup-dab-login.ps1")
    cfg = json.loads(SERVERS[name]["config"].read_text())["mcpServers"]["petclinic"]
    return subprocess.Popen([cfg["command"], *cfg["args"]], cwd=SERVERS[name]["cwd"],
                            stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)


def rpc(proc, msg):
    proc.stdin.write(json.dumps(msg) + "\n"); proc.stdin.flush()
    if "id" not in msg:
        return None
    while True:
        line = proc.stdout.readline()
        if not line:
            raise RuntimeError(f"{proc.args[:3]} closed stdout; exit={proc.poll()}; stderr={proc.stderr.read()[:500]!r}")
        try:
            r = json.loads(line)
        except ValueError:
            continue
        if r.get("id") == msg["id"]:
            return r


def static_listing(name):
    proc = spawn(name)
    try:
        rpc(proc, {"jsonrpc": "2.0", "id": 1, "method": "initialize", "params": {
            "protocolVersion": "2025-06-18", "capabilities": {}, "clientInfo": {"name": "cmp", "version": "1"}}})
        rpc(proc, {"jsonrpc": "2.0", "method": "notifications/initialized"})
        tools = rpc(proc, {"jsonrpc": "2.0", "id": 2, "method": "tools/list"})["result"]["tools"]
    finally:
        proc.kill()
    text = json.dumps(tools)
    return {"tool_count": len(tools), "names": [t["name"] for t in tools],
            "chars": len(text), "approx_tokens": len(text) // 4}


def claude_run(name, prompt, model):
    cmd = ["claude", "-p", prompt, "--mcp-config", str(SERVERS[name]["config"]), "--strict-mcp-config",
           "--tools", "", "--allowedTools", "mcp__petclinic__*", "--append-system-prompt", SYSTEM,
           "--output-format", "stream-json", "--verbose", "--max-turns", "12"]
    if model:
        cmd += ["--model", model]
    t0 = time.time()
    p = subprocess.run(cmd, cwd=SERVERS[name]["cwd"], capture_output=True, text=True, timeout=300)
    events = [json.loads(l) for l in p.stdout.splitlines() if l.strip().startswith("{")]
    calls, result = [], {}
    for e in events:
        if e.get("type") == "assistant":
            for b in e["message"].get("content", []):
                if b.get("type") == "tool_use":
                    calls.append(b["name"].replace("mcp__petclinic__", ""))
        if e.get("type") == "result":
            result = e
    u = result.get("usage", {})
    return {"tool_calls": len(calls), "tools": calls, "turns": result.get("num_turns"),
            "input": u.get("input_tokens"), "output": u.get("output_tokens"),
            "cache_create": u.get("cache_creation_input_tokens"), "cache_read": u.get("cache_read_input_tokens"),
            "cost_usd": result.get("total_cost_usd"), "seconds": round(time.time() - t0, 1),
            "error": result.get("is_error"), "answer": (result.get("result") or "")[:600]}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--runs", type=int, default=1)
    ap.add_argument("--model", default=None)
    ap.add_argument("--static-only", action="store_true")
    a = ap.parse_args()
    RESULTS.mkdir(exist_ok=True)
    out = {"static": {}, "runs": []}
    for name in SERVERS:
        out["static"][name] = static_listing(name)
        s = out["static"][name]
        print(f"{name}: {s['tool_count']} tools, tools/list {s['chars']} chars (~{s['approx_tokens']} tokens): {', '.join(s['names'])}")
    if not a.static_only:
        for pname, prompt in PROMPTS.items():
            for name in SERVERS:
                for i in range(a.runs):
                    r = {"server": name, "prompt": pname, "run": i + 1, **claude_run(name, prompt, a.model)}
                    out["runs"].append(r)
                    print(f"{name:7} {pname:14} calls={r['tool_calls']} turns={r['turns']} in={r['input']} out={r['output']} "
                          f"cache_c={r['cache_create']} cache_r={r['cache_read']} ${r['cost_usd']} {r['tools']}")
    (RESULTS / "comparison.json").write_text(json.dumps(out, indent=2))
    print(f"\nWrote {RESULTS / 'comparison.json'}")


if __name__ == "__main__":
    sys.exit(main())
