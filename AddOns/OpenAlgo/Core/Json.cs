// OpenAlgo NinjaScript SDK for NinjaTrader 8
// Core/Json.cs: OAJson, the JSON value every SDK call returns, with its own
// parser and writer (no Newtonsoft, no System.Text.Json, no
// System.Web.Extensions).
//
// Copyright (c) 2026 OpenAlgo. MIT licensed, see LICENSE.
//
// Parsing follows RFC 8259 plus NaN, Infinity and -Infinity, which Python's
// json module also accepts. Numbers keep their raw text, so an order id sent
// as a long number or a price such as 100.50 is written back exactly as read.
// Object keys keep their insertion order; a duplicate key keeps its first
// position and takes the last value, as Python's dict does.
//
// The writer turns OAJson trees and plain .NET values into JSON: IDictionary,
// IEnumerable and arrays, anonymous types and POCOs (public properties and
// fields), strings, chars, bools, numbers, enums (as their name) and null.
// A C# double is written as Python writes a float (1.0, 0.1, 1e-05).
#region Using declarations
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
#endregion

namespace NinjaTrader.NinjaScript.AddOns.OpenAlgo
{
	/// <summary>The kind of value an <see cref="OAJson"/> holds.</summary>
	public enum OAJsonType
	{
		/// <summary>JSON null (also a missing member).</summary>
		Null = 0,
		/// <summary>true or false.</summary>
		Bool,
		/// <summary>A number, kept as its raw text.</summary>
		Number,
		/// <summary>A string.</summary>
		String,
		/// <summary>An ordered list of values.</summary>
		Array,
		/// <summary>An ordered set of key and value pairs.</summary>
		Object
	}

	/// <summary>Raised by <see cref="OAJson.Parse"/> for malformed JSON, and by the writer for a value JSON cannot carry.</summary>
	public sealed class OAJsonException : Exception
	{
		/// <summary>Character offset of the problem in the parsed text, or -1.</summary>
		public int Position { get; private set; }

		/// <summary>Creates the exception.</summary>
		public OAJsonException(string message) : base(message) { Position = -1; }

		/// <summary>Creates the exception for a position in parsed text.</summary>
		public OAJsonException(string message, int position) : base(message) { Position = position; }
	}

	/// <summary>
	/// A JSON value: the response of every SDK call and the builder for request bodies.
	/// Reading never throws: a missing member or index returns a shared read-only null
	/// value, and the typed readers return their default for it. Reading never changes
	/// the value, so any number of threads may read one OAJson at the same time; changing
	/// it (Set, Add, Remove, Clear) needs the caller's own lock if another thread reads it.
	/// </summary>
	public sealed class OAJson : IEnumerable<OAJson>
	{
		// number kinds: how Python would hold the number (int, float or Decimal)
		private const byte NumInt = 0;
		private const byte NumFloat = 1;
		private const byte NumDecimal = 2;

		private const int MaxDepth = 512;
		private const int IndexThreshold = 12;

		private static readonly OAJson missing = CreateMissing();

		private OAJsonType type;
		private bool boolValue;
		private string text;          // string value, or the raw text of a number
		private byte numKind;
		private bool numParsed;
		private double numValue;
		private List<OAJson> items;   // array elements, or object values
		private List<string> keys;    // object keys, parallel to items
		private Dictionary<string, int> index;
		private bool frozen;

		/// <summary>Creates a JSON null. It becomes an object or an array on the first Set or Add.</summary>
		public OAJson()
		{
			type = OAJsonType.Null;
		}

		private static OAJson CreateMissing()
		{
			OAJson m = new OAJson();
			m.frozen = true;
			return m;
		}

		// ------------------------------------------------------------------
		// Factories
		// ------------------------------------------------------------------

		/// <summary>Returns a new empty JSON object.</summary>
		public static OAJson NewObject()
		{
			OAJson j = new OAJson();
			j.MakeObject();
			return j;
		}

		/// <summary>Returns a new empty JSON array.</summary>
		public static OAJson NewArray()
		{
			OAJson j = new OAJson();
			j.MakeArray();
			return j;
		}

		/// <summary>
		/// Converts a .NET value to a new OAJson tree: an OAJson (deep copy), IDictionary,
		/// IEnumerable or array, anonymous type or POCO, string, char, bool, number, enum or null.
		/// Throws <see cref="OAJsonException"/> for a value JSON cannot carry (a DateTime, a cycle).
		/// </summary>
		public static OAJson From(object value)
		{
			return Convert(value, 0, null);
		}

		/// <summary>Parses JSON text. Throws <see cref="OAJsonException"/> when the text is not valid JSON.</summary>
		public static OAJson Parse(string json)
		{
			if (json == null)
				throw new OAJsonException("Cannot parse null text", 0);
			Parser p = new Parser(json);
			return p.ParseDocument();
		}

		/// <summary>Parses JSON text; returns false (and a null value) when it is not valid JSON.</summary>
		public static bool TryParse(string json, out OAJson value)
		{
			string error;
			return TryParse(json, out value, out error);
		}

		/// <summary>Parses JSON text; returns false, a null value and the reason when it is not valid JSON.</summary>
		public static bool TryParse(string json, out OAJson value, out string error)
		{
			try
			{
				value = Parse(json);
				error = null;
				return true;
			}
			catch (OAJsonException e)
			{
				value = new OAJson();
				error = e.Message;
				return false;
			}
		}

		// ------------------------------------------------------------------
		// Type
		// ------------------------------------------------------------------

		/// <summary>The kind of value held.</summary>
		public OAJsonType Type { get { return type; } }

		/// <summary>True for JSON null and for a missing member.</summary>
		public bool IsNull { get { return type == OAJsonType.Null; } }

		/// <summary>True for true and false.</summary>
		public bool IsBool { get { return type == OAJsonType.Bool; } }

		/// <summary>True for a number.</summary>
		public bool IsNumber { get { return type == OAJsonType.Number; } }

		/// <summary>True for a string.</summary>
		public bool IsString { get { return type == OAJsonType.String; } }

		/// <summary>True for an array.</summary>
		public bool IsArray { get { return type == OAJsonType.Array; } }

		/// <summary>True for an object.</summary>
		public bool IsObject { get { return type == OAJsonType.Object; } }

		/// <summary>True only for the shared read-only value returned for a missing member or index.</summary>
		public bool IsMissing { get { return ReferenceEquals(this, missing); } }

		/// <summary>
		/// HTTP status of the response this value came from: the status code, -1 when the
		/// request never got an answer, 0 when nothing was sent (validation errors, guards).
		/// </summary>
		public int HttpStatus { get; internal set; }

		/// <summary>The raw body text of the response this value came from, or null.</summary>
		public string RawBody { get; internal set; }

		// ------------------------------------------------------------------
		// Reading
		// ------------------------------------------------------------------

		/// <summary>Member of an object, or the shared read-only null when it is missing.</summary>
		public OAJson this[string key] { get { return Get(key); } }

		/// <summary>Element of an array (or the value at a position of an object), or the shared read-only null.</summary>
		public OAJson this[int position] { get { return At(position); } }

		/// <summary>Member of an object, or the shared read-only null when it is missing.</summary>
		public OAJson Get(string key)
		{
			int i = IndexOf(key);
			return i >= 0 ? items[i] : missing;
		}

		/// <summary>Element at a position of an array or object, or the shared read-only null.</summary>
		public OAJson At(int position)
		{
			if ((type == OAJsonType.Array || type == OAJsonType.Object) && position >= 0 && position < items.Count)
				return items[position];
			return missing;
		}

		/// <summary>
		/// Value at a path such as "data.bids.0.price" or "data.asks[0].price". An empty
		/// path is this value. A missing step returns the shared read-only null.
		/// </summary>
		public OAJson Path(string path)
		{
			OAJson found = Find(path);
			return found ?? missing;
		}

		/// <summary>True when this is an object holding the key.</summary>
		public bool Has(string key)
		{
			return IndexOf(key) >= 0;
		}

		/// <summary>Number of elements (array) or members (object); 0 for anything else.</summary>
		public int Size()
		{
			return (type == OAJsonType.Array || type == OAJsonType.Object) ? items.Count : 0;
		}

		/// <summary>Number of elements (array) or members (object); 0 for anything else.</summary>
		public int Count { get { return Size(); } }

		/// <summary>Key of the member at a position of an object, or "".</summary>
		public string KeyAt(int position)
		{
			if (type == OAJsonType.Object && position >= 0 && position < keys.Count)
				return keys[position];
			return "";
		}

		/// <summary>The keys of an object in order (empty for anything else).</summary>
		public IEnumerable<string> Keys
		{
			get
			{
				if (type != OAJsonType.Object)
					yield break;
				for (int i = 0; i < keys.Count; i++)
					yield return keys[i];
			}
		}

		/// <summary>The members of an object in order (empty for anything else).</summary>
		public IEnumerable<KeyValuePair<string, OAJson>> Members
		{
			get
			{
				if (type != OAJsonType.Object)
					yield break;
				for (int i = 0; i < keys.Count; i++)
					yield return new KeyValuePair<string, OAJson>(keys[i], items[i]);
			}
		}

		/// <summary>Enumerates the elements of an array or the values of an object.</summary>
		public IEnumerator<OAJson> GetEnumerator()
		{
			if (type != OAJsonType.Array && type != OAJsonType.Object)
				yield break;
			for (int i = 0; i < items.Count; i++)
				yield return items[i];
		}

		IEnumerator IEnumerable.GetEnumerator()
		{
			return GetEnumerator();
		}

		/// <summary>
		/// Text at path ("" reads this value). A string returns itself, a number its raw
		/// text, a bool "true" or "false", an array or object its compact JSON; null or
		/// missing returns def.
		/// </summary>
		public string Str(string path = "", string def = "")
		{
			OAJson v = Find(path);
			if (v == null)
				return def;
			switch (v.type)
			{
				case OAJsonType.String:
				case OAJsonType.Number:
					return v.text;
				case OAJsonType.Bool:
					return v.boolValue ? "true" : "false";
				case OAJsonType.Array:
				case OAJsonType.Object:
					return v.ToString();
				default:
					return def;
			}
		}

		/// <summary>
		/// Number at path ("" reads this value). A numeric string is parsed, so values a
		/// broker sends as text ("320.66") read the same way; a bool reads 1 or 0.
		/// Anything else returns def.
		/// </summary>
		public double Num(string path = "", double def = 0)
		{
			OAJson v = Find(path);
			if (v == null)
				return def;
			switch (v.type)
			{
				case OAJsonType.Number:
					return v.NumberValue();
				case OAJsonType.Bool:
					return v.boolValue ? 1.0 : 0.0;
				case OAJsonType.String:
				{
					double d;
					if (OANumbers.TryParseLoose(v.text, out d))
						return d;
					return def;
				}
				default:
					return def;
			}
		}

		/// <summary>Same as <see cref="Num"/> (the MQL5 SDK name).</summary>
		public double Dbl(string path = "", double def = 0)
		{
			return Num(path, def);
		}

		/// <summary>
		/// Integer at path ("" reads this value). A fractional number is truncated toward
		/// zero, as Python int() does; numeric strings are parsed. Anything else, or a value
		/// outside the long range, returns def.
		/// </summary>
		public long Int(string path = "", long def = 0)
		{
			OAJson v = Find(path);
			if (v == null)
				return def;
			switch (v.type)
			{
				case OAJsonType.Number:
				{
					long l;
					if (v.numKind == NumInt && long.TryParse(v.text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out l))
						return l;
					return OANumbers.TruncateToLong(v.NumberValue(), def);
				}
				case OAJsonType.Bool:
					return v.boolValue ? 1 : 0;
				case OAJsonType.String:
				{
					string s = v.text.Trim();
					long l;
					if (long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out l))
						return l;
					double d;
					if (OANumbers.TryParseLoose(s, out d))
						return OANumbers.TruncateToLong(d, def);
					return def;
				}
				default:
					return def;
			}
		}

		/// <summary>
		/// Bool at path ("" reads this value). Accepts true/false, non-zero numbers and the
		/// strings "true", "1", "yes" (true) and "false", "0", "no", "" (false), any case.
		/// Anything else returns def.
		/// </summary>
		public bool Bool(string path = "", bool def = false)
		{
			OAJson v = Find(path);
			if (v == null)
				return def;
			switch (v.type)
			{
				case OAJsonType.Bool:
					return v.boolValue;
				case OAJsonType.Number:
					return v.NumberValue() != 0.0;
				case OAJsonType.String:
				{
					string s = v.text.Trim().ToLowerInvariant();
					if (s == "true" || s == "1" || s == "yes")
						return true;
					if (s == "false" || s == "0" || s == "no" || s == "")
						return false;
					return def;
				}
				default:
					return def;
			}
		}

		/// <summary>Text of the value (see <see cref="Str"/>).</summary>
		public static explicit operator string(OAJson value) { return value == null ? null : value.Str(); }

		/// <summary>Number of the value (see <see cref="Num"/>).</summary>
		public static explicit operator double(OAJson value) { return value == null ? 0.0 : value.Num(); }

		/// <summary>Integer of the value (see <see cref="Int"/>).</summary>
		public static explicit operator long(OAJson value) { return value == null ? 0L : value.Int(); }

		/// <summary>Integer of the value (see <see cref="Int"/>), clamped to the int range.</summary>
		public static explicit operator int(OAJson value)
		{
			long l = value == null ? 0L : value.Int();
			if (l > int.MaxValue) return int.MaxValue;
			if (l < int.MinValue) return int.MinValue;
			return (int)l;
		}

		/// <summary>Bool of the value (see <see cref="Bool"/>).</summary>
		public static explicit operator bool(OAJson value) { return value != null && value.Bool(); }

		// ------------------------------------------------------------------
		// Building (chainable). A null value becomes an object on the first Set and an
		// array on the first Add. The shared missing value is read-only.
		// ------------------------------------------------------------------

		/// <summary>Sets key to a JSON value converted from value (see <see cref="From"/>). Returns this.</summary>
		public OAJson Set(string key, object value)
		{
			EnsureObject();
			Put(key, Convert(value, 0, null));
			return this;
		}

		/// <summary>Sets key unless value is null (Python: if value is not None). Returns this.</summary>
		public OAJson SetOpt(string key, object value)
		{
			if (value == null)
			{
				EnsureObject();
				return this;
			}
			return Set(key, value);
		}

		/// <summary>Sets key to the string value (Python str(value)). Returns this.</summary>
		public OAJson SetStr(string key, string value)
		{
			EnsureObject();
			Put(key, StringValue(value ?? "None"));
			return this;
		}

		/// <summary>
		/// Sets key to Python str() of a typed number parameter: a whole value prints as an
		/// integer ("1", "24500"), anything else as Python prints a float ("16.5"). Returns this.
		/// </summary>
		public OAJson SetStr(string key, double value)
		{
			EnsureObject();
			Put(key, StringValue(OANumbers.NumStr(value)));
			return this;
		}

		/// <summary>Sets key to the integer as a string (Python str(int)). Returns this.</summary>
		public OAJson SetStr(string key, long value)
		{
			EnsureObject();
			Put(key, StringValue(value.ToString(CultureInfo.InvariantCulture)));
			return this;
		}

		/// <summary>Sets key to the integer as a string (Python str(int)). Returns this.</summary>
		public OAJson SetStr(string key, int value)
		{
			return SetStr(key, (long)value);
		}

		/// <summary>Sets key to "True" or "False" (Python str(bool)). Returns this.</summary>
		public OAJson SetStr(string key, bool value)
		{
			EnsureObject();
			Put(key, StringValue(value ? "True" : "False"));
			return this;
		}

		/// <summary>Sets key to Python str() of any value (see <see cref="PyStr"/>). Returns this.</summary>
		public OAJson SetStr(string key, object value)
		{
			EnsureObject();
			Put(key, StringValue(PyStr(value)));
			return this;
		}

		/// <summary>Sets key to the string unless it is null (Python kwargs: str(value) if value is not None). Returns this.</summary>
		public OAJson SetStrOpt(string key, string value)
		{
			EnsureObject();
			if (value != null)
				Put(key, StringValue(value));
			return this;
		}

		/// <summary>Sets key to str() of the number unless it is null (see <see cref="SetStr(string, double)"/>). Returns this.</summary>
		public OAJson SetStrOpt(string key, double? value)
		{
			EnsureObject();
			if (value.HasValue)
				Put(key, StringValue(OANumbers.NumStr(value.Value)));
			return this;
		}

		/// <summary>Sets key to str() of the integer unless it is null. Returns this.</summary>
		public OAJson SetStrOpt(string key, long? value)
		{
			EnsureObject();
			if (value.HasValue)
				Put(key, StringValue(value.Value.ToString(CultureInfo.InvariantCulture)));
			return this;
		}

		/// <summary>Sets key to str() of the integer unless it is null. Returns this.</summary>
		public OAJson SetStrOpt(string key, int? value)
		{
			EnsureObject();
			if (value.HasValue)
				Put(key, StringValue(value.Value.ToString(CultureInfo.InvariantCulture)));
			return this;
		}

		/// <summary>Sets key to "True" or "False" unless it is null. Returns this.</summary>
		public OAJson SetStrOpt(string key, bool? value)
		{
			EnsureObject();
			if (value.HasValue)
				Put(key, StringValue(value.Value ? "True" : "False"));
			return this;
		}

		/// <summary>Sets key to Python str() of the value unless it is null. Returns this.</summary>
		public OAJson SetStrOpt(string key, object value)
		{
			EnsureObject();
			if (value != null)
				Put(key, StringValue(PyStr(value)));
			return this;
		}

		/// <summary>Sets key to a new empty object and returns that object.</summary>
		public OAJson SetObject(string key)
		{
			EnsureObject();
			OAJson child = NewObject();
			Put(key, child);
			return child;
		}

		/// <summary>Sets key to a new empty array and returns that array.</summary>
		public OAJson SetArray(string key)
		{
			EnsureObject();
			OAJson child = NewArray();
			Put(key, child);
			return child;
		}

		/// <summary>Removes a member of an object; true when it existed.</summary>
		public bool Remove(string key)
		{
			CheckWritable();
			int i = IndexOf(key);
			if (i < 0)
				return false;
			keys.RemoveAt(i);
			items.RemoveAt(i);
			RebuildIndex();
			return true;
		}

		/// <summary>Removes the element (array) or member (object) at a position; true when it existed.</summary>
		public bool RemoveAt(int position)
		{
			CheckWritable();
			if ((type != OAJsonType.Array && type != OAJsonType.Object) || position < 0 || position >= items.Count)
				return false;
			items.RemoveAt(position);
			if (type == OAJsonType.Object)
			{
				keys.RemoveAt(position);
				RebuildIndex();
			}
			return true;
		}

		/// <summary>Appends a JSON value converted from value (see <see cref="From"/>) to an array. Returns this.</summary>
		public OAJson Add(object value)
		{
			EnsureArray();
			items.Add(Convert(value, 0, null));
			return this;
		}

		/// <summary>Appends a new empty object to an array and returns that object.</summary>
		public OAJson AddObject()
		{
			EnsureArray();
			OAJson child = NewObject();
			items.Add(child);
			return child;
		}

		/// <summary>Appends a new empty array to an array and returns that array.</summary>
		public OAJson AddArray()
		{
			EnsureArray();
			OAJson child = NewArray();
			items.Add(child);
			return child;
		}

		/// <summary>Turns this value into JSON null.</summary>
		public OAJson Clear()
		{
			CheckWritable();
			type = OAJsonType.Null;
			text = null;
			items = null;
			keys = null;
			index = null;
			numParsed = false;
			return this;
		}

		/// <summary>Returns a deep copy (without the response metadata).</summary>
		public OAJson Clone()
		{
			OAJson c = new OAJson();
			c.type = type;
			c.boolValue = boolValue;
			c.text = text;
			c.numKind = numKind;
			c.numParsed = System.Threading.Volatile.Read(ref numParsed);
			c.numValue = numValue;
			if (items != null)
			{
				c.items = new List<OAJson>(items.Count);
				for (int i = 0; i < items.Count; i++)
					c.items.Add(items[i].Clone());
			}
			if (keys != null)
				c.keys = new List<string>(keys);
			if (index != null)
				c.index = new Dictionary<string, int>(index, StringComparer.Ordinal);
			return c;
		}

		// ------------------------------------------------------------------
		// Output
		// ------------------------------------------------------------------

		/// <summary>Compact one-line JSON. NaN and infinities print as NaN, Infinity, -Infinity.</summary>
		public override string ToString()
		{
			StringBuilder sb = new StringBuilder(64);
			Write(sb, false, 0, 0);
			return sb.ToString();
		}

		/// <summary>Indented JSON, as Python json.dumps(value, indent=2) lays it out.</summary>
		public string Pretty(int indent = 2)
		{
			StringBuilder sb = new StringBuilder(128);
			Write(sb, false, indent < 0 ? 0 : indent, 0);
			return sb.ToString();
		}

		/// <summary>
		/// Strict JSON for the wire: compact, UTF-8 ready. Throws <see cref="OAJsonException"/>
		/// for NaN or an infinity, as Python's HTTP client refuses them.
		/// </summary>
		public string ToWire()
		{
			StringBuilder sb = new StringBuilder(128);
			Write(sb, true, 0, 0);
			return sb.ToString();
		}

		// ------------------------------------------------------------------
		// Python str()
		// ------------------------------------------------------------------

		/// <summary>
		/// Python str() of the value as Python would hold it: null is "None", a bool "True"
		/// or "False", an integer its digits, a double Python's float text ("1.0", "0.1",
		/// "1e-05", "nan"), a decimal its invariant text, a string itself. A JSON number
		/// follows its raw text (an integer literal stays an int, any other a float). Lists
		/// and dicts print as Python prints them ("[1, 'a']", "{'k': 1}").
		/// </summary>
		public static string PyStr(object value)
		{
			if (value == null || value is DBNull)
				return "None";
			string s = value as string;
			if (s != null)
				return s;
			OAJson j = value as OAJson;
			if (j != null)
			{
				if (j.type == OAJsonType.String)
					return j.text;
				StringBuilder sb0 = new StringBuilder();
				j.WritePy(sb0, 0);
				return sb0.ToString();
			}
			if (value is char)
				return value.ToString();
			if (value is bool)
				return (bool)value ? "True" : "False";
			if (value is double)
				return OANumbers.PyRepr((double)value);
			if (value is float)
				return OANumbers.PyRepr((double)(float)value);
			if (value is decimal)
				return ((decimal)value).ToString(CultureInfo.InvariantCulture);
			if (IsInteger(value))
				return System.Convert.ToString(value, CultureInfo.InvariantCulture);
			if (value is Enum)
				return value.ToString();
			OAJson converted = Convert(value, 0, null);
			if (converted.type == OAJsonType.String)
				return converted.text;
			StringBuilder sb = new StringBuilder();
			converted.WritePy(sb, 0);
			return sb.ToString();
		}

		/// <summary>The name Python gives the type of the value it would hold (str, int, float, bool, list, dict, NoneType).</summary>
		public static string PyTypeName(object value)
		{
			if (value == null || value is DBNull)
				return "NoneType";
			OAJson j = value as OAJson;
			if (j != null)
			{
				switch (j.type)
				{
					case OAJsonType.Null: return "NoneType";
					case OAJsonType.Bool: return "bool";
					case OAJsonType.String: return "str";
					case OAJsonType.Array: return "list";
					case OAJsonType.Object: return "dict";
					default:
						if (j.numKind == NumInt) return "int";
						if (j.numKind == NumDecimal) return "Decimal";
						return "float";
				}
			}
			if (value is string || value is char) return "str";
			if (value is bool) return "bool";
			if (value is double || value is float) return "float";
			if (value is decimal) return "Decimal";
			if (IsInteger(value)) return "int";
			if (value is Enum) return "str";
			if (value is IDictionary || DictionaryShape(value.GetType()) != null) return "dict";
			if (value is IEnumerable) return "list";
			return "dict";
		}

		/// <summary>
		/// Python repr() of a string, as Python's error texts quote values ("'abc'", "\"it's\""):
		/// single quotes unless the text holds a single quote and no double quote; backslash,
		/// the quote, \n, \r, \t and the other ASCII control characters are escaped. Null gives
		/// "None". Python also escapes non-printable non-ASCII characters (for example U+00A0 and U+2028);
		/// this helper leaves them as they are.
		/// </summary>
		public static string PyRepr(string value)
		{
			if (value == null)
				return "None";
			StringBuilder sb = new StringBuilder(value.Length + 2);
			AppendPyRepr(sb, value);
			return sb.ToString();
		}

		// ------------------------------------------------------------------
		// Internals used by the SDK
		// ------------------------------------------------------------------

		/// <summary>True when this number was written as an integer literal (Python int).</summary>
		internal bool IsIntegerNumber { get { return type == OAJsonType.Number && numKind == NumInt; } }

		internal static OAJson StringValue(string s)
		{
			OAJson j = new OAJson();
			if (s == null)
				return j;
			j.type = OAJsonType.String;
			j.text = s;
			return j;
		}

		internal static OAJson NumberRaw(string raw, byte kind)
		{
			OAJson j = new OAJson();
			j.type = OAJsonType.Number;
			j.text = raw;
			j.numKind = kind;
			return j;
		}

		internal static OAJson BoolValue(bool b)
		{
			OAJson j = new OAJson();
			j.type = OAJsonType.Bool;
			j.boolValue = b;
			return j;
		}

		/// <summary>Appends (or replaces in place) a member without converting the value. Used by the SDK.</summary>
		internal void PutRaw(string key, OAJson value)
		{
			EnsureObject();
			Put(key, value ?? new OAJson());
		}

		/// <summary>Appends a member at the end even when the key exists elsewhere (Python setdefault semantics need the check first).</summary>
		internal void AppendRaw(OAJson value)
		{
			EnsureArray();
			items.Add(value ?? new OAJson());
		}

		// The parsed double is cached. Two threads reading at once may both parse and both
		// store the same value; the flag is published after the value, so a reader that
		// sees it set also sees the value.
		private double NumberValue()
		{
			if (System.Threading.Volatile.Read(ref numParsed))
				return numValue;
			double d;
			if (!OANumbers.TryParseJsonNumber(text, out d))
				d = 0.0;
			numValue = d;
			System.Threading.Volatile.Write(ref numParsed, true);
			return d;
		}

		private void CheckWritable()
		{
			if (frozen)
				throw new InvalidOperationException("This is the shared read-only value returned for a missing member or index; it cannot be changed. Build a new OAJson instead.");
		}

		private void MakeObject()
		{
			type = OAJsonType.Object;
			items = new List<OAJson>();
			keys = new List<string>();
			index = null;
		}

		private void MakeArray()
		{
			type = OAJsonType.Array;
			items = new List<OAJson>();
			keys = null;
			index = null;
		}

		private void EnsureObject()
		{
			CheckWritable();
			if (type == OAJsonType.Null)
				MakeObject();
			else if (type != OAJsonType.Object)
				throw new InvalidOperationException("Set needs a JSON object, but this value is " + type + ".");
		}

		private void EnsureArray()
		{
			CheckWritable();
			if (type == OAJsonType.Null)
				MakeArray();
			else if (type != OAJsonType.Array)
				throw new InvalidOperationException("Add needs a JSON array, but this value is " + type + ".");
		}

		// A lookup only reads: the key index of a large object is built by the writers
		// (Put, Remove, RemoveAt) and copied by Clone, never on a read, so concurrent
		// reads of one value are safe.
		private int IndexOf(string key)
		{
			if (type != OAJsonType.Object || key == null)
				return -1;
			Dictionary<string, int> map = index;
			if (map != null)
			{
				int found;
				return map.TryGetValue(key, out found) ? found : -1;
			}
			for (int i = 0; i < keys.Count; i++)
				if (string.Equals(keys[i], key, StringComparison.Ordinal))
					return i;
			return -1;
		}

		// Holds the index exactly when the object has more than IndexThreshold keys.
		private void RebuildIndex()
		{
			if (keys == null || keys.Count <= IndexThreshold)
			{
				index = null;
				return;
			}
			Dictionary<string, int> map = new Dictionary<string, int>(keys.Count, StringComparer.Ordinal);
			for (int i = 0; i < keys.Count; i++)
				map[keys[i]] = i;
			index = map;
		}

		private void Put(string key, OAJson value)
		{
			if (key == null)
				key = "null";
			int i = IndexOf(key);
			if (i >= 0)
			{
				items[i] = value;
				return;
			}
			keys.Add(key);
			items.Add(value);
			if (index != null)
				index[key] = keys.Count - 1;
			else if (keys.Count > IndexThreshold)
				RebuildIndex();
		}

		private OAJson Find(string path)
		{
			if (string.IsNullOrEmpty(path))
				return IsMissing ? null : this;
			OAJson cur = this;
			int n = path.Length;
			int i = 0;
			while (i < n)
			{
				if (cur == null || cur.IsMissing)
					return null;
				char c = path[i];
				if (c == '.')
				{
					i++;
					continue;
				}
				string seg;
				bool bracket = false;
				if (c == '[')
				{
					int close = path.IndexOf(']', i + 1);
					if (close < 0)
						return null;
					seg = path.Substring(i + 1, close - i - 1);
					i = close + 1;
					bracket = true;
				}
				else
				{
					int j = i;
					while (j < n && path[j] != '.' && path[j] != '[')
						j++;
					seg = path.Substring(i, j - i);
					i = j;
				}
				cur = cur.Step(seg, bracket);
			}
			if (cur == null || cur.IsMissing)
				return null;
			return cur;
		}

		private OAJson Step(string seg, bool bracket)
		{
			if (type == OAJsonType.Array)
			{
				int pos;
				if (int.TryParse(seg, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out pos))
				{
					if (pos < 0)
						pos += items.Count;
					if (pos >= 0 && pos < items.Count)
						return items[pos];
				}
				return null;
			}
			if (type == OAJsonType.Object)
			{
				int k = IndexOf(seg);
				if (k >= 0)
					return items[k];
				if (bracket)
				{
					int pos;
					if (int.TryParse(seg, NumberStyles.None, CultureInfo.InvariantCulture, out pos) && pos < items.Count)
						return items[pos];
				}
				return null;
			}
			return null;
		}

		// ------------------------------------------------------------------
		// Writer
		// ------------------------------------------------------------------

		private void Write(StringBuilder sb, bool strict, int indent, int level)
		{
			if (level > MaxDepth)
				throw new OAJsonException("Maximum JSON nesting depth exceeded");
			switch (type)
			{
				case OAJsonType.Null:
					sb.Append("null");
					return;
				case OAJsonType.Bool:
					sb.Append(boolValue ? "true" : "false");
					return;
				case OAJsonType.Number:
					if (strict && (text == "NaN" || text == "Infinity" || text == "-Infinity"))
						throw new OAJsonException("Out of range float values are not JSON compliant: " + (text == "NaN" ? "nan" : (text == "Infinity" ? "inf" : "-inf")));
					sb.Append(text);
					return;
				case OAJsonType.String:
					AppendQuoted(sb, text);
					return;
				case OAJsonType.Array:
				case OAJsonType.Object:
				{
					bool obj = type == OAJsonType.Object;
					int n = items.Count;
					sb.Append(obj ? '{' : '[');
					if (n == 0)
					{
						sb.Append(obj ? '}' : ']');
						return;
					}
					for (int i = 0; i < n; i++)
					{
						if (i > 0)
							sb.Append(',');
						if (indent > 0)
						{
							sb.Append('\n');
							sb.Append(' ', indent * (level + 1));
						}
						if (obj)
						{
							AppendQuoted(sb, keys[i]);
							sb.Append(indent > 0 ? ": " : ":");
						}
						items[i].Write(sb, strict, indent, level + 1);
					}
					if (indent > 0)
					{
						sb.Append('\n');
						sb.Append(' ', indent * level);
					}
					sb.Append(obj ? '}' : ']');
					return;
				}
			}
		}

		// Python repr() of the value it would hold (used by PyStr for containers).
		private void WritePy(StringBuilder sb, int level)
		{
			if (level > MaxDepth)
				throw new OAJsonException("Maximum JSON nesting depth exceeded");
			switch (type)
			{
				case OAJsonType.Null:
					sb.Append("None");
					return;
				case OAJsonType.Bool:
					sb.Append(boolValue ? "True" : "False");
					return;
				case OAJsonType.Number:
					sb.Append(PyNumberText());
					return;
				case OAJsonType.String:
					if (level == 0)
						sb.Append(text);
					else
						AppendPyRepr(sb, text);
					return;
				case OAJsonType.Array:
					sb.Append('[');
					for (int i = 0; i < items.Count; i++)
					{
						if (i > 0)
							sb.Append(", ");
						items[i].WritePy(sb, level + 1);
					}
					sb.Append(']');
					return;
				case OAJsonType.Object:
					sb.Append('{');
					for (int i = 0; i < items.Count; i++)
					{
						if (i > 0)
							sb.Append(", ");
						AppendPyRepr(sb, keys[i]);
						sb.Append(": ");
						items[i].WritePy(sb, level + 1);
					}
					sb.Append('}');
					return;
			}
		}

		// str() of a number as Python holds it after json.loads (int, float) or as a Decimal.
		private string PyNumberText()
		{
			if (numKind == NumDecimal)
				return text;
			if (numKind == NumInt)
			{
				string t = text;
				bool allZero = true;
				for (int i = 0; i < t.Length; i++)
					if (t[i] != '-' && t[i] != '0')
					{
						allZero = false;
						break;
					}
				return allZero ? "0" : t;
			}
			return OANumbers.PyRepr(NumberValue());
		}

		internal static void AppendQuoted(StringBuilder sb, string s)
		{
			sb.Append('"');
			int n = s.Length;
			for (int i = 0; i < n; i++)
			{
				char c = s[i];
				switch (c)
				{
					case '"': sb.Append("\\\""); break;
					case '\\': sb.Append("\\\\"); break;
					case '\n': sb.Append("\\n"); break;
					case '\r': sb.Append("\\r"); break;
					case '\t': sb.Append("\\t"); break;
					case '\b': sb.Append("\\b"); break;
					case '\f': sb.Append("\\f"); break;
					default:
						if (c < 0x20)
						{
							AppendHex4(sb, c);
						}
						else if (char.IsSurrogate(c))
						{
							// a valid pair is kept as text; a lone surrogate is escaped so the
							// UTF-8 body stays valid
							if (char.IsHighSurrogate(c) && i + 1 < n && char.IsLowSurrogate(s[i + 1]))
							{
								sb.Append(c);
								sb.Append(s[i + 1]);
								i++;
							}
							else
							{
								AppendHex4(sb, c);
							}
						}
						else
						{
							sb.Append(c);
						}
						break;
				}
			}
			sb.Append('"');
		}

		private static void AppendHex4(StringBuilder sb, char c)
		{
			const string hex = "0123456789abcdef";
			sb.Append("\\u");
			sb.Append(hex[(c >> 12) & 0xF]);
			sb.Append(hex[(c >> 8) & 0xF]);
			sb.Append(hex[(c >> 4) & 0xF]);
			sb.Append(hex[c & 0xF]);
		}

		private static void AppendPyRepr(StringBuilder sb, string s)
		{
			char quote = (s.IndexOf('\'') >= 0 && s.IndexOf('"') < 0) ? '"' : '\'';
			sb.Append(quote);
			foreach (char c in s)
			{
				if (c == quote || c == '\\')
				{
					sb.Append('\\');
					sb.Append(c);
				}
				else if (c == '\n') sb.Append("\\n");
				else if (c == '\r') sb.Append("\\r");
				else if (c == '\t') sb.Append("\\t");
				else if (c < 0x20 || c == 0x7f)
					sb.Append("\\x").Append(((int)c).ToString("x2", CultureInfo.InvariantCulture));
				else
					sb.Append(c);
			}
			sb.Append(quote);
		}

		// ------------------------------------------------------------------
		// .NET value conversion
		// ------------------------------------------------------------------

		private sealed class Member
		{
			internal string Name;
			internal PropertyInfo Property;
			internal FieldInfo Field;
		}

		private static readonly ConcurrentDictionary<Type, Member[]> memberCache = new ConcurrentDictionary<Type, Member[]>();
		private static readonly ConcurrentDictionary<Type, Type> dictionaryShapeCache = new ConcurrentDictionary<Type, Type>();

		private static bool IsInteger(object value)
		{
			return value is int || value is long || value is short || value is byte
				|| value is sbyte || value is ushort || value is uint || value is ulong;
		}

		private static OAJson Convert(object value, int depth, List<object> stack)
		{
			if (depth > MaxDepth)
				throw new OAJsonException("Maximum JSON nesting depth exceeded");
			if (value == null || value is DBNull)
				return new OAJson();
			OAJson j = value as OAJson;
			if (j != null)
				return j.IsMissing ? new OAJson() : j.Clone();
			string s = value as string;
			if (s != null)
				return StringValue(s);
			if (value is bool)
				return BoolValue((bool)value);
			if (value is char)
				return StringValue(value.ToString());
			if (value is double)
				return NumberRaw(OANumbers.JsonFloat((double)value), NumFloat);
			if (value is float)
				return NumberRaw(OANumbers.JsonFloat((double)(float)value), NumFloat);
			if (value is decimal)
				return NumberRaw(((decimal)value).ToString(CultureInfo.InvariantCulture), NumDecimal);
			if (IsInteger(value))
				return NumberRaw(System.Convert.ToString(value, CultureInfo.InvariantCulture), NumInt);
			if (value is Enum)
				return StringValue(value.ToString());

			Type t = value.GetType();
			if (value is Delegate || value is Type || value is MemberInfo)
				throw NotSerializable(t);

			// containers and objects: guard against cycles
			if (stack == null)
				stack = new List<object>();
			for (int i = 0; i < stack.Count; i++)
				if (ReferenceEquals(stack[i], value))
					throw new OAJsonException("Circular reference detected");
			stack.Add(value);
			try
			{
				IDictionary dict = value as IDictionary;
				if (dict != null)
				{
					OAJson o = NewObject();
					foreach (DictionaryEntry e in dict)
						o.Put(KeyText(e.Key), Convert(e.Value, depth + 1, stack));
					return o;
				}
				Type kv = DictionaryShape(t);
				if (kv != null)
				{
					PropertyInfo keyProp = kv.GetProperty("Key");
					PropertyInfo valueProp = kv.GetProperty("Value");
					OAJson o = NewObject();
					foreach (object pair in (IEnumerable)value)
						o.Put(KeyText(keyProp.GetValue(pair, null)), Convert(valueProp.GetValue(pair, null), depth + 1, stack));
					return o;
				}
				IEnumerable seq = value as IEnumerable;
				if (seq != null)
				{
					OAJson a = NewArray();
					foreach (object item in seq)
						a.items.Add(Convert(item, depth + 1, stack));
					return a;
				}
				if (IsFrameworkType(t))
					throw NotSerializable(t);
				Member[] members = memberCache.GetOrAdd(t, BuildMembers);
				OAJson obj = NewObject();
				for (int i = 0; i < members.Length; i++)
				{
					Member m = members[i];
					object v = m.Property != null ? m.Property.GetValue(value, null) : m.Field.GetValue(value);
					obj.Put(m.Name, Convert(v, depth + 1, stack));
				}
				return obj;
			}
			finally
			{
				stack.RemoveAt(stack.Count - 1);
			}
		}

		private static OAJsonException NotSerializable(Type t)
		{
			return new OAJsonException("Object of type " + t.Name + " is not JSON serializable");
		}

		private static bool IsFrameworkType(Type t)
		{
			string ns = t.Namespace ?? "";
			return ns == "System" || ns.StartsWith("System.", StringComparison.Ordinal)
				|| ns == "Microsoft" || ns.StartsWith("Microsoft.", StringComparison.Ordinal)
				|| t.IsPointer || t.IsCOMObject;
		}

		private static Type DictionaryShape(Type t)
		{
			return dictionaryShapeCache.GetOrAdd(t, FindDictionaryShape);
		}

		// KeyValuePair<K,V> type when t is a generic dictionary that is not an IDictionary.
		private static Type FindDictionaryShape(Type t)
		{
			if (typeof(IDictionary).IsAssignableFrom(t))
				return null;
			foreach (Type itf in t.GetInterfaces())
			{
				if (!itf.IsGenericType)
					continue;
				Type def = itf.GetGenericTypeDefinition();
				if (def == typeof(IDictionary<,>) || def == typeof(IReadOnlyDictionary<,>))
					return typeof(KeyValuePair<,>).MakeGenericType(itf.GetGenericArguments());
			}
			return null;
		}

		private static Member[] BuildMembers(Type t)
		{
			List<Member> list = new List<Member>();
			foreach (PropertyInfo p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
			{
				if (!p.CanRead || p.GetIndexParameters().Length > 0 || p.GetGetMethod() == null)
					continue;
				list.Add(new Member { Name = p.Name, Property = p });
			}
			foreach (FieldInfo f in t.GetFields(BindingFlags.Public | BindingFlags.Instance))
				list.Add(new Member { Name = f.Name, Field = f });
			return list.ToArray();
		}

		// Python json.dumps turns int, float, bool and None keys into text.
		private static string KeyText(object key)
		{
			if (key == null)
				return "null";
			string s = key as string;
			if (s != null)
				return s;
			if (key is bool)
				return (bool)key ? "true" : "false";
			if (key is double)
				return OANumbers.JsonFloat((double)key);
			if (key is float)
				return OANumbers.JsonFloat((double)(float)key);
			OAJson j = key as OAJson;
			if (j != null)
				return j.type == OAJsonType.String || j.type == OAJsonType.Number ? j.text : j.ToString();
			return System.Convert.ToString(key, CultureInfo.InvariantCulture);
		}

		// ------------------------------------------------------------------
		// Parser
		// ------------------------------------------------------------------

		private sealed class Parser
		{
			private readonly string s;
			private readonly int n;
			private int pos;

			internal Parser(string text)
			{
				s = text;
				n = text.Length;
				pos = 0;
				if (n > 0 && s[0] == '\uFEFF')
					pos = 1;
			}

			internal OAJson ParseDocument()
			{
				SkipWs();
				if (pos >= n)
					throw Error("Expecting value");
				OAJson v = ParseValue(0);
				SkipWs();
				if (pos < n)
					throw Error("Extra data");
				return v;
			}

			private OAJsonException Error(string what)
			{
				return new OAJsonException(what + " at char " + pos.ToString(CultureInfo.InvariantCulture), pos);
			}

			private void SkipWs()
			{
				while (pos < n)
				{
					char c = s[pos];
					if (c == ' ' || c == '\t' || c == '\n' || c == '\r')
						pos++;
					else
						break;
				}
			}

			private bool Match(string word)
			{
				if (string.CompareOrdinal(s, pos, word, 0, word.Length) == 0 && pos + word.Length <= n)
				{
					pos += word.Length;
					return true;
				}
				return false;
			}

			private OAJson ParseValue(int depth)
			{
				if (depth > MaxDepth)
					throw Error("Maximum nesting depth exceeded");
				if (pos >= n)
					throw Error("Expecting value");
				char c = s[pos];
				switch (c)
				{
					case '{':
						return ParseObject(depth);
					case '[':
						return ParseArray(depth);
					case '"':
						return StringValue(ParseString());
					case 't':
						if (Match("true")) return BoolValue(true);
						break;
					case 'f':
						if (Match("false")) return BoolValue(false);
						break;
					case 'n':
						if (Match("null")) return new OAJson();
						break;
					case 'N':
						if (Match("NaN")) return NumberRaw("NaN", NumFloat);
						break;
					case 'I':
						if (Match("Infinity")) return NumberRaw("Infinity", NumFloat);
						break;
					case '-':
						if (pos + 1 < n && s[pos + 1] == 'I')
						{
							if (Match("-Infinity")) return NumberRaw("-Infinity", NumFloat);
							break;
						}
						return ParseNumber();
					default:
						if (c >= '0' && c <= '9')
							return ParseNumber();
						break;
				}
				throw Error("Expecting value");
			}

			private OAJson ParseObject(int depth)
			{
				pos++; // {
				OAJson o = NewObject();
				SkipWs();
				if (pos < n && s[pos] == '}')
				{
					pos++;
					return o;
				}
				while (true)
				{
					SkipWs();
					if (pos >= n || s[pos] != '"')
						throw Error("Expecting property name enclosed in double quotes");
					string key = ParseString();
					SkipWs();
					if (pos >= n || s[pos] != ':')
						throw Error("Expecting ':' delimiter");
					pos++;
					SkipWs();
					OAJson v = ParseValue(depth + 1);
					o.Put(key, v);
					SkipWs();
					if (pos >= n)
						throw Error("Expecting ',' delimiter");
					char c = s[pos];
					if (c == ',')
					{
						pos++;
						continue;
					}
					if (c == '}')
					{
						pos++;
						return o;
					}
					throw Error("Expecting ',' delimiter");
				}
			}

			private OAJson ParseArray(int depth)
			{
				pos++; // [
				OAJson a = NewArray();
				SkipWs();
				if (pos < n && s[pos] == ']')
				{
					pos++;
					return a;
				}
				while (true)
				{
					SkipWs();
					a.items.Add(ParseValue(depth + 1));
					SkipWs();
					if (pos >= n)
						throw Error("Expecting ',' delimiter");
					char c = s[pos];
					if (c == ',')
					{
						pos++;
						continue;
					}
					if (c == ']')
					{
						pos++;
						return a;
					}
					throw Error("Expecting ',' delimiter");
				}
			}

			private string ParseString()
			{
				pos++; // opening quote
				StringBuilder sb = null;
				int start = pos;
				while (true)
				{
					if (pos >= n)
						throw Error("Unterminated string");
					char c = s[pos];
					if (c == '"')
					{
						string result;
						if (sb == null)
							result = s.Substring(start, pos - start);
						else
						{
							sb.Append(s, start, pos - start);
							result = sb.ToString();
						}
						pos++;
						return result;
					}
					if (c < 0x20)
						throw Error("Invalid control character in string");
					if (c != '\\')
					{
						pos++;
						continue;
					}
					if (sb == null)
						sb = new StringBuilder();
					sb.Append(s, start, pos - start);
					pos++;
					if (pos >= n)
						throw Error("Unterminated string");
					char e = s[pos];
					switch (e)
					{
						case '"': sb.Append('"'); break;
						case '\\': sb.Append('\\'); break;
						case '/': sb.Append('/'); break;
						case 'b': sb.Append('\b'); break;
						case 'f': sb.Append('\f'); break;
						case 'n': sb.Append('\n'); break;
						case 'r': sb.Append('\r'); break;
						case 't': sb.Append('\t'); break;
						case 'u':
						{
							if (pos + 4 >= n)
								throw Error("Invalid \\uXXXX escape");
							int code = 0;
							for (int k = 1; k <= 4; k++)
							{
								int h = HexValue(s[pos + k]);
								if (h < 0)
									throw Error("Invalid \\uXXXX escape");
								code = (code << 4) | h;
							}
							sb.Append((char)code);
							pos += 4;
							break;
						}
						default:
							throw Error("Invalid \\escape");
					}
					pos++;
					start = pos;
				}
			}

			private static int HexValue(char c)
			{
				if (c >= '0' && c <= '9') return c - '0';
				if (c >= 'a' && c <= 'f') return c - 'a' + 10;
				if (c >= 'A' && c <= 'F') return c - 'A' + 10;
				return -1;
			}

			private OAJson ParseNumber()
			{
				int start = pos;
				bool isFloat = false;
				if (s[pos] == '-')
					pos++;
				if (pos >= n)
					throw Error("Expecting value");
				if (s[pos] == '0')
				{
					pos++;
				}
				else if (s[pos] >= '1' && s[pos] <= '9')
				{
					while (pos < n && s[pos] >= '0' && s[pos] <= '9')
						pos++;
				}
				else
				{
					throw Error("Expecting value");
				}
				if (pos + 1 < n && s[pos] == '.' && s[pos + 1] >= '0' && s[pos + 1] <= '9')
				{
					isFloat = true;
					pos++;
					while (pos < n && s[pos] >= '0' && s[pos] <= '9')
						pos++;
				}
				if (pos < n && (s[pos] == 'e' || s[pos] == 'E'))
				{
					int save = pos;
					pos++;
					if (pos < n && (s[pos] == '+' || s[pos] == '-'))
						pos++;
					if (pos < n && s[pos] >= '0' && s[pos] <= '9')
					{
						isFloat = true;
						while (pos < n && s[pos] >= '0' && s[pos] <= '9')
							pos++;
					}
					else
					{
						// Python's scanner stops before an incomplete exponent
						pos = save;
					}
				}
				return NumberRaw(s.Substring(start, pos - start), isFloat ? NumFloat : NumInt);
			}
		}
	}

	/// <summary>
	/// Number text helpers shared by the SDK: Python float text (shortest round-trip digits,
	/// computed exactly as CPython's repr does) and correctly rounded parsing. .NET Framework's
	/// own 16 and 17 digit formatting and double.Parse are not exact, so neither decides a result.
	/// </summary>
	public static class OANumbers
	{
		private static readonly double[] pow10 = BuildPow10();

		private static double[] BuildPow10()
		{
			double[] p = new double[23];
			p[0] = 1.0;
			for (int i = 1; i < p.Length; i++)
				p[i] = p[i - 1] * 10.0;
			return p;
		}

		/// <summary>
		/// Python str() of a typed number parameter: a whole value below 1e16 prints as an
		/// integer ("1", "-5", "24500"), as Python prints the int a caller passes; any other
		/// value prints as Python prints a float ("16.5", "0.05", "nan").
		/// </summary>
		public static string NumStr(double value)
		{
			if (!double.IsNaN(value) && !double.IsInfinity(value) && Math.Floor(value) == value && Math.Abs(value) < 1e16)
				return ((long)value).ToString(CultureInfo.InvariantCulture);
			return PyRepr(value);
		}

		/// <summary>Python repr() of a float: the shortest text that reads back as the same double ("0.1", "100.0", "1e-05", "nan", "inf").</summary>
		public static string PyRepr(double value)
		{
			if (double.IsNaN(value))
				return "nan";
			if (double.IsPositiveInfinity(value))
				return "inf";
			if (double.IsNegativeInfinity(value))
				return "-inf";
			bool neg = BitConverter.DoubleToInt64Bits(value) < 0;
			if (value == 0.0)
				return neg ? "-0.0" : "0.0";
			string digits;
			int decpt;
			ShortestDigits(Math.Abs(value), out digits, out decpt);
			StringBuilder sb = new StringBuilder(32);
			if (neg)
				sb.Append('-');
			int nd = digits.Length;
			if (decpt > -4 && decpt <= 16)
			{
				if (decpt <= 0)
				{
					sb.Append("0.");
					sb.Append('0', -decpt);
					sb.Append(digits);
				}
				else if (decpt >= nd)
				{
					sb.Append(digits);
					sb.Append('0', decpt - nd);
					sb.Append(".0");
				}
				else
				{
					sb.Append(digits, 0, decpt);
					sb.Append('.');
					sb.Append(digits, decpt, nd - decpt);
				}
			}
			else
			{
				sb.Append(digits[0]);
				if (nd > 1)
				{
					sb.Append('.');
					sb.Append(digits, 1, nd - 1);
				}
				int e = decpt - 1;
				sb.Append('e');
				sb.Append(e < 0 ? '-' : '+');
				int ae = Math.Abs(e);
				if (ae < 10)
					sb.Append('0');
				sb.Append(ae.ToString(CultureInfo.InvariantCulture));
			}
			return sb.ToString();
		}

		/// <summary>JSON text of a double as Python's json module writes it (Python repr; NaN, Infinity, -Infinity for the specials).</summary>
		public static string JsonFloat(double value)
		{
			if (double.IsNaN(value))
				return "NaN";
			if (double.IsPositiveInfinity(value))
				return "Infinity";
			if (double.IsNegativeInfinity(value))
				return "-Infinity";
			return PyRepr(value);
		}

		// Shortest round-trip digits of a positive finite double (Burger and Dybvig's
		// free-format algorithm with exact integers, round-half-even boundaries, a tie in the
		// last digit going to the even digit, as CPython's dtoa mode 0). The value is
		// 0.DIGITS x 10^decpt.
		private static void ShortestDigits(double v, out string digits, out int decpt)
		{
			long bits = BitConverter.DoubleToInt64Bits(v);
			int be = (int)((bits >> 52) & 0x7FF);
			ulong frac = (ulong)bits & 0xFFFFFFFFFFFFFUL;
			ulong f;
			int e;
			if (be == 0)
			{
				f = frac;
				e = -1074;
			}
			else
			{
				f = frac | (1UL << 52);
				e = be - 1075;
			}
			bool even = (f & 1UL) == 0;
			bool unequalGaps = frac == 0 && be > 1;
			OABigNum r, s, mp, mm;
			if (e >= 0)
			{
				if (!unequalGaps)
				{
					r = OABigNum.From(f).ShiftLeft(e + 1);
					s = OABigNum.From(2);
					mp = OABigNum.From(1).ShiftLeft(e);
					mm = OABigNum.From(1).ShiftLeft(e);
				}
				else
				{
					r = OABigNum.From(f).ShiftLeft(e + 2);
					s = OABigNum.From(4);
					mp = OABigNum.From(1).ShiftLeft(e + 1);
					mm = OABigNum.From(1).ShiftLeft(e);
				}
			}
			else
			{
				if (!unequalGaps)
				{
					r = OABigNum.From(f).ShiftLeft(1);
					s = OABigNum.From(1).ShiftLeft(1 - e);
					mp = OABigNum.From(1);
					mm = OABigNum.From(1);
				}
				else
				{
					r = OABigNum.From(f).ShiftLeft(2);
					s = OABigNum.From(1).ShiftLeft(2 - e);
					mp = OABigNum.From(2);
					mm = OABigNum.From(1);
				}
			}
			int k = (int)Math.Ceiling(Math.Log10(v) - 1e-10);
			if (k >= 0)
				s.MulPow10(k);
			else
			{
				r.MulPow10(-k);
				mp.MulPow10(-k);
				mm.MulPow10(-k);
			}
			// fix the estimate: the high end of the interval must lie in (0.1, 1] (scaled)
			while (true)
			{
				int c = OABigNum.Compare(OABigNum.Sum(r, mp), s);
				if (even ? c >= 0 : c > 0)
				{
					s.MulSmall(10);
					k++;
					continue;
				}
				int c10 = OABigNum.Compare(OABigNum.Sum(r, mp).MulSmall(10), s);
				if (even ? c10 < 0 : c10 <= 0)
				{
					r.MulSmall(10);
					mp.MulSmall(10);
					mm.MulSmall(10);
					k--;
					continue;
				}
				break;
			}
			StringBuilder sb = new StringBuilder(20);
			while (true)
			{
				r.MulSmall(10);
				mp.MulSmall(10);
				mm.MulSmall(10);
				int d = 0;
				while (OABigNum.Compare(r, s) >= 0)
				{
					r.Sub(s);
					d++;
				}
				int lowCmp = OABigNum.Compare(r, mm);
				bool tc1 = even ? lowCmp <= 0 : lowCmp < 0;
				int highCmp = OABigNum.Compare(OABigNum.Sum(r, mp), s);
				bool tc2 = even ? highCmp >= 0 : highCmp > 0;
				if (!tc1 && !tc2)
				{
					sb.Append((char)('0' + d));
					continue;
				}
				if (tc1 && !tc2)
					sb.Append((char)('0' + d));
				else if (!tc1)
					sb.Append((char)('0' + d + 1));
				else
				{
					int half = OABigNum.Compare(r.Clone().ShiftLeft(1), s);
					if (half < 0 || (half == 0 && (d & 1) == 0))
						sb.Append((char)('0' + d));
					else
						sb.Append((char)('0' + d + 1));
				}
				break;
			}
			digits = sb.ToString();
			decpt = k;
		}

		/// <summary>
		/// Parses JSON number text (and NaN, Infinity, -Infinity) to the correctly rounded
		/// double, as Python's float() does. Mantissas of up to 15 significant digits (every
		/// price) take an exact fast path.
		/// </summary>
		public static bool TryParseJsonNumber(string text, out double value)
		{
			value = 0.0;
			if (string.IsNullOrEmpty(text))
				return false;
			if (text == "NaN")
			{
				value = double.NaN;
				return true;
			}
			if (text == "Infinity")
			{
				value = double.PositiveInfinity;
				return true;
			}
			if (text == "-Infinity")
			{
				value = double.NegativeInfinity;
				return true;
			}
			int n = text.Length;
			int i = 0;
			bool neg = false;
			if (text[i] == '-' || text[i] == '+')
			{
				neg = text[i] == '-';
				i++;
			}
			StringBuilder digits = new StringBuilder(24);
			int fracCount = 0;
			bool anyDigit = false;
			while (i < n && text[i] >= '0' && text[i] <= '9')
			{
				anyDigit = true;
				if (digits.Length > 0 || text[i] != '0')
					digits.Append(text[i]);
				i++;
			}
			if (i < n && text[i] == '.')
			{
				i++;
				while (i < n && text[i] >= '0' && text[i] <= '9')
				{
					anyDigit = true;
					fracCount++;
					if (digits.Length > 0 || text[i] != '0')
						digits.Append(text[i]);
					i++;
				}
			}
			if (!anyDigit)
				return false;
			long exp = 0;
			if (i < n && (text[i] == 'e' || text[i] == 'E'))
			{
				i++;
				bool eneg = false;
				if (i < n && (text[i] == '+' || text[i] == '-'))
				{
					eneg = text[i] == '-';
					i++;
				}
				if (i >= n || text[i] < '0' || text[i] > '9')
					return false;
				while (i < n && text[i] >= '0' && text[i] <= '9')
				{
					if (exp < 100000000)
						exp = exp * 10 + (text[i] - '0');
					i++;
				}
				if (eneg)
					exp = -exp;
			}
			if (i != n)
				return false;
			// digits holds the significant digits; the value is digits x 10^exp10
			long exp10 = exp - fracCount;
			int end = digits.Length;
			while (end > 0 && digits[end - 1] == '0')
			{
				end--;
				exp10++;
			}
			digits.Length = end;
			if (end == 0)
			{
				value = neg ? -0.0 : 0.0;
				return true;
			}
			if (end + exp10 > 310)
			{
				value = neg ? double.NegativeInfinity : double.PositiveInfinity;
				return true;
			}
			if (end + exp10 < -330)
			{
				value = neg ? -0.0 : 0.0;
				return true;
			}
			string ds = digits.ToString();
			int e10 = (int)exp10;
			if (end <= 15)
			{
				double m = (double)ulong.Parse(ds, NumberStyles.None, CultureInfo.InvariantCulture);
				if (e10 >= 0 && e10 <= 22)
				{
					value = m * pow10[e10];
					if (neg) value = -value;
					return true;
				}
				if (e10 < 0 && e10 >= -22)
				{
					value = m / pow10[-e10];
					if (neg) value = -value;
					return true;
				}
				// m has end digits; m * 10^j stays exact while it has at most 15 digits
				if (e10 > 22 && e10 <= 22 + (15 - end))
				{
					value = (m * pow10[e10 - 22]) * pow10[22];
					if (neg) value = -value;
					return true;
				}
			}
			value = SlowParse(ds, e10);
			if (neg)
				value = -value;
			return true;
		}

		// Correct rounding of digits x 10^e10 (a positive value): start from double.Parse and
		// step one double at a time while the decimal value lies beyond a rounding midpoint,
		// comparing with exact integers.
		private static double SlowParse(string digits, int e10)
		{
			double x;
			try
			{
				x = double.Parse(digits + "E" + e10.ToString(CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);
			}
			catch (OverflowException)
			{
				x = double.MaxValue;
			}
			if (double.IsInfinity(x))
				x = double.MaxValue;
			if (x == 0.0)
				x = double.Epsilon;
			OABigNum d = OABigNum.FromDecimal(digits);
			for (int iter = 0; iter < 128; iter++)
			{
				long bits = BitConverter.DoubleToInt64Bits(x);
				int be = (int)((bits >> 52) & 0x7FF);
				ulong frac = (ulong)bits & 0xFFFFFFFFFFFFFUL;
				ulong m;
				int e;
				if (be == 0)
				{
					m = frac;
					e = -1074;
				}
				else
				{
					m = frac | (1UL << 52);
					e = be - 1075;
				}
				bool odd = (m & 1UL) == 1;
				// upper midpoint: (2m + 1) x 2^(e - 1)
				int up = CompareDecimal(d, e10, 2 * m + 1, e - 1);
				if (up > 0 || (up == 0 && odd))
				{
					if (x == double.MaxValue)
						return double.PositiveInfinity;
					x = BitConverter.Int64BitsToDouble(bits + 1);
					continue;
				}
				// lower midpoint: (2m - 1) x 2^(e - 1), or (4m - 1) x 2^(e - 2) at the start of a binade
				int low = (frac == 0 && be > 1)
					? CompareDecimal(d, e10, 4 * m - 1, e - 2)
					: CompareDecimal(d, e10, 2 * m - 1, e - 1);
				if (low < 0 || (low == 0 && odd))
				{
					if (bits <= 1)
						return 0.0;
					x = BitConverter.Int64BitsToDouble(bits - 1);
					continue;
				}
				return x;
			}
			return x;
		}

		// Compares digits x 10^e10 with a x 2^b.
		private static int CompareDecimal(OABigNum digits, int e10, ulong a, int b)
		{
			OABigNum left = digits.Clone();
			OABigNum right = OABigNum.From(a);
			if (e10 >= 0)
				left.MulPow10(e10);
			else
				right.MulPow10(-e10);
			if (b >= 0)
				right.ShiftLeft(b);
			else
				left.ShiftLeft(-b);
			return OABigNum.Compare(left, right);
		}

		/// <summary>Parses number text loosely: surrounding spaces, a leading '+', and nan / inf / infinity in any case, as Python float() does.</summary>
		public static bool TryParseLoose(string text, out double value)
		{
			value = 0.0;
			if (text == null)
				return false;
			string t = text.Trim();
			if (t.Length == 0)
				return false;
			string lower = t.ToLowerInvariant();
			string body = lower.TrimStart('+', '-');
			bool neg = lower.StartsWith("-", StringComparison.Ordinal);
			if (lower.Length - body.Length <= 1)
			{
				if (body == "nan")
				{
					value = double.NaN;
					return true;
				}
				if (body == "inf" || body == "infinity")
				{
					value = neg ? double.NegativeInfinity : double.PositiveInfinity;
					return true;
				}
			}
			return TryParseJsonNumber(t, out value);
		}

		/// <summary>
		/// Python int(value) of a double as exact decimal text: truncated toward zero, and exact
		/// beyond the long range too (int(1e20) is "100000000000000000000", int(-2.5) is "-2").
		/// Null for NaN or an infinity (where Python's int() raises).
		/// </summary>
		public static string IntText(double value)
		{
			if (double.IsNaN(value) || double.IsInfinity(value))
				return null;
			double t = Math.Truncate(value);
			if (t >= -9223372036854775808.0 && t < 9223372036854775808.0)
				return ((long)t).ToString(CultureInfo.InvariantCulture);
			// |t| >= 2^63: mantissa * 2^shift with shift > 0, written in base 1e9 limbs
			long bits = BitConverter.DoubleToInt64Bits(t);
			bool neg = bits < 0;
			int exponent = (int)((bits >> 52) & 0x7FF);
			ulong mantissa = ((ulong)bits & 0xFFFFFFFFFFFFFUL) | (1UL << 52);
			int shift = exponent - 1075;
			List<ulong> limbs = new List<ulong>();
			while (mantissa > 0)
			{
				limbs.Add(mantissa % 1000000000UL);
				mantissa /= 1000000000UL;
			}
			while (shift > 0)
			{
				int step = shift > 30 ? 30 : shift;
				ulong carry = 0;
				for (int i = 0; i < limbs.Count; i++)
				{
					ulong v = (limbs[i] << step) + carry;
					limbs[i] = v % 1000000000UL;
					carry = v / 1000000000UL;
				}
				while (carry > 0)
				{
					limbs.Add(carry % 1000000000UL);
					carry /= 1000000000UL;
				}
				shift -= step;
			}
			StringBuilder sb = new StringBuilder(limbs.Count * 9 + 1);
			if (neg)
				sb.Append('-');
			sb.Append(limbs[limbs.Count - 1].ToString(CultureInfo.InvariantCulture));
			for (int i = limbs.Count - 2; i >= 0; i--)
				sb.Append(limbs[i].ToString("D9", CultureInfo.InvariantCulture));
			return sb.ToString();
		}

		internal static long TruncateToLong(double d, long def)
		{
			if (double.IsNaN(d) || double.IsInfinity(d) || d >= 9.2233720368547758e18 || d < -9.2233720368547758e18)
				return def;
			return (long)Math.Truncate(d);
		}
	}

	/// <summary>A minimal unsigned big integer (little-endian 32-bit limbs) for exact number text.</summary>
	internal sealed class OABigNum
	{
		private uint[] limbs;
		private int length;

		private OABigNum(int capacity)
		{
			limbs = new uint[capacity < 4 ? 4 : capacity];
			length = 0;
		}

		internal static OABigNum From(ulong v)
		{
			OABigNum b = new OABigNum(4);
			if (v != 0)
			{
				b.limbs[0] = (uint)v;
				b.limbs[1] = (uint)(v >> 32);
				b.length = b.limbs[1] != 0 ? 2 : 1;
			}
			return b;
		}

		internal static OABigNum FromDecimal(string digits)
		{
			OABigNum b = new OABigNum(digits.Length / 9 + 2);
			int i = 0;
			int n = digits.Length;
			int first = n % 9;
			if (first == 0)
				first = 9;
			while (i < n)
			{
				int take = i == 0 ? first : 9;
				uint chunk = uint.Parse(digits.Substring(i, take), NumberStyles.None, CultureInfo.InvariantCulture);
				b.MulSmall(i == 0 ? 1u : 1000000000u);
				b.AddSmall(chunk);
				i += take;
			}
			return b;
		}

		internal OABigNum Clone()
		{
			OABigNum c = new OABigNum(length + 2);
			Array.Copy(limbs, c.limbs, length);
			c.length = length;
			return c;
		}

		private void Ensure(int size)
		{
			if (limbs.Length < size)
			{
				uint[] grown = new uint[Math.Max(size, limbs.Length * 2)];
				Array.Copy(limbs, grown, length);
				limbs = grown;
			}
		}

		internal OABigNum MulSmall(uint m)
		{
			if (m == 1 || length == 0)
				return this;
			if (m == 0)
			{
				length = 0;
				return this;
			}
			ulong carry = 0;
			for (int i = 0; i < length; i++)
			{
				ulong p = (ulong)limbs[i] * m + carry;
				limbs[i] = (uint)p;
				carry = p >> 32;
			}
			if (carry != 0)
			{
				Ensure(length + 1);
				limbs[length++] = (uint)carry;
			}
			return this;
		}

		internal OABigNum AddSmall(uint a)
		{
			ulong carry = a;
			int i = 0;
			while (carry != 0)
			{
				if (i == length)
				{
					Ensure(length + 1);
					limbs[length++] = 0;
				}
				ulong s = (ulong)limbs[i] + carry;
				limbs[i] = (uint)s;
				carry = s >> 32;
				i++;
			}
			return this;
		}

		internal OABigNum MulPow10(int k)
		{
			while (k >= 9)
			{
				MulSmall(1000000000u);
				k -= 9;
			}
			uint p = 1;
			while (k-- > 0)
				p *= 10;
			return MulSmall(p);
		}

		internal OABigNum ShiftLeft(int bitsToShift)
		{
			if (length == 0 || bitsToShift <= 0)
				return this;
			int words = bitsToShift >> 5;
			int bitShift = bitsToShift & 31;
			Ensure(length + words + 1);
			limbs[length + words] = 0;
			if (bitShift == 0)
			{
				for (int i = length - 1; i >= 0; i--)
					limbs[i + words] = limbs[i];
			}
			else
			{
				for (int i = length - 1; i >= 0; i--)
				{
					uint cur = limbs[i];
					limbs[i + words + 1] |= cur >> (32 - bitShift);
					limbs[i + words] = cur << bitShift;
				}
			}
			for (int i = 0; i < words; i++)
				limbs[i] = 0;
			length += words + 1;
			Trim();
			return this;
		}

		private void Trim()
		{
			while (length > 0 && limbs[length - 1] == 0)
				length--;
		}

		internal static OABigNum Sum(OABigNum a, OABigNum b)
		{
			OABigNum big = a.length >= b.length ? a : b;
			OABigNum small = a.length >= b.length ? b : a;
			OABigNum r = new OABigNum(big.length + 1);
			ulong carry = 0;
			for (int i = 0; i < big.length; i++)
			{
				ulong s = (ulong)big.limbs[i] + (i < small.length ? small.limbs[i] : 0u) + carry;
				r.limbs[i] = (uint)s;
				carry = s >> 32;
			}
			r.length = big.length;
			if (carry != 0)
				r.limbs[r.length++] = (uint)carry;
			return r;
		}

		// this -= b, with this >= b
		internal void Sub(OABigNum b)
		{
			long borrow = 0;
			for (int i = 0; i < length; i++)
			{
				long d = (long)limbs[i] - (i < b.length ? b.limbs[i] : 0u) - borrow;
				if (d < 0)
				{
					d += 1L << 32;
					borrow = 1;
				}
				else
					borrow = 0;
				limbs[i] = (uint)d;
			}
			Trim();
		}

		internal static int Compare(OABigNum a, OABigNum b)
		{
			if (a.length != b.length)
				return a.length < b.length ? -1 : 1;
			for (int i = a.length - 1; i >= 0; i--)
				if (a.limbs[i] != b.limbs[i])
					return a.limbs[i] < b.limbs[i] ? -1 : 1;
			return 0;
		}
	}
}
