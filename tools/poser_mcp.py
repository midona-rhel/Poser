#!/usr/bin/env python3
"""Expose the Debug build's local HTTP bridge as MCP tools over standard I/O.

Each tool calls the matching endpoint in Poser/Bridge/DebugBridge.cs. The
server uses only Python's standard library and cannot connect to Release builds.
"""
import json, sys, urllib.request, urllib.parse

BASE = "http://127.0.0.1:47999"

TOOLS = [
    ("poser_shortcut", "Read configured shortcuts or inject a parsed chord through the real resolver and deferred dispatch. Release Down with Released; no desktop/game input. Change bindings in Settings; this tool never edits them.",
     {"chord": "optional chord to inject, e.g. Ctrl+I", "kind": "Down, Held, or Released"}),
    ("poser_selection", "Read global selection or select existing actors through normal selection commands.",
     {"actors": "comma-separated actor names or indices", "clear": "1 to clear selection"}),
    ("poser_uiinput", "Queue mouse, key, scroll, or text input to the plugin UI only (not desktop/game controls). Separate press/release calls; always release held buttons and keys with down=0. Screenshot pixels are relative to the viewport, input x/y are absolute screen coordinates.",
     {"x": "screen X", "y": "screen Y", "button": "0 left, 1 right, 2 middle", "down": "1 press, 0 release", "key": "ImGui key name, e.g. Enter or Escape", "text": "text input", "wheel": "vertical scroll amount"}),
    ("poser_screenshot", "Capture the game and plugin UI as a PNG image, without desktop control.", {}),
    ("poser_scene", "Read scene progress. Supply a path to add new actors, props, lights and overlays. Existing actors, cameras, map objects and the environment stay unchanged. With save=1, save to a new file through production capture instead, without packaging mods or overwriting files.",
     {"path": "optional absolute scene path", "placement": "optional AsSaved, InFrontOfCamera, RelativeToSelectedActor, or RelativeToCamera", "save": "1 to save instead of load", "onlyActor": "optional actor name or index for a single-actor save"}),
    ("poser_rig", "Read cached bone names and native skeleton bone counts for an actor.", {"actor": "name or index"}),
    ("poser_resources", "Read the actor's loaded Penumbra resources.", {"actor": "name or index", "full": "1 for resolved and original paths"}),
    ("poser_undo", "Undo the latest operation through the normal history route.", {}),
    ("poser_redo", "Redo the latest operation through the normal history route.", {}),
    ("poser_actors", "List scene actors (index, name, id, paused).", {}),
    ("poser_importstate", "Read captured import targets and Library preview/apply target identities without changing them.", {}),
    ("poser_interior", "Read housing brightness or change it through normal undoable Environment commands. Unavailable outside housing.",
     {"value": "optional brightness from 0 to 1", "reset": "1 to reset to saved housing level", "release": "1 to restore the pre-edit brightness"}),
    ("poser_cameras", "Read current camera values without mutating cameras or saving scene files.", {}),
    ("poser_poseedit", "Read or edit an actor pose through the shared application commands and normal undo history.",
     {"actor": "name or index", "action": "read, reset, mirror, stash, or applystash", "region": "reset region: All, Body, Face, or Hair"}),
    ("poser_gaze", "Read pointer-free gaze settings and the current target.", {"actor": "name or index"}),
    ("poser_gazemode", "Change gaze mode through the normal undoable application command.",
     {"actor": "name or index", "mode": "None, Forward, Camera, Position, Entity, or Detached"}),
    ("poser_gazepoint", "Apply one committed gaze point edit through application history. This is not a held-mouse drag simulation.",
     {"actor": "name or index", "x": "world X", "y": "world Y", "z": "world Z", "part": "None (shared anchor), Eyes, Head, or Body"}),
    ("poser_state", "Full animation state of an actor: slots, controls, clocks, owned record.",
     {"actor": "name or index"}),
    ("poser_apply", "Stage a timeline on a slot (Apply: loads frozen, does not play).",
     {"actor": "name or index", "slot": "0 base, 1 upper body", "timeline": "timeline id"}),
    ("poser_play", "Play one layer (only that layer moves).", {"actor": "", "slot": ""}),
    ("poser_pause", "Pause one layer.", {"actor": "", "slot": ""}),
    ("poser_pauseall", "Pause the whole actor.", {"actor": ""}),
    ("poser_resumeall", "Play everything on the actor.", {"actor": ""}),
    ("poser_scrub", "Scrub a slot to a time in seconds. Only that layer stops; the actor is not paused.",
     {"actor": "", "slot": "", "time": "seconds"}),
    ("poser_loop", "Switch the loop on a slot on or off, or read it when on is left out.", {"actor": "", "slot": "", "on": "1 or 0; leave out to read"}),
    ("poser_speed", "Set a slot's speed override.", {"actor": "", "slot": "", "value": "e.g. 0.5"}),
    ("poser_clearspeed", "Clear a slot's speed override.", {"actor": "", "slot": ""}),
    ("poser_reset", "Reset a slot (release Poser's ownership of that layer).", {"actor": "", "slot": ""}),
    ("poser_watch", "Arm the 60s per-frame clock watch on an actor.", {"actor": ""}),
    ("poser_dump", "Log a full native dump of the actor.", {"actor": ""}),
    ("poser_findclocks", "Run the clock hunt on the actor.", {"actor": ""}),
    ("poser_clone", "Clone the actor.", {"actor": ""}),
    ("poser_log", "Tail dalamud.log (lines, optional regex filter).",
     {"lines": "count", "filter": "regex"}),
]

def call(path, params):
    q = urllib.parse.urlencode({k: v for k, v in params.items() if v not in (None, "")})
    url = f"{BASE}{path}" + (f"?{q}" if q else "")
    with urllib.request.urlopen(url, timeout=30) as r:
        return r.read().decode("utf-8")

def tool_schema(name, desc, props):
    return {
        "name": name,
        "description": desc,
        "inputSchema": {
            "type": "object",
            "additionalProperties": False,
            "properties": {k: {"type": "string", "description": v} for k, v in props.items()},
        },
    }

def handle(msg):
    method = msg.get("method")
    mid = msg.get("id")
    if method == "initialize":
        return {"jsonrpc": "2.0", "id": mid, "result": {
            "protocolVersion": "2024-11-05",
            "capabilities": {"tools": {}},
            "serverInfo": {"name": "poser-debug", "version": "0.1"}}}
    if method == "notifications/initialized":
        return None
    if method == "tools/list":
        return {"jsonrpc": "2.0", "id": mid,
                "result": {"tools": [tool_schema(n, d, p) for n, d, p in TOOLS]}}
    if method == "tools/call":
        name = msg["params"]["name"]
        args = msg["params"].get("arguments", {}) or {}
        allowed = next((fields for n, _, fields in TOOLS if n == name), None)
        if allowed is None:
            return {"jsonrpc": "2.0", "id": mid,
                    "error": {"code": -32602, "message": f"unknown tool {name}"}}
        if not isinstance(args, dict) or args.keys() - allowed.keys() or any(
                not isinstance(value, str) for value in args.values()):
            return {"jsonrpc": "2.0", "id": mid,
                    "error": {"code": -32602, "message": "Use only the listed string arguments."}}
        path = "/" + name.removeprefix("poser_")
        if name == "poser_scene" and "path" in args and args.get("save") != "1":
            if args.keys() - {"path", "placement"}:
                return {"jsonrpc": "2.0", "id": mid,
                        "error": {"code": -32602, "message": "Use save=1 for a save. Only saves accept onlyActor."}}
            path = "/sceneadd"
        try:
            text = call(path, args)
            payload = json.loads(text)
            if name == "poser_screenshot" and "data" in payload:
                return {"jsonrpc": "2.0", "id": mid, "result": {"content": [
                    {"type": "image", "mimeType": payload["mimeType"], "data": payload["data"]}]}}
        except Exception as e:
            text = json.dumps({"error": str(e)})
        return {"jsonrpc": "2.0", "id": mid,
                "result": {"content": [{"type": "text", "text": text}]}}
    if mid is not None:
        return {"jsonrpc": "2.0", "id": mid,
                "error": {"code": -32601, "message": f"unknown method {method}"}}
    return None

def main():
    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        try:
            msg = json.loads(line)
        except json.JSONDecodeError:
            continue
        reply = handle(msg)
        if reply is not None:
            sys.stdout.write(json.dumps(reply) + "\n")
            sys.stdout.flush()

if __name__ == "__main__":
    main()
