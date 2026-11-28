// OpenAlgo NinjaScript SDK sample strategy: read-only self test of the connection to your
// OpenAlgo server. Sends no order.
//
// Copyright (c) 2026 OpenAlgo. MIT licensed, see LICENSE.
//
// Enable it on any chart. When the strategy reaches State.Realtime it prints to the
// NinjaScript Output window:
//   1. the SDK version and the Python SDK version it mirrors
//   2. ping           (is the API key accepted, which broker session is active)
//   3. funds          (available cash, used margin)
//   4. analyzerstatus (analyzer mode (sandbox) or live)
//   5. quotes         (the latest quote of QuoteSymbol on QuoteExchange)
// and a PASS or FAIL line per check, then a summary. Every call is read-only.
//
// The checks run one after another on the client's ordered queue (client.enqueue), so the
// chart never waits for the network. With owner: this, the safety guard refuses every
// request while the strategy processes historical data, runs in the Strategy Analyzer or
// runs on the Playback connection (the checks then report historical_blocked or
// playback_blocked).
#region Using declarations
using System;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using NinjaTrader.NinjaScript.AddOns.OpenAlgo;
#endregion

// The namespace follows the folder: bin/Custom/Strategies/OpenAlgo.
namespace NinjaTrader.NinjaScript.Strategies.OpenAlgo
{
	/// <summary>Read-only checks of the OpenAlgo connection (version, ping, funds, analyzerstatus, quotes). Sends no order.</summary>
	public class OpenAlgoSelfTest : Strategy
	{
		private api client;
		private bool started;

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description		= "Read-only checks of the OpenAlgo connection (version, ping, funds, analyzerstatus, quotes). Sends no order.";
				Name			= "OpenAlgoSelfTest";
				Calculate		= Calculate.OnBarClose;
				IsExitOnSessionCloseStrategy = false;

				ApiKey			= "";
				HostUrl			= "http://127.0.0.1:5000";
				QuoteSymbol		= "RELIANCE";
				QuoteExchange	= "NSE";
				Verbose			= 0;
			}
			else if (State == State.Realtime)
			{
				if (started)
					return;
				started = true;
				string name = Name;
				Print(name + ": OpenAlgo NinjaScript SDK " + OpenAlgoSdk.Version + " (mirrors the OpenAlgo Python SDK "
					+ OpenAlgoSdk.PythonSdkVersion + ")");
				if (string.IsNullOrEmpty(ApiKey))
				{
					Print(name + ": enter your OpenAlgo API key in the API key input, then enable the strategy again.");
					return;
				}
				client = new api(ApiKey, HostUrl, verbose: Verbose, owner: this);
				Print(name + ": REST " + client.base_url + ", feed " + client.ws_url);
				string symbol = QuoteSymbol;
				string exchange = QuoteExchange;
				// one queued call runs every check in turn on the queue's thread
				client.enqueue(c => RunChecks(c, name, symbol, exchange));
			}
			else if (State == State.Terminated)
			{
				if (client != null)
				{
					client.close();
					client = null;
				}
			}
		}

		protected override void OnBarUpdate()
		{
			// the self test does its work in OnStateChange; bars are not used
		}

		// Runs on the client's queue thread: blocking calls are fine here, and Print is the only
		// NinjaScript member used.
		private OAJson RunChecks(api c, string name, string symbol, string exchange)
		{
			int passed = 0;
			int failed = 0;

			// Python: client.ping()
			OAJson r = c.ping();
			if (Report(name, "ping", r, ref passed, ref failed))
				Print(name + ":   broker " + r.Str("data.broker") + ", " + r.Str("data.message"));

			// Python: client.funds()
			r = c.funds();
			if (Report(name, "funds", r, ref passed, ref failed))
				Print(name + ":   available cash " + r.Str("data.availablecash") + ", used margin " + r.Str("data.utiliseddebits"));

			// Python: client.analyzerstatus()
			r = c.analyzerstatus();
			if (Report(name, "analyzerstatus", r, ref passed, ref failed))
				Print(name + ":   mode " + r.Str("data.mode") + (r.Bool("data.analyze_mode")
					? " (analyzer mode (sandbox): orders are simulated)" : " (LIVE: orders reach your broker)"));

			// Python: client.quotes(symbol="RELIANCE", exchange="NSE")
			r = c.quotes(symbol: symbol, exchange: exchange);
			if (Report(name, "quotes " + exchange + ":" + symbol, r, ref passed, ref failed))
				Print(name + ":   ltp " + r.Str("data.ltp") + ", bid " + r.Str("data.bid") + ", ask " + r.Str("data.ask")
					+ ", volume " + r.Str("data.volume"));

			Print(name + ": " + passed + " passed, " + failed + " failed" + (failed == 0 ? "" : " (see the FAIL lines above)"));
			return r;
		}

		private bool Report(string name, string check, OAJson r, ref int passed, ref int failed)
		{
			if (r.Str("status") == "success")
			{
				passed++;
				Print(name + ": PASS " + check);
				return true;
			}
			failed++;
			string type = r.Str("error_type");
			Print(name + ": FAIL " + check + ": " + r.Str("message") + (type.Length > 0 ? " (" + type + ")" : ""));
			return false;
		}

		#region Properties
		[PasswordPropertyText(true)]
		[Display(Name = "API key", Description = "Your OpenAlgo API key (OpenAlgo web UI, API Key page). Saved with the workspace like any input.", GroupName = "OpenAlgo", Order = 1)]
		public string ApiKey { get; set; }

		[Display(Name = "Host", Description = "OpenAlgo server URL, e.g. http://127.0.0.1:5000 or https://yourdomain.com.", GroupName = "OpenAlgo", Order = 2)]
		public string HostUrl { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Quote symbol", Description = "OpenAlgo symbol for the quotes check.", GroupName = "OpenAlgo", Order = 3)]
		public string QuoteSymbol { get; set; }

		[NinjaScriptProperty]
		[Display(Name = "Quote exchange", Description = "Exchange of the quote symbol, e.g. NSE.", GroupName = "OpenAlgo", Order = 4)]
		public string QuoteExchange { get; set; }

		[Range(0, 2)]
		[Display(Name = "Verbose", Description = "SDK logging: 0 silent, 1 basic, 2 every request (the API key is always masked).", GroupName = "OpenAlgo", Order = 5)]
		public int Verbose { get; set; }
		#endregion
	}
}
