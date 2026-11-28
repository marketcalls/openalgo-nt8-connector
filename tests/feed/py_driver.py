"""Runs the feed scenario through the published OpenAlgo Python SDK (openalgo 2.4.1).

The C# driver (tests/feed/FeedDriver.cs) runs the same scenario step by step through
the C# SDK; tests/feed/compare_feed.py compares the two outputs: the results of every
call, every data callback and hook in the order they arrived, every frame the mock
server received, and the verbose log lines.

Scenario (client A, verbose 2, auto_reconnect on, backoff shortened to 0.3 s):
  subscribe before connecting, connect (the request is replayed), subscribe LTP
  (with an invalid entry, an exchange_token entry and a symbol the server refuses),
  quote, depth and the order stream, receive ticks, a callback that raises, a frame
  that is not JSON and a server error; snapshots of every cache; the server closes
  the connection (1012); reconnect and replay; unsubscribe each mode (one symbol the
  server reports as not subscribed); the connection is lost without a close frame;
  reconnect and replay; disconnect; subscribe while stopped; connect again; the
  edge frames of the mock (malformed and unusual frames); disconnect. Client B uses a wrong API key, client C a port with no listener.

Usage: python -I tests/feed/py_driver.py --ws ws://127.0.0.1:P --control http://127.0.0.1:C
           --closed-port Q --key KEY --out OUT.json
"""

import argparse
import json
import sys
import threading
import time
import urllib.request

import openalgo

EXPECTED_VERSION = "2.4.1"
_opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))


class LineCapture:
    """sys.stdout replacement: collects whole lines, per thread, so concurrent prints never merge."""

    def __init__(self):
        self.lines = []
        self._lock = threading.Lock()
        self._partial = threading.local()

    def write(self, text):
        buf = getattr(self._partial, "buf", "") + text
        parts = buf.split("\n")
        self._partial.buf = parts[-1]
        if len(parts) > 1:
            with self._lock:
                self.lines.extend(parts[:-1])
        return len(text)

    def flush(self):
        pass


def control(base, path, payload=None):
    data = None if payload is None else json.dumps(payload).encode("utf-8")
    req = urllib.request.Request(base + path, data=data, method="POST" if data is not None else "GET")
    if data is not None:
        req.add_header("Content-Type", "application/json")
    with _opener.open(req, timeout=30) as resp:
        return json.loads(resp.read().decode("utf-8"))


class Recorder:
    def __init__(self):
        self.lock = threading.Lock()
        self.events = []
        self.steps = {}

    def event(self, client, name, **fields):
        item = {"client": client, "event": name}
        item.update(fields)
        with self.lock:
            self.events.append(json.loads(json.dumps(item)))

    def count(self, client=None):
        with self.lock:
            return sum(1 for e in self.events if client is None or e["client"] == client)

    def step(self, name, value):
        self.steps[name] = json.loads(json.dumps(value))

    def wait_symbol(self, client, symbol, timeout=15.0):
        deadline = time.time() + timeout
        while time.time() < deadline:
            with self.lock:
                for e in self.events:
                    p = e.get("payload")
                    if e["client"] == client and isinstance(p, dict) and p.get("symbol") == symbol:
                        return True
            time.sleep(0.02)
        return False

    def wait(self, client, n, timeout=15.0):
        deadline = time.time() + timeout
        while time.time() < deadline:
            if self.count(client) >= n:
                return True
            time.sleep(0.02)
        return False


def error_text(error):
    return None if error is None else str(error)


def hooks(client, name, rec):
    client.on_connect(lambda p: rec.event(name, "connect", payload=p))
    client.on_disconnect(lambda p: rec.event(name, "disconnect", payload=dict(p, error=error_text(p.get("error")))))
    client.on_reconnect(lambda p: rec.event(name, "reconnect", payload=p))

    def on_error(error, context):
        kind = context.get("kind")
        text = str(error) if kind in ("server", "authentication", "callback") else None
        rec.event(name, "error", kind=kind, error=text, context=context)

    client.on_error(on_error)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--ws", required=True)
    ap.add_argument("--control", required=True)
    ap.add_argument("--closed-port", required=True)
    ap.add_argument("--key", required=True)
    ap.add_argument("--out", required=True)
    args = ap.parse_args()
    if openalgo.__version__ != EXPECTED_VERSION:
        print(f"openalgo {openalgo.__version__} is imported from {openalgo.__file__}; the feed test needs {EXPECTED_VERSION}")
        return 2

    real_stdout = sys.stdout
    capture = LineCapture()
    sys.stdout = capture
    rec = Recorder()
    problems = []
    control(args.control, "/begin", {"run": "python"})

    def expect(client, n, what):
        if not rec.wait(client, n):
            problems.append(f"timed out waiting for {what}: {rec.count(client)} of {n} events")
        time.sleep(0.3)

    def cb(kind, raise_for=None):
        def f(p):
            rec.event("A", kind, payload=p)
            if raise_for is not None and p.get("symbol") == raise_for:
                raise ValueError("boom " + raise_for)
        return f

    cb_ltp = cb("ltp", "INFY")
    cb_quote = cb("quote")
    cb_depth = cb("depth")
    cb_order = cb("order")

    try:
        a = openalgo.api(api_key=args.key, host="http://127.0.0.1:9", ws_url=args.ws, verbose=2, auto_reconnect=True)
        a._timing = a._timing._replace(backoff=(0.3,), replay_ack=1.5)
        hooks(a, "A", rec)

        rec.step("A.pre.subscribe_ltp", a.subscribe_ltp([{"exchange": "NSE", "symbol": "PRE"}], on_data_received=cb_ltp))
        rec.step("A.pre.subscriptions", a.get_subscriptions())
        rec.step("A.connect", a.connect())
        rec.step("A.subscribe_ltp", a.subscribe_ltp([
            {"exchange": "NSE", "symbol": "RELIANCE"},
            {"exchange": "NSE", "symbol": "INFY"},
            {"exchange": "NSE"},
            {"exchange": "NSE", "exchange_token": "2885"},
            {"exchange": "NSE", "symbol": "BAD"},
        ], cb_ltp))
        rec.step("A.subscribe_quote", a.subscribe_quote([{"exchange": "NSE", "symbol": "TCS"}], cb_quote))
        rec.step("A.subscribe_depth", a.subscribe_depth([{"exchange": "NSE", "symbol": "SBIN"}], cb_depth))
        rec.step("A.subscribe_orders", a.subscribe_orders(cb_order))
        rec.step("A.subscribe_ltp.again", a.subscribe_ltp([{"exchange": "NSE", "symbol": "RELIANCE"}]))
        expect("A", 13, "the ticks of the first connection")

        rec.step("A.get_ltp", a.get_ltp())
        rec.step("A.get_ltp.NSE", a.get_ltp(exchange="NSE"))
        rec.step("A.get_ltp.NSE.INFY", a.get_ltp(exchange="NSE", symbol="INFY"))
        rec.step("A.get_ltp.BSE", a.get_ltp(exchange="BSE"))
        rec.step("A.get_ltp.symbol.PRE", a.get_ltp(symbol="PRE"))
        rec.step("A.get_quotes", a.get_quotes())
        rec.step("A.get_quotes.NSE.TCS", a.get_quotes(exchange="NSE", symbol="TCS"))
        rec.step("A.get_quotes.NSE.XYZ", a.get_quotes(exchange="NSE", symbol="XYZ"))
        rec.step("A.get_depth", a.get_depth())
        rec.step("A.get_depth.NSE", a.get_depth(exchange="NSE"))
        rec.step("A.get_orders", a.get_orders())
        rec.step("A.get_subscriptions", a.get_subscriptions())
        rec.step("A.connected", a.connected)
        rec.step("A.authenticated", a.authenticated)

        rec.step("drop1", control(args.control, "/drop", {"conn": 1, "how": "close", "code": 1012, "reason": "Broker credentials changed"}))
        expect("A", 25, "the reconnect after the close frame")
        rec.step("A.after_close.subscriptions", a.get_subscriptions())
        rec.step("A.after_close.get_ltp", a.get_ltp())
        rec.step("A.after_close.connected", a.connected)

        rec.step("A.unsubscribe_ltp", a.unsubscribe_ltp([{"exchange": "NSE", "symbol": "INFY"}, {"exchange": "NSE", "symbol": "NOTSUB"}]))
        rec.step("A.unsubscribe_quote", a.unsubscribe_quote([{"exchange": "NSE", "symbol": "TCS"}]))
        rec.step("A.unsubscribe_depth", a.unsubscribe_depth([{"exchange": "NSE", "symbol": "SBIN"}, {"symbol": "X"}]))
        rec.step("A.unsubscribe_orders", a.unsubscribe_orders())
        expect("A", 27, "the unsubscribe replies")
        rec.step("A.after_unsubscribe.subscriptions", a.get_subscriptions())
        rec.step("A.after_unsubscribe.get_ltp", a.get_ltp())
        rec.step("A.after_unsubscribe.get_quotes", a.get_quotes())
        rec.step("A.after_unsubscribe.get_depth", a.get_depth())

        rec.step("drop2", control(args.control, "/drop", {"conn": -1, "how": "abort"}))
        expect("A", 34, "the reconnect after the lost connection")
        rec.step("A.after_abort.subscriptions", a.get_subscriptions())

        rec.step("A.disconnect", a.disconnect())
        expect("A", 35, "the disconnect hook")
        rec.step("A.after_disconnect.connected", a.connected)
        rec.step("A.after_disconnect.subscriptions", a.get_subscriptions())
        rec.step("A.stopped.subscribe_ltp", a.subscribe_ltp([{"exchange": "NSE", "symbol": "AFTER"}], cb_ltp))
        rec.step("A.stopped.subscriptions", a.get_subscriptions())
        rec.step("A.connect.again", a.connect())
        expect("A", 37, "the second session")
        rec.step("inject", control(args.control, "/inject", {"conn": -1, "set": "edge"}))
        if not rec.wait_symbol("A", "SYNC2"):
            problems.append("timed out waiting for the edge frames")
        time.sleep(0.3)
        rec.step("A.final.get_ltp", a.get_ltp())
        rec.step("A.final.get_quotes", a.get_quotes())
        rec.step("A.final.get_orders", a.get_orders())
        before = rec.count("A")
        rec.step("A.disconnect.again", a.disconnect())
        expect("A", before + 1, "the second disconnect hook")
        rec.step("A.final.state", {"connected": a.connected, "authenticated": a.authenticated})

        b = openalgo.api(api_key="wrong-key-for-the-feed-test", host="http://127.0.0.1:9", ws_url=args.ws, verbose=2, auto_reconnect=False)
        b._timing = b._timing._replace(authenticate=1.0)
        hooks(b, "B", rec)
        rec.step("B.connect", b.connect())
        rec.step("B.state", {"connected": b.connected, "authenticated": b.authenticated})
        rec.step("B.disconnect", b.disconnect())
        expect("B", 1, "the authentication error")

        closed_url = f"ws://127.0.0.1:{args.closed_port}"
        c = openalgo.api(api_key=args.key, host="http://127.0.0.1:9", ws_url=closed_url, verbose=2, auto_reconnect=False)
        rec.step("C.subscribe_ltp", c.subscribe_ltp([{"exchange": "NSE", "symbol": "X"}]))
        rec.step("C.connect", c.connect())
        rec.step("C.subscriptions", c.get_subscriptions())
        rec.step("C.disconnect", c.disconnect())

        time.sleep(0.5)
        server = control(args.control, "/log")
    finally:
        sys.stdout = real_stdout

    for name, value in list(rec.steps.items()):
        if (name.startswith("drop") or name == "inject") and not value.get("ok"):
            problems.append(f"{name} failed: {value}")
    out = {
        "runner": "python",
        "openalgo": openalgo.__version__,
        "steps": rec.steps,
        "events": rec.events,
        "server": server,
        "logs": capture.lines,
        "problems": problems,
        "checks": [],
    }
    with open(args.out, "w", encoding="utf-8") as f:
        json.dump(out, f, ensure_ascii=False, indent=1)
    print(f"python feed scenario: {len(rec.steps)} steps, {len(rec.events)} events, "
          f"{len(server['connections'])} connections, {len(capture.lines)} log lines, {len(problems)} problems")
    for p in problems:
        print("  " + p)
    return 0


if __name__ == "__main__":
    sys.exit(main())
