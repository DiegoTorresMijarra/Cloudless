"""Stand-in for the server, on the loopback of the test container: link, tokens, unlink and no Jobs."""
import http.server
import json
import sys

DEVICE = "11111111-2222-3333-4444-555555555555"


class Handler(http.server.BaseHTTPRequestHandler):
    rotation = 0

    def answer(self, status, body=None):
        data = b"" if body is None else json.dumps(body).encode()
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def handle_any(self):
        self.rfile.read(int(self.headers.get("Content-Length") or 0))
        path = self.path.split("?")[0]
        if path == "/.well-known/openid-configuration":
            self.answer(200, {})
        elif path == "/connect/token":
            Handler.rotation += 1
            self.answer(200, {"access_token": f"access-{self.rotation}", "refresh_token": f"refresh-{self.rotation}",
                              "token_type": "Bearer", "expires_in": 3600, "device_id": DEVICE})
        elif path.endswith("/device/jobs"):
            self.answer(200, {"deviceId": DEVICE, "serverTime": "2026-01-01T00:00:00Z", "jobs": []})
        elif path == "/api/devices/me/unlink":
            with open(sys.argv[2], "a") as log:
                log.write("unlink\n")
            self.answer(204)
        else:
            self.answer(503, {})

    do_GET = do_POST = do_PUT = handle_any


http.server.ThreadingHTTPServer(("127.0.0.1", int(sys.argv[1])), Handler).serve_forever()
