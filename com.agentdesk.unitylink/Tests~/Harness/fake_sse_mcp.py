"""Fake MCP server using the legacy HTTP+SSE transport (GET /sse, POST /messages), like older
Visual Studio MCP extensions. Usage: python fake_sse_mcp.py <port>"""
import json
import queue
import sys
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

PORT = int(sys.argv[1]) if len(sys.argv) > 1 else 8766
streams = {}
lock = threading.Lock()


def handle(msg):
    mid, method = msg.get("id"), msg.get("method")
    if mid is None:
        return None
    if method == "initialize":
        result = {"protocolVersion": "2024-11-05", "serverInfo": {"name": "fake-vs-sse", "version": "1"}, "capabilities": {"tools": {}}}
    elif method == "tools/list":
        result = {"tools": [{"name": n, "description": "fake " + n, "inputSchema": {"type": "object", "properties": {}}}
                            for n in ["solution_info", "build_solution", "errors_list", "debugger_launch"]]}
    elif method == "tools/call":
        name = msg["params"]["name"]
        result = {"content": [{"type": "text", "text": "Build succeeded: 0 errors" if name == "build_solution" else "ok " + name}]}
    else:
        return {"jsonrpc": "2.0", "id": mid, "error": {"code": -32601, "message": "Method not found"}}
    return {"jsonrpc": "2.0", "id": mid, "result": result}


class H(BaseHTTPRequestHandler):
    def log_message(self, *a):
        pass

    def do_GET(self):
        if self.path != "/sse":
            self.send_error(404)
            return
        q = queue.Queue()
        sid = str(id(q))
        with lock:
            streams[sid] = q
        self.send_response(200)
        self.send_header("Content-Type", "text/event-stream")
        self.send_header("Cache-Control", "no-cache")
        self.end_headers()
        self.wfile.write(f"event: endpoint\ndata: /messages?session_id={sid}\n\n".encode())
        self.wfile.flush()
        try:
            while True:
                item = q.get()
                if item is None:
                    break
                self.wfile.write(f"event: message\ndata: {json.dumps(item)}\n\n".encode())
                self.wfile.flush()
        except OSError:
            pass

    def do_POST(self):
        if not self.path.startswith("/messages?session_id="):
            self.send_error(404)
            return
        sid = self.path.split("=", 1)[1]
        body = json.loads(self.rfile.read(int(self.headers.get("Content-Length", 0))))
        reply = handle(body)
        self.send_response(202)
        self.send_header("Content-Length", "8")
        self.end_headers()
        self.wfile.write(b"Accepted")
        if reply is not None:
            with lock:
                q = streams.get(sid)
            if q:
                q.put(reply)


ThreadingHTTPServer(("127.0.0.1", PORT), H).serve_forever()
