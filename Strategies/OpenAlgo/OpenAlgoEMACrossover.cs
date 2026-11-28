// OpenAlgo NinjaScript SDK sample strategy: an EMA crossover that trades through OpenAlgo.
//
// Copyright (c) 2026 OpenAlgo. MIT licensed, see LICENSE.
//
// The EMAs are computed on the chart's instrument and bar type. When a bar closes in real
// time, the last two closed bars are compared:
//   fast EMA crosses above the slow EMA: placesmartorder BUY with position_size = +Quantity
//   fast EMA crosses below the slow EMA: placesmartorder SELL with position_size = -Quantity
//   (short), or 0 (flat) when AllowShort is false
// placesmartorder trades only the difference between the current OpenAlgo position and
// position_size, so a reversal from short to long is one order.
//
// The orders go to OpenAlgoSymbol on OpenAlgoExchange through your OpenAlgo server, which
// routes them to your broker. The chart instrument only produces the signal, and no
// NinjaTrader order is placed.
//
// SAFETY
// - EnableOrders is false by default: the strategy prints its signals and sends no order.
//   Run it with OpenAlgo in analyzer mode (sandbox) first.
// - It acts only on bars that close in real time (State.Realtime), at most once per bar.
// - The client is created with owner: this, so while the strategy processes historical
//   data, runs in the Strategy Analyzer or runs on the Playback connection, every request
//   is refused (historical_blocked, playback_blocked) and nothing reaches the account.
// - Orders go through client.enqueue: OnBarUpdate never waits for the network, and two
//   signals reach OpenAlgo in the order they happened.
#region Using declarations
using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Windows.Media;
using NinjaTrader.NinjaScript.AddOns.OpenAlgo;
using NinjaTrader.NinjaScript.Indicators;
#endregion

// The namespace follows the folder: bin/Custom/Strategies/OpenAlgo.
namespace NinjaTrader.NinjaScript.Strategies.OpenAlgo
{
	/// <summary>EMA crossover that sends OpenAlgo smart orders. Prints signals only until EnableOrders is true.</summary>
	public class OpenAlgoEMACrossover : Strategy
	{
		private EMA emaFast;
		private EMA emaSlow;
		private api client;
		private int lastSignalBar = -1;

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description					= "EMA crossover that places OpenAlgo smart orders (placesmartorder). Prints signals only until EnableOrders is true.";
				Name						= "OpenAlgoEMACrossover";
				Calculate					= Calculate.OnBarClose;
				BarsRequiredToTrade			= 20;
				IsExitOnSessionCloseStrategy = false;

				ApiKey						= "";
				HostUrl						= "http://127.0.0.1:5000";
				StrategyLabel				= "NinjaTrader EMA Crossover";
				OpenAlgoSymbol				= "RELIANCE";
				OpenAlgoExchange			= "NSE";
				OpenAlgoProduct				= "MIS";
				Quantity					= 1;
				FastPeriod					= 9;
				SlowPeriod					= 21;
				AllowShort					= true;
				EnableOrders				= false;
			}
			else if (State == State.DataLoaded)
			{
				emaFast = EMA(FastPeriod);
				emaSlow = EMA(SlowPeriod);
				emaFast.Plots[0].Brush = Brushes.Goldenrod;
				emaSlow.Plots[0].Brush = Brushes.SeaGreen;
				AddChartIndicator(emaFast);
				AddChartIndicator(emaSlow);
			}
			else if (State == State.Realtime)
			{
				// Historical bars are done: from here on a closed bar may produce an order.
				if (string.IsNullOrEmpty(ApiKey))
				{
					Print(Name + ": enter your OpenAlgo API key in the API key input. Nothing is sent.");
					return;
				}
				if (FastPeriod >= SlowPeriod)
				{
					Print(Name + ": the fast EMA period must be smaller than the slow one. Nothing is sent.");
					return;
				}
				// owner: this turns on the safety guard (no request while historical or on Playback)
				client = new api(ApiKey, HostUrl, owner: this);
				Print(Name + ": EMA " + FastPeriod + "/" + SlowPeriod + " on " + Instrument.FullName + ", trading "
					+ OpenAlgoExchange + ":" + OpenAlgoSymbol + " " + OpenAlgoProduct + " x " + Num(Quantity)
					+ " as \"" + StrategyLabel + "\" through " + HostUrl + " (OpenAlgo NinjaScript SDK " + OpenAlgoSdk.Version + ")");
				if (!EnableOrders)
				{
					Print(Name + ": EnableOrders is false: signals are printed, no order is sent.");
				}
				else
				{
					string name = Name;
					// read-only: tell the user whether the orders are simulated
					client.enqueue(c => c.analyzerstatus(), r =>
					{
						if (r.Str("status") == "success")
							Print(name + ": OpenAlgo mode is " + r.Str("data.mode")
								+ (r.Bool("data.analyze_mode") ? " (analyzer mode: orders are simulated)" : " (LIVE: orders reach your broker)"));
						else
							Print(name + ": analyzerstatus failed: " + r.ToString());
					});
				}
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
			if (BarsInProgress != 0 || State != State.Realtime || client == null)
				return;

			// With Calculate.OnBarClose the bar that just closed is [0]. If Calculate was changed to
			// OnEachTick or OnPriceChange, act on the first tick of a new bar and read the closed bar [1].
			int closedAgo = Calculate == Calculate.OnBarClose ? 0 : 1;
			if (closedAgo == 1 && !IsFirstTickOfBar)
				return;
			int closedBar = CurrentBar - closedAgo;
			if (CurrentBar < Math.Max(BarsRequiredToTrade, SlowPeriod) + closedAgo + 1 || closedBar <= lastSignalBar)
				return;

			double fastNow = emaFast[closedAgo];
			double slowNow = emaSlow[closedAgo];
			double fastBefore = emaFast[closedAgo + 1];
			double slowBefore = emaSlow[closedAgo + 1];
			bool bullish = fastNow > slowNow && fastBefore <= slowBefore;
			bool bearish = fastNow < slowNow && fastBefore >= slowBefore;
			if (bullish)
				Signal(closedBar, closedAgo, "BUY", Quantity, "bullish cross");
			else if (bearish)
				Signal(closedBar, closedAgo, "SELL", AllowShort ? -Quantity : 0, AllowShort ? "bearish cross" : "bearish cross (go flat)");
		}

		// Prints the signal and, with EnableOrders, queues the smart order. Never repeats a bar.
		private void Signal(int closedBar, int closedAgo, string action, double positionSize, string reason)
		{
			lastSignalBar = closedBar;
			string name = Name;
			Print(name + ": " + Time[closedAgo].ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " "
				+ reason + ": " + action + " " + OpenAlgoSymbol + ", target position " + Num(positionSize));
			if (!EnableOrders)
				return;

			string label = StrategyLabel;
			string symbol = OpenAlgoSymbol;
			string exchange = OpenAlgoExchange;
			string product = OpenAlgoProduct;
			double quantity = Quantity;
			// Python: client.placesmartorder(strategy=..., symbol=..., action=..., exchange=...,
			//         price_type="MARKET", product=..., quantity=..., position_size=...)
			client.enqueue(
				c => c.placesmartorder(strategy: label, symbol: symbol, action: action, exchange: exchange,
					price_type: "MARKET", product: product, quantity: quantity, position_size: positionSize),
				r =>
				{
					// runs on the client's queue thread: only Print here, no series or orders
					if (r.Str("status") == "success")
						Print(name + ": order accepted, orderid " + r.Str("orderid") + " " + r.Str("message"));
					else
						Print(name + ": order failed: " + r.ToString());
				});
		}

		private static string Num(double value)
		{
			return OANumbers.NumStr(value);
		}

		#region Properties
		[PasswordPropertyText(true)]
		[Display(Name = "API key", Description = "Your OpenAlgo API key (OpenAlgo web UI, API Key page). Saved with the workspace like any input.", GroupName = "OpenAlgo", Order = 1)]
		public string ApiKey { get; set; }

		[Display(Name = "Host", Description = "OpenAlgo server URL, e.g. http://127.0.0.1:5000 or https://yourdomain.com.", GroupName = "OpenAlgo", Order = 2)]
		public string HostUrl { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Strategy label", Description = "The strategy name sent to OpenAlgo with each order.", GroupName = "OpenAlgo", Order = 3)]
		public string StrategyLabel { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "OpenAlgo symbol", Description = "The OpenAlgo symbol to trade, e.g. RELIANCE or NIFTY30DEC25FUT.", GroupName = "OpenAlgo", Order = 4)]
		public string OpenAlgoSymbol { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "OpenAlgo exchange", Description = "NSE, BSE, NFO, BFO, CDS, BCD or MCX.", GroupName = "OpenAlgo", Order = 5)]
		public string OpenAlgoExchange { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Product", Description = "MIS (intraday), CNC (delivery) or NRML (carry forward F&O).", GroupName = "OpenAlgo", Order = 6)]
		public string OpenAlgoProduct { get; set; }

		[NinjaScriptProperty]
		[Range(1, double.MaxValue)]
		[Display(Name = "Quantity", Description = "Shares, or lots times the lot size for F&O.", GroupName = "OpenAlgo", Order = 7)]
		public double Quantity { get; set; }

		[NinjaScriptProperty]
		[Range(1, int.MaxValue)]
		[Display(Name = "Fast EMA", GroupName = "Signal", Order = 1)]
		public int FastPeriod { get; set; }

		[NinjaScriptProperty]
		[Range(2, int.MaxValue)]
		[Display(Name = "Slow EMA", GroupName = "Signal", Order = 2)]
		public int SlowPeriod { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Allow short", Description = "Bearish cross: true goes short, false goes flat.", GroupName = "Signal", Order = 3)]
		public bool AllowShort { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Enable orders", Description = "false: print signals only, send no order. Test with OpenAlgo in analyzer mode (sandbox) first.", GroupName = "Signal", Order = 4)]
		public bool EnableOrders { get; set; }
		#endregion
	}
}
