// OpenAlgo NinjaScript SDK: unit checks of the Core (JSON, numbers, query
// strings, the ordered queue, the guard and the HTTP pipeline). Runs offline:
// the HTTP checks use TinyHttpServer on a free loopback port.
//
// Usage: unit.exe [floats.txt]
// floats.txt comes from tests/unit/gen_floats.py (CPython repr and float()).
#region Using declarations
using System;
using System.Collections.Generic;
using System.Dynamic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NinjaTrader.NinjaScript.AddOns.OpenAlgo;
#endregion

namespace OpenAlgo.Tests.Unit
{
	internal enum Side { Buy, Sell }

	internal sealed class Poco
	{
		public string symbol = "SBIN";
		public int quantity { get; set; }
		public double? price { get; set; }
		private int hidden = 5;
		public int Hidden() { return hidden; }
	}

	internal struct PointStruct
	{
		public int x;
		public int y;
	}

	internal sealed class Node
	{
		public Node next { get; set; }
	}

	internal sealed class FakeOwner : IOAOwnerState
	{
		public volatile bool historical;
		public volatile bool playback;
		public bool is_historical { get { return historical; } }
		public bool is_playback { get { return playback; } }
	}

	internal static class UnitChecks
	{
		private static int passed;
		private static int failed;

		private static void Check(bool ok, string name)
		{
			if (ok)
				passed++;
			else
			{
				failed++;
				Console.WriteLine("FAIL " + name);
			}
		}

		private static void Eq(string expected, string actual, string name)
		{
			if (expected == actual)
				passed++;
			else
			{
				failed++;
				Console.WriteLine("FAIL " + name + "\n     expected: " + Show(expected) + "\n     actual:   " + Show(actual));
			}
		}

		private static string Show(string s)
		{
			return s == null ? "(null)" : "[" + s.Replace("\n", "\\n") + "]";
		}

		private static void Throws<T>(Action a, string name, string messagePart = null) where T : Exception
		{
			try
			{
				a();
				failed++;
				Console.WriteLine("FAIL " + name + ": no exception");
			}
			catch (T e)
			{
				if (messagePart != null && e.Message.IndexOf(messagePart, StringComparison.Ordinal) < 0)
				{
					failed++;
					Console.WriteLine("FAIL " + name + ": message [" + e.Message + "]");
				}
				else
					passed++;
			}
			catch (Exception e)
			{
				failed++;
				Console.WriteLine("FAIL " + name + ": " + e.GetType().Name + ": " + e.Message);
			}
		}

		private static int Main(string[] args)
		{
			Console.WriteLine("OpenAlgo NinjaScript SDK " + OpenAlgoSdk.Version + " unit checks");
			Run("json parse and write", JsonChecks);
			Run("json readers", ReaderChecks);
			Run("json from .NET values", FromChecks);
			Run("json concurrent reads", ConcurrentReadChecks);
			Run("python str and numbers", NumberChecks);
			Run("query strings", QueryChecks);
			if (args.Length > 0)
				Run("float data from CPython", () => FloatFile(args[0]));
			else
				Console.WriteLine("SKIP float data from CPython (no file given)");
			Run("ordered queue", QueueChecks);
			Run("guard", GuardChecks);
			Run("http pipeline", HttpChecks);
			Run("close with a request in flight", CloseInFlightChecks);
			Console.WriteLine("Unit: " + passed.ToString(CultureInfo.InvariantCulture) + " passed, " + failed.ToString(CultureInfo.InvariantCulture) + " failed");
			return failed == 0 ? 0 : 1;
		}

		private static void Run(string name, Action group)
		{
			int before = failed;
			int beforePassed = passed;
			try
			{
				group();
			}
			catch (Exception e)
			{
				failed++;
				Console.WriteLine("FAIL " + name + " threw " + e);
			}
			Console.WriteLine((failed == before ? "ok   " : "FAIL ") + name + " (" + (passed - beforePassed).ToString(CultureInfo.InvariantCulture) + " passed)");
		}

		// ------------------------------------------------------------------

		private static void JsonChecks()
		{
			string[] roundTrip =
			{
				"{\"a\":1,\"b\":[true,false,null],\"c\":\"x\"}",
				"[]",
				"{}",
				"[1,-0,0.5,1e5,1E-7,100.50,12345678901234567890123,-1.25e+300]",
				"\"\u00e9 \u0938\u092b\u0932 \ud840\udc00\"",
				"{\"k\":\"line\\nbreak \\\"q\\\" \\\\ \\t \\u0001 \\u001f\"}",
				"[NaN,Infinity,-Infinity]",
				"{\"nested\":{\"deeper\":[[],[{}],{\"x\":[1,[2,[3]]]}]}}",
			};
			foreach (string s in roundTrip)
				Eq(s, OAJson.Parse(s).ToString(), "round trip " + s);

			Eq("\u00e9", OAJson.Parse("\"\\u00E9\"").Str(), "unicode escape decoded");
			Eq("\ud840\udc00", OAJson.Parse("\"\\ud840\\udc00\"").Str(), "surrogate pair escape decoded");
			Eq("\"\\ud800x\"", OAJson.Parse("\"\\ud800x\"").ToWire(), "lone surrogate escaped on the wire");
			Eq("\"/\"", OAJson.Parse("\"\\/\"").ToString(), "escaped slash");
			Eq("{}", OAJson.Parse("\uFEFF {} ").ToString(), "BOM and spaces");
			Eq("{\"a\":3,\"b\":2}", OAJson.Parse("{\"a\":1,\"b\":2,\"a\":3}").ToString(), "duplicate key keeps first position, last value");
			Eq("{\n  \"a\": [\n    1,\n    2\n  ],\n  \"b\": {},\n  \"c\": []\n}", OAJson.Parse("{\"a\":[1,2],\"b\":{},\"c\":[]}").Pretty(), "pretty like json.dumps indent=2");

			string[] malformed =
			{
				"", " ", "{", "}", "[1,]", "{\"a\":1,}", "01", "1.", ".5", "-", "+1", "1e", "1e+", "\"abc",
				"\"\\x\"", "\"\\u12G4\"", "{'a':1}", "[1 2]", "nul", "tru", "{\"a\" 1}", "\"a\tb\"", "[1]x",
				"NaNx", "-Infinit", "{1:2}", "[", "[\"a\",", "{\"a\":}", "\"\\u12\"", "1 2",
			};
			foreach (string s in malformed)
			{
				OAJson v;
				Check(!OAJson.TryParse(s, out v) && v.IsNull, "malformed rejected: " + Show(s));
			}
			Throws<OAJsonException>(() => OAJson.Parse("[1,"), "Parse throws OAJsonException");

			string deep = new string('[', 500) + new string(']', 500);
			OAJson ok;
			Check(OAJson.TryParse(deep, out ok), "500 levels of nesting parse");
			string tooDeep = new string('[', 600) + new string(']', 600);
			Check(!OAJson.TryParse(tooDeep, out ok), "600 levels of nesting refused");

			Throws<OAJsonException>(() => OAJson.Parse("[NaN]").ToWire(), "NaN refused on the wire", "Out of range float values are not JSON compliant: nan");
			Throws<OAJsonException>(() => OAJson.From(double.NegativeInfinity).ToWire(), "-inf refused on the wire", "not JSON compliant: -inf");
			Eq("NaN", OAJson.From(double.NaN).ToString(), "NaN displayed");

			// a big object (indexed lookups) after removals
			OAJson big = OAJson.NewObject();
			for (int i = 0; i < 40; i++)
				big.Set("k" + i.ToString(CultureInfo.InvariantCulture), i);
			Check(big.Int("k39") == 39 && big.Remove("k3") && !big.Has("k3") && big.Int("k39") == 39 && big.Count == 39, "indexed object lookups after Remove");
			big.Set("k5", "five");
			Eq("five", big.Str("k5"), "replace in place");
			Eq("k5", big.KeyAt(4), "replace keeps the position");

			OAJson arr = OAJson.NewArray().Add(1).Add("x").Add(null);
			arr.AddObject().Set("a", 1);
			arr.AddArray().Add(2);
			Eq("[1,\"x\",null,{\"a\":1},[2]]", arr.ToString(), "array building");
			Check(arr.RemoveAt(1) && arr.Count == 4, "RemoveAt");
			OAJson clone = arr.Clone();
			arr[2].Set("b", 2);
			Eq("[1,null,{\"a\":1},[2]]", clone.ToString(), "Clone is deep");
			Throws<InvalidOperationException>(() => OAJson.NewArray().Set("a", 1), "Set on an array throws");
			Throws<InvalidOperationException>(() => OAJson.NewObject().Add(1), "Add on an object throws");
		}

		private static void ReaderChecks()
		{
			OAJson r = OAJson.Parse("{\"status\":\"success\",\"data\":{\"ltp\":1187.75,\"cash\":\"320.66\",\"id\":250408000989443123,"
				+ "\"neg\":-1.9,\"frac\":\"1.9\",\"flag\":\"yes\",\"off\":\"0\",\"n\":0,\"bids\":[{\"price\":100.50},{\"price\":101}],"
				+ "\"dot.key\":7,\"nul\":null,\"t\":true}}");
			Eq("success", r.Str("status"), "Str");
			Eq("100.50", r.Str("data.bids[0].price"), "Str of a number keeps its raw text");
			Check(r.Num("data.bids.0.price") == 100.5, "Num through dotted index");
			Check(r.Num("data.bids[-1].price") == 101 && r.Num("data.bids.-1.price") == 101, "negative index from the end");
			Check(r.Num("data.cash") == 320.66, "Num of a numeric string");
			Check(r.Int("data.id") == 250408000989443123L, "Int of a long integer");
			Check(r.Int("data.neg") == -1 && r.Int("data.frac") == 1, "Int truncates like Python int()");
			Check(r.Bool("data.flag") && !r.Bool("data.off", true) && !r.Bool("data.n", true) && r.Bool("data.t"), "Bool conversions");
			Eq("def", r.Str("data.missing", "def"), "missing path gives def");
			Eq("def", r.Str("data.nul", "def"), "null gives def");
			Check(r.Num("data.ltp.deeper", -1) == -1, "path through a scalar gives def");
			Check(r["data"]["nope"]["x"].IsMissing && r["data"]["nope"][3].IsMissing, "indexer chain on missing");
			Check(r["data"]["dot.key"].Int() == 7, "keys with dots through the indexer");
			Check(r["data"]["bids"].Count == 2 && r["data"]["bids"].Size() == 2 && r["data"].Has("ltp"), "Count, Size, Has");
			Throws<InvalidOperationException>(() => r["nope"].Set("x", 1), "missing value is read-only");
			Check((double)r["data"]["ltp"] == 1187.75 && (string)r["status"] == "success" && (long)r["data"]["id"] == 250408000989443123L && (int)r["data"]["n"] == 0 && (bool)r["data"]["t"], "explicit conversions");
			int n = 0;
			foreach (OAJson bid in r["data"]["bids"])
				n += bid.Num("price") > 0 ? 1 : 0;
			Check(n == 2, "enumeration of an array");
			Check(r["data"].Keys.Count() == 12 && r["data"].Members.First().Key == "ltp", "Keys and Members");
			Eq("{\"price\":101}", r.Str("data.bids.1"), "Str of an object is its JSON");
		}

		private static void FromChecks()
		{
			Eq("{\"symbol\":\"BHEL\",\"quantity\":1,\"price\":16.5,\"ok\":true,\"none\":null}",
				OAJson.From(new { symbol = "BHEL", quantity = 1, price = 16.5, ok = true, none = (string)null }).ToString(), "anonymous type");
			Eq("[{\"a\":1},{\"a\":2}]", OAJson.From(new[] { new { a = 1 }, new { a = 2 } }).ToString(), "array of anonymous types");
			Eq("[1,2,3]", OAJson.From(new List<int> { 1, 2, 3 }).ToString(), "List<int>");
			Eq("[1.0,2.5]", OAJson.From(new[] { 1.0, 2.5 }).ToString(), "double[] written as Python floats");
			Eq("{\"x\":1,\"y\":\"z\"}", OAJson.From(new Dictionary<string, object> { { "x", 1 }, { "y", "z" } }).ToString(), "Dictionary");
			Eq("{\"1\":true,\"2.5\":false}", OAJson.From(new Dictionary<object, bool> { { 1, true }, { 2.5, false } }).ToString(), "non-string keys");
			Eq("{\"quantity\":3,\"price\":null,\"symbol\":\"SBIN\"}", OAJson.From(new Poco { quantity = 3 }).ToString(), "POCO properties then fields");
			Eq("{\"x\":1,\"y\":2}", OAJson.From(new PointStruct { x = 1, y = 2 }).ToString(), "struct fields");
			Eq("[\"Buy\",\"c\",100.50,1.5,1.0]", OAJson.From(new object[] { Side.Buy, 'c', 100.50m, 1.5f, 1.0 }).ToString(), "enum, char, decimal, float, double");
			Eq("{\"inner\":{\"a\":[1]}}", OAJson.From(new { inner = OAJson.Parse("{\"a\":[1]}") }).ToString(), "OAJson inside an anonymous type");
			ExpandoObject exp = new ExpandoObject();
			IDictionary<string, object> expd = exp;
			expd["symbol"] = "NHPC";
			expd["qty"] = 2;
			Eq("{\"symbol\":\"NHPC\",\"qty\":2}", OAJson.From(exp).ToString(), "ExpandoObject (generic dictionary)");
			Throws<OAJsonException>(() => OAJson.From(DateTime.Now), "DateTime refused", "Object of type DateTime is not JSON serializable");
			Node a = new Node();
			a.next = new Node { next = a };
			Throws<OAJsonException>(() => OAJson.From(a), "cycle refused", "Circular reference detected");
			Eq("null", OAJson.From(null).ToString(), "null");
			Eq("\"x\"", OAJson.From("x").ToString(), "string");
			OAJson src = OAJson.Parse("{\"a\":1}");
			OAJson copy = OAJson.From(src);
			copy.Set("b", 2);
			Check(!src.Has("b"), "From(OAJson) copies");
		}

		private static void NumberChecks()
		{
			Eq("None", OAJson.PyStr(null), "PyStr None");
			Eq("True", OAJson.PyStr(true), "PyStr True");
			Eq("1", OAJson.PyStr(1), "PyStr int");
			Eq("1.0", OAJson.PyStr(1.0), "PyStr float 1.0");
			Eq("0.1", OAJson.PyStr(0.1), "PyStr 0.1");
			Eq("1e+16", OAJson.PyStr(1e16), "PyStr 1e16");
			Eq("1e-05", OAJson.PyStr(1e-05), "PyStr 1e-05");
			Eq("nan", OAJson.PyStr(double.NaN), "PyStr nan");
			Eq("-inf", OAJson.PyStr(double.NegativeInfinity), "PyStr -inf");
			Eq("100.50", OAJson.PyStr(100.50m), "PyStr Decimal");
			Eq("[1, 'a', None, True, 2.5]", OAJson.PyStr(new object[] { 1, "a", null, true, 2.5 }), "PyStr list");
			Eq("{'k': \"it's\", 'q': 'say \"x\"'}", OAJson.PyStr(new Dictionary<string, object> { { "k", "it's" }, { "q", "say \"x\"" } }), "PyStr dict quotes");
			Eq("100.0", OAJson.PyStr(OAJson.Parse("1e2")), "PyStr of JSON float literal");
			Eq("0", OAJson.PyStr(OAJson.Parse("-0")), "PyStr of JSON -0");
			Eq("7.1", OAJson.PyStr(OAJson.Parse("7.10")), "PyStr of JSON 7.10");
			Eq("12345678901234567890123", OAJson.PyStr(OAJson.Parse("12345678901234567890123")), "PyStr of a big JSON int");
			Eq("int", OAJson.PyTypeName(OAJson.Parse("1")), "PyTypeName int");
			Eq("float", OAJson.PyTypeName(OAJson.Parse("1.5")), "PyTypeName float");
			Eq("list", OAJson.PyTypeName(new List<int>()), "PyTypeName list");
			Eq("NoneType", OAJson.PyTypeName(null), "PyTypeName None");

			Eq("1", OANumbers.NumStr(1), "NumStr 1");
			Eq("-5", OANumbers.NumStr(-5), "NumStr -5");
			Eq("0", OANumbers.NumStr(0), "NumStr 0");
			Eq("0", OANumbers.NumStr(-0.0), "NumStr -0.0");
			Eq("16.5", OANumbers.NumStr(16.5), "NumStr 16.5");
			Eq("24500", OANumbers.NumStr(24500), "NumStr 24500");
			Eq("1e+16", OANumbers.NumStr(1e16), "NumStr 1e16");
			Eq("2695.0550000000003", OANumbers.NumStr(2450.05 * 1.1), "NumStr keeps every digit");
			Eq("nan", OANumbers.NumStr(double.NaN), "NumStr nan");

			Eq("0.30000000000000004", OANumbers.PyRepr(0.1 + 0.2), "repr 0.1+0.2");
			Eq("0.3333333333333333", OANumbers.PyRepr(1.0 / 3), "repr 1/3");
			Eq("100.0", OANumbers.PyRepr(100.0), "repr 100.0");
			Eq("1000000000000000.0", OANumbers.PyRepr(1e15), "repr 1e15");
			Eq("1.2345678901234568e+17", OANumbers.PyRepr(123456789012345678.0), "repr 1.23e17");
			Eq("5e-324", OANumbers.PyRepr(5e-324), "repr smallest subnormal");
			Eq("1.7976931348623157e+308", OANumbers.PyRepr(double.MaxValue), "repr max");
			Eq("-0.0", OANumbers.PyRepr(-0.0), "repr -0.0");
			Eq("0.0001", OANumbers.PyRepr(0.0001), "repr 0.0001");

			double d;
			Check(OANumbers.TryParseJsonNumber("100.50", out d) && d == 100.5, "parse 100.50");
			Check(OANumbers.TryParseJsonNumber("1e400", out d) && double.IsPositiveInfinity(d), "parse overflow is inf");
			Check(OANumbers.TryParseJsonNumber("-0", out d) && d == 0 && BitConverter.DoubleToInt64Bits(d) < 0, "parse -0");
			Check(OANumbers.TryParseLoose(" 320.66 ", out d) && d == 320.66, "loose parse with spaces");
			Check(OANumbers.TryParseLoose("-inf", out d) && double.IsNegativeInfinity(d), "loose parse -inf");
			Check(!OANumbers.TryParseLoose("12abc", out d), "loose parse rejects junk");

			// Python int() of a float, exact beyond the long range
			Eq("100000000000000000000", OANumbers.IntText(1e20), "IntText 1e20");
			Eq("18446744073709551616", OANumbers.IntText(18446744073709551616.0), "IntText 2^64");
			Eq("9223372036854775808", OANumbers.IntText(9223372036854775808.0), "IntText 2^63");
			Eq("-9223372036854775808", OANumbers.IntText(-9223372036854775808.0), "IntText -2^63");
			Eq("-2", OANumbers.IntText(-2.5), "IntText truncates toward zero");
			Eq("0", OANumbers.IntText(-0.0), "IntText -0.0");
			string maxText = OANumbers.IntText(double.MaxValue);
			Check(maxText.Length == 309 && maxText.StartsWith("17976931348623157081", StringComparison.Ordinal)
				&& maxText.EndsWith("50404026184124858368", StringComparison.Ordinal), "IntText of the largest double");
			Check(OANumbers.IntText(double.NaN) == null && OANumbers.IntText(double.NegativeInfinity) == null, "IntText of NaN and infinity is null");

			// Python repr() of a string
			Eq("'abc'", OAJson.PyRepr("abc"), "PyRepr plain");
			Eq("\"it's\"", OAJson.PyRepr("it's"), "PyRepr with a single quote");
			Eq("'both \\' and \"'", OAJson.PyRepr("both ' and \""), "PyRepr with both quotes");
			Eq("'a\\nb\\t'", OAJson.PyRepr("a\nb\t"), "PyRepr escapes control characters");
			Eq("'x\\\\y'", OAJson.PyRepr("x\\y"), "PyRepr escapes a backslash");
			Eq("None", OAJson.PyRepr(null), "PyRepr of null");

			OAJson p = OAJson.NewObject()
				.SetStr("q", 1.0).SetStr("i", 5).SetStr("l", 5L).SetStr("b", true).SetStr("s", (string)null)
				.SetStrOpt("none", (double?)null).SetStrOpt("p", (double?)16.25).SetStrOpt("dq", (int?)3)
				.SetStr("o", (object)1.0).SetOpt("skip", null).Set("n", (object)null);
			Eq("{\"q\":\"1\",\"i\":\"5\",\"l\":\"5\",\"b\":\"True\",\"s\":\"None\",\"p\":\"16.25\",\"dq\":\"3\",\"o\":\"1.0\",\"n\":null}", p.ToString(), "SetStr and SetStrOpt");
		}

		private static void QueryChecks()
		{
			OAQuery q = new OAQuery().Add("a", null).Add("b", true).Add("c", 1.0).Add("d", "x y&z").AddOpt("skip", null).Add("e", 5);
			Eq("a=&b=true&c=1.0&d=x+y%26z&e=5", q.ToString(), "query like httpx params");
			Eq("%C3%A9%2F%2B%3D~._-", OAQuery.QuotePlus("\u00e9/+=~._-"), "quote_plus");
			Eq("NSE%3ARELIANCE/x", OAQuery.Quote("NSE:RELIANCE/x"), "quote with safe /");
			OAQuery fromObj = OAQuery.From(new { symbol = "RELIANCE", list = new[] { 1, 2 }, flag = false, none = (string)null });
			Eq("symbol=RELIANCE&list=1&list=2&flag=false&none=", fromObj.ToString(), "query from an anonymous type");
		}

		private static void FloatFile(string path)
		{
			int lines = 0;
			int reprBad = 0;
			int parseBad = 0;
			foreach (string line in File.ReadLines(path))
			{
				if (line.Length < 3)
					continue;
				lines++;
				string[] parts = line.Split(' ');
				if (parts[0] == "R")
				{
					long bits = (long)ulong.Parse(parts[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
					double v = BitConverter.Int64BitsToDouble(bits);
					string repr = OANumbers.PyRepr(v);
					if (repr != parts[2])
					{
						if (reprBad++ < 10)
							Console.WriteLine("     repr " + parts[1] + ": python " + parts[2] + ", C# " + repr);
					}
					double back;
					if (!OANumbers.TryParseJsonNumber(parts[2], out back) || BitConverter.DoubleToInt64Bits(back) != bits)
					{
						if (parseBad++ < 10)
							Console.WriteLine("     parse " + parts[2] + ": expected " + parts[1] + ", got " + BitConverter.DoubleToInt64Bits(back).ToString("x16"));
					}
				}
				else if (parts[0] == "P")
				{
					long bits = (long)ulong.Parse(parts[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
					double back;
					if (!OANumbers.TryParseJsonNumber(parts[1], out back) || BitConverter.DoubleToInt64Bits(back) != bits)
					{
						if (parseBad++ < 10)
							Console.WriteLine("     parse " + parts[1] + ": expected " + parts[2] + ", got " + BitConverter.DoubleToInt64Bits(back).ToString("x16"));
					}
				}
			}
			Console.WriteLine("     " + lines.ToString(CultureInfo.InvariantCulture) + " lines, " + reprBad.ToString(CultureInfo.InvariantCulture)
				+ " repr differences, " + parseBad.ToString(CultureInfo.InvariantCulture) + " parse differences");
			Check(lines > 0, "float file has lines");
			Check(reprBad == 0, "every repr equals CPython");
			Check(parseBad == 0, "every parse equals CPython");
		}

		// ------------------------------------------------------------------

		// Reading never changes an OAJson, so several threads may read one value at the same
		// moment. The objects below are the shapes whose key index a lazy reader would build:
		// exactly 13 keys parsed, a Clone of a large object, and a large object after Remove.
		private static void ConcurrentReadChecks()
		{
			const int readers = 4;
			const int rounds = 3000;
			StringBuilder text13 = new StringBuilder("{");
			for (int i = 0; i < 13; i++)
				text13.Append(i == 0 ? "" : ",").Append("\"k").Append(i.ToString(CultureInfo.InvariantCulture)).Append("\":").Append(i.ToString(CultureInfo.InvariantCulture)).Append(".5");
			text13.Append('}');
			OAJson big = OAJson.NewObject();
			for (int i = 0; i < 40; i++)
				big.Set("k" + i.ToString(CultureInfo.InvariantCulture), i + 0.5);

			OAJson shared = null;
			int misses = 0;
			int errors = 0;
			bool hung = false;
			using (Barrier barrier = new Barrier(readers + 1))
			{
				Thread[] threads = new Thread[readers];
				for (int t = 0; t < readers; t++)
				{
					threads[t] = new Thread(() =>
					{
						for (int r = 0; r < rounds; r++)
						{
							if (!barrier.SignalAndWait(10000))
								return;
							try
							{
								OAJson v = Volatile.Read(ref shared);
								if (!v.Has("k12") || v.Num("k12") != 12.5 || v.Int("k0") != 0 || v["k7"].Num() != 7.5)
									Interlocked.Increment(ref misses);
							}
							catch (Exception)
							{
								Interlocked.Increment(ref errors);
							}
							if (!barrier.SignalAndWait(10000))
								return;
						}
					});
					threads[t].IsBackground = true;
					threads[t].Start();
				}
				for (int r = 0; r < rounds && !hung; r++)
				{
					OAJson v;
					switch (r % 3)
					{
						case 0:
							v = OAJson.Parse(text13.ToString());
							break;
						case 1:
							v = big.Clone();
							break;
						default:
							v = big.Clone();
							for (int i = 39; i > 13; i--)
								v.Remove("k" + i.ToString(CultureInfo.InvariantCulture));
							break;
					}
					Volatile.Write(ref shared, v);
					if (!barrier.SignalAndWait(10000) || !barrier.SignalAndWait(10000))
						hung = true;
				}
				foreach (Thread t in threads)
					if (!t.Join(hung ? 100 : 10000))
						hung = true;
			}
			Check(!hung, "concurrent first reads never hang");
			Check(misses == 0, "concurrent first reads always find the keys (" + misses.ToString(CultureInfo.InvariantCulture) + " misses)");
			Check(errors == 0, "concurrent first reads never throw (" + errors.ToString(CultureInfo.InvariantCulture) + " exceptions)");
		}

		// ------------------------------------------------------------------

		private static void QueueChecks()
		{
			List<string> log = new List<string>();
			Action<string> sink = s => { lock (log) log.Add(s); };
			using (api client = new api("queue-key", "http://127.0.0.1:1", log: sink))
			{
				int mainThread = Thread.CurrentThread.ManagedThreadId;
				List<int> ran = new List<int>();
				List<int> done = new List<int>();
				HashSet<int> threads = new HashSet<int>();
				HashSet<int> callbackThreads = new HashSet<int>();
				Random rnd = new Random(3);
				for (int i = 0; i < 300; i++)
				{
					int k = i;
					int sleep = rnd.Next(0, 4) == 0 ? 1 : 0;
					client.enqueue(c =>
					{
						if (sleep > 0)
							Thread.Sleep(sleep);
						lock (ran)
						{
							ran.Add(k);
							threads.Add(Thread.CurrentThread.ManagedThreadId);
						}
						return OAJson.NewObject().Set("k", k);
					}, r =>
					{
						lock (done)
						{
							done.Add((int)r.Int("k"));
							callbackThreads.Add(Thread.CurrentThread.ManagedThreadId);
						}
					});
				}
				OAJson last = client.run_async(c => OAJson.NewObject().Set("last", true)).Result;
				Check(last.Bool("last"), "run_async result");
				Check(ran.Count == 300 && ran.SequenceEqual(Enumerable.Range(0, 300)), "calls run in submission order");
				Check(done.Count == 300 && done.SequenceEqual(Enumerable.Range(0, 300)), "on_done runs in submission order");
				Check(threads.Count == 1 && !threads.Contains(mainThread), "one background worker thread");
				Check(callbackThreads.SetEquals(threads), "callbacks run on the worker thread");
				Check(client.queue_count == 0, "queue drained");

				OAJson thrown = client.run_async(c => { throw new InvalidOperationException("boom"); }).Result;
				Eq("unknown_error", thrown.Str("error_type"), "a throwing call completes with unknown_error");
				Eq("An unexpected error occurred: boom", thrown.Str("message"), "its message");
				OAJson nothing = client.run_async(c => null).Result;
				Eq("unknown_error", nothing.Str("error_type"), "a call returning null completes with an error");

				bool afterBadCallback = false;
				client.enqueue(c => OAJson.NewObject(), r => { throw new Exception("callback bug"); });
				client.enqueue(c => OAJson.NewObject(), r => { afterBadCallback = true; });
				client.run_async(c => OAJson.NewObject()).Wait();
				Check(afterBadCallback, "the queue continues after a failing callback");
				lock (log)
					Check(log.Any(l => l.Contains("on_done callback failed: Exception: callback bug")), "a failing callback is logged");
				Throws<ArgumentNullException>(() => client.enqueue(null), "enqueue(null) throws");

				// ordering with real requests is checked in HttpChecks
				Task<OAJson> t = client.run_async(c => c.post("ping"));
				Eq("connection_error", t.Result.Str("error_type"), "a queued request returns its error");
			}
		}

		private static void GuardChecks()
		{
			FakeOwner owner = new FakeOwner();
			using (TinyHttpServer server = new TinyHttpServer())
			using (api client = new api("guard-key", server.Url, owner: owner))
			{
				owner.historical = true;
				OAJson r = client.post("ping");
				Eq("historical_blocked", r.Str("error_type"), "historical owner is refused");
				Check(r.Str("message").Contains("allow_historical: true") && r.HttpStatus == 0, "message names the opt-in");
				Eq("historical_blocked", client.block_reason, "block_reason");
				owner.historical = false;
				owner.playback = true;
				Eq("playback_blocked", client.post("ping").Str("error_type"), "playback is refused");
				Check(server.Requests.Count == 0, "nothing reached the server");

				// a call queued while historical stays refused even when it runs later
				owner.playback = false;
				ManualResetEvent gate = new ManualResetEvent(false);
				Task<OAJson> blocker = client.run_async(c => { gate.WaitOne(); return OAJson.NewObject(); });
				owner.historical = true;
				bool ran = false;
				Task<OAJson> queuedWhileHistorical = client.run_async(c => { ran = true; return c.post("ping"); });
				owner.historical = false;
				Task<OAJson> queuedWhileLive = client.run_async(c => c.post("ping"));
				owner.playback = true;     // switches before the live call is sent
				gate.Set();
				Eq("historical_blocked", queuedWhileHistorical.Result.Str("error_type"), "queued while historical is refused");
				Check(!ran, "the refused call never ran");
				Eq("playback_blocked", queuedWhileLive.Result.Str("error_type"), "the guard is checked again when sent");
				blocker.Wait();
				owner.playback = false;
				Check(client.block_reason == null, "no block reason when live");
				Eq("success", client.post("ping").Str("status"), "live requests go out");
				Check(server.Requests.Count == 1, "exactly one request reached the server");
			}
			using (TinyHttpServer server = new TinyHttpServer())
			using (api client = new api("guard-key", server.Url, owner: new FakeOwner { historical = true, playback = true }, allow_historical: true, allow_playback: true))
			{
				Eq("success", client.post("ping").Str("status"), "allow_historical and allow_playback lift the guard");
			}
			Check(OAGuard.Message(OAGuard.Historical).Contains("allow_historical: true to the api constructor"), "guard message names the api constructor");
			Check(OAGuard.Message(OAGuard.Playback, "OAStrategy").Contains("allow_playback: true to the OAStrategy constructor"), "guard message names another constructor");
		}

		private static void HttpChecks()
		{
			const string key = "unit-key-ABC123/+=\"x";
			List<string> log = new List<string>();
			Action<string> sink = s => { lock (log) log.Add(s); };
			using (TinyHttpServer server = new TinyHttpServer())
			{
				api client = new api(key, server.Url + "/", verbose: 2, log: sink);
				Eq(server.Url + "/api/v1/", client.base_url, "trailing slash of host trimmed");
				lock (log)
					Check(log.Count > 0 && log[0].Contains("OpenAlgo NinjaScript SDK " + OpenAlgoSdk.Version), "version logged on construction");

				for (int i = 0; i < 50; i++)
				{
					int k = i;
					client.enqueue(c => c.post("seq", new { n = k }));
				}
				client.run_async(c => c.post("seq", new { n = 50 })).Wait();
				List<RecordedRequest> reqs = server.Requests;
				Check(reqs.Count == 51, "51 queued requests arrived");
				bool ordered = true;
				for (int i = 0; i < reqs.Count; i++)
					if (OAJson.Parse(reqs[i].Body).Int("n", -1) != i)
						ordered = false;
				Check(ordered, "queued requests reach the server in submission order");
				Check(server.Connections <= 2, "keep-alive reuses the connection (" + server.Connections.ToString(CultureInfo.InvariantCulture) + " connections)");
				RecordedRequest first = reqs[0];
				Eq("POST", first.Method, "method");
				Eq("/api/v1/seq", first.Target, "path");
				string ct;
				first.Headers.TryGetValue("Content-Type", out ct);
				Eq("application/json", ct, "Content-Type exactly application/json");
				Check(!first.Headers.ContainsKey("Expect"), "no Expect: 100-continue");
				OAJson body = OAJson.Parse(first.Body);
				Eq(key, body.Str("apikey"), "apikey added first by post");
				Eq("apikey", body.KeyAt(0), "apikey is the first key");

				server.Clear();
				OAJson text = client.get("text");
				Eq("success", text.Str("status"), "text answer of get");
				Eq("date,close\n2026-11-27,1187.75\n", text.Str("data"), "text answer kept whole");
				Eq("/api/v1/text?apikey=unit-key-ABC123%2F%2B%3D%22x", server.Requests[0].Target, "apikey first in the query, quote_plus encoded");
				server.Clear();
				client.get("quotes", new { symbol = "RELIANCE", exchange = "NSE", flag = true, none = (string)null });
				Eq("/api/v1/quotes?apikey=unit-key-ABC123%2F%2B%3D%22x&symbol=RELIANCE&exchange=NSE&flag=true&none=", server.Requests[0].Target, "get query from an anonymous type");
				Check(!server.Requests[0].Headers.ContainsKey("Content-Type"), "GET without a body has no Content-Type");

				OAJson ok = client.post("ping");
				Check(ok.HttpStatus == 200 && ok.RawBody.StartsWith("{\"status\":\"success\"", StringComparison.Ordinal), "HttpStatus and RawBody");
				Check(client.last_status() == 200 && client.last_raw() == ok.RawBody && ReferenceEquals(client.response(), ok), "last_status, last_raw, response");

				OAJson nan = client.post("ping", new { price = double.NaN });
				Eq("An unexpected error occurred: Out of range float values are not JSON compliant: nan", nan.Str("message"), "NaN payload refused before sending");

				lock (log)
				{
					Check(!log.Any(l => l.Contains(key) || l.Contains("unit-key-ABC123")), "the API key never appears in the log");
					Check(log.Any(l => l.Contains("\"apikey\":\"***\"")), "the key is masked in logged bodies");
					Check(log.Any(l => l.Contains("apikey=***")), "the key is masked in logged queries");
				}

				client.close();
				OAJson closed = client.post("ping");
				Eq("An unexpected error occurred: Cannot send a request, as the client has been closed.", closed.Str("message"), "request after close");
				Eq("unknown_error", closed.Str("error_type"), "error_type after close");
				Eq("unknown_error", client.run_async(c => c.post("ping")).Result.Str("error_type"), "queued request after close");

				server.SlowMs = 3000;
				using (api slow = new api(key, server.Url, timeout: 0.5))
				{
					OAJson t = slow.post("slow");
					Eq("timeout_error", t.Str("error_type"), "timeout");
					Eq("Request timed out. The server took too long to respond.", t.Str("message"), "timeout message");
					Check(t.HttpStatus == -1, "HttpStatus -1 without an answer");
				}
			}
			using (api refused = new api(key, "http://127.0.0.1:1"))
			{
				OAJson c = refused.post("ping");
				Eq("connection_error", c.Str("error_type"), "connection refused");
				Eq("Failed to connect to the server. Please check if the server is running.", c.Str("message"), "connection message");
			}
			using (api noScheme = new api(key, "127.0.0.1:1"))
				Eq("HTTP error occurred: Request URL is missing an 'http://' or 'https://' protocol.", noScheme.post("ping").Str("message"), "missing protocol");
			List<string> quiet = new List<string>();
			using (api silent = new api(key, "http://127.0.0.1:1", log: s => quiet.Add(s)))
			{
				silent.post("ping");
				Check(quiet.Count == 0, "verbose 0 logs nothing");
				// verbose and auto_reconnect can change at runtime, as Python's attributes
				silent.verbose = 1;
				silent.post("ping");
				Check(quiet.Count > 0 && silent.verbose == 1, "verbose raised at runtime logs");
				silent.verbose = -3;
				Check(silent.verbose == 0, "a negative verbose counts as 0");
				silent.auto_reconnect = false;
				Check(!silent.auto_reconnect, "auto_reconnect can be turned off at runtime");
			}
		}

		// close() while a queued request is on the wire: that request was sent and the server
		// acts on it, so it must return the server's answer, never the closed-client error.
		// A queued call that had not started returns the closed-client error and is not sent.
		private static void CloseInFlightChecks()
		{
			using (TinyHttpServer server = new TinyHttpServer())
			{
				server.SlowMs = 1500;
				api client = new api("close-key", server.Url);
				OAJson first = null;
				OAJson second = null;
				using (ManualResetEventSlim firstDone = new ManualResetEventSlim(false))
				using (ManualResetEventSlim secondDone = new ManualResetEventSlim(false))
				{
					client.enqueue(c => c.post("slow", new { n = 1 }), r => { first = r; firstDone.Set(); });
					client.enqueue(c => c.post("ping", new { n = 2 }), r => { second = r; secondDone.Set(); });
					DateTime deadline = DateTime.UtcNow.AddSeconds(5);
					while (server.Requests.Count == 0 && DateTime.UtcNow < deadline)
						Thread.Sleep(10);
					Check(server.Requests.Count == 1, "the slow request reached the server before close()");
					System.Diagnostics.Stopwatch w = System.Diagnostics.Stopwatch.StartNew();
					client.close();
					long closeMs = w.ElapsedMilliseconds;
					Check(closeMs < 500, "close() does not wait for the request in flight (" + closeMs.ToString(CultureInfo.InvariantCulture) + " ms)");
					Check(firstDone.Wait(10000), "the request in flight completes");
					Check(secondDone.Wait(10000), "the queued call that had not started completes");
				}
				Check(first != null && first.Str("status") == "success" && first.HttpStatus == 200,
					"the request in flight returns the server's answer: " + (first == null ? "(none)" : first.ToString()));
				Check(second != null && second.Str("error_type") == "unknown_error"
					&& second.Str("message") == "An unexpected error occurred: Cannot send a request, as the client has been closed.",
					"the queued call that had not started returns the closed-client error: " + (second == null ? "(none)" : second.ToString()));
				Check(server.Requests.Count == 1, "the queued call that had not started was never sent");
				Eq("unknown_error", client.post("ping").Str("error_type"), "a request after the transport was released");
			}
		}
	}
}
