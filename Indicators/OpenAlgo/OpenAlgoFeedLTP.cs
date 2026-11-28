// OpenAlgo NinjaScript SDK sample indicator: streams the last traded price (LTP) of one
// OpenAlgo symbol over the OpenAlgo WebSocket feed and plots it in its own panel.
//
// Copyright (c) 2026 OpenAlgo. MIT licensed, see LICENSE.
//
// How it works
// - In State.Realtime the indicator creates the client with owner: this, subscribes to LTP
//   for OpenAlgoExchange:OpenAlgoSymbol and connects with connect_async(), so the chart
//   never waits for the network. The feed URL comes from the host as in Python
//   (http://host gives ws://host:8765, https://host gives wss://host/ws); set WebSocket URL
//   to override it.
// - Feed data callbacks run on a background thread of the feed, never on the chart's
//   thread. The callback only stores the price and calls TriggerCustomEvent, which runs the
//   update on the indicator's own thread, where Value[0] and Print may be used.
// - In State.Terminated the indicator closes the client, which disconnects the feed. The
//   disconnect hook then runs inside that call, on the OnStateChange thread (Python runs
//   it on the thread that calls disconnect() too), so it only prints.
// - While the chart processes historical data or runs on the Playback connection, the
//   safety guard keeps the feed closed (no connection is opened).
//
// The plot shows the OpenAlgo LTP on the chart's current bar, so it works on any chart
// instrument; it reads nothing from the chart's own data.
#region Using declarations
using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Windows.Media;
using NinjaTrader.NinjaScript.AddOns.OpenAlgo;
#endregion

// The namespace follows the folder: bin/Custom/Indicators/OpenAlgo.
namespace NinjaTrader.NinjaScript.Indicators.OpenAlgo
{
	/// <summary>Plots the OpenAlgo WebSocket LTP of one symbol, updated tick by tick.</summary>
	public class OpenAlgoFeedLTP : Indicator
	{
		private readonly object sync = new object();
		private api client;
		private double latestLtp = double.NaN;
		private volatile bool stopping;

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description					= "Streams the LTP of one OpenAlgo symbol over the OpenAlgo WebSocket feed and plots it.";
				Name						= "OpenAlgoFeedLTP";
				Calculate					= Calculate.OnEachTick;
				IsOverlay					= false;
				DisplayInDataBox			= true;
				DrawOnPricePanel			= false;
				PaintPriceMarkers			= true;
				IsSuspendedWhileInactive	= false;

				ApiKey						= "";
				HostUrl						= "http://127.0.0.1:5000";
				WebSocketUrl				= "";
				OpenAlgoSymbol				= "RELIANCE";
				OpenAlgoExchange			= "NSE";
				PrintTicks					= false;
				Verbose						= 1;

				AddPlot(Brushes.DodgerBlue, "LTP");
			}
			else if (State == State.Realtime)
			{
				if (string.IsNullOrEmpty(ApiKey))
				{
					Print(Name + ": enter your OpenAlgo API key in the API key input. The feed is not started.");
					return;
				}
				stopping = false;
				string name = Name;
				string ws = string.IsNullOrEmpty(WebSocketUrl) ? null : WebSocketUrl;
				// owner: this turns on the safety guard; verbose 1 prints connection lines to this Output tab
				client = new api(ApiKey, HostUrl, ws_url: ws, verbose: Verbose, owner: this);
				client.on_connect(e => Print(name + ": feed connected to " + e.Str("url")));
				client.on_disconnect(e => Print(name + ": feed disconnected (" + e.Str("reason") + ")"
					+ (e.Bool("will_reconnect") ? ", reconnecting" : "")));
				client.on_reconnect(e => Print(name + ": feed session restored (connection " + e.Str("seq") + ")"));
				// Python: client.subscribe_ltp([{"exchange": "NSE", "symbol": "RELIANCE"}], on_data_received=on_ltp)
				client.subscribe_ltp(new[] { new { exchange = OpenAlgoExchange, symbol = OpenAlgoSymbol } }, OnLtp);
				client.connect_async();
				Print(name + ": streaming " + OpenAlgoExchange + ":" + OpenAlgoSymbol + " from " + client.ws_url
					+ " (OpenAlgo NinjaScript SDK " + OpenAlgoSdk.Version + ")");
			}
			else if (State == State.Terminated)
			{
				stopping = true;
				if (client != null)
				{
					// close() also disconnects the feed
					client.close();
					client = null;
				}
			}
		}

		// Feed thread: store the price, then hand the work to the indicator's thread.
		// {"type": "market_data", "symbol": "RELIANCE", "exchange": "NSE", "mode": 1,
		//  "data": {"ltp": 1424.0, "timestamp": 1712345678901}}
		private void OnLtp(OAJson tick)
		{
			if (stopping || !tick["data"].Has("ltp"))
				return;
			double ltp = tick.Num("data.ltp");
			lock (sync)
				latestLtp = ltp;
			try
			{
				TriggerCustomEvent(state => Apply((double)state), ltp);
			}
			catch (Exception)
			{
				// the indicator is being removed: nothing left to update
			}
		}

		// Indicator thread (inside TriggerCustomEvent or OnBarUpdate).
		private void Apply(double ltp)
		{
			if (stopping || CurrentBar < 0)
				return;
			Value[0] = ltp;
			if (PrintTicks)
				Print(Name + ": " + OpenAlgoExchange + ":" + OpenAlgoSymbol + " ltp " + ltp.ToString("0.00##", CultureInfo.InvariantCulture));
		}

		protected override void OnBarUpdate()
		{
			// a new bar of the chart keeps showing the latest OpenAlgo price
			if (State != State.Realtime)
				return;
			double ltp;
			lock (sync)
				ltp = latestLtp;
			if (!double.IsNaN(ltp))
				Value[0] = ltp;
		}

		/// <summary>Shows the streamed symbol in the chart label.</summary>
		public override string DisplayName
		{
			get { return "OpenAlgo LTP " + OpenAlgoExchange + ":" + OpenAlgoSymbol; }
		}

		#region Properties
		[PasswordPropertyText(true)]
		[Display(Name = "API key", Description = "Your OpenAlgo API key (OpenAlgo web UI, API Key page). Saved with the workspace like any input.", GroupName = "OpenAlgo", Order = 1)]
		public string ApiKey { get; set; }

		[Display(Name = "Host", Description = "OpenAlgo server URL, e.g. http://127.0.0.1:5000 or https://yourdomain.com.", GroupName = "OpenAlgo", Order = 2)]
		public string HostUrl { get; set; }

		[Display(Name = "WebSocket URL", Description = "Leave empty to derive it from the host (ws://host:8765, or wss://host/ws for an https host).", GroupName = "OpenAlgo", Order = 3)]
		public string WebSocketUrl { get; set; }

		[Display(Name = "OpenAlgo symbol", Description = "The OpenAlgo symbol to stream, e.g. RELIANCE or NIFTY30DEC25FUT.", GroupName = "OpenAlgo", Order = 4)]
		public string OpenAlgoSymbol { get; set; }

		[Display(Name = "OpenAlgo exchange", Description = "NSE, BSE, NFO, BFO, CDS, BCD, MCX, NSE_INDEX or BSE_INDEX.", GroupName = "OpenAlgo", Order = 5)]
		public string OpenAlgoExchange { get; set; }

		[Display(Name = "Print ticks", Description = "Print every LTP update to the NinjaScript Output window.", GroupName = "OpenAlgo", Order = 6)]
		public bool PrintTicks { get; set; }

		[Range(0, 2)]
		[Display(Name = "Verbose", Description = "SDK logging: 0 silent, 1 connection and subscription lines, 2 every message.", GroupName = "OpenAlgo", Order = 7)]
		public int Verbose { get; set; }
		#endregion
	}
}

#region NinjaScript generated code. Neither change nor remove.

namespace NinjaTrader.NinjaScript.Indicators
{
	public partial class Indicator : NinjaTrader.Gui.NinjaScript.IndicatorRenderBase
	{
		private OpenAlgo.OpenAlgoFeedLTP[] cacheOpenAlgoFeedLTP;
		public OpenAlgo.OpenAlgoFeedLTP OpenAlgoFeedLTP()
		{
			return OpenAlgoFeedLTP(Input);
		}

		public OpenAlgo.OpenAlgoFeedLTP OpenAlgoFeedLTP(ISeries<double> input)
		{
			if (cacheOpenAlgoFeedLTP != null)
				for (int idx = 0; idx < cacheOpenAlgoFeedLTP.Length; idx++)
					if (cacheOpenAlgoFeedLTP[idx] != null &&  cacheOpenAlgoFeedLTP[idx].EqualsInput(input))
						return cacheOpenAlgoFeedLTP[idx];
			return CacheIndicator<OpenAlgo.OpenAlgoFeedLTP>(new OpenAlgo.OpenAlgoFeedLTP(), input, ref cacheOpenAlgoFeedLTP);
		}
	}
}

namespace NinjaTrader.NinjaScript.MarketAnalyzerColumns
{
	public partial class MarketAnalyzerColumn : MarketAnalyzerColumnBase
	{
		public Indicators.OpenAlgo.OpenAlgoFeedLTP OpenAlgoFeedLTP()
		{
			return indicator.OpenAlgoFeedLTP(Input);
		}

		public Indicators.OpenAlgo.OpenAlgoFeedLTP OpenAlgoFeedLTP(ISeries<double> input )
		{
			return indicator.OpenAlgoFeedLTP(input);
		}
	}
}

namespace NinjaTrader.NinjaScript.Strategies
{
	public partial class Strategy : NinjaTrader.Gui.NinjaScript.StrategyRenderBase
	{
		public Indicators.OpenAlgo.OpenAlgoFeedLTP OpenAlgoFeedLTP()
		{
			return indicator.OpenAlgoFeedLTP(Input);
		}

		public Indicators.OpenAlgo.OpenAlgoFeedLTP OpenAlgoFeedLTP(ISeries<double> input )
		{
			return indicator.OpenAlgoFeedLTP(input);
		}
	}
}

#endregion
