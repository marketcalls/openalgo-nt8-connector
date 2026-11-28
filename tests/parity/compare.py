"""Compares the Python and C# parity outputs case by case.

A case is identical when both sides sent the same requests: the same number, and for
each one the same method, path, query parameters (decoded, order-insensitive) and
Content-Type, and a body with the same keys and the same JSON value types. Numbers
compare by value (a JSON number has one type: 1 and 1.0 are equal), strings exactly
("1" and "1.0" differ), and true/false are never numbers. Attributes listed by the
case must be equal, and with "compare_result": true the returned JSON must be equal
too. A C# exception fails the case (the SDK never throws), unless the case sets
"expect_exception": true, which requires both sides to raise (constructors only).

Usage: python -I tests/parity/compare.py PY.json CS.json CASES.json [CASES.json ...]
Exits 0 when every case is identical.
"""

import json
import sys
from decimal import Decimal


def load_json_text(text):
    return json.loads(text, parse_float=Decimal, parse_int=Decimal)


def normalize(value):
    """Re-read a stored JSON value with numbers as Decimal."""
    return load_json_text(json.dumps(value))


def describe(v):
    if v is None:
        return "null"
    if isinstance(v, bool):
        return "bool"
    if isinstance(v, Decimal):
        return "number"
    if isinstance(v, str):
        return "string"
    if isinstance(v, list):
        return "array"
    if isinstance(v, dict):
        return "object"
    return type(v).__name__


def diff(a, b, path="$"):
    """Return None when a and b are the same JSON, else a description of the first difference."""
    ta, tb = describe(a), describe(b)
    if ta != tb:
        return f"{path}: python {ta} {short(a)}, C# {tb} {short(b)}"
    if ta == "object":
        ka, kb = set(a.keys()), set(b.keys())
        if ka != kb:
            only_a = sorted(ka - kb)
            only_b = sorted(kb - ka)
            return f"{path}: keys differ, only python {only_a}, only C# {only_b}"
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


def short(v):
    text = json.dumps(v, default=str, ensure_ascii=False)
    return text if len(text) <= 120 else text[:117] + "..."


def body_value(req):
    body = req.get("body")
    if body is None:
        return None, None
    try:
        return load_json_text(body), None
    except ValueError:
        return None, body


def compare_requests(py, cs):
    if len(py) != len(cs):
        return [f"python sent {len(py)} requests, C# sent {len(cs)}"]
    problems = []
    for i, (p, c) in enumerate(zip(py, cs)):
        tag = f"request {i + 1}"
        if p["method"] != c["method"]:
            problems.append(f"{tag}: method python {p['method']}, C# {c['method']}")
        if p["path"] != c["path"]:
            problems.append(f"{tag}: path python {p['path']}, C# {c['path']}")
        if sorted(map(tuple, p["query"])) != sorted(map(tuple, c["query"])):
            problems.append(f"{tag}: query python {p['query']}, C# {c['query']}")
        if (p.get("content_type") or None) != (c.get("content_type") or None):
            problems.append(f"{tag}: Content-Type python {p.get('content_type')!r}, C# {c.get('content_type')!r}")
        if c.get("expect"):
            problems.append(f"{tag}: C# sent Expect: {c.get('expect')}")
        pj, praw = body_value(p)
        cj, craw = body_value(c)
        if praw is not None or craw is not None:
            if (p.get("body") or None) != (c.get("body") or None):
                problems.append(f"{tag}: raw body python {short(p.get('body'))}, C# {short(c.get('body'))}")
        else:
            d = diff(pj, cj, "body")
            if d:
                problems.append(f"{tag}: {d}")
    return problems


def main():
    if len(sys.argv) < 4:
        print(__doc__)
        return 2
    with open(sys.argv[1], encoding="utf-8") as f:
        py_out = json.load(f)["cases"]
    with open(sys.argv[2], encoding="utf-8") as f:
        cs_out = json.load(f)["cases"]
    total = 0
    failed = 0
    per_module = {}
    for path in sys.argv[3:]:
        with open(path, encoding="utf-8") as f:
            doc = json.load(f)
        module = doc.get("module", path)
        stats = per_module.setdefault(module, [0, 0])
        for case in doc["cases"]:
            cid = case["id"]
            variants = [k for k in cs_out if k == cid or k.startswith(cid + "#")]
            if case.get("cs_only"):
                continue
            if cid not in py_out:
                print(f"FAIL {cid}: no python result")
                failed += 1
                stats[1] += 1
                total += 1
                stats[0] += 1
                continue
            if not variants:
                print(f"FAIL {cid}: no C# result")
                failed += 1
                stats[1] += 1
                total += 1
                stats[0] += 1
                continue
            p = py_out[cid]
            for vid in variants:
                total += 1
                stats[0] += 1
                c = cs_out[vid]
                problems = []
                if c.get("harness_error"):
                    problems.append("harness: " + c["harness_error"])
                if case.get("expect_exception"):
                    # both sides must refuse the call (e.g. a constructor without a token)
                    if not p.get("exception"):
                        problems.append("expect_exception is set but python did not raise")
                    if not c.get("exception"):
                        problems.append("expect_exception is set but C# did not throw")
                elif c.get("exception"):
                    problems.append("C# threw " + c["exception"])
                problems += compare_requests(p.get("requests", []), c.get("requests", []))
                if "attrs" in case:
                    d = diff(normalize(p.get("attrs")), normalize(c.get("attrs")), "attrs")
                    if d:
                        problems.append(d)
                if case.get("compare_result"):
                    if "exception" in p:
                        problems.append("compare_result is set but python raised " + p["exception"])
                    else:
                        d = diff(normalize(p.get("result")), normalize(c.get("result")), "result")
                        if d:
                            problems.append(d)
                if problems:
                    failed += 1
                    stats[1] += 1
                    print(f"FAIL {vid}")
                    for pr in problems:
                        print("     " + pr)
    for module, (n, bad) in per_module.items():
        print(f"{module}: {n} cases, {n - bad} identical, {bad} different")
    print(f"Parity: {total} cases, {total - failed} identical, {failed} different")
    return 0 if failed == 0 and total > 0 else 1


if __name__ == "__main__":
    sys.exit(main())
