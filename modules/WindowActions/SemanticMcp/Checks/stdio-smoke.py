#!/usr/bin/env python3
"""Exercise real MCP stdout/stderr framing, with no UI and no pipe server.

Usage: python stdio-smoke.py dotnet path/to/OpsDock.SemanticMcp.dll
       python stdio-smoke.py path/to/OpsDock.SemanticMcp.exe
"""
import json
import subprocess
import sys
import secrets
import tempfile
from pathlib import Path

if not sys.argv[1:]:
    raise SystemExit(__doc__)
command = sys.argv[1:]
pipe = "OpsDock.Semantic." + secrets.token_hex(24)
messages = [
    {"jsonrpc":"2.0","id":1,"method":"initialize","params":{
        "protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"smoke","version":"1"}}},
    {"jsonrpc":"2.0","method":"notifications/initialized"},
    {"jsonrpc":"2.0","id":"tools","method":"tools/list"},
    {"jsonrpc":"2.0","id":2,"method":"ping"},
    {"jsonrpc":"2.0","id":3,"method":"tools/call","params":{
        "name":"semantic_action","arguments":{"ref":"r1","kind":"set_text","text":"hello\n"}}},
    {"jsonrpc":"2.0","method":"tools/call","params":{"name":"semantic_stop"}},
    {"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"semantic_status"}},
    {"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"semantic_point","arguments":{"ref":"r1"}}},
]
def run(name, input_text):
    return subprocess.run(command + ["--pipe", name], input=input_text.encode("utf-8"),
        capture_output=True, timeout=30, check=False)

request_bytes = "".join(json.dumps(x, ensure_ascii=False) + "\n" for x in messages)
p = run(pipe, request_bytes + "{bad\n")
assert p.returncode == 0, (p.returncode, p.stderr)
assert not p.stderr, p.stderr
responses = [json.loads(line) for line in p.stdout.decode("utf-8").splitlines()]
assert [r["id"] for r in responses] == [1,"tools",2,3,4,5,None], responses
assert responses[0]["result"]["protocolVersion"] == "2025-11-25"
assert [s["name"] for s in responses[1]["result"]["tools"]] == [
    "semantic_status","semantic_start","semantic_observe","semantic_frame","semantic_point","semantic_action","semantic_write_empty_editor","semantic_report","semantic_open_app","semantic_open_url","semantic_stop"]
assert responses[3]["error"]["code"] == -32602
assert responses[4]["result"]["isError"]
assert json.loads(responses[4]["result"]["content"][0]["text"])["status"] == "app_offline"
assert responses[5]["result"]["isError"]
assert "not retried" in responses[5]["result"]["content"][0]["text"]
assert responses[6]["error"]["code"] == -32700

oversized = run(pipe, " "*65537 + "\n")
assert oversized.returncode == 0
assert json.loads(oversized.stdout)["error"]["code"] == -32600
assert not oversized.stderr

bad_name = run("OpsDock.Semantic.nothex", "")
assert bad_name.returncode == 2 and not bad_name.stdout and b"Usage:" in bad_name.stderr
with tempfile.TemporaryDirectory() as tmp:
    cfg = Path(tmp) / "data" / "semantic-connection.json"
    def setup(path):
        return subprocess.run(command + ["--setup", str(path)],capture_output=True,timeout=10)
    s1 = setup(cfg)
    assert s1.returncode == 0 and not s1.stderr
    s2 = setup(cfg)
    assert s2.returncode == 0 and s1.stdout == s2.stdout
    stored = json.loads(cfg.read_text(encoding="utf-8"))
    assert set(stored) == {"version","pipe"} and stored["version"] == 1
    assert stored["pipe"] == s1.stdout.decode().strip()
    assert run(stored["pipe"], "").returncode == 0
    before_app = subprocess.run(command+["--config",str(cfg)],input=request_bytes.encode("utf-8"),
        capture_output=True,timeout=30)
    assert before_app.returncode == 0 and not before_app.stderr
    configured = [json.loads(line) for line in before_app.stdout.decode().splitlines()]
    assert len(configured[1]["result"]["tools"]) == 11
    assert json.loads(configured[4]["result"]["content"][0]["text"])["status"] == "app_offline"
    assert subprocess.run(command+["--config",str(Path(tmp)/"missing"/"semantic-connection.json")],
        input=b"",capture_output=True,timeout=10).returncode == 2
    cfg.write_text('broken',encoding="utf-8")
    denied = setup(cfg)
    assert denied.returncode == 2 and not denied.stdout and cfg.read_text() == "broken"
    assert setup(Path(tmp)/"bad.json").returncode == 2
print("MCP stdio process smoke: 3 framing and 1 persistent setup scenarios passed.")
