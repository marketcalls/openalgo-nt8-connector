// OpenAlgo NinjaScript SDK for NinjaTrader 8
// Orders.cs: order placement and management, the twin of Python openalgo
// 2.4.1 orders.py (OrderAPI). Same method names, same parameter names, the
// same JSON body on the wire.
//
// Copyright (c) 2026 OpenAlgo. MIT licensed, see LICENSE.
//
// Required parameters come first (in Python order), then the optional ones
// (in Python order), then the **kwargs fields the server accepts. Python
// None is C# null and leaves the field out of the body. Python sends these
// numbers as strings (str(quantity)); a whole double prints as an integer
// ("1"), as Python prints the int a caller passes.
//
// NOTE: the placeorder and placesmartorder docstrings in Python list target,
// stoploss and trailing_sl as **kwargs. The server's OrderSchema and
// SmartOrderSchema do not declare them and answer HTTP 400 for unknown
// fields, so they are not offered (as in the MQL5 SDK). underlying_ltp is
// filled internally by the options order path and is not offered either.
//
// Responses follow Python OrderAPI._make_request: a non-200 answer becomes
// {"status": "error", "message": "HTTP <code>: <text>", "code": <code>,
// "error_type": "http_error"} and a 200 answer with status "error" becomes
// error_type "api_error".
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
		/// Places an order. POST /api/v1/placeorder.
		/// Response: {"orderid": "250408000989443", "status": "success"}.
		/// </summary>
		/// <param name="symbol">OpenAlgo symbol, e.g. "NHPC", "NIFTY30JAN25FUT".</param>
		/// <param name="action">"BUY" or "SELL".</param>
		/// <param name="exchange">Exchange code, e.g. "NSE", "NFO".</param>
		/// <param name="strategy">Strategy label.</param>
		/// <param name="price_type">"MARKET", "LIMIT", "SL" or "SL-M" (sent as "pricetype").</param>
		/// <param name="product">"MIS", "CNC" or "NRML".</param>
		/// <param name="quantity">Quantity (sent as a string, as Python str(quantity)).</param>
		/// <param name="price">Limit price for LIMIT and SL orders; null leaves it out.</param>
		/// <param name="trigger_price">Trigger price for SL and SL-M orders; null leaves it out.</param>
		/// <param name="disclosed_quantity">Disclosed quantity; null leaves it out.</param>
		public OAJson placeorder(string symbol, string action, string exchange, string strategy = "Python",
			string price_type = "MARKET", string product = "MIS", double quantity = 1,
			double? price = null, double? trigger_price = null, int? disclosed_quantity = null)
		{
			OAJson payload = _payload()
				.Set("strategy", strategy)
				.Set("symbol", symbol)
				.Set("action", action)
				.Set("exchange", exchange)
				.Set("pricetype", price_type)
				.Set("product", product)
				.SetStr("quantity", quantity)
				.SetStrOpt("price", price)
				.SetStrOpt("trigger_price", trigger_price)
				.SetStrOpt("disclosed_quantity", disclosed_quantity);
			return _make_request("placeorder", payload);
		}

		/// <summary>
		/// Places an order that brings the open position of symbol, exchange and product to
		/// position_size (5 long, -5 short, 0 flat); OpenAlgo trades only the difference.
		/// POST /api/v1/placesmartorder.
		/// Response: {"orderid": "250408000997543", "status": "success"}.
		/// </summary>
		/// <param name="symbol">OpenAlgo symbol.</param>
		/// <param name="action">"BUY" or "SELL".</param>
		/// <param name="exchange">Exchange code.</param>
		/// <param name="position_size">Target net position, signed (sent as a string).</param>
		/// <param name="strategy">Strategy label.</param>
		/// <param name="price_type">"MARKET", "LIMIT", "SL" or "SL-M" (sent as "pricetype").</param>
		/// <param name="product">"MIS", "CNC" or "NRML".</param>
		/// <param name="quantity">Signal quantity (sent as a string).</param>
		/// <param name="price">Limit price; null leaves it out.</param>
		/// <param name="trigger_price">Trigger price; null leaves it out.</param>
		/// <param name="disclosed_quantity">Disclosed quantity; null leaves it out.</param>
		public OAJson placesmartorder(string symbol, string action, string exchange, double position_size,
			string strategy = "Python", string price_type = "MARKET", string product = "MIS", double quantity = 1,
			double? price = null, double? trigger_price = null, int? disclosed_quantity = null)
		{
			OAJson payload = _payload()
				.Set("strategy", strategy)
				.Set("symbol", symbol)
				.Set("action", action)
				.Set("exchange", exchange)
				.Set("pricetype", price_type)
				.Set("product", product)
				.SetStr("quantity", quantity)
				.SetStr("position_size", position_size)
				.SetStrOpt("price", price)
				.SetStrOpt("trigger_price", trigger_price)
				.SetStrOpt("disclosed_quantity", disclosed_quantity);
			return _make_request("placesmartorder", payload);
		}

		/// <summary>
		/// Places several orders in one call. POST /api/v1/basketorder.
		/// orders is a list of order objects (OAJson array, arrays or lists of anonymous types,
		/// dictionaries or POCOs), each with symbol, exchange, action, quantity and optionally
		/// pricetype, product, price, trigger_price, disclosed_quantity. As in Python, every
		/// int or float in an order is sent as a string; orders itself is not changed.
		/// Example: orders: new[] { new { symbol = "BHEL", exchange = "NSE", action = "BUY", quantity = 1, pricetype = "MARKET", product = "MIS" } }.
		/// Response: {"status": "success", "results": [{"symbol": "BHEL", "status": "success", "orderid": "..."}, ...]}.
		/// </summary>
		/// <param name="orders">The orders (a list of objects).</param>
		/// <param name="strategy">Strategy label.</param>
		public OAJson basketorder(object orders, string strategy = "Python")
		{
			OAJson list;
			try
			{
				list = OAJson.From(orders);
			}
			catch (OAJsonException e)
			{
				return _unexpected(e.Message);
			}
			// Python: for order in orders: for key, value in order.items(): ...
			if (list.IsNull || list.IsNumber || list.IsBool)
				return _unexpected("'" + OAJson.PyTypeName(list) + "' object is not iterable");
			OAJson processed = OAJson.NewArray();
			if (list.IsString)
			{
				// iterating a str yields one-character strings, which have no items()
				if (list.Str().Length > 0)
					return _unexpected("'str' object has no attribute 'items'");
			}
			else if (list.IsObject)
			{
				// iterating a dict yields its keys
				if (list.Count > 0)
					return _unexpected("'str' object has no attribute 'items'");
			}
			else
			{
				foreach (OAJson order in list)
				{
					if (!order.IsObject)
						return _unexpected("'" + OAJson.PyTypeName(order) + "' object has no attribute 'items'");
					OAJson item = processed.AddObject();
					foreach (KeyValuePair<string, OAJson> m in order.Members)
					{
						// str(value) if isinstance(value, (int, float)) else value; a bool is an int
						if (m.Value.IsNumber || m.Value.IsBool)
							item.SetStr(m.Key, (object)m.Value);
						else
							item.Set(m.Key, m.Value);
					}
				}
			}
			OAJson payload = _payload()
				.Set("strategy", strategy)
				.Set("orders", processed);
			return _make_request("basketorder", payload);
		}

		/// <summary>
		/// Splits a large order into orders of splitsize each (the last one takes the
		/// remainder). POST /api/v1/splitorder.
		/// Response: {"status": "success", "split_size": 20, "total_quantity": 105, "results": [{"order_num": 1, "orderid": "...", "quantity": 20, "status": "success"}, ...]}.
		/// </summary>
		/// <param name="symbol">OpenAlgo symbol.</param>
		/// <param name="action">"BUY" or "SELL".</param>
		/// <param name="exchange">Exchange code.</param>
		/// <param name="quantity">Total quantity (sent as a string).</param>
		/// <param name="splitsize">Size of each order (sent as a string).</param>
		/// <param name="strategy">Strategy label.</param>
		/// <param name="price_type">"MARKET", "LIMIT", "SL" or "SL-M" (sent as "pricetype").</param>
		/// <param name="product">"MIS", "CNC" or "NRML".</param>
		/// <param name="price">Limit price; null leaves it out.</param>
		/// <param name="trigger_price">Trigger price; null leaves it out.</param>
		/// <param name="disclosed_quantity">Disclosed quantity; null leaves it out.</param>
		public OAJson splitorder(string symbol, string action, string exchange, double quantity, int splitsize,
			string strategy = "Python", string price_type = "MARKET", string product = "MIS",
			double? price = null, double? trigger_price = null, int? disclosed_quantity = null)
		{
			OAJson payload = _payload()
				.Set("strategy", strategy)
				.Set("symbol", symbol)
				.Set("action", action)
				.Set("exchange", exchange)
				.SetStr("quantity", quantity)
				.SetStr("splitsize", splitsize)
				.Set("pricetype", price_type)
				.Set("product", product)
				.SetStrOpt("price", price)
				.SetStrOpt("trigger_price", trigger_price)
				.SetStrOpt("disclosed_quantity", disclosed_quantity);
			return _make_request("splitorder", payload);
		}

		/// <summary>
		/// Current status of one order. POST /api/v1/orderstatus.
		/// Response: {"status": "success", "data": {"action": "BUY", "order_status": "complete", "orderid": "...", "price": 0, ...}}.
		/// </summary>
		/// <param name="order_id">Order id (sent as "orderid").</param>
		/// <param name="strategy">Strategy label.</param>
		public OAJson orderstatus(string order_id, string strategy = "Python")
		{
			OAJson payload = _payload()
				.Set("strategy", strategy)
				.Set("orderid", order_id);
			return _make_request("orderstatus", payload);
		}

		/// <summary>
		/// Net open quantity of one symbol, exchange and product. POST /api/v1/openposition.
		/// Response: {"quantity": "-10", "status": "success"} (read it with Num("quantity"): with
		/// no position the server sends the number 0).
		/// </summary>
		/// <param name="symbol">OpenAlgo symbol.</param>
		/// <param name="exchange">Exchange code.</param>
		/// <param name="product">"MIS", "CNC" or "NRML".</param>
		/// <param name="strategy">Strategy label.</param>
		public OAJson openposition(string symbol, string exchange, string product, string strategy = "Python")
		{
			OAJson payload = _payload()
				.Set("strategy", strategy)
				.Set("symbol", symbol)
				.Set("exchange", exchange)
				.Set("product", product);
			return _make_request("openposition", payload);
		}

		/// <summary>
		/// Modifies an open order. The server needs the full order, not only what changes.
		/// POST /api/v1/modifyorder. Response: {"orderid": "250408001002736", "status": "success"}.
		/// </summary>
		/// <param name="order_id">Order id (sent as "orderid").</param>
		/// <param name="symbol">OpenAlgo symbol.</param>
		/// <param name="action">"BUY" or "SELL".</param>
		/// <param name="exchange">Exchange code.</param>
		/// <param name="product">"MIS", "CNC" or "NRML".</param>
		/// <param name="quantity">New quantity (sent as a string).</param>
		/// <param name="price">New price (sent as a string).</param>
		/// <param name="strategy">Strategy label.</param>
		/// <param name="price_type">"MARKET", "LIMIT", "SL" or "SL-M" (sent as "pricetype").</param>
		/// <param name="disclosed_quantity">Disclosed quantity (always sent, default 0).</param>
		/// <param name="trigger_price">Trigger price (always sent, default 0).</param>
		public OAJson modifyorder(string order_id, string symbol, string action, string exchange, string product,
			double quantity, double price, string strategy = "Python", string price_type = "LIMIT",
			int disclosed_quantity = 0, double trigger_price = 0)
		{
			OAJson payload = _payload()
				.Set("orderid", order_id)
				.Set("strategy", strategy)
				.Set("symbol", symbol)
				.Set("action", action)
				.Set("exchange", exchange)
				.Set("pricetype", price_type)
				.Set("product", product)
				.SetStr("quantity", quantity)
				.SetStr("price", price)
				.SetStr("disclosed_quantity", disclosed_quantity)
				.SetStr("trigger_price", trigger_price);
			return _make_request("modifyorder", payload);
		}

		/// <summary>
		/// Cancels one open order. POST /api/v1/cancelorder.
		/// Response: {"orderid": "250408001002736", "status": "success"}.
		/// </summary>
		/// <param name="order_id">Order id (sent as "orderid").</param>
		/// <param name="strategy">Strategy label.</param>
		public OAJson cancelorder(string order_id, string strategy = "Python")
		{
			OAJson payload = _payload()
				.Set("orderid", order_id)
				.Set("strategy", strategy);
			return _make_request("cancelorder", payload);
		}

		/// <summary>
		/// Closes ALL open positions of the account. WARNING: account-wide, not scoped to a
		/// strategy: strategy is a label for logging only. To exit one position, send an
		/// opposite order for that symbol. POST /api/v1/closeposition.
		/// Response: {"message": "All Open Positions Squared Off", "status": "success"}.
		/// </summary>
		/// <param name="strategy">Strategy label (does not filter positions).</param>
		public OAJson closeposition(string strategy = "Python")
		{
			OAJson payload = _payload()
				.Set("strategy", strategy);
			return _make_request("closeposition", payload);
		}

		/// <summary>
		/// Cancels ALL open and trigger-pending orders of the account, including stop-loss
		/// orders protecting other positions. WARNING: account-wide, not scoped to a strategy:
		/// strategy is a label for logging only. To cancel one order, use cancelorder.
		/// POST /api/v1/cancelallorder.
		/// Response: {"status": "success", "message": "Canceled 5 orders. Failed to cancel 0 orders.", "canceled_orders": [...], "failed_cancellations": []}.
		/// </summary>
		/// <param name="strategy">Strategy label (does not filter orders).</param>
		public OAJson cancelallorder(string strategy = "Python")
		{
			OAJson payload = _payload()
				.Set("strategy", strategy);
			return _make_request("cancelallorder", payload);
		}
	}
}
