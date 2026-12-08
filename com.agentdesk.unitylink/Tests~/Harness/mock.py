import json, sys
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
LOG=[]
class H(BaseHTTPRequestHandler):
    def log_message(self,*a): pass
    def sse(self, chunks):
        self.send_response(200); self.send_header("Content-Type","text/event-stream"); self.end_headers()
        for c in chunks:
            self.wfile.write(("data: "+(c if isinstance(c,str) else json.dumps(c))+"\n\n").encode()); self.wfile.flush()
    def do_POST(self):
        body=json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        open(sys.argv[2],"a").write(self.path+" "+json.dumps({"auth":self.headers.get("Authorization"),"goog":self.headers.get("x-goog-api-key"),"body":body})+"\n")
        if self.path.endswith("/chat/completions"):
            has_tool_result=any(m["role"]=="tool" for m in body["messages"])
            if has_tool_result:
                self.sse([{"choices":[{"delta":{"content":"Scene has "}}]},{"choices":[{"delta":{"content":"**2** objects."},"finish_reason":"stop"}]},{"choices":[],"usage":{"prompt_tokens":50,"completion_tokens":7}},"[DONE]"])
            else:
                self.sse([
                  {"choices":[{"delta":{"reasoning_content":"Need to look "}}]},
                  {"choices":[{"delta":{"reasoning_content":"at the scene."}}]},
                  {"choices":[{"delta":{"content":"Checking."}}]},
                  {"choices":[{"delta":{"tool_calls":[{"index":0,"id":"call_A","type":"function","function":{"name":"unityMCP__manage_scene","arguments":""}}]}}]},
                  {"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"arguments":"{\"action\":"}}]}}]},
                  {"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"arguments":"\"get_hierarchy\"}"}}]}}]},
                  {"choices":[{"delta":{"tool_calls":[{"index":1,"id":"call_B","function":{"name":"unityMCP__read_console","arguments":"{}"}}]},"finish_reason":"tool_calls"}]},
                  "[DONE]"])
        elif ":streamGenerateContent" in self.path:
            self.sse([
              {"candidates":[{"content":{"role":"model","parts":[{"text":"I'll check. <tool_"}]}}]},
              {"candidates":[{"content":{"role":"model","parts":[{"text":"call>\n{\"name\": \"unityMCP__manage_scene\", \"arguments\": {\"action\": \"get_hierarchy\"}}\n</tool_call>"}]},"finishReason":"STOP"}],"usageMetadata":{"promptTokenCount":900,"candidatesTokenCount":30}}])
        elif self.path == "/api/chat":
            def nd(lines, code=200):
                self.send_response(code); self.send_header("Content-Type","application/x-ndjson"); self.end_headers()
                for l in lines: self.wfile.write((json.dumps(l)+"
").encode()); self.wfile.flush()
            if body["model"] == "notools" and body.get("tools"):
                nd([{"error":"registry.ollama.ai/library/notools:latest does not support tools"}], 400); return
            if body["model"] == "notools":
                nd([{"message":{"role":"assistant","content":"<tool_call>{\"name\":\"unityMCP__read_console\",\"arguments\":{}}</tool_call>"},"done":False},
                    {"message":{"role":"assistant","content":""},"done":True,"done_reason":"stop","prompt_eval_count":10,"eval_count":5}]); return
            if any(m["role"]=="tool" for m in body["messages"]):
                nd([{"message":{"role":"assistant","content":"All good."},"done":False},
                    {"message":{"role":"assistant","content":""},"done":True,"done_reason":"stop","prompt_eval_count":120,"eval_count":3}])
            else:
                nd([{"message":{"role":"assistant","content":"","thinking":"Look first."},"done":False},
                    {"message":{"role":"assistant","content":"On it."},"done":False},
                    {"message":{"role":"assistant","content":"","tool_calls":[{"function":{"name":"unityMCP__manage_scene","arguments":{"action":"get_hierarchy"}}}]},"done":False},
                    {"message":{"role":"assistant","content":""},"done":True,"done_reason":"stop","prompt_eval_count":800,"eval_count":12}])
        else:
            self.send_response(404); self.end_headers()
ThreadingHTTPServer(("127.0.0.1",int(sys.argv[1])),H).serve_forever()
