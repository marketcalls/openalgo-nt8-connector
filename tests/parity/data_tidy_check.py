"""Checks the row order the C# history() returns against pandas (data module).

Python openalgo 2.4.1 history() returns a DataFrame, so the parity comparison can only
compare the requests of a successful call. The C# SDK returns the API JSON with the
rows tidied as Python tidies the DataFrame: sorted by timestamp (NaT last), rows with a
duplicate timestamp dropped (the first kept). For every case of data.json marked
"tidy_check": true, this script runs the reply's rows through the exact pandas steps of
data.py history(), with a hidden row number, and requires the C# result (from the
harness output) to hold the same rows in the same order, with "status" and every other
member of the reply kept.

Usage: python -I tests/parity/data_tidy_check.py CSHARP.json tests/parity/cases/data.json
Run tools/parity.ps1 -Modules Data,Utilities first (it writes CSHARP.json under
tests/out/<RunName>/). Exits 0 when every checked case matches.
"""

import json
import sys
from decimal import Decimal

import pandas as pd


def normalize(value):
    return json.loads(json.dumps(value), parse_float=Decimal, parse_int=Decimal)


def expected_rows(data, interval):
    # the steps of openalgo 2.4.1 data.py history(), plus a row number to follow the rows
    df = pd.DataFrame(data)
    df["__row"] = range(len(df))
    df["timestamp"] = pd.to_datetime(df["timestamp"], unit="s")
    if interval not in ["D", "W", "M"]:
        df["timestamp"] = df["timestamp"].dt.tz_localize("UTC").dt.tz_convert("Asia/Kolkata")
    df.set_index("timestamp", inplace=True)
    df = df.sort_index()
    df = df[~df.index.duplicated(keep="first")]
    return [data[int(i)] for i in df["__row"]]


def main():
    if len(sys.argv) != 3:
        print(__doc__)
        return 2
    with open(sys.argv[1], encoding="utf-8") as f:
        cs = json.load(f)["cases"]
    with open(sys.argv[2], encoding="utf-8") as f:
        cases = json.load(f)["cases"]
    checked = 0
    failed = 0
    for case in cases:
        if not case.get("tidy_check"):
            continue
        checked += 1
        cid = case["id"]
        reply = case["reply"]["json"]
        want_rows = expected_rows(reply["data"], case["kwargs"]["interval"])
        want = dict(reply)
        want["data"] = want_rows
        got = cs.get(cid, {}).get("result")
        if normalize(got) != normalize(want):
            failed += 1
            print(f"FAIL {cid}")
            print("     pandas order: " + json.dumps(want_rows))
            print("     C# result:    " + json.dumps(got))
    print(f"History tidy: {checked} cases, {checked - failed} identical, {failed} different")
    return 0 if failed == 0 and checked > 0 else 1


if __name__ == "__main__":
    sys.exit(main())
