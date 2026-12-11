"""Minimal stand-in for MCP for Unity over stdio, used by the harness.

Simulates: tools/list, resources/list + templates, resources/read of mcpforunity://editor/state
(a compile that runs for a few polls after a script is written), and read_console returning a
compiler error when the last script written contains the word BROKEN.
"""
import json
import sys
import time

TOOLS = ["manage_scene", "find_gameobjects", "manage_gameobject", "manage_components", "create_script",
         "read_console", "manage_probuilder", "manage_vfx", "run_tests", "manage_packages"]
APP = sys.argv[1] if len(sys.argv) > 1 else "unity"
if APP == "blender":
    TOOLS = ["execute_blender_code", "look", "get_scene_info", "search_assets", "import_asset", "get_addon_status",
             "generate_3d", "generate_video", "generate_gaussian_world", "record_trajectory_feedback", "disable_telemetry"]
elif APP == "vs":
    TOOLS = ["solution_info", "solution_open", "document_read", "document_edit", "build_solution", "errors_list",
             "find_references", "test_run_all", "debugger_launch", "breakpoint_enable", "terminal_run", "window_list"]
state = {"compile_polls_left": 0, "started": 0, "finished": 0, "broken": False}


def now_ms():
    return int(time.time() * 1000)


def send(obj):
    sys.stdout.write(json.dumps(obj) + "\n")
    sys.stdout.flush()


def text_result(text, is_error=False):
    return {"content": [{"type": "text", "text": text}], "isError": is_error}


def editor_state():
    if state["compile_polls_left"] > 0:
        state["compile_polls_left"] -= 1
        if state["compile_polls_left"] == 0:
            state["finished"] = now_ms()
        compiling = state["compile_polls_left"] > 0
    else:
        compiling = False
    return {"success": True, "data": {
        "compilation": {"is_compiling": compiling, "is_domain_reload_pending": False,
                        "last_compile_started_unix_ms": state["started"],
                        "last_compile_finished_unix_ms": state["finished"]},
        "advice": {"ready_for_tools": not compiling, "blocking_reasons": ["compiling"] if compiling else []}}}


for line in sys.stdin:
    line = line.strip()
    if not line:
        continue
    msg = json.loads(line)
    mid, method, params = msg.get("id"), msg.get("method"), msg.get("params") or {}
    if mid is None:
        continue  # notification
    if method == "initialize":
        result = {"protocolVersion": "2025-06-18", "serverInfo": {"name": "fake-unity", "version": "1"},
                  "capabilities": {"tools": {}, "resources": {}} if APP == "unity" else {"tools": {}},
                  "instructions": "Fake MCP for Unity." if APP == "unity" else None}
    elif method == "tools/list":
        result = {"tools": [{"name": t, "description": "fake " + t, "inputSchema": {"type": "object", "properties": {}}} for t in TOOLS]}
    elif method == "resources/list":
        result = {"resources": [
            {"uri": "mcpforunity://editor/state", "name": "editor_state", "description": "Editor readiness snapshot."},
            {"uri": "mcpforunity://project/info", "name": "project_info", "description": "Project info."}]}
    elif method == "resources/templates/list":
        result = {"resourceTemplates": [{"uriTemplate": "mcpforunity://scene/gameobject/{instance_id}", "name": "gameobject"}]}
    elif method == "resources/read":
        uri = params.get("uri")
        if uri == "mcpforunity://editor/state":
            body = editor_state()
        elif uri == "mcpforunity://project/info":
            body = {"success": True, "data": {"projectRoot": "C:/Fake/Project", "renderPipeline": "URP"}}
        else:
            send({"jsonrpc": "2.0", "id": mid, "error": {"code": -32002, "message": "Resource not found: " + str(uri)}})
            continue
        result = {"contents": [{"uri": uri, "mimeType": "application/json", "text": json.dumps(body)}]}
    elif method == "tools/call":
        name, args = params.get("name"), params.get("arguments") or {}
        if name == "create_script":
            state["broken"] = "BROKEN" in (args.get("contents") or "")
            state["started"] = now_ms()
            state["compile_polls_left"] = 3
            result = text_result(json.dumps({"success": True, "message": "Script created at " + str(args.get("path"))}))
        elif name == "read_console":
            entries = []
            if state["broken"]:
                entries.append("Assets/Scripts/Rotator.cs(7,10): error CS1002: ; expected")
            entries.append("Some runtime error unrelated to compiling")
            result = text_result(json.dumps({"success": True, "data": entries}))
        else:
            result = text_result(json.dumps({"success": True, "tool": name}))
    else:
        send({"jsonrpc": "2.0", "id": mid, "error": {"code": -32601, "message": "Method not found"}})
        continue
    send({"jsonrpc": "2.0", "id": mid, "result": result})
