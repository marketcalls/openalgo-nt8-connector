"""Writes the expected side of the strategy-endpoints checks in the parity output format.

The GET routes of Endpoints.cs have no Python SDK method (the Python SDK 2.4.1 has no
generic GET helper either), and a few OAStrategy results are returned by the C# SDK where
Python raises. For those, each case in tests/strategy-endpoints/expected.json carries an
"expect" object: the requests the C# SDK must send ("method", "path", "query" pairs,
"content_type", "body" as a JSON value or null) and, with "compare_result", the result it
must return. This script turns them into the same shape tests/parity/run_python.py
writes, so tests/parity/compare.py compares the C# harness output with them unchanged.

Usage: python -I tests/strategy-endpoints/expected_runner.py --mock http://127.0.0.1:PORT
           --key KEY --out OUT.json CASES.json [CASES.json ...]
Nothing is sent anywhere: the mock URL only fills in $HOST.
"""

import argparse
import json
import sys


def substitute(value, key, mock):
    if isinstance(value, str):
        return value.replace("$APIKEY", key).replace("$HOST", mock)
    if isinstance(value, list):
        return [substitute(v, key, mock) for v in value]
    if isinstance(value, dict):
        return {k: substitute(v, key, mock) for k, v in value.items()}
    return value


def expected_request(req, key, mock):
    body = req.get("body")
    if body is not None:
        body = json.dumps(substitute(body, key, mock), ensure_ascii=False, allow_nan=False)
    return {
        "method": req["method"],
        "path": req["path"],
        "query": [list(p) for p in substitute(req.get("query", []), key, mock)],
        "content_type": req.get("content_type"),
        "expect": None,
        "body": body,
    }


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--mock", required=True)
    ap.add_argument("--key", required=True)
    ap.add_argument("--out", required=True)
    ap.add_argument("cases", nargs="+")
    args = ap.parse_args()
    mock = args.mock.rstrip("/")
    results = {}
    for path in args.cases:
        with open(path, encoding="utf-8") as f:
            doc = json.load(f)
        for case in doc["cases"]:
            cid = case["id"]
            if cid in results:
                print(f"duplicate case id {cid} in {path}")
                return 2
            exp = case.get("expect")
            if exp is None:
                print(f"case {cid} has no expect object")
                return 2
            out = {"requests": [expected_request(r, args.key, mock) for r in exp.get("requests", [])]}
            if "result" in exp:
                out["result"] = substitute(exp["result"], args.key, mock)
            elif case.get("compare_result"):
                print(f"case {cid} sets compare_result but expect has no result")
                return 2
            results[cid] = out
    with open(args.out, "w", encoding="utf-8") as f:
        json.dump({"runner": "expected", "cases": results}, f, ensure_ascii=False, indent=1)
    print(f"expected: {len(results)} cases written")
    return 0


if __name__ == "__main__":
    sys.exit(main())
