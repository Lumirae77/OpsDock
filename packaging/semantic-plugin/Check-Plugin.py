#!/usr/bin/env python3
"""Verify the ZIP emitted by Create-Plugin.ps1, no server or network needed."""
import json
import re
import sys
import zipfile

with zipfile.ZipFile(sys.argv[1]) as z:
    expected = {"plugin.json", "mcp.json", "server/OpsDock.SemanticMcp.exe", "skills/opsdock-control/SKILL.md", "skills/opsdock-control/agents/openai.yaml"}
    assert len(z.namelist()) == len(expected) and set(z.namelist()) == expected
    assert z.testzip() is None
    manifest = json.loads(z.read("plugin.json"))
    assert manifest["name"] == "opsdock-semantic-local"
    assert manifest["version"] == "0.3.1"
    assert manifest["extensions"]["com.openai"]["requires_local_executor"] is True
    mcp = json.loads(z.read("mcp.json"))["mcpServers"]
    assert list(mcp) == ["opsdock-semantic"]
    server = mcp["opsdock-semantic"]
    assert server["type"] == "stdio"
    assert server["command"] == "${PLUGIN_ROOT}/server/OpsDock.SemanticMcp.exe"
    assert server["cwd"] == "${PLUGIN_ROOT}"
    assert len(server["args"]) == 2 and server["args"][0] == "--pipe"
    assert re.fullmatch(r"OpsDock\.Semantic\.[0-9a-f]{48}", server["args"][1])
    assert z.read("server/OpsDock.SemanticMcp.exe")[:2] == b"MZ"
    skill = z.read("skills/opsdock-control/SKILL.md").decode("utf-8")
    assert skill.startswith("---\nname: opsdock-control\n")
    for term in ("semantic_status", "semantic_start", "semantic_report", "semantic_observe", "semantic_action", "semantic_frame", "semantic_stop"):
        assert term in skill
    assert "Never report passwords" in skill
    agent = z.read('skills/opsdock-control/agents/openai.yaml').decode('utf-8')
    assert agent.startswith('interface:')
    assert 'display_name:' in agent and 'short_description:' in agent and 'default_prompt:' in agent
print("Plugin ZIP: five entries, metadata, local stdio and skill verified.")
