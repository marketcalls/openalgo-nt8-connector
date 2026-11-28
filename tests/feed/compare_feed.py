"""Compares the Python and C# outputs of the feed scenario (tests/feed/py_driver.py and
tests/feed/FeedDriver.cs).

Compared:
- steps: the value every call returned, strictly: the same keys, the same JSON value
  types, numbers by value AND kind (Python int vs float: 800 and 800.0 differ, 100.0
  and 1e2 do not), strings exactly.
- events: every data callback and hook, in the order they arrived, strictly, except
  the code, reason and error of a disconnect hook for a drop (the texts differ by
  platform). The scenario's first drop is a close frame with code 1012, as the
  OpenAlgo server sends when the broker session changes. websocket-client 1.9.0
  (Python 2.4.1) hands that frame to on_error and None to on_close, so Python reports
  code None and the frame's repr as reason and error. The Windows WebSocket stack of
  .NET Framework refuses close codes 1012 to 1014 as invalid frames, so the C# SDK
  reports a transport error: code None, the error text as reason. Both reconnect
  the same way. A connection lost without a close frame: both report code None and
  an error text. (Close codes Windows accepts, 1001 for one, are reported with code
  and reason by the C# SDK; tests/feed/FeedDriver.cs checks that.)
- server: per connection the path, the Origin header, every frame received (parsed,
  strictly) and the close frame the client sent. Known difference: after the 1012
  close the Python client answers with a close frame (1000), the C# client cannot
  (Windows aborts the socket), so the server records no close frame from it.
- logs: the verbose lines of both runs as multisets (order across threads is not
  deterministic), after dropping the lines that carry platform error texts
  ("WebSocket error: ...", "Error connecting to WebSocket: ...") and the C# Core lines
  ([SDK], [GUARD], [HTTP], [QUEUE]). The C# prefix "OpenAlgo " is removed.
- checks: the C#-only checks must all pass; both runs must report no problems.

Usage: python -I tests/feed/compare_feed.py PY.json CS.json
Exits 0 when everything matches.
"""

import json
import sys
from collections import Counter
from decimal import Decimal


class Num:
    """A JSON number with its kind (int or float) and exact value."""

    __slots__ = ("kind", "value", "text")

    def __init__(self, kind, text):
        self.kind = kind
        self.text = text
        try:
            self.value = Decimal(text)
        except Exception:
            self.value = None

    def __eq__(self, other):
        if not isinstance(other, Num) or self.kind != other.kind:
            return False
        if self.value is None or other.value is None or self.value.is_nan() or other.value.is_nan():
            return self.text.lower().lstrip("+") == other.text.lower().lstrip("+")
        return self.value == other.value

    def __repr__(self):
        return f"{self.kind}:{self.text}"


def load(path):
    with open(path, encoding="utf-8") as f:
        return json.load(
            f,
            parse_int=lambda s: Num("int", s),
            parse_float=lambda s: Num("float", s),
            parse_constant=lambda s: Num("float", s),
        )


def describe(v):
    if v is None:
        return "null"
    if isinstance(v, bool):
        return "bool"
    if isinstance(v, Num):
        return "number(" + v.kind + ")"
    if isinstance(v, str):
        return "string"
    if isinstance(v, list):
        return "array"
    if isinstance(v, dict):
        return "object"
    return type(v).__name__


def short(v):
    text = json.dumps(v, default=repr, ensure_ascii=False)
    return text if len(text) <= 160 else text[:157] + "..."


def diff(a, b, path="$"):
    ta, tb = describe(a), describe(b)
    if ta != tb:
        return f"{path}: python {ta} {short(a)}, C# {tb} {short(b)}"
    if ta == "object":
        if set(a) != set(b):
            return f"{path}: keys differ, only python {sorted(set(a) - set(b))}, only C# {sorted(set(b) - set(a))}"
        for k in a:
            d = diff(a[k], b[k], f"{path}.{k}")
            if d:
                return d
        return None
    if ta == "array":
        if len(a) != len(b):
            return f"{path}: python {len(a)} items, C# {len(b)} items"
        for i, (x, y) in enumerate(zip(a, b)):
            d = diff(x, y, f"{path}[{i}]")
            if d:
                return d
        return None
    if a != b:
        return f"{path}: python {short(a)}, C# {short(b)}"
    return None


def compare_disconnect(i, p, c, close_frame):
    """The disconnect payloads: strict, except the code, reason and error of a drop (see the module doc)."""
    pp, cp = p["payload"], c["payload"]
    if pp.get("requested") is True or cp.get("requested") is True:
        d = diff(pp, cp, f"events[{i}].payload")
        return ([d] if d else []), None
    rest_p = {k: v for k, v in pp.items() if k not in ("code", "reason", "error")}
    rest_c = {k: v for k, v in cp.items() if k not in ("code", "reason", "error")}
    problems = []
    d = diff(rest_p, rest_c, f"events[{i}].payload")
    if d:
        problems.append(d)
    if close_frame:
        # the server closed with code 1012: see the module doc
        python_quirk = pp.get("code") is None and str(pp.get("reason", "")).startswith("fin=1 opcode=8")
        if not python_quirk:
            problems.append(f"events[{i}]: python close frame reported as {short(pp)}")
        error = cp.get("error")
        if not (cp.get("code") is None and isinstance(error, str) and "1012 to 1014" in error and cp.get("reason") == error):
            problems.append(f"events[{i}]: C# close 1012 reported as {short(cp)}")
        return problems, "known"
    # the connection was lost without a close frame
    for side, x in (("python", pp), ("C#", cp)):
        if x.get("code") is not None or not isinstance(x.get("error"), str) or not x.get("error") or x.get("reason") != x.get("error"):
            problems.append(f"events[{i}]: {side} lost connection reported as {short(x)}")
    return problems, None


def normalise_logs(lines, csharp):
    out = []
    for line in lines:
        if csharp and line.startswith("OpenAlgo ["):
            line = line[len("OpenAlgo "):]
        if csharp and line.startswith(("[SDK]", "[GUARD]", "[HTTP]", "[QUEUE]")):
            continue
        if line.startswith(("[ERROR]  WebSocket error:", "[ERROR]  Error connecting to WebSocket:")):
            continue
        out.append(line)
    return out


def main():
    if len(sys.argv) != 3:
        print(__doc__)
        return 2
    py = load(sys.argv[1])
    cs = load(sys.argv[2])
    failures = []
    notes = []

    for side, out in (("python", py), ("C#", cs)):
        for p in out.get("problems", []):
            failures.append(f"{side} run: {p}")

    # steps
    ps, css = py["steps"], cs["steps"]
    if list(ps) != list(css):
        failures.append(f"steps differ: only python {sorted(set(ps) - set(css))}, only C# {sorted(set(css) - set(ps))}")
    same_steps = 0
    for name in ps:
        if name in css:
            d = diff(ps[name], css[name], name)
            if d:
                failures.append("step " + d)
            else:
                same_steps += 1

    # events
    pe, ce = py["events"], cs["events"]
    same_events = 0
    if len(pe) != len(ce):
        failures.append(f"events: python {len(pe)}, C# {len(ce)}")
    for i, (p, c) in enumerate(zip(pe, ce)):
        if (p.get("client"), p.get("event")) != (c.get("client"), c.get("event")):
            failures.append(f"events[{i}]: python {p.get('client')}/{p.get('event')}, C# {c.get('client')}/{c.get('event')}")
            break
        if p.get("event") == "disconnect":
            close_frame = p.get("client") == "A" and isinstance(p["payload"].get("seq"), Num) and p["payload"]["seq"].text == "1"
            problems, note = compare_disconnect(i, p, c, close_frame)
            failures.extend(problems)
            if note == "known" and not problems:
                notes.append(f"events[{i}]: close 1012: Python 2.4.1 reports code None and reason {short(p['payload'].get('reason'))} "
                             f"(websocket-client 1.9.0); C# reports code None and reason {short(c['payload'].get('reason'))} (Windows refuses 1012)")
            if not problems:
                same_events += 1
            continue
        d = diff(p, c, f"events[{i}]")
        if d:
            failures.append(d)
        else:
            same_events += 1

    # server frames
    pc, cc = py["server"]["connections"], cs["server"]["connections"]
    same_conns = 0
    frames = 0
    if len(pc) != len(cc):
        failures.append(f"server: python opened {len(pc)} connections, C# {len(cc)}")
    for i, (p, c) in enumerate(zip(pc, cc)):
        bad = False
        for key in ("path", "origin", "close", "closed"):
            if key == "close" and i == 0:
                # after the 1012 close: Python answers 1000, the C# client cannot (see the module doc)
                if p.get("close") is None or p["close"].get("reason") != "" or c.get("close") is not None:
                    failures.append(f"connection 1.close: python {short(p.get('close'))}, C# {short(c.get('close'))}")
                    bad = True
                else:
                    notes.append("connection 1.close: Python answered the 1012 close with 1000, the C# client could not (Windows aborts the socket)")
                continue
            d = diff(p.get(key), c.get(key), f"connection {i + 1}.{key}")
            if d:
                failures.append(d)
                bad = True
        d = diff(p.get("frames"), c.get("frames"), f"connection {i + 1}.frames")
        if d:
            failures.append(d)
            bad = True
        frames += len(p.get("frames") or [])
        if not bad:
            same_conns += 1

    # logs
    pl = Counter(normalise_logs(py["logs"], False))
    cl = Counter(normalise_logs(cs["logs"], True))
    only_py = pl - cl
    only_cs = cl - pl
    for line, n in sorted(only_py.items()):
        failures.append(f"log line only in python (x{n}): {line}")
    for line, n in sorted(only_cs.items()):
        failures.append(f"log line only in C# (x{n}): {line}")

    # C#-only checks
    passed = 0
    for ch in cs.get("checks", []):
        if ch.get("ok") is True:
            passed += 1
        else:
            failures.append(f"C# check failed: {ch.get('name')} ({ch.get('detail')})")

    for n in notes:
        print("NOTE " + n)
    for f in failures:
        print("FAIL " + f)
    print(f"steps: {len(ps)} python, {same_steps} identical")
    print(f"events: {len(pe)} python, {len(ce)} C#, {same_events} identical")
    print(f"server: {len(pc)} connections, {same_conns} identical ({frames} frames)")
    print(f"logs: {sum(pl.values())} python lines, {sum(cl.values())} C# lines compared, "
          f"{sum(only_py.values())} only python, {sum(only_cs.values())} only C#")
    print(f"C# checks: {len(cs.get('checks', []))}, {passed} passed")
    print(f"Feed test: {len(failures)} differences")
    return 0 if not failures else 1


if __name__ == "__main__":
    sys.exit(main())
