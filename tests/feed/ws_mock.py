"""A mock OpenAlgo WebSocket feed server for the feed scenario test (tools/feed-test.ps1).

It speaks the frames of the OpenAlgo websocket proxy (websocket_proxy/server.py): the
authenticate, subscribe, unsubscribe, subscribe_orders and unsubscribe_orders actions,
with the same reply shapes, and it pushes deterministic ticks after every accepted
subscription. Every frame a client sends is recorded per connection, with the Origin
header, the path and the close frame the client sent, so the Python SDK run and the
C# SDK run of the same scenario can be compared frame by frame.

Rules of the mock (the same for every run):
- api_key equal to --key is accepted; any other key gets the server's
  {"status": "error", "code": "AUTHENTICATION_ERROR", "message": "Invalid API key"}.
- symbol "BAD" is refused in every subscribe reply; symbol "SILENT" is left out of
  the reply (never answered).
- unsubscribing something this connection has not subscribed is reported in "failed".
- subscribe_orders is answered and followed by one order_update; on the first
  connection of a run also by a frame that is not JSON and a server error frame.
- unsubscribe_orders is answered and followed by a market_data tick for NSE:SYNC
  (a marker the drivers wait for).

Control (HTTP on a second port, loopback only):
  POST /begin {"run": name}           forget the recorded connections
  POST /drop {"conn": n, "how": "close"|"abort", "code": 1012, "reason": "..."}
                                      close connection n (1-based, -1 the latest)
  POST /inject {"conn": n, "set": "edge"}
                                      send the EDGE_FRAMES to connection n
  GET  /log                           {"connections": [...]}
  POST /shutdown

Usage: python -I tests/feed/ws_mock.py --key KEY --port-file FILE
FILE receives {"ws": port, "control": port, "closed": port-with-no-listener}.
"""

import argparse
import asyncio
import json
import socket
import sys
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

import websockets
from websockets.asyncio.server import serve

BROKER = "mockbroker"
USER = "mockuser"
LABELS = {1: "LTP", 2: "Quote", 3: "Depth"}
T0 = 1764300000000

state_lock = threading.Lock()
connections = []  # recorded connections of the current run
sockets = {}  # index -> websocket of the current run
loop = None
good_key = None


def tick(conn_no, mode, exchange, symbol):
    """The market_data message the mock pushes for an accepted subscription."""
    ts = T0 + conn_no
    if mode == 1:
        if symbol == "RELIANCE":
            data = {"ltp": 1250 + conn_no, "timestamp": ts}
        elif symbol == "2885":
            data = {"ltp": 10.5, "timestamp": ts, "data": {"ltt": 1764299990}}
        else:
            data = {"ltp": 100.25 + conn_no, "timestamp": ts, "ltt": 1764299999}
    elif mode == 2:
        data = {
            "ltp": 3500.25, "open": 3490, "high": 3510.5, "low": "3480.0", "close": 3495.75,
            "volume": 123456 + conn_no, "average_price": 3501.1, "last_quantity": 10,
            "change": 5.5, "change_percent": 0.16, "total_buy_quantity": 1000,
            "total_sell_quantity": 900, "oi": 0, "timestamp": ts,
        }
    else:
        data = {
            "ltp": 800.5, "timestamp": ts,
            "depth": {
                "buy": [
                    {"price": 800.4, "quantity": 100, "orders": 3},
                    {"price": "800.3", "quantity": "50", "orders": None},
                    {"price": 800, "quantity": 7.9, "orders": 2},
                ],
                "sell": [
                    {"price": 800.6, "quantity": 20, "orders": 1},
                    {"price": 0, "quantity": 0},
                ],
            },
        }
    return {"type": "market_data", "symbol": symbol, "exchange": exchange, "mode": mode, "data": data}


# Frames sent by POST /inject {"set": "edge"}: shapes a broker adapter or a newer server
# may send, each exercising one Python behaviour (an error report, a value Python cannot
# format, a mode compared with ==, a field read under another name). The last one is the
# marker the drivers wait for.
EDGE_FRAMES = [
    {"type": "market_data", "exchange": "NSE", "symbol": "Q1", "mode": 2, "data": {"open": None, "ltp": 1, "timestamp": 11}},
    {"type": "market_data", "exchange": "NSE", "symbol": "Q2", "mode": 2.0,
     "data": {"open": True, "high": "1", "low": [1], "close": 0, "ltp": 5, "timestamp": 12}},
    {"type": "market_data", "exchange": "NSE", "symbol": "L1", "mode": 1, "data": {"ltp": None, "timestamp": 13}},
    {"type": "market_data", "exchange": "NSE", "symbol": "L2", "mode": True, "data": {"ltp": 7, "timestamp": 14}},
    {"type": "market_data", "exchange": "NSE", "symbol": "L3", "mode": 1, "data": None},
    {"type": "market_data", "exchange": "", "symbol": "L4", "mode": 1, "data": {"ltp": 1, "timestamp": 15}},
    {"type": "market_data", "exchange": "NSE", "symbol": "L5", "mode": 1, "data": {"price": 1, "timestamp": 16}},
    {"type": "market_data", "exchange": "NSE", "symbol": "L6", "mode": 1, "data": {"ltp": 3, "timestamp": 17, "data": {"ltt": "t9"}}},
    {"type": "market_data", "exchange": "NSE", "symbol": "L7", "mode": 1.0, "data": {"ltp": 1e2, "timestamp": 18, "ltt": 0}},
    {"type": "market_data", "exchange": "NSE", "symbol": "M9", "mode": 9, "data": {"ltp": 1, "timestamp": 19}},
    {"type": "market_data", "exchange": "NSE", "symbol": "D1", "mode": 3, "data": {"ltp": 5, "timestamp": 20, "depth": {"buy": "x", "sell": []}}},
    {"type": "market_data", "exchange": "NSE", "symbol": "D2", "mode": 3, "data": {"timestamp": 21, "depth": {"sell": [{"price": 1.5}]}}},
    {"type": "market_data", "exchange": "NSE", "symbol": "Q3", "mode": 2,
     "data": {"ltp": 9, "open": 1, "high": 2, "low": 3, "close": 4, "last_trade_quantity": 11, "avg_trade_price": 12.5,
              "last_quantity": 13, "timestamp": 22}},
    {"type": "order_update", "symbol": None, "order_status": "open"},
    {"type": "order_update", "symbol": 123, "order_status": True, "orderid": "X9"},
    {"type": "subscribe", "subscriptions": None},
    {"type": "subscribe", "subscriptions": [{"symbol": "S1", "exchange": "NSE", "status": "error"}, "junk"]},
    {"type": "subscribe", "status": "error", "code": "INVALID_MODE", "message": "Invalid mode: 7"},
    {"type": "unsubscribe", "failed": {"a": 1}},
    {"type": "unsubscribe", "status": "error", "failed": [{"symbol": "U1", "exchange": "BSE", "status": "error"}]},
    {"type": "auth", "status": "error", "code": 0, "message": ""},
    {"type": "auth", "status": "success", "broker": "other"},
    {"status": "error", "code": "AUTHENTICATION_ERROR", "message": "Session expired"},
    {"status": "error", "message": {"detail": "x"}},
    {"type": "pong", "status": "success", "server_timestamp": 5},
    [1, 2],
    "just a string",
    {"__raw__": "{\"type\": \"market_data\", \"exchange\": \"NSE\", \"symbol\": \"BIG\", \"mode\": 1, "
                "\"data\": {\"ltp\": 123456789012345678901234567890, \"timestamp\": 23}}"},
    {"__raw__": "{\"type\": \"market_data\", \"exchange\": \"NSE\", \"symbol\": \"NAN\", \"mode\": 1, "
                "\"data\": {\"ltp\": NaN, \"timestamp\": 25}}"},
    {"type": "market_data", "exchange": "NSE", "symbol": "SYNC2", "mode": 1, "data": {"ltp": 1, "timestamp": 24}},
]


def order_update(conn_no):
    return {
        "type": "order_update", "orderid": f"25040800098944{conn_no}", "symbol": "NHPC",
        "exchange": "NSE", "action": "BUY", "quantity": 1, "pricetype": "MARKET",
        "product": "MIS", "order_status": "complete", "filled_quantity": 1,
        "pending_quantity": 0, "average_price": 82.5, "rejection_reason": "",
        "broker": BROKER, "user_id": USER,
    }


async def send(ws, message):
    await ws.send(message if isinstance(message, str) else json.dumps(message))


async def handle(ws, conn, msg):
    n = conn["index"]
    action = msg.get("action") or msg.get("type")
    if action == "authenticate":
        if msg.get("api_key") == good_key:
            conn["authed"] = True
            await send(ws, {"type": "auth", "status": "success", "message": "Authentication successful",
                            "broker": BROKER, "user_id": USER,
                            "supported_features": {"ltp": True, "quote": True, "depth": True}})
        else:
            await send(ws, {"status": "error", "code": "AUTHENTICATION_ERROR", "message": "Invalid API key"})
        return
    if not conn["authed"]:
        await send(ws, {"status": "error", "code": "NOT_AUTHENTICATED", "message": "You must authenticate first"})
        return
    if action == "subscribe":
        mode = msg.get("mode")
        entries = []
        accepted = []
        for item in msg.get("symbols") or []:
            symbol, exchange = item.get("symbol"), item.get("exchange")
            if symbol == "SILENT":
                continue  # never answered: the replay deadline of the SDK
            if symbol == "BAD":
                entries.append({"symbol": symbol, "exchange": exchange, "status": "error",
                                "message": "Subscription failed", "broker": BROKER})
            else:
                entries.append({"symbol": symbol, "exchange": exchange, "status": "success",
                                "mode": LABELS.get(mode, "Quote"), "depth": msg.get("depth", 5), "broker": BROKER})
                accepted.append((exchange, symbol))
                conn["subs"].add((exchange, str(symbol), mode))
        status = "success" if len(accepted) == len(entries) else "partial"
        await send(ws, {"type": "subscribe", "status": status, "subscriptions": entries,
                        "message": "Subscription processing complete", "broker": BROKER})
        for exchange, symbol in accepted:
            await send(ws, tick(n, mode, exchange, symbol))
        return
    if action == "unsubscribe":
        ok, failed = [], []
        for item in msg.get("symbols") or []:
            symbol, exchange, mode = item.get("symbol"), item.get("exchange"), item.get("mode")
            key = (exchange, str(symbol), mode)
            if key in conn["subs"]:
                conn["subs"].discard(key)
                ok.append({"symbol": symbol, "exchange": exchange, "mode": LABELS.get(mode), "status": "success", "broker": BROKER})
            else:
                failed.append({"symbol": symbol, "exchange": exchange, "mode": LABELS.get(mode), "status": "error",
                               "message": "Not subscribed", "broker": BROKER})
        status = "success" if not failed else ("partial" if ok else "error")
        await send(ws, {"type": "unsubscribe", "status": status, "message": "Unsubscription processing complete",
                        "successful": ok, "failed": failed, "broker": BROKER})
        return
    if action == "subscribe_orders":
        await send(ws, {"type": "subscribe_orders", "status": "success", "message": "Subscribed to order updates"})
        await send(ws, order_update(n))
        if n == 1:
            await send(ws, "not json {")
            await send(ws, {"status": "error", "code": "RATE_LIMIT", "message": "Too many requests"})
        return
    if action == "unsubscribe_orders":
        await send(ws, {"type": "unsubscribe_orders", "status": "success", "message": "Unsubscribed from order updates"})
        await send(ws, tick(n, 1, "NSE", "SYNC"))
        return
    await send(ws, {"status": "error", "code": "INVALID_ACTION", "message": f"Invalid action: {action}"})


async def handler(ws):
    with state_lock:
        conn = {
            "index": len(connections) + 1,
            "path": ws.request.path,
            "origin": ws.request.headers.get("Origin"),
            "frames": [],
            "close": None,
            "closed": False,
            "authed": False,
            "subs": set(),
        }
        connections.append(conn)
        sockets[conn["index"]] = ws
    try:
        async for raw in ws:
            try:
                msg = json.loads(raw)
            except ValueError:
                conn["frames"].append({"__raw__": raw if isinstance(raw, str) else raw.decode("utf-8", "replace")})
                continue
            conn["frames"].append(msg)
            if isinstance(msg, dict):
                await handle(ws, conn, msg)
    except websockets.ConnectionClosed:
        pass
    finally:
        rcvd = ws.protocol.close_rcvd
        conn["close"] = None if rcvd is None else {"code": rcvd.code, "reason": rcvd.reason}
        conn["closed"] = True


async def inject(index, name):
    with state_lock:
        if index == -1:
            index = len(connections)
        ws = sockets.get(index)
    if ws is None or name != "edge":
        return {"ok": False, "error": f"no connection {index} or unknown set {name}"}
    for frame in EDGE_FRAMES:
        if isinstance(frame, dict) and "__raw__" in frame:
            await send(ws, frame["__raw__"])
        else:
            await send(ws, json.dumps(frame))
    return {"ok": True, "conn": index, "frames": len(EDGE_FRAMES)}


async def drop(index, how, code, reason):
    with state_lock:
        if index == -1:
            index = len(connections)
        ws = sockets.get(index)
    if ws is None:
        return {"ok": False, "error": f"no connection {index}"}
    if how == "abort":
        ws.transport.abort()
    else:
        await ws.close(code=code, reason=reason)
    return {"ok": True, "conn": index}


def snapshot():
    with state_lock:
        out = []
        for c in connections:
            out.append({k: c[k] for k in ("index", "path", "origin", "frames", "close", "closed")})
        return {"connections": out}


class Control(BaseHTTPRequestHandler):
    def log_message(self, fmt, *args):
        pass

    def reply(self, obj, status=200):
        body = json.dumps(obj).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def body(self):
        n = int(self.headers.get("Content-Length") or 0)
        return json.loads(self.rfile.read(n) or b"{}") if n else {}

    def do_GET(self):
        if self.path.startswith("/log"):
            self.reply(snapshot())
        else:
            self.reply({"error": "unknown"}, 404)

    def do_POST(self):
        data = self.body()
        if self.path == "/begin":
            with state_lock:
                connections.clear()
                sockets.clear()
            self.reply({"ok": True, "run": data.get("run")})
        elif self.path == "/drop":
            fut = asyncio.run_coroutine_threadsafe(
                drop(int(data.get("conn", -1)), data.get("how", "close"), int(data.get("code", 1000)), data.get("reason", "")), loop)
            self.reply(fut.result(timeout=20))
        elif self.path == "/inject":
            fut = asyncio.run_coroutine_threadsafe(inject(int(data.get("conn", -1)), data.get("set", "edge")), loop)
            self.reply(fut.result(timeout=20))
        elif self.path == "/shutdown":
            self.reply({"ok": True})
            threading.Thread(target=self.server.shutdown, daemon=True).start()
            loop.call_soon_threadsafe(stop_event.set)
        else:
            self.reply({"error": "unknown"}, 404)


stop_event = None


def closed_port():
    """A loopback port with no listener (bound and released)."""
    s = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    s.bind(("127.0.0.1", 0))
    port = s.getsockname()[1]
    s.close()
    return port


async def main_async(args):
    global loop, stop_event
    loop = asyncio.get_running_loop()
    stop_event = asyncio.Event()
    async with serve(handler, "127.0.0.1", 0, ping_interval=None) as server:
        ws_port = server.sockets[0].getsockname()[1]
        httpd = ThreadingHTTPServer(("127.0.0.1", 0), Control)
        threading.Thread(target=httpd.serve_forever, daemon=True).start()
        info = {"ws": ws_port, "control": httpd.server_address[1], "closed": closed_port()}
        with open(args.port_file, "w", encoding="utf-8") as f:
            json.dump(info, f)
        await stop_event.wait()


def main():
    global good_key
    ap = argparse.ArgumentParser()
    ap.add_argument("--key", required=True)
    ap.add_argument("--port-file", required=True)
    args = ap.parse_args()
    good_key = args.key
    asyncio.run(main_async(args))
    return 0


if __name__ == "__main__":
    sys.exit(main())
