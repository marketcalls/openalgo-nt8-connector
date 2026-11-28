// OpenAlgo NinjaScript SDK for NinjaTrader 8
// Account.cs: account information, the twin of Python openalgo 2.4.1
// account.py (AccountAPI): ping, funds, orderbook, tradebook, positionbook,
// holdings, analyzerstatus, analyzertoggle, margin and charges. Same method
// names, same parameter names, the same JSON body on the wire.
//
// Copyright (c) 2026 OpenAlgo. MIT licensed, see LICENSE.
//
// NOTE: Python ping, funds, orderbook, tradebook, positionbook, holdings,
// analyzerstatus, analyzertoggle and margin take **kwargs "for future API
// extensions" and copy them into the body. The server schemas (PingSchema,
// FundsSchema, ..., AnalyzerToggleSchema, MarginCalculatorSchema) declare only
// their own fields and answer any other field with HTTP 400, so no extra
// parameters are offered (as in the MQL5 SDK). The raw post() client method
// covers a field a later server may accept.
//
// Responses: every method except charges goes through Python
// OrderAPI._make_request (OrderAPI comes first in the MRO of Python's api
// class): a non-200 answer becomes {"status": "error", "message": "HTTP
// <code>: <text>", "code": <code>, "error_type": "http_error"} and a 200 answer
// with status "error" becomes error_type "api_error". charges uses Python
// BaseAPI._post: a non-200 JSON object comes back as the server sent it, with
// "code" added.
//
// The pnl/symbols and chart routes (API-only, not in the Python SDK) are in
// Endpoints.cs.
#region Using declarations
using System;
using System.Collections;
using System.Collections.Generic;
#endregion

namespace NinjaTrader.NinjaScript.AddOns.OpenAlgo
{
	public partial class api
	{
		/// <summary>
		/// Checks that the API key is valid and returns the broker OpenAlgo is logged in to.
		/// POST /api/v1/ping.
		/// Response: {"data": {"broker": "broker_name", "message": "pong"}, "status": "success"}.
		/// An unknown API key, or a broker session that was logged out, is answered with HTTP 403
		/// ("Invalid openalgo apikey"), returned as error_type "http_error" with "code": 403.
		/// </summary>
		public OAJson ping()
		{
			return _make_request("ping", _payload());
		}

		/// <summary>
		/// Funds and margin details of the trading account. The values are strings; read them
		/// as numbers with Num("data.availablecash"). POST /api/v1/funds.
		/// Response: {"status": "success", "data": {"availablecash": "320.66", "collateral": "0.00",
		/// "m2mrealized": "3.27", "m2munrealized": "-7.88", "utiliseddebits": "679.34"}}.
		/// </summary>
		public OAJson funds()
		{
			return _make_request("funds", _payload());
		}

		/// <summary>
		/// Every order of the trading day, with statistics. POST /api/v1/orderbook.
		/// Response: {"status": "success", "data": {"orders": [{"action": "BUY", "symbol": "RELIANCE",
		/// "exchange": "NSE", "orderid": "250408000989443", "product": "MIS", "quantity": "1",
		/// "price": 1186.0, "pricetype": "MARKET", "order_status": "complete", "trigger_price": 0.0,
		/// "timestamp": "08-Apr-2025 13:58:03"}, ...], "statistics": {"total_buy_orders": 2.0,
		/// "total_sell_orders": 0.0, "total_completed_orders": 1.0, "total_open_orders": 0.0,
		/// "total_rejected_orders": 0.0}}}.
		/// </summary>
		public OAJson orderbook()
		{
			return _make_request("orderbook", _payload());
		}

		/// <summary>
		/// Every executed trade (fill) of the trading day; one order can have several rows.
		/// POST /api/v1/tradebook.
		/// Response: {"status": "success", "data": [{"action": "BUY", "symbol": "RELIANCE",
		/// "exchange": "NSE", "orderid": "250408000989443", "product": "MIS", "quantity": 1.0,
		/// "average_price": 1180.1, "timestamp": "13:58:03", "trade_value": 1180.1}, ...]}.
		/// </summary>
		public OAJson tradebook()
		{
			return _make_request("tradebook", _payload());
		}

		/// <summary>
		/// Every position of the day, closed ones included (quantity "0").
		/// POST /api/v1/positionbook.
		/// Response: {"status": "success", "data": [{"symbol": "NHPC", "exchange": "NSE",
		/// "product": "MIS", "quantity": "-1", "average_price": "83.74", "ltp": "83.72",
		/// "pnl": "0.02"}, ...]}.
		/// </summary>
		public OAJson positionbook()
		{
			return _make_request("positionbook", _payload());
		}

		/// <summary>
		/// Delivery holdings with P&amp;L and portfolio statistics. POST /api/v1/holdings.
		/// Response: {"status": "success", "data": {"holdings": [{"symbol": "RELIANCE",
		/// "exchange": "NSE", "product": "CNC", "quantity": 1, "pnl": -149.0, "pnlpercent": -11.1},
		/// ...], "statistics": {"totalholdingvalue": 1768.0, "totalinvvalue": 2001.0,
		/// "totalprofitandloss": -233.15, "totalpnlpercentage": -11.65}}}.
		/// </summary>
		public OAJson holdings()
		{
			return _make_request("holdings", _payload());
		}

		/// <summary>
		/// Whether OpenAlgo is in analyzer mode (sandbox), where orders are simulated.
		/// POST /api/v1/analyzer.
		/// Response: {"data": {"analyze_mode": true, "mode": "analyze", "total_logs": 2}, "status": "success"}.
		/// Check it before trading: <c>if (!client.analyzerstatus().Bool("data.analyze_mode"))</c>
		/// means orders go to the broker.
		/// </summary>
		public OAJson analyzerstatus()
		{
			return _make_request("analyzer", _payload());
		}

		/// <summary>
		/// Switches analyzer mode (sandbox) on or off. POST /api/v1/analyzer/toggle.
		/// Response: {"data": {"analyze_mode": true, "message": "Analyzer mode switched to analyze",
		/// "mode": "analyze", "total_logs": 2}, "status": "success"}.
		/// </summary>
		/// <param name="mode">true turns analyzer mode (sandbox) on, so orders are simulated; false turns it off, so orders go to the broker.</param>
		public OAJson analyzertoggle(bool mode)
		{
			OAJson payload = _payload()
				.Set("mode", mode);
			return _make_request("analyzer/toggle", payload);
		}

		/// <summary>
		/// Margin required for a basket of 1 to 50 positions (hedged baskets may get a margin
		/// benefit). POST /api/v1/margin.
		/// positions is a list of position objects (OAJson array, arrays or lists of anonymous
		/// types, dictionaries or POCOs), each with symbol, exchange, action, product, pricetype,
		/// quantity and optionally price and trigger_price. As in Python, quantity, price and
		/// trigger_price are sent as strings (Python str()), a missing price or trigger_price is
		/// sent as "0", and positions itself is not changed.
		/// Example: positions: new[] { new { symbol = "SBIN", exchange = "NSE", action = "BUY", product = "MIS", pricetype = "LIMIT", quantity = "10", price = "750.50" } }.
		/// Client-side checks, as Python (error_type "validation_error", nothing is sent):
		/// "Positions must be an array", "Positions array cannot be empty",
		/// "Maximum 50 positions allowed".
		/// Response: {"status": "success", "data": {"total_margin_required": 91555.7625,
		/// "span_margin": 0.0, "exposure_margin": 91555.7625}}.
		/// </summary>
		/// <param name="positions">The positions (a list of objects, at most 50).</param>
		public OAJson margin(object positions)
		{
			OAJson list;
			try
			{
				list = OAJson.From(positions);
			}
			catch (OAJsonException e)
			{
				// Python reaches the JSON encoder only with a list; anything else fails
				// the isinstance check first
				if (_account_is_list(positions))
					return _unexpected(e.Message);
				return _validation_error("Positions must be an array");
			}
			if (!list.IsArray)
				return _validation_error("Positions must be an array");
			if (list.Count == 0)
				return _validation_error("Positions array cannot be empty");
			if (list.Count > 50)
				return _validation_error("Maximum 50 positions allowed");

			OAJson processed = OAJson.NewArray();
			foreach (OAJson position in list)
			{
				// Python: for key, value in position.items()
				if (!position.IsObject)
					return _unexpected("'" + OAJson.PyTypeName(position) + "' object has no attribute 'items'");
				OAJson item = processed.AddObject();
				foreach (KeyValuePair<string, OAJson> m in position.Members)
				{
					// str(value) for quantity, price and trigger_price unless None
					if ((m.Key == "quantity" || m.Key == "price" || m.Key == "trigger_price") && !m.Value.IsNull)
						item.SetStr(m.Key, (object)m.Value);
					else
						item.Set(m.Key, m.Value);
				}
				// defaults for the optional fields (a price given as None stays None)
				if (!item.Has("price"))
					item.Set("price", "0");
				if (!item.Has("trigger_price"))
					item.Set("trigger_price", "0");
			}
			OAJson payload = _payload()
				.Set("positions", processed);
			return _make_request("margin", payload);
		}

		/// <summary>
		/// Brokerage and statutory charges for one order, before it is placed. OpenAlgo works the
		/// figures out from the brokerage plan saved on its /sandbox/commissions page and the
		/// published statutory rates; no broker is called, so the answer is the same with
		/// analyzer mode (sandbox) on or off. One call prices one order: a round trip is two
		/// calls, one per side. POST /api/v1/charges.
		/// Response: {"status": "success", "data": {"symbol": "RELIANCE", "exchange": "NSE",
		/// "product": "CNC", "action": "BUY", "quantity": 50, "price": 1350.0,
		/// "segment": "Equity Delivery", "trade_value": 67500.0, "charges": {"total": 104.13,
		/// "brokerage": 20.0, "taxes": {"gst": 3.99, "stt": 68.0, "stamp_duty": 10.0},
		/// "other_charges": {"transaction": 2.0, "clearing": 0.0, "ipft": 0.07,
		/// "sebi_turnover": 0.07}}}}.
		/// Errors come back as the server's JSON body with the HTTP status in "code" (400 for a
		/// missing or invalid field, 403 "Invalid openalgo apikey").
		/// </summary>
		/// <param name="symbol">Trading symbol in OpenAlgo format, e.g. "RELIANCE".</param>
		/// <param name="exchange">NSE, BSE, NFO, BFO, CDS, BCD, MCX, NCDEX, NCO or CRYPTO.</param>
		/// <param name="action">"BUY" or "SELL".</param>
		/// <param name="product">"MIS", "CNC" or "NRML" (on NSE and BSE it decides the segment: MIS intraday, CNC delivery).</param>
		/// <param name="quantity">Order quantity in units, never lots: one NIFTY lot of 65 is 65 (sent as a JSON number).</param>
		/// <param name="price">Price per unit, above zero: the premium for an option, the last traded price for a MARKET order (sent as a JSON number).</param>
		public OAJson charges(string symbol, string exchange, string action, string product, double quantity, double price)
		{
			OAJson payload = _payload()
				.Set("symbol", symbol)
				.Set("exchange", exchange)
				.Set("action", action)
				.Set("product", product)
				.Set("quantity", quantity)
				.Set("price", price);
			return _post("charges", payload);
		}

		// A value Python would hold as a list or tuple: a sequence that is neither text
		// nor a dictionary.
		private static bool _account_is_list(object value)
		{
			return value is IEnumerable && !(value is string) && !(value is IDictionary) && !(value is OAJson);
		}
	}
}
