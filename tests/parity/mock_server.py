"""Mock OpenAlgo HTTP server for the parity checks.

Listens on 127.0.0.1 (a free port unless --port is given), records every request
(method, path, decoded query pairs, Content-Type and body) and answers with a canned
reply. Control routes live under /__mock/ and are never recorded:

    POST /__mock/reset      clear the log and restore the default reply
    POST /__mock/reply      set the reply for every following request:
                            {"status": 200, "json": {...}} or
                            {"status": 200, "body": "<raw text>", "content_type": "text/plain"}
    GET  /__mock/log        {"requests": [...]}
    POST /__mock/shutdown   stop the server

Usage: python -I tests/parity/mock_server.py --port-file <path> [--port N]
The port file receives the port number once the server listens.
"""

import argparse
import json
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qsl, urlsplit

DEFAULT_REPLY = {"status": 200, "json": {"status": "success", "data": {}}}

_lock = threading.Lock()
_log = []
_reply = dict(DEFAULT_REPLY)


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, fmt, *args):  # keep the console quiet
        pass

    def _body(self):
        length = int(self.headers.get("Content-Length") or 0)
        return self.rfile.read(length) if length > 0 else b""

    def _send(self, status, body, content_type):
        data = body.encode("utf-8") if isinstance(body, str) else body
        self.send_response(status)
        if content_type:
            self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def _control(self, method, path, raw):
        global _reply
        if path == "/__mock/reset" and method == "POST":
            with _lock:
                _log.clear()
                _reply = dict(DEFAULT_REPLY)
            self._send(200, '{"ok":true}', "application/json")
        elif path == "/__mock/reply" and method == "POST":
            with _lock:
                _reply = json.loads(raw.decode("utf-8"))
            self._send(200, '{"ok":true}', "application/json")
        elif path == "/__mock/log" and method == "GET":
            with _lock:
                text = json.dumps({"requests": list(_log)}, ensure_ascii=False)
            self._send(200, text, "application/json; charset=utf-8")
        elif path == "/__mock/shutdown" and method == "POST":
            self._send(200, '{"ok":true}', "application/json")
            threading.Thread(target=self.server.shutdown, daemon=True).start()
        else:
            self._send(404, '{"error":"unknown control route"}', "application/json")

    def _handle(self, method):
        raw = self._body()
        parts = urlsplit(self.path)
        if parts.path.startswith("/__mock/"):
            self._control(method, parts.path, raw)
            return
        try:
            text = raw.decode("utf-8")
            decode_ok = True
        except UnicodeDecodeError:
            text = raw.decode("latin-1")
            decode_ok = False
        entry = {
            "method": method,
            "path": parts.path,
            "query": [list(p) for p in parse_qsl(parts.query, keep_blank_values=True)],
            "raw_query": parts.query,
            "content_type": self.headers.get("Content-Type"),
            "expect": self.headers.get("Expect"),
            "body": text if raw else None,
            "body_utf8": decode_ok,
        }
        with _lock:
            _log.append(entry)
            reply = dict(_reply)
        status = int(reply.get("status", 200))
        if "json" in reply:
            self._send(status, json.dumps(reply["json"]), reply.get("content_type", "application/json"))
        else:
            self._send(status, reply.get("body", ""), reply.get("content_type", "text/plain"))

    def do_GET(self):
        self._handle("GET")

    def do_POST(self):
        self._handle("POST")

    def do_PUT(self):
        self._handle("PUT")

    def do_DELETE(self):
        self._handle("DELETE")

    def do_PATCH(self):
        self._handle("PATCH")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--port", type=int, default=0)
    ap.add_argument("--port-file", required=True)
    args = ap.parse_args()
    server = ThreadingHTTPServer(("127.0.0.1", args.port), Handler)
    server.daemon_threads = True
    with open(args.port_file, "w", encoding="ascii") as f:
        f.write(str(server.server_address[1]))
    server.serve_forever()


if __name__ == "__main__":
    main()
