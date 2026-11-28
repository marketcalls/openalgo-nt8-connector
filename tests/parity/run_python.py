"""Runs the parity cases through the published OpenAlgo Python SDK (openalgo 2.4.1).

For every case: reset the mock, set its reply, build openalgo.api(api_key, host=<mock>,
**init) (or openalgo.<py_class>(**init) when the case names another class), read the
listed attributes, call the method with the case kwargs, and store
the requests the mock recorded, the return value (or the exception) and the
attributes. The C# harness (tests/parity/harness) runs the same cases; compare.py
compares the two outputs.

Usage: python -I tests/parity/run_python.py --mock http://127.0.0.1:PORT --key KEY
           --out OUT.json CASES.json [CASES.json ...]
Run it with -I so a development checkout of openalgo can never shadow the published
package.
"""

import argparse
import json
import math
import sys
import urllib.request

import openalgo

EXPECTED_VERSION = "2.4.1"

_opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))


def control(mock, path, payload=None):
    data = None if payload is None else json.dumps(payload).encode("utf-8")
    req = urllib.request.Request(mock + path, data=data, method="POST" if data is not None or path != "/__mock/log" else "GET")
    if data is not None:
        req.add_header("Content-Type", "application/json")
    with _opener.open(req, timeout=30) as resp:
        return json.loads(resp.read().decode("utf-8"))


def substitute(value, key, mock):
    if isinstance(value, str):
        return value.replace("$APIKEY", key).replace("$HOST", mock)
    if isinstance(value, list):
        return [substitute(v, key, mock) for v in value]
    if isinstance(value, dict):
        return {k: substitute(v, key, mock) for k, v in value.items()}
    return value


def plain(value):
    """Return value in a JSON-ready form (DataFrames are summarised)."""
    try:
        import pandas as pd
        if isinstance(value, pd.DataFrame):
            return {"__dataframe__": {"shape": list(value.shape), "columns": [str(c) for c in value.columns]}}
    except ImportError:
        pass
    try:
        import numpy as np
        if isinstance(value, np.generic):
            return value.item()
    except ImportError:
        pass
    if isinstance(value, float) and (math.isnan(value) or math.isinf(value)):
        return {"__float__": repr(value)}
    if isinstance(value, dict):
        return {str(k): plain(v) for k, v in value.items()}
    if isinstance(value, (list, tuple)):
        return [plain(v) for v in value]
    if value is None or isinstance(value, (str, int, float, bool)):
        return value
    return {"__repr__": repr(value)}


def run_case(case, mock, key):
    out = {}
    control(mock, "/__mock/reset", {})
    if "reply" in case:
        control(mock, "/__mock/reply", case["reply"])
    py_class = case.get("py_class")
    if py_class:
        # another SDK class (e.g. Strategy): built from the case init only
        kwargs = substitute(case.get("py_init", case.get("init", {})), key, mock)
        try:
            client = getattr(openalgo, py_class)(**kwargs)
        except Exception as e:
            out["exception"] = f"{type(e).__name__}: {e}"
            out["requests"] = control(mock, "/__mock/log")["requests"]
            return out
    else:
        init = substitute(case.get("py_init", case.get("init", {})), key, mock)
        kwargs = dict(api_key=key, host=mock)
        kwargs.update(init)
        client = openalgo.api(**kwargs)
    try:
        if "attrs" in case:
            attrs = {}
            for name in case["attrs"]:
                attrs[name] = plain(getattr(client, name, None))
            out["attrs"] = attrs
        method = case.get("py_method", case.get("method"))
        if method:
            call_kwargs = substitute(case.get("py_kwargs", case.get("kwargs", {})), key, mock)
            try:
                result = getattr(client, method)(**call_kwargs)
                out["result"] = plain(result)
            except Exception as e:  # recorded, the C# side returns an error object instead
                out["exception"] = f"{type(e).__name__}: {e}"
        out["requests"] = control(mock, "/__mock/log")["requests"]
    finally:
        client.close()
    return out


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--mock", required=True)
    ap.add_argument("--key", required=True)
    ap.add_argument("--out", required=True)
    ap.add_argument("cases", nargs="+")
    args = ap.parse_args()
    if openalgo.__version__ != EXPECTED_VERSION:
        print(f"openalgo {openalgo.__version__} is imported from {openalgo.__file__}; parity needs {EXPECTED_VERSION}")
        return 2
    mock = args.mock.rstrip("/")
    results = {}
    count = 0
    for path in args.cases:
        with open(path, encoding="utf-8") as f:
            doc = json.load(f)
        for case in doc["cases"]:
            if case.get("cs_only"):
                continue
            cid = case["id"]
            if cid in results:
                print(f"duplicate case id {cid} in {path}")
                return 2
            results[cid] = run_case(case, mock, args.key)
            count += 1
    with open(args.out, "w", encoding="utf-8") as f:
        json.dump({"runner": "python", "openalgo": openalgo.__version__, "cases": results}, f, ensure_ascii=False, indent=1)
    print(f"python: {count} cases run with openalgo {openalgo.__version__}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
