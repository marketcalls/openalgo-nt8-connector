"""Writes float test data for the C# unit checks, computed by CPython.

Lines:
    R <hex64> <repr>   repr() of the double with these bits (the SDK's PyRepr must match,
                       and parsing <repr> must give the same bits)
    P <text> <hex64>   float(<text>) for long decimal texts (the SDK's parser must match)

Usage: python -I tests/unit/gen_floats.py --out FILE [--n 200000] [--seed 7]
"""

import argparse
import math
import random
import struct


def bits(x):
    return struct.unpack("<Q", struct.pack("<d", x))[0]


def from_bits(b):
    return struct.unpack("<d", struct.pack("<Q", b))[0]


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--out", required=True)
    ap.add_argument("--n", type=int, default=200000)
    ap.add_argument("--seed", type=int, default=7)
    args = ap.parse_args()
    rnd = random.Random(args.seed)
    values = []
    # fixed values that matter for prices and quantities
    fixed = [0.1, 0.2, 0.3, 0.1 + 0.2, 1.0, 1.5, 16.5, 100.05, 2450.05, 2450.0500000000002, 52345.75,
             0.0025, 0.05, 1e-05, 0.0001, 1e15, 1e16, 1e17, 123456789.125, 5e-324, 2.2250738585072014e-308,
             1.7976931348623157e308, 9007199254740993.0, 0.30000000000000004, 1 / 3, 2 / 3, 100 / 3,
             23450.25, 0.015, 7.1, 7.15, 812.35, 1499.05]
    values.extend(fixed)
    n = args.n
    for _ in range(n // 4):
        # random bit patterns over the whole finite range
        while True:
            b = rnd.getrandbits(64)
            x = from_bits(b)
            if math.isfinite(x):
                values.append(x)
                break
    for _ in range(n // 4):
        # prices with 0 to 6 decimals
        k = rnd.randint(0, 6)
        values.append(round(rnd.uniform(0, 200000), k))
    for _ in range(n // 4):
        # computed prices: products, quotients, sums of prices (16 and 17 digit results)
        a = round(rnd.uniform(0.05, 50000), rnd.randint(0, 2))
        b = round(rnd.uniform(0.05, 500), rnd.randint(0, 2)) or 0.05
        op = rnd.randint(0, 3)
        values.append(a * b if op == 0 else a / b if op == 1 else a + b * 0.05 if op == 2 else a - b)
    for _ in range(n - 3 * (n // 4)):
        # small and large magnitudes
        e = rnd.randint(-30, 30)
        values.append(rnd.random() * 10.0 ** e)
    with open(args.out, "w", encoding="ascii", newline="\n") as f:
        for x in values:
            if rnd.random() < 0.3:
                x = -x
            f.write(f"R {bits(x):016x} {x!r}\n")
        for _ in range(n // 10):
            digits = rnd.randint(16, 25)
            mant = "".join(rnd.choice("0123456789") for _ in range(digits)).lstrip("0") or "1"
            point = rnd.randint(0, len(mant))
            text = mant[:point] + "." + mant[point:] if point < len(mant) else mant
            if text.startswith("."):
                text = "0" + text
            if rnd.random() < 0.5:
                text += f"e{rnd.randint(-40, 40)}"
            x = float(text)
            f.write(f"P {text} {bits(x):016x}\n")
    print(f"wrote {len(values)} repr lines and {n // 10} parse lines to {args.out}")


if __name__ == "__main__":
    main()
