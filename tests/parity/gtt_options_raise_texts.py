"""Checks the error text of the cases where Python raises while it builds a request.

The parity comparison (compare.py) can only check that neither side sent a request when
Python raises (KeyError, TypeError, ValueError, OverflowError), because Python returns no
value then. The C# SDK never throws: it returns {"status": "error", "message":
"An unexpected error occurred: <text>", "error_type": "unknown_error"} instead. This
script checks that <text> is Python's exception text, for the gtt and options cases.

Usage (after tools/parity.ps1 -Modules Gtt,Options -RunName gtt-options):
    python -I tests/parity/gtt_options_raise_texts.py tests/out/gtt-options
Exits 0 when every such case carries Python's text.
"""

import json
import os
import sys

# #native variants whose input the harness cannot carry in plain .NET values: an integer
# beyond the long range becomes a double (here infinity), so Python's int-only error
# ("int too large to convert to float") cannot arise. The OAJson run checks the text.
NATIVE_LOSSY = {"optionsmultiorder-raise-price-huge-int#native"}


def main():
    if len(sys.argv) != 2:
        print(__doc__)
        return 2
    out = sys.argv[1]
    with open(os.path.join(out, "python.json"), encoding="utf-8") as f:
        py = json.load(f)["cases"]
    with open(os.path.join(out, "csharp.json"), encoding="utf-8") as f:
        cs = json.load(f)["cases"]
    checked = 0
    failed = 0
    for cid, p in sorted(py.items()):
        if not (cid.startswith("gtt-") or cid.startswith("option")):
            continue
        exc = p.get("exception")
        if not exc:
            continue
        text = exc.split(": ", 1)[1] if ": " in exc else exc
        expected = "An unexpected error occurred: " + text
        for vid in (cid, cid + "#native"):
            c = cs.get(vid)
            if c is None or vid in NATIVE_LOSSY:
                continue
            checked += 1
            r = c.get("result") or {}
            ok = (r.get("status") == "error" and r.get("error_type") == "unknown_error"
                  and r.get("message") == expected and not c.get("requests"))
            if not ok:
                failed += 1
                print("FAIL " + vid)
                print("     python: " + ascii(expected))
                print("     C#:     " + ascii(r.get("message")) + " (" + str(r.get("error_type")) + ")")
    print("Raise texts: %d checked, %d identical, %d different" % (checked, checked - failed, failed))
    return 0 if failed == 0 and checked > 0 else 1


if __name__ == "__main__":
    sys.exit(main())
