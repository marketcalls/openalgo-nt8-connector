// OpenAlgo NinjaScript SDK for NinjaTrader 8
// Data.cs: market data (quotes, depth, history, symbol search, expiries,
// instruments, synthetic futures), the twin of Python openalgo 2.4.1 data.py
// (DataAPI). Same method names, same parameter names, the same JSON body on
// the wire.
//
// Copyright (c) 2026 OpenAlgo. MIT licensed, see LICENSE.
//
// Required parameters come first (in Python order), then the optional ones.
// Python None is C# null. Python sends every data field as the caller passed
// it (no str() conversion), so a null string is sent as JSON null, exactly as
// Python sends None.
//
// NOTE: every data.py method except instruments and interval takes **kwargs
// "for future API extensions". The server schemas (QuotesSchema,
// MultiQuotesSchema, DepthSchema, SymbolSchema, SearchSchema, HistorySchema,
// IntervalsSchema, ExpirySchema, SyntheticFutureSchema) declare no other
// field and answer HTTP 400 for unknown ones, so no extra parameter is
// offered (as in the MQL5 SDK). The raw post() and get() client methods reach
// any future field.
//
// NOTE: where Python returns a pandas DataFrame (history, instruments) this
// module returns the API JSON with the rows as an array under "data", as the
// MQL5 SDK does. Python's checks on that data are mirrored (no rows gives
// error_type "no_data", a shape pandas cannot read gives "processing_error"
// with the data under "raw_data"); see history and instruments.
//
// Responses follow Python OrderAPI._make_request (the handler data.py's
// self._make_request reaches on the api class): a non-200 answer becomes
// {"status": "error", "message": "HTTP <code>: <text>", "code": <code>,
// "error_type": "http_error"} and a 200 answer with status "error" becomes
// error_type "api_error". The instruments GET uses the same handling.
#region Using declarations
using System;
using System.Collections.Generic;
#endregion

namespace NinjaTrader.NinjaScript.AddOns.OpenAlgo
{
	public partial class api
	{
		// Python instruments(): the exchanges downloaded one by one when exchange is None.
		private static readonly string[] _data_all_exchanges =
			{ "NSE", "BSE", "NFO", "BFO", "MCX", "CDS", "BCD", "NSE_INDEX", "BSE_INDEX" };

		/// <summary>
		/// Real-time quote of one symbol: OHLC, LTP, bid, ask, previous close, volume and OI.
		/// POST /api/v1/quotes.
		/// Response: {"status": "success", "data": {"open": 1172.0, "high": 1196.6, "low": 1163.3, "ltp": 1187.75, "ask": 1188.0, "bid": 1187.85, "prev_close": 1165.7, "volume": 14414545}}.
		/// Read it with r.Num("data.ltp").
		/// </summary>
		/// <param name="symbol">OpenAlgo symbol, e.g. "RELIANCE", "NIFTY30JAN25FUT".</param>
		/// <param name="exchange">Exchange code, e.g. "NSE", "NFO", "NSE_INDEX".</param>
		public OAJson quotes(string symbol, string exchange)
		{
			OAJson payload = _payload()
				.Set("symbol", symbol)
				.Set("exchange", exchange);
			return _make_request("quotes", payload);
		}

		/// <summary>
		/// Real-time quotes of several symbols in one request. POST /api/v1/multiquotes.
		/// symbols is a list of {"symbol", "exchange"} objects (OAJson array, arrays or lists
		/// of anonymous types, dictionaries or POCOs), sent as given; it is not changed.
		/// Example: symbols: new[] { new { symbol = "RELIANCE", exchange = "NSE" }, new { symbol = "TCS", exchange = "NSE" } }.
		/// Response (each entry holds "data", or "error" for a symbol that failed):
		/// {"status": "success", "results": [{"symbol": "RELIANCE", "exchange": "NSE", "data": {"open": 1542.3, "high": 1571.6, "low": 1540.5, "ltp": 1569.9, "prev_close": 1539.7, "ask": 1569.9, "bid": 0, "oi": 0, "volume": 14054299}}, ...]}.
		/// </summary>
		/// <param name="symbols">The symbol and exchange pairs (a list of objects).</param>
		public OAJson multiquotes(object symbols)
		{
			OAJson list;
			try
			{
				list = OAJson.From(symbols);
			}
			catch (OAJsonException e)
			{
				return _unexpected(e.Message);
			}
			OAJson payload = _payload();
			payload.PutRaw("symbols", list);
			return _make_request("multiquotes", payload);
		}

		/// <summary>
		/// Market depth (order book) of one symbol over REST, with five levels of bids and
		/// asks. POST /api/v1/depth.
		/// Response: {"status": "success", "data": {"open": 760.0, "high": 774.0, "low": 758.15, "ltp": 769.6, "ltq": 205, "prev_close": 746.9, "volume": 9362799, "oi": 161265750, "totalbuyqty": 591351, "totalsellqty": 835701, "asks": [{"price": 769.6, "quantity": 767}, ...], "bids": [{"price": 769.4, "quantity": 886}, ...]}}.
		/// Read the best bid with r.Num("data.bids.0.price"). This is not the shape of the
		/// WebSocket depth snapshot.
		/// </summary>
		/// <param name="symbol">OpenAlgo symbol, e.g. "SBIN".</param>
		/// <param name="exchange">Exchange code, e.g. "NSE".</param>
		public OAJson depth(string symbol, string exchange)
		{
			OAJson payload = _payload()
				.Set("symbol", symbol)
				.Set("exchange", exchange);
			return _make_request("depth", payload);
		}

		/// <summary>
		/// Details of one symbol: broker symbol, token, lot size, tick size, expiry and
		/// strike. POST /api/v1/symbol.
		/// Response: {"status": "success", "data": {"brexchange": "NSE_FO", "brsymbol": "NIFTY FUT 30 DEC 25", "exchange": "NFO", "expiry": "30-DEC-25", "freeze_qty": 1800, "id": 57900, "instrumenttype": "FUT", "lotsize": 65, "name": "NIFTY", "strike": 0, "symbol": "NIFTY30DEC25FUT", "tick_size": 10, "token": "NSE_FO|49543"}}.
		/// </summary>
		/// <param name="symbol">OpenAlgo symbol, e.g. "NIFTY30DEC25FUT", "RELIANCE".</param>
		/// <param name="exchange">Exchange code, e.g. "NFO", "NSE".</param>
		public OAJson symbol(string symbol, string exchange)
		{
			OAJson payload = _payload()
				.Set("symbol", symbol)
				.Set("exchange", exchange);
			return _make_request("symbol", payload);
		}

		/// <summary>
		/// Searches the instrument master. POST /api/v1/search.
		/// Response (no match is still "success" with an empty "data"):
		/// {"status": "success", "message": "Found 7 matching symbols", "data": [{"brexchange": "NSE_FO", "brsymbol": "NIFTY 26000 CE 30 DEC 25", "exchange": "NFO", "expiry": "30-DEC-25", "freeze_qty": 1800, "instrumenttype": "CE", "lotsize": 65, "name": "NIFTY", "strike": 26000, "symbol": "NIFTY30DEC2526000CE", "tick_size": 5, "token": "NSE_FO|71399"}, ...]}.
		/// </summary>
		/// <param name="query">Search text, e.g. "NIFTY 26000 DEC CE".</param>
		/// <param name="exchange">Optional exchange filter, e.g. "NFO"; null or "" searches every exchange (not sent, as Python's "if exchange:").</param>
		public OAJson search(string query, string exchange = null)
		{
			OAJson payload = _payload()
				.Set("query", query);
			// Python: if exchange: payload["exchange"] = exchange
			if (!string.IsNullOrEmpty(exchange))
				payload.Set("exchange", exchange);
			return _make_request("search", payload);
		}

		/// <summary>
		/// Historical OHLCV candles. POST /api/v1/history.
		/// Python returns a pandas DataFrame; this returns the API JSON with the candles as an
		/// array under "data". As in Python, the rows are sorted by timestamp and rows with a
		/// duplicate timestamp are dropped (the first is kept); rows without a timestamp go
		/// last. "timestamp" stays Unix epoch seconds (UTC), where Python converts it to a
		/// datetime (Asia/Kolkata for every interval except D, W and M): for Indian time use
		/// DateTimeOffset.FromUnixTimeSeconds(bar.Int("timestamp")).ToOffset(TimeSpan.FromHours(5.5)).
		/// Python's checks are mirrored: no rows gives {"status": "error", "message": "No data
		/// available for the specified period", "error_type": "no_data"} (source "api"); data
		/// pandas cannot read gives error_type "processing_error" with the data under
		/// "raw_data". With source "db" and nothing downloaded the server answers HTTP 404,
		/// returned as error_type "http_error" with "code": 404.
		/// Response: {"status": "success", "data": [{"timestamp": 1743480300, "open": 766.50, "high": 774.00, "low": 763.20, "close": 772.50, "volume": 318625, "oi": 0}, {"timestamp": 1743480600, "open": 772.45, "high": 774.95, "low": 772.10, "close": 773.20, "volume": 197189, "oi": 0}, ...]}.
		/// </summary>
		/// <param name="symbol">OpenAlgo symbol, e.g. "SBIN".</param>
		/// <param name="exchange">Exchange code, e.g. "NSE".</param>
		/// <param name="interval">One of 1s 5s 10s 15s 30s 45s, 1m 2m 3m 5m 10m 15m 20m 30m, 1h 2h 3h 4h, D W M Q Y (Q and Y only with source "db"); with source "api" also one the broker supports (see intervals()).</param>
		/// <param name="start_date">Start date "YYYY-MM-DD", sent as given.</param>
		/// <param name="end_date">End date "YYYY-MM-DD", sent as given.</param>
		/// <param name="source">"api" (the broker, default) or "db" (the OpenAlgo Historify store).</param>
		public OAJson history(string symbol, string exchange, string interval, string start_date, string end_date,
			string source = "api")
		{
			OAJson payload = _payload()
				.Set("symbol", symbol)
				.Set("exchange", exchange)
				.Set("interval", interval)
				.Set("start_date", start_date)
				.Set("end_date", end_date)
				.Set("source", source);
			OAJson result = _make_request("history", payload);
			if (!_data_is_success(result) || !result.Has("data"))
				return result;

			OAJson data = result["data"];
			// pd.DataFrame(result['data']) raises for a shape it cannot read
			string error = _data_frame_error(data);
			if (error == null && _data_frame_empty(data))
				return _data_error(result, "No data available for the specified period", "no_data", null);
			if (error == null && data.IsArray)
			{
				OAJson rows;
				error = _data_history_tidy(data, out rows);
				if (error == null && rows != null)
					result.PutRaw("data", rows);
			}
			if (error != null)
				return _data_error(result, "Failed to process historical data: " + error, "processing_error", data);
			return result;
		}

		/// <summary>
		/// History intervals the connected broker supports, limited to the ones history()
		/// accepts (Q and Y are never listed). POST /api/v1/intervals.
		/// Response: {"status": "success", "data": {"months": [], "weeks": [], "days": ["D"], "hours": ["1h"], "minutes": ["10m", "15m", "1m", "30m", "3m", "5m"], "seconds": []}}.
		/// </summary>
		public OAJson intervals()
		{
			OAJson payload = _payload();
			return _make_request("intervals", payload);
		}

		/// <summary>
		/// Legacy name of <see cref="intervals"/> (Python keeps it for old code); the same
		/// request and response. POST /api/v1/intervals.
		/// </summary>
		public OAJson interval()
		{
			return intervals();
		}

		/// <summary>
		/// Expiry dates of an underlying's futures or options. POST /api/v1/expiry.
		/// Dates come as DD-MMM-YY ("10-JUL-25"); the option methods want DDMMMYY, so remove
		/// the hyphens: r.Str("data.0").Replace("-", "").
		/// Response: {"status": "success", "message": "Found 18 expiry dates for NIFTY options in NFO", "data": ["10-JUL-25", "17-JUL-25", "24-JUL-25", ...]}.
		/// </summary>
		/// <param name="symbol">Underlying, e.g. "NIFTY".</param>
		/// <param name="exchange">Derivatives exchange: NFO, BFO, MCX, CDS, NCO, BCD, NCDEX or CRYPTO.</param>
		/// <param name="instrumenttype">"futures" or "options" (lower case).</param>
		public OAJson expiry(string symbol, string exchange, string instrumenttype)
		{
			OAJson payload = _payload()
				.Set("symbol", symbol)
				.Set("exchange", exchange)
				.Set("instrumenttype", instrumenttype);
			return _make_request("expiry", payload);
		}

		/// <summary>
		/// Downloads the instrument master. GET /api/v1/instruments?apikey=...&amp;exchange=....
		/// Python returns a pandas DataFrame; this returns the API JSON with the rows as an
		/// array under "data".
		/// With an exchange: one request; an exchange without rows gives {"status": "error",
		/// "message": "No instruments available for the specified exchange", "error_type":
		/// "no_data"}.
		/// With exchange null (the default), as Python: NSE, BSE, NFO, BFO, MCX, CDS, BCD,
		/// NSE_INDEX and BSE_INDEX are downloaded one by one and their rows merged into
		/// {"status": "success", "data": [...]}; an exchange that fails is skipped, and when
		/// none gives rows the answer is {"status": "error", "message": "Failed to fetch
		/// instruments from any exchange", "error_type": "no_data"}. That is a large download:
		/// pass an exchange whenever you can. last_status() and last_raw() then describe the
		/// last exchange requested (BSE_INDEX).
		/// Response: {"status": "success", "message": "Found 1 instruments", "data": [{"symbol": "NIFTY30JUL2625000CE", "brsymbol": "NIFTY26JUL25000CE", "name": "NIFTY", "exchange": "NFO", "brexchange": "NFO", "token": "12345", "expiry": "30-JUL-26", "strike": 25000, "lotsize": 65, "instrumenttype": "CE", "tick_size": 0.05}]}.
		/// </summary>
		/// <param name="exchange">Exchange to download, e.g. "NSE", "NFO"; null downloads all nine (see above).</param>
		public OAJson instruments(string exchange = null)
		{
			if (exchange == null)
				return _data_instruments_all();

			OAJson result = _get("instruments", _query().Add("exchange", exchange), OAMode.Legacy);
			if (!_data_is_success(result) || !result.Has("data"))
				return result;
			OAJson data = result["data"];
			string error = _data_frame_error(data);
			if (error != null)
				return _data_error(result, "Failed to process instruments data: " + error, "processing_error", data);
			if (_data_frame_empty(data))
				return _data_error(result, "No instruments available for the specified exchange", "no_data", null);
			return result;
		}

		/// <summary>
		/// Synthetic future price from the ATM call and put (strike + call premium - put
		/// premium). A calculation only: no order is placed. POST /api/v1/syntheticfuture.
		/// Response: {"status": "success", "underlying": "NIFTY", "underlying_ltp": 25910.05, "expiry": "25NOV25", "atm_strike": 25900.0, "synthetic_future_price": 25980.05}.
		/// </summary>
		/// <param name="underlying">Underlying symbol, e.g. "NIFTY", "BANKNIFTY", "RELIANCE".</param>
		/// <param name="exchange">Underlying exchange: "NSE_INDEX", "BSE_INDEX", "NSE" or "BSE".</param>
		/// <param name="expiry_date">Expiry in DDMMMYY, e.g. "28NOV25".</param>
		public OAJson syntheticfuture(string underlying, string exchange, string expiry_date)
		{
			OAJson payload = _payload()
				.Set("underlying", underlying)
				.Set("exchange", exchange)
				.Set("expiry_date", expiry_date);
			return _make_request("syntheticfuture", payload);
		}

		// ------------------------------------------------------------------
		// Helpers (pandas behaviour that decides Python's answer)
		// ------------------------------------------------------------------

		// Python instruments() with exchange None: nine GETs, failures skipped, rows merged.
		private OAJson _data_instruments_all()
		{
			// Python would skip every refused exchange and answer no_data; the guard's own
			// error says why nothing was sent.
			OAJson blocked = _guard();
			if (blocked != null)
				return _remember(blocked);

			OAJson rows = OAJson.NewArray();
			OAJson last = null;
			foreach (string exch in _data_all_exchanges)
			{
				OAJson result = _get("instruments", _query().Add("exchange", exch), OAMode.Legacy);
				last = result;
				if (!_data_is_success(result) || !result.Has("data"))
					continue;
				OAJson data = result["data"];
				// pd.DataFrame(data) that raises or is empty is skipped
				if (_data_frame_error(data) != null || _data_frame_empty(data))
					continue;
				// NOTE: Python would also merge data sent as an object of columns; the server
				// sends a list of rows, and only a list is merged here.
				if (!data.IsArray)
					continue;
				foreach (OAJson row in data)
					rows.AppendRaw(row);
			}

			OAJson merged;
			if (rows.Count == 0)
			{
				merged = OAResponses.Error("Failed to fetch instruments from any exchange", "no_data");
			}
			else
			{
				merged = OAJson.NewObject();
				merged.PutRaw("status", OAJson.StringValue("success"));
				merged.PutRaw("data", rows);
			}
			if (last != null)
			{
				merged.HttpStatus = last.HttpStatus;
				merged.RawBody = last.RawBody;
			}
			return _remember(merged);
		}

		// Python: result.get('status') == 'success'
		private static bool _data_is_success(OAJson result)
		{
			OAJson status = result["status"];
			return status.IsString && status.Str() == "success";
		}

		// A Python-built error dict for a response that did arrive: it keeps the response's
		// HTTP status and body (last_status(), last_raw()); raw_data is added when given.
		private OAJson _data_error(OAJson response, string message, string error_type, OAJson raw_data)
		{
			OAJson e = OAResponses.Error(message, error_type);
			if (raw_data != null)
				e.PutRaw("raw_data", raw_data);
			e.HttpStatus = response.HttpStatus;
			e.RawBody = response.RawBody;
			return _remember(e);
		}

		// The text of the exception pandas.DataFrame(data) raises for a shape it cannot read,
		// or null: a string, number or bool, or a dict holding only scalar values.
		private static string _data_frame_error(OAJson data)
		{
			if (data.IsString || data.IsNumber || data.IsBool)
				return "DataFrame constructor not properly called!";
			if (data.IsObject && data.Count > 0)
			{
				foreach (OAJson v in data)
					if (v.IsArray || v.IsObject)
						return null;
				return "If using all scalar values, you must pass an index";
			}
			return null;
		}

		// True when pandas.DataFrame(data).empty: null, [], {}, a list whose rows are all
		// empty ({} or []), or a dict whose columns hold no value ({"a": []}).
		private static bool _data_frame_empty(OAJson data)
		{
			if (data.IsNull)
				return true;
			if (data.IsArray)
			{
				foreach (OAJson row in data)
					if (!((row.IsObject || row.IsArray) && row.Count == 0))
						return false;
				return true;
			}
			if (data.IsObject)
			{
				if (data.Count == 0)
					return true;
				bool column = false;
				foreach (OAJson v in data)
				{
					if (v.IsArray || v.IsObject)
					{
						if (v.Count > 0)
							return false;
						column = true;
					}
				}
				return column;
			}
			return false;
		}

		// Python history(): df["timestamp"], pd.to_datetime(unit="s"), sort_index() and
		// dropping duplicated timestamps (keep first). Returns the exception text Python
		// gets, or null; rows is the tidied list, or null when data stays as received.
		// A missing or null timestamp is NaT: those rows sort last and only the first is
		// kept. A text timestamp is left alone (pandas would parse it as a date or fail;
		// the server sends epoch seconds), so the rows are then returned as received.
		private static string _data_history_tidy(OAJson data, out OAJson rows)
		{
			rows = null;
			int n = data.Count;
			double[] keys = new double[n];
			bool[] nat = new bool[n];
			bool any = false;
			bool text = false;
			string typeError = null;
			for (int i = 0; i < n; i++)
			{
				OAJson row = data[i];
				nat[i] = true;
				if (!row.IsObject || !row.Has("timestamp"))
					continue;
				any = true;
				OAJson t = row["timestamp"];
				if (t.IsNumber)
				{
					double d = t.Num();
					if (!double.IsNaN(d))
					{
						keys[i] = d;
						nat[i] = false;
					}
				}
				else if (t.IsString)
				{
					text = true;
				}
				else if (!t.IsNull && typeError == null)
				{
					typeError = "<class '" + OAJson.PyTypeName(t) + "'> is not convertible to datetime";
				}
			}
			if (!any)
				return "'timestamp'";   // Python KeyError('timestamp')
			if (text)
				return null;
			if (typeError != null)
				return typeError;

			// stable order: by timestamp, NaT last, ties in their original order
			int[] order = new int[n];
			for (int i = 0; i < n; i++)
				order[i] = i;
			Array.Sort(order, (a, b) =>
			{
				if (nat[a] != nat[b])
					return nat[a] ? 1 : -1;
				if (!nat[a])
				{
					int c = keys[a].CompareTo(keys[b]);
					if (c != 0)
						return c;
				}
				return a.CompareTo(b);
			});

			List<int> kept = new List<int>(n);
			for (int k = 0; k < n; k++)
			{
				int i = order[k];
				if (kept.Count > 0)
				{
					int p = kept[kept.Count - 1];
					if (nat[i] && nat[p])
						continue;
					if (!nat[i] && !nat[p] && keys[i] == keys[p])
						continue;
				}
				kept.Add(i);
			}

			bool same = kept.Count == n;
			for (int k = 0; same && k < n; k++)
				if (kept[k] != k)
					same = false;
			if (same)
				return null;

			rows = OAJson.NewArray();
			foreach (int i in kept)
				rows.AppendRaw(data[i]);
			return null;
		}
	}
}
