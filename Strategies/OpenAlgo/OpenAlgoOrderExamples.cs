// OpenAlgo NinjaScript SDK sample strategy: one example of each order call, written with the
// values of the OpenAlgo Python SDK documentation.
//
// Copyright (c) 2026 OpenAlgo. MIT licensed, see LICENSE.
//
//   placeorder (MARKET, LIMIT, SL, SL-M), placesmartorder, modifyorder, cancelorder,
//   basketorder, splitorder, optionsorder, optionsmultiorder, placegttorder,
//   cancelgttorder, and with RunCloseAndCancelAll also closeposition and cancelallorder
//
// SAFETY: these are real order calls.
// - Nothing is sent unless ConfirmLiveOrders is true.
// - Before the first order the strategy reads analyzerstatus. It sends the examples only
//   when OpenAlgo is in analyzer mode (sandbox), where orders are simulated, unless
//   AllowLiveMode is also true. Switch OpenAlgo to analyzer mode first, with the Analyzer
//   toggle in the OpenAlgo web UI (or client.analyzertoggle(mode: true)).
// - closeposition squares off every open position and cancelallorder cancels every open
//   order of the account: they also need RunCloseAndCancelAll.
// - The client is created with owner: this, so nothing is sent while the strategy
//   processes historical data, runs in the Strategy Analyzer or on the Playback connection.
//
// Enable the strategy on any chart; the examples run once, when it reaches State.Realtime,
// on the client's ordered queue (one after another, never on the chart's thread). Every
// response is printed to the NinjaScript Output window.
#region Using declarations
using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using NinjaTrader.NinjaScript.AddOns.OpenAlgo;
#endregion

// The namespace follows the folder: bin/Custom/Strategies/OpenAlgo.
namespace NinjaTrader.NinjaScript.Strategies.OpenAlgo
{
	/// <summary>The order calls of the OpenAlgo Python SDK documentation. Sends nothing unless ConfirmLiveOrders is true.</summary>
	public class OpenAlgoOrderExamples : Strategy
	{
		private api client;
		private bool started;

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description		= "One example of each OpenAlgo order call. Sends nothing unless ConfirmLiveOrders is true, and only in analyzer mode (sandbox) unless AllowLiveMode is true.";
				Name			= "OpenAlgoOrderExamples";
				Calculate		= Calculate.OnBarClose;
				IsExitOnSessionCloseStrategy = false;

				ApiKey				= "";
				HostUrl				= "http://127.0.0.1:5000";
				ConfirmLiveOrders	= false;
				AllowLiveMode		= false;
				RunCloseAndCancelAll = false;
			}
			else if (State == State.Realtime)
			{
				if (started)
					return;
				started = true;
				string name = Name;
				Print(name + ": recommendation: switch OpenAlgo to analyzer mode (sandbox) before running these examples, "
					+ "with the Analyzer toggle in the OpenAlgo web UI, so the orders are simulated and never reach your broker.");
				if (!ConfirmLiveOrders)
				{
					Print(name + ": ConfirmLiveOrders is false, so nothing was sent. Set it to true to place the example orders.");
					return;
				}
				if (string.IsNullOrEmpty(ApiKey))
				{
					Print(name + ": enter your OpenAlgo API key in the API key input.");
					return;
				}
				client = new api(ApiKey, HostUrl, owner: this);
				bool allowLive = AllowLiveMode;
				bool closeAll = RunCloseAndCancelAll;
				client.enqueue(c => RunExamples(c, name, allowLive, closeAll));
			}
			else if (State == State.Terminated)
			{
				if (client != null)
				{
					// close() does not wait for an order in flight and does not abort it: its
					// on_done still prints OpenAlgo's answer. Queued orders that have not
					// started are not sent; their on_done prints the closed-client error.
					client.close();
					client = null;
				}
			}
		}

		protected override void OnBarUpdate()
		{
			// the examples run once from OnStateChange; bars are not used
		}

		private void Show(string name, string title, OAJson r)
		{
			Print(name + ": " + title + ": " + r.ToString());
		}

		// Runs on the client's queue thread: blocking calls are fine here, and Print is the only
		// NinjaScript member used.
		private OAJson RunExamples(api c, string name, bool allowLive, bool closeAll)
		{
			// read-only: which mode is OpenAlgo in?
			OAJson r = c.analyzerstatus();
			Show(name, "analyzerstatus", r);
			if (r.Str("status") != "success")
			{
				Print(name + ": could not read the analyzer status, so no order was sent.");
				return r;
			}
			if (r.Bool("data.analyze_mode"))
			{
				Print(name + ": analyzer mode (sandbox) is ON: the orders below are simulated.");
			}
			else if (!allowLive)
			{
				Print(name + ": OpenAlgo is in LIVE mode, so no order was sent. Switch OpenAlgo to analyzer mode (sandbox), "
					+ "or set AllowLiveMode to true to send these example orders to your broker.");
				return r;
			}
			else
			{
				Print(name + ": analyzer mode is OFF and AllowLiveMode is true: the orders below go to your broker (LIVE).");
			}

			// PlaceOrder: market order
			// Python: client.placeorder(strategy="Python", symbol="NHPC", action="BUY", exchange="NSE",
			//         price_type="MARKET", product="MIS", quantity=1)
			r = c.placeorder(strategy: "Python", symbol: "NHPC", action: "BUY", exchange: "NSE",
				price_type: "MARKET", product: "MIS", quantity: 1);
			Show(name, "placeorder MARKET", r);

			// PlaceOrder: limit order
			// Python: client.placeorder(strategy="Python", symbol="YESBANK", action="BUY", exchange="NSE",
			//         price_type="LIMIT", product="MIS", quantity="1", price="16", trigger_price="0",
			//         disclosed_quantity="0")
			r = c.placeorder(strategy: "Python", symbol: "YESBANK", action: "BUY", exchange: "NSE",
				price_type: "LIMIT", product: "MIS", quantity: 1, price: 16, trigger_price: 0, disclosed_quantity: 0);
			Show(name, "placeorder LIMIT", r);
			string limitOrderId = r.Str("orderid");

			// PlaceOrder: stop-loss limit order (SL): a sell stop below the market
			// Python: client.placeorder(strategy="Python", symbol="YESBANK", action="SELL", exchange="NSE",
			//         price_type="SL", product="MIS", quantity=1, price=15.45, trigger_price=15.5)
			r = c.placeorder(strategy: "Python", symbol: "YESBANK", action: "SELL", exchange: "NSE",
				price_type: "SL", product: "MIS", quantity: 1, price: 15.45, trigger_price: 15.5);
			Show(name, "placeorder SL", r);
			string slOrderId = r.Str("orderid");

			// PlaceOrder: stop-loss market order (SL-M)
			// Python: client.placeorder(strategy="Python", symbol="YESBANK", action="SELL", exchange="NSE",
			//         price_type="SL-M", product="MIS", quantity=1, trigger_price=15.5)
			r = c.placeorder(strategy: "Python", symbol: "YESBANK", action: "SELL", exchange: "NSE",
				price_type: "SL-M", product: "MIS", quantity: 1, trigger_price: 15.5);
			Show(name, "placeorder SL-M", r);
			string slmOrderId = r.Str("orderid");

			// PlaceSmartOrder: target a net position of 5 (position_size)
			// Python: client.placesmartorder(strategy="Python", symbol="TATAMOTORS", action="SELL",
			//         exchange="NSE", price_type="MARKET", product="MIS", quantity=1, position_size=5)
			r = c.placesmartorder(strategy: "Python", symbol: "TATAMOTORS", action: "SELL", exchange: "NSE",
				price_type: "MARKET", product: "MIS", quantity: 1, position_size: 5);
			Show(name, "placesmartorder", r);

			// ModifyOrder: the documentation modifies order 250408001002736; here the YESBANK limit
			// order placed above is modified when it was accepted.
			// Python: client.modifyorder(order_id="250408001002736", strategy="Python", symbol="YESBANK",
			//         action="BUY", exchange="NSE", price_type="LIMIT", product="CNC", quantity=1, price=16.5)
			string orderId = limitOrderId.Length > 0 ? limitOrderId : "250408001002736";
			r = c.modifyorder(order_id: orderId, strategy: "Python", symbol: "YESBANK", action: "BUY", exchange: "NSE",
				price_type: "LIMIT", product: "CNC", quantity: 1, price: 16.5);
			Show(name, "modifyorder", r);

			// CancelOrder: the limit order, then the two stop orders
			// Python: client.cancelorder(order_id="250408001002736", strategy="Python")
			r = c.cancelorder(order_id: orderId, strategy: "Python");
			Show(name, "cancelorder", r);
			if (slOrderId.Length > 0)
				Show(name, "cancelorder SL", c.cancelorder(order_id: slOrderId, strategy: "Python"));
			if (slmOrderId.Length > 0)
				Show(name, "cancelorder SL-M", c.cancelorder(order_id: slmOrderId, strategy: "Python"));

			// BasketOrder: orders is a list; anonymous types read like the Python dicts
			// Python: client.basketorder(orders=[{"symbol": "BHEL", "exchange": "NSE", "action": "BUY",
			//         "quantity": 1, "pricetype": "MARKET", "product": "MIS"}, {"symbol": "ZOMATO", ...}])
			r = c.basketorder(orders: new[]
			{
				new { symbol = "BHEL", exchange = "NSE", action = "BUY", quantity = 1, pricetype = "MARKET", product = "MIS" },
				new { symbol = "ZOMATO", exchange = "NSE", action = "SELL", quantity = 1, pricetype = "MARKET", product = "MIS" }
			});
			Show(name, "basketorder", r);
			foreach (OAJson result in r["results"])
				Print(name + ":   " + result.Str("symbol") + ": " + result.Str("status") + " " + result.Str("orderid"));

			// SplitOrder: 105 shares in orders of at most 20
			// Python: client.splitorder(symbol="YESBANK", exchange="NSE", action="SELL", quantity=105,
			//         splitsize=20, price_type="MARKET", product="MIS")
			r = c.splitorder(symbol: "YESBANK", exchange: "NSE", action: "SELL", quantity: 105, splitsize: 20,
				price_type: "MARKET", product: "MIS");
			Show(name, "splitorder", r);

			// OptionsOrder: NIFTY ATM call. The documentation's expiry has passed and the NIFTY lot
			// size changes over time, so both are looked up first (read-only calls).
			// Python: client.optionsorder(strategy="python", underlying="NIFTY", exchange="NSE_INDEX",
			//         expiry_date="28OCT25", offset="ATM", option_type="CE", action="BUY", quantity=75,
			//         price_type="MARKET", product="NRML")
			string expiryDate = "28OCT25";
			OAJson e = c.expiry(symbol: "NIFTY", exchange: "NFO", instrumenttype: "options");
			if (e.Str("status") == "success" && e["data"].Count > 0)
				expiryDate = e.Str("data.0").Replace("-", "");     // "DD-MMM-YY" to "DDMMMYY"
			double lot = 75;
			OAJson s = c.optionsymbol(underlying: "NIFTY", exchange: "NSE_INDEX", offset: "ATM", option_type: "CE",
				expiry_date: expiryDate);
			if (s.Str("status") == "success" && s.Int("lotsize") > 0)
				lot = s.Int("lotsize");
			Print(name + ": optionsorder: expiry " + expiryDate + ", quantity " + OANumbers.NumStr(lot) + " (one lot)");
			r = c.optionsorder(strategy: "python", underlying: "NIFTY", exchange: "NSE_INDEX", expiry_date: expiryDate,
				offset: "ATM", option_type: "CE", action: "BUY", quantity: lot, price_type: "MARKET", product: "NRML");
			Show(name, "optionsorder", r);

			// OptionsMultiOrder: a bull call spread (BUY legs are executed first)
			// Python: client.optionsmultiorder(strategy="python", underlying="NIFTY", exchange="NSE_INDEX",
			//         expiry_date="28OCT25", legs=[{"offset": "OTM5", "option_type": "CE", "action": "BUY",
			//         "quantity": 75}, {"offset": "OTM10", "option_type": "CE", "action": "SELL", "quantity": 75}])
			r = c.optionsmultiorder(strategy: "python", underlying: "NIFTY", exchange: "NSE_INDEX", expiry_date: expiryDate,
				legs: new[]
				{
					new { offset = "OTM5", option_type = "CE", action = "BUY", quantity = lot },
					new { offset = "OTM10", option_type = "CE", action = "SELL", quantity = lot }
				});
			Show(name, "optionsmultiorder", r);

			// PlaceGTTOrder: a SINGLE trigger (buy IDEA at 9.5 when it trades at 9.55), then cancel it
			// Python: client.placegttorder(strategy="Python", symbol="IDEA", action="BUY", exchange="NSE",
			//         trigger_type="SINGLE", product="CNC", quantity=1, price_type="LIMIT", price=9.5,
			//         triggerprice_sl=9.55)
			r = c.placegttorder(strategy: "Python", symbol: "IDEA", action: "BUY", exchange: "NSE", trigger_type: "SINGLE",
				product: "CNC", quantity: 1, price_type: "LIMIT", price: 9.5, triggerprice_sl: 9.55);
			Show(name, "placegttorder", r);
			string triggerId = r.Str("trigger_id");
			if (triggerId.Length > 0)
			{
				// Python: client.cancelgttorder(trigger_id="23132604291205", strategy="Python")
				Show(name, "cancelgttorder", c.cancelgttorder(trigger_id: triggerId, strategy: "Python"));
			}

			// Account-wide calls: they also need RunCloseAndCancelAll
			if (!closeAll)
			{
				Print(name + ": RunCloseAndCancelAll is false, so closeposition and cancelallorder were not sent.");
				return r;
			}

			// ClosePosition: squares off every open position of the account
			// Python: client.closeposition(strategy="Python")
			r = c.closeposition(strategy: "Python");
			Show(name, "closeposition", r);

			// CancelAllOrder: cancels every open order of the account
			// Python: client.cancelallorder(strategy="Python")
			r = c.cancelallorder(strategy: "Python");
			Show(name, "cancelallorder", r);
			return r;
		}

		#region Properties
		[PasswordPropertyText(true)]
		[Display(Name = "API key", Description = "Your OpenAlgo API key (OpenAlgo web UI, API Key page). Saved with the workspace like any input.", GroupName = "OpenAlgo", Order = 1)]
		public string ApiKey { get; set; }

		[Display(Name = "Host", Description = "OpenAlgo server URL, e.g. http://127.0.0.1:5000 or https://yourdomain.com.", GroupName = "OpenAlgo", Order = 2)]
		public string HostUrl { get; set; }

		[Display(Name = "Confirm live orders", Description = "true: really send the example orders. false: send nothing.", GroupName = "Safety", Order = 1)]
		public bool ConfirmLiveOrders { get; set; }

		[Display(Name = "Allow live mode", Description = "false: send the examples only while OpenAlgo is in analyzer mode (sandbox). true: also send them to your broker.", GroupName = "Safety", Order = 2)]
		public bool AllowLiveMode { get; set; }

		[Display(Name = "Run close and cancel all", Description = "true: also run closeposition and cancelallorder, which act on the whole account.", GroupName = "Safety", Order = 3)]
		public bool RunCloseAndCancelAll { get; set; }
		#endregion
	}
}
