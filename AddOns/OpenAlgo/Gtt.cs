// OpenAlgo NinjaScript SDK for NinjaTrader 8
// Gtt.cs: GTT (Good Till Triggered) orders, the twin of Python openalgo 2.4.1
// gtt.py (GTTAPI). Same method names, same parameter names, the same
// client-side validation and the same JSON body on the wire.
//
// Copyright (c) 2026 OpenAlgo. MIT licensed, see LICENSE.
//
// A GTT is a price trigger that sits with the broker until the last traded
// price crosses the level; then the underlying order is placed.
//
// SINGLE: one trigger, one order. Exactly one of triggerprice_sl (a level
// below the last price) and triggerprice_tg (a level above it) is set, the
// other stays 0. stoploss and target are not used and go out as null.
// OCO: two triggers, one fires and cancels the other. triggerprice_sl is the
// stoploss leg's trigger with stoploss as its limit, triggerprice_tg the
// target leg's trigger with target as its limit; all four are required and
// triggerprice_sl must be below triggerprice_tg.
//
// GTT numbers go out as JSON numbers (not strings as in the rest of the
// order surface), because the server validates them as floats. A whole
// quantity goes out as a JSON integer, a fractional one (crypto) as a float.
// Products: CNC or NRML only (the server refuses MIS).
//
// NOTE: SINGLE with both triggers positive: Python refuses it client-side
// ("SINGLE GTT takes exactly one ..."), while the server schema accepts it
// and keeps triggerprice_sl. The Python check is mirrored.
// NOTE: expires_at is a PlaceGTTOrderSchema field that Python passes through
// **kwargs; it is an explicit trailing parameter of placegttorder only.
// ModifyGTTOrderSchema has no expires_at (it drops unknown fields), so
// modifygttorder does not offer it.
// NOTE: gttorderbook takes only **kwargs in Python; the one field the server
// accepts, status ("active" or "all"), is an explicit parameter.
// NOTE: Python upper-cases trigger_type and action with str.upper(). The SDK
// does the same for ASCII text and for the ten non-ASCII letters whose Python
// upper case is ASCII (U+00DF, U+0131, U+017F, U+FB00 to U+FB06), so every
// value that can be valid is upper-cased exactly as Python does; other
// non-ASCII letters use .NET's invariant upper case (such a value is refused
// either way).
//
// Responses follow Python BaseAPI._post: a non-200 JSON answer comes back as
// the server sent it, with "code" added and "status" defaulting to "error",
// so a 400 keeps its per-field "message" object.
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
		/// Places a GTT trigger. POST /api/v1/placegttorder.
		/// SINGLE example: placegttorder(symbol: "IDEA", action: "BUY", exchange: "NSE", price: 9.5, triggerprice_sl: 9.55).
		/// OCO example: placegttorder(symbol: "INFY", action: "SELL", exchange: "NSE", trigger_type: "OCO", quantity: 10, triggerprice_sl: 1480, stoploss: 1478, triggerprice_tg: 1620, target: 1618).
		/// Client-side errors (error_type "validation_error", nothing is sent):
		/// "trigger_type must be 'SINGLE' or 'OCO'.";
		/// "Required for OCO: triggerprice_sl, stoploss, triggerprice_tg, target." (the missing ones);
		/// "Stoploss trigger must be less than target trigger (triggerprice_sl &lt; triggerprice_tg).";
		/// "SINGLE GTT requires a positive triggerprice_sl or triggerprice_tg.";
		/// "SINGLE GTT takes exactly one of triggerprice_sl or triggerprice_tg; set the other to 0.".
		/// Response: {"status": "success", "trigger_id": "23132604291205"}. Save trigger_id: modify
		/// and cancel need it. In analyzer mode (sandbox) the response adds "mode": "analyze" and the
		/// trigger_id starts with "GTT-".
		/// </summary>
		/// <param name="symbol">OpenAlgo symbol, e.g. "IDEA".</param>
		/// <param name="action">"BUY" or "SELL" (upper-cased); for OCO it applies to both legs.</param>
		/// <param name="exchange">Exchange code, e.g. "NSE".</param>
		/// <param name="strategy">Strategy label, used as the broker correlation id where supported.</param>
		/// <param name="trigger_type">"SINGLE" or "OCO" (upper-cased).</param>
		/// <param name="product">"CNC" or "NRML" (MIS is refused).</param>
		/// <param name="quantity">Quantity; a whole value is sent as a JSON integer, a fractional one (crypto only) as a number.</param>
		/// <param name="price_type">"LIMIT" or "MARKET" (sent as "pricetype").</param>
		/// <param name="price">SINGLE only: the child order's limit price; 0 with price_type "MARKET".</param>
		/// <param name="triggerprice_sl">SINGLE: a trigger below the last price (or use triggerprice_tg); OCO: the stoploss leg's trigger.</param>
		/// <param name="triggerprice_tg">SINGLE: a trigger above the last price (or use triggerprice_sl); OCO: the target leg's trigger.</param>
		/// <param name="stoploss">OCO only: the stoploss leg's limit price (null for SINGLE).</param>
		/// <param name="target">OCO only: the target leg's limit price (null for SINGLE).</param>
		/// <param name="expires_at">Requested expiry of the trigger, for brokers that support one; null leaves it out.</param>
		public OAJson placegttorder(string symbol, string action, string exchange, string strategy = "Python",
			string trigger_type = "SINGLE", string product = "CNC", double quantity = 1, string price_type = "LIMIT",
			double price = 0, double triggerprice_sl = 0, double triggerprice_tg = 0,
			double? stoploss = null, double? target = null, string expires_at = null)
		{
			OAJson error;
			OAJson payload = _gtt_payload(strategy, trigger_type, symbol, action, exchange, product, quantity,
				price_type, price, triggerprice_sl, triggerprice_tg, stoploss, target, out error);
			if (payload == null)
				return error;
			// Python: for key, value in kwargs.items(): if value is not None: payload[key] = value
			payload.SetOpt("expires_at", expires_at);
			return _post("placegttorder", payload);
		}

		/// <summary>
		/// Modifies an active GTT trigger. POST /api/v1/modifygttorder.
		/// Modify is a full replacement, not a patch: every field of the trigger is replaced by what
		/// this call sends, so pass everything you want to keep. trigger_type, symbol, exchange and
		/// action cannot change (cancel and place again instead), and only active triggers can be
		/// modified. Client-side errors: as in placegttorder.
		/// Response: {"status": "success", "trigger_id": "23132604291205"}.
		/// </summary>
		/// <param name="trigger_id">The trigger to modify, as returned by placegttorder (sent as a string).</param>
		/// <param name="symbol">OpenAlgo symbol.</param>
		/// <param name="action">"BUY" or "SELL" (upper-cased).</param>
		/// <param name="exchange">Exchange code.</param>
		/// <param name="strategy">Strategy label.</param>
		/// <param name="trigger_type">"SINGLE" or "OCO" (upper-cased).</param>
		/// <param name="product">"CNC" or "NRML".</param>
		/// <param name="quantity">Quantity; a whole value is sent as a JSON integer.</param>
		/// <param name="price_type">"LIMIT" or "MARKET" (sent as "pricetype").</param>
		/// <param name="price">SINGLE only: the child order's limit price.</param>
		/// <param name="triggerprice_sl">SINGLE: trigger below the last price; OCO: the stoploss leg's trigger.</param>
		/// <param name="triggerprice_tg">SINGLE: trigger above the last price; OCO: the target leg's trigger.</param>
		/// <param name="stoploss">OCO only: the stoploss leg's limit price.</param>
		/// <param name="target">OCO only: the target leg's limit price.</param>
		public OAJson modifygttorder(string trigger_id, string symbol, string action, string exchange,
			string strategy = "Python", string trigger_type = "SINGLE", string product = "CNC", double quantity = 1,
			string price_type = "LIMIT", double price = 0, double triggerprice_sl = 0, double triggerprice_tg = 0,
			double? stoploss = null, double? target = null)
		{
			OAJson error;
			OAJson payload = _gtt_payload(strategy, trigger_type, symbol, action, exchange, product, quantity,
				price_type, price, triggerprice_sl, triggerprice_tg, stoploss, target, out error);
			if (payload == null)
				return error;
			payload.SetStr("trigger_id", trigger_id);
			return _post("modifygttorder", payload);
		}

		/// <summary>
		/// Cancels an active GTT trigger. POST /api/v1/cancelgttorder.
		/// Cancelling an OCO removes both legs; there is no per-leg cancel. Cancelling a trigger that
		/// already fired returns what the broker says (a success or a "trigger not found" error).
		/// Response: {"status": "success", "trigger_id": "23132604291205"}.
		/// </summary>
		/// <param name="trigger_id">The trigger to cancel (sent as a string).</param>
		/// <param name="strategy">Strategy label, recorded in the event log.</param>
		public OAJson cancelgttorder(string trigger_id, string strategy = "Python")
		{
			OAJson payload = _payload()
				.Set("strategy", strategy)
				.SetStr("trigger_id", trigger_id);
			return _post("cancelgttorder", payload);
		}

		/// <summary>
		/// Lists the account's GTT triggers. POST /api/v1/gttorderbook.
		/// Without status the server returns the active triggers (the ones that can still fire);
		/// status "all" adds the history (triggered, cancelled, expired, rejected), active first.
		/// Older servers refuse the status field.
		/// Response: {"status": "success", "data": [{"trigger_id": "23132604291205",
		/// "trigger_type": "single", "status": "active", "symbol": "IDEA", "exchange": "NSE",
		/// "trigger_prices": [9.55], "last_price": 9.5, "legs": [{"action": "BUY", "quantity": 1,
		/// "price": 9.5, "pricetype": "LIMIT", "product": "CNC"}], "created_at": "2026-04-29 12:18:42",
		/// "updated_at": "", "expires_at": ""}]}. An OCO entry has trigger_type "two-leg", two
		/// trigger_prices (ascending) and two legs, stoploss first.
		/// </summary>
		/// <param name="status">"active" or "all"; null leaves it out (the server reads "active").</param>
		public OAJson gttorderbook(string status = null)
		{
			OAJson payload = _payload()
				.SetOpt("status", status);
			return _post("gttorderbook", payload);
		}

		// ------------------------------------------------------------------
		// Python GTTAPI._gtt_payload
		// ------------------------------------------------------------------

		// Validates the SINGLE / OCO combination and builds the flat body shared by place and
		// modify, in Python's key order. Returns null with error set (nothing is sent) when
		// Python returns its validation error.
		private OAJson _gtt_payload(string strategy, string trigger_type, string symbol, string action,
			string exchange, string product, double quantity, string price_type, double price,
			double triggerprice_sl, double triggerprice_tg, double? stoploss, double? target, out OAJson error)
		{
			error = null;
			// trigger_type = str(trigger_type).upper()
			string tt = _gtt_upper(OAJson.PyStr(trigger_type));
			if (tt != "SINGLE" && tt != "OCO")
			{
				error = _validation_error("trigger_type must be 'SINGLE' or 'OCO'.");
				return null;
			}

			// _num(): float(value) of a typed number
			double sl_trigger = triggerprice_sl;
			double tg_trigger = triggerprice_tg;
			double? sl_limit;
			double? tg_limit;

			if (tt == "OCO")
			{
				sl_limit = stoploss;
				tg_limit = target;
				// missing: "if not value" (None or zero; NaN is truthy)
				List<string> missing = new List<string>();
				if (sl_trigger == 0.0)
					missing.Add("triggerprice_sl");
				if (!sl_limit.HasValue || sl_limit.Value == 0.0)
					missing.Add("stoploss");
				if (tg_trigger == 0.0)
					missing.Add("triggerprice_tg");
				if (!tg_limit.HasValue || tg_limit.Value == 0.0)
					missing.Add("target");
				if (missing.Count > 0)
				{
					error = _validation_error("Required for OCO: " + string.Join(", ", missing.ToArray()) + ".");
					return null;
				}
				if (sl_trigger >= tg_trigger)
				{
					error = _validation_error("Stoploss trigger must be less than target trigger "
						+ "(triggerprice_sl < triggerprice_tg).");
					return null;
				}
			}
			else
			{
				if (sl_trigger <= 0 && tg_trigger <= 0)
				{
					error = _validation_error("SINGLE GTT requires a positive triggerprice_sl or "
						+ "triggerprice_tg.");
					return null;
				}
				if (sl_trigger > 0 && tg_trigger > 0)
				{
					error = _validation_error("SINGLE GTT takes exactly one of triggerprice_sl or "
						+ "triggerprice_tg; set the other to 0.");
					return null;
				}
				// SINGLE has no legs, so the per-leg limits go out as null
				sl_limit = null;
				tg_limit = null;
			}

			OAJson payload = _payload()
				.Set("strategy", strategy)
				.Set("trigger_type", tt)
				.Set("exchange", exchange)
				.Set("symbol", symbol)
				.Set("action", _gtt_upper(OAJson.PyStr(action)))
				.Set("product", product)
				.Set("quantity", _gtt_quantity(quantity))
				.Set("pricetype", price_type)
				.Set("price", price)
				.Set("triggerprice_sl", sl_trigger)
				.Set("triggerprice_tg", tg_trigger)
				.Set("stoploss", sl_limit.HasValue ? (object)sl_limit.Value : null)
				.Set("target", tg_limit.HasValue ? (object)tg_limit.Value : null);
			return payload;
		}

		// Python: float(quantity) if float(quantity) % 1 else int(quantity). A fractional value
		// (and NaN or an infinity, whose remainder is NaN) stays a float; a whole value becomes
		// the exact integer, also beyond the long range (int(1e20) is 100000000000000000000).
		private static object _gtt_quantity(double quantity)
		{
			if (quantity % 1.0 != 0.0 || double.IsNaN(quantity) || double.IsInfinity(quantity))
				return quantity;
			if (quantity >= -9223372036854775808.0 && quantity < 9223372036854775808.0)
				return (long)quantity;
			return OAJson.Parse(OANumbers.IntText(quantity));
		}

		// Python str.upper() for the GTT fields: exact for ASCII and for the non-ASCII letters
		// whose Python upper case is ASCII (see the NOTE at the top of the file).
		private static string _gtt_upper(string text)
		{
			StringBuilder sb = new StringBuilder(text.Length + 4);
			foreach (char c in text)
			{
				if (c >= 'a' && c <= 'z')
					sb.Append((char)(c - 32));
				else if (c < 0x80)
					sb.Append(c);
				else
				{
					switch (c)
					{
						case '\u00DF': sb.Append("SS"); break;
						case '\u0131': sb.Append('I'); break;
						case '\u017F': sb.Append('S'); break;
						case '\uFB00': sb.Append("FF"); break;
						case '\uFB01': sb.Append("FI"); break;
						case '\uFB02': sb.Append("FL"); break;
						case '\uFB03': sb.Append("FFI"); break;
						case '\uFB04': sb.Append("FFL"); break;
						case '\uFB05': sb.Append("ST"); break;
						case '\uFB06': sb.Append("ST"); break;
						default: sb.Append(char.ToUpperInvariant(c)); break;
					}
				}
			}
			return sb.ToString();
		}
	}
}
