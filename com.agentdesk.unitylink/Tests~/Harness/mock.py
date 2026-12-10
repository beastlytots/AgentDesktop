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
        if self.path.endswith("/chat/completions") and body.get("model") == "vision":
            user=body["messages"][-1]["content"]
            seen=isinstance(user,list) and any(p.get("type")=="image_url" and p["image_url"]["url"].startswith("data:image/png;base64,") for p in user)
            self.sse([{"choices":[{"delta":{"content":"saw image" if seen else "no image"},"finish_reason":"stop"}]},"[DONE]"])
        elif self.path.endswith("/responses"):
            items=body["input"]
            if any(i.get("type")=="function_call_output" for i in items):
                # Second turn: the encrypted reasoning item must come back, without its id.
                r=[i for i in items if i.get("type")=="reasoning"]
                ok=len(r)==1 and r[0].get("encrypted_content")=="ENC" and "id" not in r[0]
                self.sse([{"type":"response.output_text.delta","delta":"Done." if ok else "MISSING-REASONING"},
                          {"type":"response.output_item.done","item":{"id":"msg_2","type":"message","role":"assistant","status":"completed","content":[{"type":"output_text","text":"Done." if ok else "MISSING-REASONING","annotations":[]}]}},
                          {"type":"response.completed","response":{"status":"completed","usage":{"input_tokens":70,"output_tokens":2}}}])
                return
            user=[i for i in items if i.get("role")=="user"][-1]["content"]
            img=isinstance(user,list) and any(p.get("type")=="input_image" and p["image_url"].startswith("data:image/png;base64,") for p in user)
            dev=items[0].get("role")=="developer"
            okreq=img and dev and body.get("store") is False and body["reasoning"]["effort"]=="high" and "temperature" not in body and body["tools"][0]["type"]=="function"
            if not okreq:
                self.send_response(400); self.send_header("Content-Type","application/json"); self.end_headers()
                self.wfile.write(json.dumps({"error":{"message":"bad request shape"}}).encode()); return
            self.sse([
              {"type":"response.reasoning_summary_text.delta","delta":"Plan: look "},
              {"type":"response.reasoning_summary_text.delta","delta":"at the scene."},
              {"type":"response.output_item.done","item":{"id":"rs_1","type":"reasoning","summary":[{"type":"summary_text","text":"Plan: look at the scene."}],"encrypted_content":"ENC"}},
              {"type":"response.output_text.delta","delta":"Looking."},
              {"type":"response.output_item.done","item":{"id":"msg_1","type":"message","role":"assistant","status":"completed","content":[{"type":"output_text","text":"Looking.","annotations":[]}]}},
              {"type":"response.output_item.done","item":{"id":"fc_1","type":"function_call","status":"completed","call_id":"call_R","name":"unityMCP__manage_scene","arguments":"{\"action\":\"get_hierarchy\"}"}},
              {"type":"response.completed","response":{"status":"completed","usage":{"input_tokens":400,"output_tokens":30}}}])
        elif self.path.endswith("/chat/completions"):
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
                for l in lines: self.wfile.write((json.dumps(l)+"\n").encode()); self.wfile.flush()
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
