// OpenAlgo NinjaScript SDK for NinjaTrader 8
// Options.cs: option orders, option symbols, the option chain and the Greeks,
// the twin of Python openalgo 2.4.1 options.py (OptionsAPI). Same method
// names, same parameter names, the same JSON body on the wire.
// syntheticfuture, which the OpenAlgo docs list with the options calls, is
// defined in Python data.py, so Data.cs defines it.
//
// Copyright (c) 2026 OpenAlgo. MIT licensed, see LICENSE.
//
// Required parameters come first (in Python order), then the optional ones
// (in Python order), then the **kwargs fields the server accepts. Python
// None is C# null and leaves the field out of the body.
//
// optionsorder and optionsmultiorder place real orders (sandbox orders in
// analyzer mode).
//
// NOTE: optionsorder sends its numbers as strings, as Python does
// (str(quantity), str(strike_int) and the **kwargs loop), while
// optionsmultiorder sends integers and floats (int(quantity),
// float(price), int(strike_int)). The server accepts both; each method
// mirrors Python.
// NOTE: splitsize, price, trigger_price and disclosed_quantity of
// optionsorder, and with_greeks and interest_rate of optionchain, reach the
// server through Python **kwargs; they are explicit trailing parameters here,
// in the order of the API docs. The other Python **kwargs loops get no extra
// parameters: their server schemas accept no other field.
// NOTE: optionsmultiorder rebuilds every leg with only the keys Python keeps
// (offset, option_type, action, quantity, expiry_date, pricetype, product,
// price, trigger_price, disclosed_quantity). The server also accepts a
// per-leg splitsize, but Python drops it, so it is not sent here either.
// Where Python raises while it rebuilds the legs (KeyError for a missing
// key, TypeError or ValueError from int() and float()), nothing is sent and
// the call returns error_type "unknown_error" with Python's exception text.
// NOTE: Python warns with DeprecationWarning when the deprecated strike_int
// (or optionsymbol's strategy) is passed. Here the same text is logged at
// verbose 1 or more.
// NOTE: optionchain: Python lets expiry_date default to None ("required
// unless underlying includes expiry"), but OptionChainSchema requires it.
// The Python default is kept; leaving it out gets HTTP 400 from the server.
//
// Responses follow Python OrderAPI._make_request (the handler every
// options.py call reaches on the api class): a non-200 answer becomes
// {"status": "error", "message": "HTTP <code>: <text>", "code": <code>,
// "error_type": "http_error"} and a 200 answer with status "error" becomes
// error_type "api_error".
#region Using declarations
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
#endregion

namespace NinjaTrader.NinjaScript.AddOns.OpenAlgo
{
	public partial class api
	{
		/// <summary>
		/// Option Greeks (delta, gamma, theta, vega, rho) and implied volatility of one option,
		/// with the Black-76 model. POST /api/v1/optiongreeks.
		/// Response: {"status": "success", "symbol": "NIFTY25NOV2526000CE", "exchange": "NFO",
		/// "underlying": "NIFTY", "strike": 26000.0, "option_type": "CE", "expiry_date": "25-Nov-2025",
		/// "days_to_expiry": 28.5071, "spot_price": 25966.05, "option_price": 435,
		/// "interest_rate": 0.0, "implied_volatility": 15.6, "greeks": {"delta": 0.4967,
		/// "gamma": 0.000352, "theta": -7.919, "vega": 28.9489, "rho": 9.733994}}.
		/// </summary>
		/// <param name="symbol">Option symbol, e.g. "NIFTY02DEC2526000CE".</param>
		/// <param name="exchange">Exchange code: NFO, BFO, CDS, MCX (or another F&amp;O exchange).</param>
		/// <param name="interest_rate">Annual risk-free rate in percent, e.g. 6.5; null leaves it out (the server uses 0).</param>
		/// <param name="forward_price">Custom forward or synthetic futures price; skips the underlying price fetch. Null leaves it out.</param>
		/// <param name="underlying_symbol">Underlying symbol, e.g. "NIFTY" or "NIFTY30DEC25FUT"; null detects it.</param>
		/// <param name="underlying_exchange">Underlying exchange, e.g. "NSE_INDEX" or "NFO"; null detects it.</param>
		/// <param name="expiry_time">Expiry time "HH:MM", e.g. "19:00" for MCX; null uses the exchange default (NFO/BFO 15:30, CDS 12:30, MCX 23:30).</param>
		public OAJson optiongreeks(string symbol, string exchange, double? interest_rate = null,
			double? forward_price = null, string underlying_symbol = null, string underlying_exchange = null,
			string expiry_time = null)
		{
			OAJson payload = _payload()
				.Set("symbol", symbol)
				.Set("exchange", exchange)
				.SetOpt("interest_rate", interest_rate)
				.SetOpt("forward_price", forward_price)
				.SetOpt("underlying_symbol", underlying_symbol)
				.SetOpt("underlying_exchange", underlying_exchange)
				.SetOpt("expiry_time", expiry_time);
			return _make_request("optiongreeks", payload);
		}

		/// <summary>
		/// Places an option order; the contract is resolved from the underlying, the expiry and the
		/// strike offset. PLACES AN ORDER. POST /api/v1/optionsorder.
		/// Example: optionsorder(underlying: "NIFTY", exchange: "NSE_INDEX", expiry_date: "28NOV24", offset: "ATM", option_type: "CE", action: "BUY", quantity: 75).
		/// Response: {"exchange": "NFO", "offset": "ATM", "option_type": "CE", "orderid": "25102800000006",
		/// "status": "success", "symbol": "NIFTY28OCT2525950CE", "underlying": "NIFTY28OCT25FUT",
		/// "underlying_ltp": 25966.05}. Analyzer mode (sandbox) adds "mode": "analyze". With splitsize
		/// above 0, "orderid" is replaced by "total_quantity", "split_size" and "results".
		/// </summary>
		/// <param name="underlying">Underlying symbol, e.g. "NIFTY", "BANKNIFTY" or "NIFTY28OCT25FUT".</param>
		/// <param name="exchange">Underlying exchange: NSE_INDEX, NSE, BSE_INDEX, BSE, NFO or BFO.</param>
		/// <param name="offset">Strike offset: "ATM", "ITM1" to "ITM50", "OTM1" to "OTM50".</param>
		/// <param name="option_type">"CE" or "PE".</param>
		/// <param name="action">"BUY" or "SELL".</param>
		/// <param name="quantity">Quantity, a multiple of the lot size (sent as a string).</param>
		/// <param name="strategy">Strategy label.</param>
		/// <param name="strike_int">DEPRECATED strike interval (sent as a string); null (recommended) lets the server read the real strikes.</param>
		/// <param name="expiry_date">Expiry in DDMMMYY, e.g. "28OCT25"; null when the underlying carries it.</param>
		/// <param name="price_type">"MARKET", "LIMIT", "SL" or "SL-M" (sent as "pricetype").</param>
		/// <param name="product">"MIS" or "NRML" (CNC is refused for options).</param>
		/// <param name="splitsize">Split into orders of this size (sent as a string); null leaves it out (no split).</param>
		/// <param name="price">Limit price for LIMIT and SL orders (sent as a string); null leaves it out.</param>
		/// <param name="trigger_price">Trigger price for SL and SL-M orders (sent as a string); null leaves it out.</param>
		/// <param name="disclosed_quantity">Disclosed quantity (sent as a string); null leaves it out.</param>
		public OAJson optionsorder(string underlying, string exchange, string offset, string option_type,
			string action, double quantity, string strategy = "Python", int? strike_int = null,
			string expiry_date = null, string price_type = "MARKET", string product = "MIS",
			int? splitsize = null, double? price = null, double? trigger_price = null, int? disclosed_quantity = null)
		{
			if (strike_int.HasValue)
				_opt_deprecated("strike_int");
			OAJson payload = _payload()
				.Set("strategy", strategy)
				.Set("underlying", underlying)
				.Set("exchange", exchange)
				.Set("offset", offset)
				.Set("option_type", option_type)
				.Set("action", action)
				.SetStr("quantity", quantity)
				.Set("pricetype", price_type)
				.Set("product", product)
				.SetStrOpt("strike_int", strike_int)
				.SetOpt("expiry_date", expiry_date)
				// Python: for key, value in kwargs.items(): if value is not None: payload[key] = str(value)
				.SetStrOpt("splitsize", splitsize)
				.SetStrOpt("price", price)
				.SetStrOpt("trigger_price", trigger_price)
				.SetStrOpt("disclosed_quantity", disclosed_quantity);
			return _make_request("optionsorder", payload);
		}

		/// <summary>
		/// Resolves an option symbol, with its lot size and tick size, from the underlying, the expiry
		/// and the strike offset, without placing an order. POST /api/v1/optionsymbol.
		/// Response: {"status": "success", "symbol": "NIFTY30DEC2525950CE", "exchange": "NFO",
		/// "lotsize": 65, "tick_size": 5, "freeze_qty": 1800, "underlying_ltp": 25966.4}.
		/// </summary>
		/// <param name="underlying">Underlying symbol, e.g. "NIFTY" or "NIFTY28OCT25FUT".</param>
		/// <param name="exchange">Underlying exchange: NSE_INDEX, NSE, BSE_INDEX, BSE, NFO or BFO.</param>
		/// <param name="offset">Strike offset: "ATM", "ITM1" to "ITM50", "OTM1" to "OTM50".</param>
		/// <param name="option_type">"CE" or "PE".</param>
		/// <param name="strategy">DEPRECATED strategy label, ignored by the server; null leaves it out.</param>
		/// <param name="strike_int">DEPRECATED strike interval (sent as a string); null (recommended) leaves it out.</param>
		/// <param name="expiry_date">Expiry in DDMMMYY, e.g. "30DEC25"; null when the underlying carries it.</param>
		public OAJson optionsymbol(string underlying, string exchange, string offset, string option_type,
			string strategy = null, int? strike_int = null, string expiry_date = null)
		{
			if (strategy != null)
				_opt_deprecated("strategy");
			if (strike_int.HasValue)
				_opt_deprecated("strike_int");
			OAJson payload = _payload()
				.Set("underlying", underlying)
				.Set("exchange", exchange)
				.Set("offset", offset)
				.Set("option_type", option_type)
				.SetOpt("strategy", strategy)
				.SetStrOpt("strike_int", strike_int)
				.SetOpt("expiry_date", expiry_date);
			return _make_request("optionsymbol", payload);
		}

		/// <summary>
		/// Places 1 to 20 option legs on one underlying; the contracts are resolved from the strike
		/// offsets and BUY legs are executed first. PLACES ORDERS. POST /api/v1/optionsmultiorder.
		/// legs is a list of leg objects (OAJson array, arrays or lists of anonymous types,
		/// dictionaries or POCOs). Each leg needs offset, option_type, action and quantity, and may
		/// carry expiry_date (per leg, for calendar and diagonal spreads), pricetype, product, price,
		/// trigger_price and disclosed_quantity. As in Python, each leg is rebuilt with only these
		/// keys: quantity and disclosed_quantity become integers (Python int()), price and
		/// trigger_price numbers (Python float()); any other key is dropped. legs itself is not changed.
		/// A leg without offset, option_type, action or quantity, or a value int() or float() cannot
		/// convert, returns error_type "unknown_error" and sends nothing (Python raises).
		/// Example: legs: new[] { new { offset = "OTM10", option_type = "CE", action = "BUY", quantity = 75 }, new { offset = "OTM5", option_type = "CE", action = "SELL", quantity = 75 } }.
		/// Response: {"status": "success", "underlying": "NIFTY", "underlying_ltp": 26050.45,
		/// "results": [{"action": "BUY", "leg": 1, "mode": "analyze", "offset": "OTM6",
		/// "option_type": "CE", "orderid": "25111996859688", "status": "success",
		/// "symbol": "NIFTY25NOV2526350CE"}, ...]}.
		/// </summary>
		/// <param name="strategy">Strategy label.</param>
		/// <param name="underlying">Underlying symbol, e.g. "NIFTY".</param>
		/// <param name="exchange">Underlying exchange: NSE_INDEX, NSE, BSE_INDEX or BSE.</param>
		/// <param name="legs">The legs (a list of objects).</param>
		/// <param name="expiry_date">Common expiry in DDMMMYY, e.g. "25NOV25"; null leaves it out.</param>
		/// <param name="strike_int">DEPRECATED strike interval (sent as an integer); null leaves it out.</param>
		public OAJson optionsmultiorder(string strategy, string underlying, string exchange, object legs,
			string expiry_date = null, int? strike_int = null)
		{
			if (strike_int.HasValue)
				_opt_deprecated("strike_int");
			OAJson list;
			try
			{
				list = OAJson.From(legs);
			}
			catch (OAJsonException e)
			{
				return _unexpected(e.Message);
			}

			// Python: for leg in legs: processed_leg = {"offset": leg["offset"], ...}
			OAJson processed = OAJson.NewArray();
			if (list.IsNull || list.IsNumber || list.IsBool)
				return _unexpected("'" + _opt_type(list) + "' object is not iterable");
			if (list.IsString || list.IsObject)
			{
				// iterating a str yields one-character strings and iterating a dict its keys;
				// indexing a str with a str raises
				if ((list.IsString && list.Str().Length > 0) || (list.IsObject && list.Count > 0))
					return _unexpected("string indices must be integers, not 'str'");
			}
			else
			{
				foreach (OAJson leg in list)
				{
					string err = _opt_leg(leg, processed.AddObject());
					if (err != null)
						return _unexpected(err);
				}
			}

			OAJson payload = _payload()
				.Set("strategy", strategy)
				.Set("underlying", underlying)
				.Set("exchange", exchange)
				.Set("legs", processed)
				.SetOpt("strike_int", strike_int)
				.SetOpt("expiry_date", expiry_date);
			return _make_request("optionsmultiorder", payload);
		}

		/// <summary>
		/// Option chain with quotes for every strike of one expiry: LTP, bid, ask, OHLC, volume, OI,
		/// lot size and moneyness label of each call and put. POST /api/v1/optionchain.
		/// Response (ce or pe is null where no contract exists): {"status": "success",
		/// "underlying": "NIFTY", "underlying_ltp": 26215.55, "expiry_date": "30DEC25",
		/// "atm_strike": 26200.0, "chain": [{"strike": 26200.0, "ce": {"symbol": "NIFTY30DEC2526200CE",
		/// "label": "ATM", "ltp": 427, "bid": 425.05, "ask": 427, "open": 449.95, "high": 503.5,
		/// "low": 384, "prev_close": 433.2, "volume": 2994000, "oi": 0, "lotsize": 65,
		/// "tick_size": 0.05}, "pe": {...}}, ...]}. Strikes below the ATM strike have ITM calls and OTM
		/// puts; strikes above it the reverse.
		/// </summary>
		/// <param name="underlying">Underlying symbol, e.g. "NIFTY", "RELIANCE" or "NIFTY30DEC25FUT".</param>
		/// <param name="exchange">Underlying exchange, e.g. "NSE_INDEX", "NSE", "NFO".</param>
		/// <param name="expiry_date">Expiry in DDMMMYY, e.g. "30DEC25". The server requires it; null leaves it out.</param>
		/// <param name="strike_count">Strikes above and below the ATM strike, 1 to 100 (sent as an integer); null returns every strike.</param>
		/// <param name="with_greeks">true adds implied volatility, delta, gamma, theta and vega to every leg; null leaves it out.</param>
		/// <param name="interest_rate">Annual rate in percent for the Greeks; null leaves it out (the exchange default, 0).</param>
		public OAJson optionchain(string underlying, string exchange, string expiry_date = null,
			int? strike_count = null, bool? with_greeks = null, double? interest_rate = null)
		{
			OAJson payload = _payload()
				.Set("underlying", underlying)
				.Set("exchange", exchange)
				.SetOpt("expiry_date", expiry_date)
				.SetOpt("strike_count", strike_count)
				// Python: for key, value in kwargs.items(): if value is not None: payload[key] = value
				.SetOpt("with_greeks", with_greeks)
				.SetOpt("interest_rate", interest_rate);
			return _make_request("optionchain", payload);
		}

		// ------------------------------------------------------------------
		// Helpers
		// ------------------------------------------------------------------

		private void _opt_deprecated(string name)
		{
			_log(1, "SDK", "DeprecationWarning: The '" + name + "' parameter is deprecated and will be removed in future versions.");
		}

		// Python optionsmultiorder leg processing into item. Returns null, or the text of the
		// exception Python raises (KeyError, TypeError, ValueError, OverflowError).
		private static string _opt_leg(OAJson leg, OAJson item)
		{
			if (leg.IsString)
				return "string indices must be integers, not 'str'";
			if (leg.IsArray)
				return "list indices must be integers or slices, not str";
			if (!leg.IsObject)
				return "'" + _opt_type(leg) + "' object is not subscriptable";
			string[] required = { "offset", "option_type", "action" };
			foreach (string key in required)
			{
				if (!leg.Has(key))
					return "'" + key + "'";
				item.Set(key, leg[key]);
			}
			if (!leg.Has("quantity"))
				return "'quantity'";
			OAJson integer;
			string err = _opt_py_int(leg["quantity"], out integer);
			if (err != null)
				return err;
			item.Set("quantity", integer);
			if (leg.Has("expiry_date"))
				item.Set("expiry_date", leg["expiry_date"]);
			if (leg.Has("pricetype"))
				item.Set("pricetype", leg["pricetype"]);
			if (leg.Has("product"))
				item.Set("product", leg["product"]);
			double number;
			if (leg.Has("price"))
			{
				err = _opt_py_float(leg["price"], out number);
				if (err != null)
					return err;
				item.Set("price", number);
			}
			if (leg.Has("trigger_price"))
			{
				err = _opt_py_float(leg["trigger_price"], out number);
				if (err != null)
					return err;
				item.Set("trigger_price", number);
			}
			if (leg.Has("disclosed_quantity"))
			{
				err = _opt_py_int(leg["disclosed_quantity"], out integer);
				if (err != null)
					return err;
				item.Set("disclosed_quantity", integer);
			}
			return null;
		}

		// The name Python gives the type in its error texts.
		private static string _opt_type(OAJson value)
		{
			string name = OAJson.PyTypeName(value);
			return name == "Decimal" ? "decimal.Decimal" : name;
		}

		// Python int(value) of a value as Python would hold it. Returns null with result set to
		// a JSON integer, or the exception text.
		private static string _opt_py_int(OAJson value, out OAJson result)
		{
			result = null;
			switch (value.Type)
			{
				case OAJsonType.Bool:
					result = OAJson.From(value.Bool() ? 1 : 0);
					return null;
				case OAJsonType.Number:
				{
					string kind = OAJson.PyTypeName(value);
					string raw = value.Str();
					if (kind == "int")
					{
						result = OAJson.Parse(_opt_int_digits(raw.StartsWith("-", StringComparison.Ordinal), raw.TrimStart('-')));
						return null;
					}
					if (kind == "Decimal")
					{
						// int(Decimal) truncates toward zero; .NET decimal text has no exponent
						bool neg = raw.StartsWith("-", StringComparison.Ordinal);
						string body = raw.TrimStart('-', '+');
						int dot = body.IndexOf('.');
						if (dot >= 0)
							body = body.Substring(0, dot);
						result = OAJson.Parse(_opt_int_digits(neg, body));
						return null;
					}
					double d = value.Num();
					if (double.IsNaN(d))
						return "cannot convert float NaN to integer";
					if (double.IsInfinity(d))
						return "cannot convert float infinity to integer";
					result = OAJson.Parse(OANumbers.IntText(d));
					return null;
				}
				case OAJsonType.String:
				{
					string s = value.Str();
					string t = _opt_ascii_number(s);
					string digits = _opt_parse_int_text(t);
					if (digits == null)
					{
						string r = OAJson.PyRepr(s);
						if (r.Length > 200)
							r = r.Substring(0, 200);
						return "invalid literal for int() with base 10: " + r;
					}
					int count = digits.TrimStart('-').Length;
					if (count > 4300)
						return "Exceeds the limit (4300 digits) for integer string conversion: value has "
							+ count.ToString(CultureInfo.InvariantCulture)
							+ " digits; use sys.set_int_max_str_digits() to increase the limit";
					result = OAJson.Parse(digits);
					return null;
				}
				default:
					return "int() argument must be a string, a bytes-like object or a real number, not '" + _opt_type(value) + "'";
			}
		}

		// Python float(value) of a value as Python would hold it. Returns null with result set, or
		// the exception text.
		private static string _opt_py_float(OAJson value, out double result)
		{
			result = 0.0;
			switch (value.Type)
			{
				case OAJsonType.Bool:
					result = value.Bool() ? 1.0 : 0.0;
					return null;
				case OAJsonType.Number:
				{
					string kind = OAJson.PyTypeName(value);
					if (kind == "float")
					{
						result = value.Num();
						return null;
					}
					double d;
					if (!OANumbers.TryParseJsonNumber(value.Str(), out d))
						return "could not convert string to float: " + OAJson.PyRepr(value.Str());
					if (kind == "int" && double.IsInfinity(d))
						return "int too large to convert to float";
					result = d;
					return null;
				}
				case OAJsonType.String:
				{
					string s = value.Str();
					string t = _opt_strip_underscores(_opt_ascii_number(s));
					double d;
					if (t == null || !OANumbers.TryParseLoose(t, out d))
						return "could not convert string to float: " + OAJson.PyRepr(s);
					result = d;
					return null;
				}
				default:
					return "float() argument must be a string or a real number, not '" + _opt_type(value) + "'";
			}
		}

		// Python _PyUnicode_TransformDecimalAndSpaceToASCII followed by the ASCII strip that
		// int() and float() apply: non-ASCII white space becomes a space, a Unicode decimal digit
		// its ASCII digit, any other non-ASCII character ends the text with '?'.
		private static string _opt_ascii_number(string s)
		{
			StringBuilder sb = new StringBuilder(s.Length);
			for (int i = 0; i < s.Length; i++)
			{
				char c = s[i];
				if (c < 127)
				{
					sb.Append(c);
					continue;
				}
				if (char.IsWhiteSpace(c))
				{
					sb.Append(' ');
					continue;
				}
				int digit = CharUnicodeInfo.GetUnicodeCategory(s, i) == UnicodeCategory.DecimalDigitNumber
					? CharUnicodeInfo.GetDecimalDigitValue(s, i) : -1;
				if (digit < 0)
				{
					sb.Append('?');
					break;
				}
				sb.Append((char)('0' + digit));
				if (char.IsSurrogatePair(s, i))
					i++;
			}
			int start = 0;
			int end = sb.Length;
			while (start < end && _opt_is_space(sb[start]))
				start++;
			while (end > start && _opt_is_space(sb[end - 1]))
				end--;
			return sb.ToString(start, end - start);
		}

		// Python Py_ISSPACE: the ASCII white space characters.
		private static bool _opt_is_space(char c)
		{
			return c == ' ' || (c >= '\t' && c <= '\r');
		}

		// Python int() of stripped ASCII text in base 10: an optional sign, then digits with single
		// underscores between them. Returns the canonical integer text, or null when invalid.
		private static string _opt_parse_int_text(string t)
		{
			int i = 0;
			bool neg = false;
			if (i < t.Length && (t[i] == '+' || t[i] == '-'))
			{
				neg = t[i] == '-';
				i++;
			}
			StringBuilder digits = new StringBuilder(t.Length);
			bool lastDigit = false;
			for (; i < t.Length; i++)
			{
				char c = t[i];
				if (c >= '0' && c <= '9')
				{
					digits.Append(c);
					lastDigit = true;
				}
				else if (c == '_' && lastDigit && i + 1 < t.Length && t[i + 1] >= '0' && t[i + 1] <= '9')
				{
					lastDigit = false;
				}
				else
				{
					return null;
				}
			}
			if (digits.Length == 0)
				return null;
			return _opt_int_digits(neg, digits.ToString());
		}

		// Canonical integer text: no leading zeros, no sign on zero.
		private static string _opt_int_digits(bool neg, string digits)
		{
			string d = digits.TrimStart('0');
			if (d.Length == 0)
				return "0";
			return neg ? "-" + d : d;
		}

		// Python float() underscore rule: an underscore only between two digits. Returns the text
		// without underscores, or null when one is misplaced.
		private static string _opt_strip_underscores(string t)
		{
			if (t.IndexOf('_') < 0)
				return t;
			StringBuilder sb = new StringBuilder(t.Length);
			for (int i = 0; i < t.Length; i++)
			{
				char c = t[i];
				if (c == '_')
				{
					bool before = i > 0 && t[i - 1] >= '0' && t[i - 1] <= '9';
					bool after = i + 1 < t.Length && t[i + 1] >= '0' && t[i + 1] <= '9';
					if (!before || !after)
						return null;
					continue;
				}
				sb.Append(c);
			}
			return sb.ToString();
		}
	}
}
