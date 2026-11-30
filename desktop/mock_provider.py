"""本地 mock: 模拟一家 OpenAI 兼容服务商，用来验证"只凭 Key 识别"的各条判定路径。

用法: python mock_provider.py <port> <mode>
  mode=full     /v1/models 正常返回 2 个模型（含一个不能对话的 embedding）
  mode=nomodels /v1/models 返回 404（模拟智谱这类不提供模型列表的服务商）

Token 约定:
  good-*   → 正常可用
  quota-*  → /models 可读，chat 返回 429 + "余额不足"
  other    → 401
"""
import json
import sys
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

PORT = int(sys.argv[1]) if len(sys.argv) > 1 else 8899
MODE = sys.argv[2] if len(sys.argv) > 2 else "full"

MODELS = [{"id": "mock-chat-mini", "object": "model"},
          {"id": "mock-embed-large", "object": "model"}]


class H(BaseHTTPRequestHandler):
    def log_message(self, *a):
        pass

    def _send(self, code, obj):
        body = json.dumps(obj).encode()
        self.send_response(code)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def _token(self):
        h = self.headers.get("Authorization", "")
        return h[7:] if h.startswith("Bearer ") else ""

    def do_GET(self):
        if not self.path.rstrip("/").endswith("/models"):
            return self._send(404, {"error": {"message": "no such path"}})
        if MODE == "nomodels":
            return self._send(404, {"error": {"message": "not found"}})
        t = self._token()
        if t.startswith("good-") or t.startswith("quota-"):
            return self._send(200, {"object": "list", "data": MODELS})
        return self._send(401, {"error": {"message": "Invalid API key"}})

    def do_POST(self):
        n = int(self.headers.get("Content-Length") or 0)
        try:
            req = json.loads(self.rfile.read(n) or b"{}")
        except Exception:
            return self._send(400, {"error": {"message": "bad json"}})

        if not self.path.rstrip("/").endswith("/chat/completions"):
            return self._send(404, {"error": {"message": "no such path"}})

        t = self._token()
        if not (t.startswith("good-") or t.startswith("quota-")):
            return self._send(401, {"error": {"message": "Invalid API key"}})

        model = req.get("model", "")
        if model not in ("mock-chat-mini", "mock-chat"):
            return self._send(404, {"error": {"code": "model_not_found",
                                              "message": "model not found: " + model}})

        if t.startswith("quota-"):
            return self._send(429, {"error": {"code": "1113",
                                              "message": "余额不足或无可用资源包"}})

        self._send(200, {
            "id": "cmpl-1",
            "choices": [{"index": 0,
                         "message": {"role": "assistant", "content": "OK"},
                         "finish_reason": "stop"}],
            "usage": {"total_tokens": 3},
        })


ThreadingHTTPServer(("127.0.0.1", PORT), H).serve_forever()
