// OpenAlgo NinjaScript SDK: checks of StrategyApi.cs, OAStrategy.cs and
// Endpoints.cs that the parity cases cannot express: the safety guard on the
// webhook class, the token and credentials kept out of every log line, the
// ordered queue and close() of OAStrategy, the read-only vocabularies, and
// named-argument calls written the way a NinjaScript author writes them
// (this file must compile for those to pass). The HTTP checks run against
// tests/unit/TinyHttpServer.cs on a loopback port.
//
// Usage: checks.exe   (exit code 0 when every check passes)
#region Using declarations
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NinjaTrader.NinjaScript.AddOns.OpenAlgo;
using OpenAlgo.Tests.Unit;
#endregion

namespace OpenAlgo.Tests.StrategyEndpoints
{
	internal sealed class Owner : IOAOwnerState
	{
		public volatile bool historical;
		public volatile bool playback;
		public bool is_historical { get { return historical; } }
		public bool is_playback { get { return playback; } }
	}

	internal static class ModuleChecks
	{
		private const string Token = "oaws_SECRET-token_0123456789";
		private const string ApiKey = "module-check-key-SECRET";
		private const string BotToken = "1234567890:AAE-bot-SECRET";

		private static int passed;
		private static int failed;

		private static void Check(bool ok, string name)
		{
			if (ok)
				passed++;
			else
			{
				failed++;
				Console.WriteLine("FAIL " + name);
			}
		}

		private static int Main()
		{
			try
			{
				Vocabularies();
				WebhookGuard();
				WebhookLogsAndRepr();
				WebhookQueueAndClose();
				StrategyApiGuardAndNamedArguments();
				EndpointsNamedArgumentsAndSecrets();
			}
			catch (Exception e)
			{
				failed++;
				Console.WriteLine("FAIL unexpected exception: " + e);
			}
			Console.WriteLine("Module checks: " + passed.ToString(CultureInfo.InvariantCulture) + " passed, "
				+ failed.ToString(CultureInfo.InvariantCulture) + " failed");
			return failed == 0 ? 0 : 1;
		}

		private static bool Throws<T>(Action a) where T : Exception
		{
			try
			{
				a();
				return false;
			}
			catch (T)
			{
				return true;
			}
		}

		private static void Vocabularies()
		{
			Check(api.RUN_MODES.SequenceEqual(new[] { "live", "sandbox" }), "api.RUN_MODES");
			Check(api.STRATEGY_STATUSES.SequenceEqual(new[] { "stopped", "running", "paused", "errored" }), "api.STRATEGY_STATUSES");
			Check(api.EVENT_SEVERITIES.SequenceEqual(new[] { "info", "warn", "critical" }), "api.EVENT_SEVERITIES");
			Check(OAStrategy.BATCH_ACTIONS.SequenceEqual(new[] { "start", "stop" }), "OAStrategy.BATCH_ACTIONS");
			Check(OAStrategy.SIGNAL_ACTIONS.SequenceEqual(new[] { "long_entry", "long_exit", "short_entry", "short_exit" }), "OAStrategy.SIGNAL_ACTIONS");
			Check(OAStrategy.RUN_MODES.SequenceEqual(api.RUN_MODES), "OAStrategy.RUN_MODES");
			Check(Throws<NotSupportedException>(() => ((IList<string>)api.RUN_MODES).Add("paper")), "vocabularies are read-only");

			MethodInfo removed = typeof(OAStrategy).GetMethod("strategyorder");
			ObsoleteAttribute ob = removed == null ? null : removed.GetCustomAttribute<ObsoleteAttribute>();
			Check(ob != null && ob.IsError && ob.Message.StartsWith("Strategy.strategyorder() was removed", StringComparison.Ordinal),
				"strategyorder is obsolete as an error, so a call does not compile");
		}

		private static void WebhookGuard()
		{
			Owner owner = new Owner();
			List<string> log = new List<string>();
			using (TinyHttpServer server = new TinyHttpServer())
			using (OAStrategy hook = new OAStrategy(server.Url, webhook_token: Token, owner: owner, verbose: 1, log: s => { lock (log) log.Add(s); }))
			{
				owner.historical = true;
				OAJson r = hook.start("sandbox");
				Check(r.Str("error_type") == "historical_blocked", "webhook refused while historical");
				Check(r.Str("message").Contains("allow_historical: true to the OAStrategy constructor"), "guard message names the OAStrategy constructor");
				Check(r.HttpStatus == 0 && hook.last_status() == 0, "nothing sent: status 0");
				Check(hook.block_reason == "historical_blocked", "block_reason historical");
				owner.historical = false;
				owner.playback = true;
				Check(hook.long_entry(leg_id: 1).Str("error_type") == "playback_blocked", "webhook refused during playback");
				Check(hook.send(new { action = "stop" }).Str("error_type") == "playback_blocked", "send refused during playback");
				Check(server.Requests.Count == 0, "no webhook request reached the server while blocked");

				// queued while blocked stays blocked; queued while clear is checked again when sent
				owner.playback = false;
				ManualResetEvent gate = new ManualResetEvent(false);
				Task<OAJson> blocker = hook.run_async(h => { gate.WaitOne(); return OAJson.NewObject(); });
				owner.historical = true;
				bool ran = false;
				Task<OAJson> whileHistorical = hook.run_async(h => { ran = true; return h.stop(); });
				owner.historical = false;
				Task<OAJson> whileClear = hook.run_async(h => h.stop());
				owner.playback = true;
				gate.Set();
				Check(whileHistorical.Result.Str("error_type") == "historical_blocked" && !ran, "a call queued while historical never runs");
				Check(whileClear.Result.Str("error_type") == "playback_blocked", "the guard is checked again when the queued call runs");
				blocker.Wait();
				owner.playback = false;
				Check(hook.block_reason == null, "no block reason when clear");
				OAJson ok = hook.stop();
				Check(ok.Str("status") == "success" && hook.last_status() == 200, "a clear webhook request goes out");
				Check(server.Requests.Count == 1 && server.Requests[0].Target == "/strategy/webhook/" + Token, "exactly one request, to the webhook path");
				lock (log)
					Check(log.Any(l => l.Contains("[GUARD]") && l.Contains("historical_blocked")), "a refusal is logged at verbose 1");
			}
			using (TinyHttpServer server = new TinyHttpServer())
			using (OAStrategy hook = new OAStrategy(server.Url, webhook_token: Token,
				owner: new Owner { historical = true, playback = true }, allow_historical: true, allow_playback: true))
			{
				Check(hook.start("sandbox").Str("status") == "success", "allow_historical and allow_playback lift the webhook guard");
			}
		}

		private static void WebhookLogsAndRepr()
		{
			List<string> log = new List<string>();
			Action<string> sink = s => { lock (log) log.Add(s); };
			using (TinyHttpServer server = new TinyHttpServer())
			using (OAStrategy hook = new OAStrategy(server.Url + "/", Token, verbose: 2, log: sink))
			{
				Check(hook.webhook_url == server.Url + "/strategy/webhook/" + Token, "webhook_url (webhook_id given positionally)");
				Check(hook.ToString() == "OAStrategy(host_url='" + server.Url + "', webhook_token=<redacted>)", "ToString redacts the token: " + hook.ToString());
				hook.start("sandbox");
				hook.signal("long_exit", 2, "RELIANCE", "NSE");
				hook.send(OAJson.NewObject().Set("action", "stop"));
				Check(server.Requests.Count == 3, "three webhook requests");
				Check(server.Requests[1].Body == "{\"action\":\"long_exit\",\"leg_id\":2,\"symbol\":\"RELIANCE\",\"exchange\":\"NSE\"}", "signal body: " + server.Requests[1].Body);
				Check(hook.last_raw().Contains("\"status\":\"success\"") && hook.response().Str("status") == "success", "last_raw and response");
			}
			// a transport failure is masked too
			using (OAStrategy hook = new OAStrategy("http://127.0.0.1:1", webhook_token: Token, verbose: 2, log: sink))
			{
				Check(hook.stop().Str("error_type") == "connection_error" && hook.last_status() == -1, "connection error, last_status -1");
			}
			using (OAStrategy hook = new OAStrategy("http://" + Token + ".invalid", webhook_token: Token, verbose: 2, log: sink))
			{
				OAJson r = hook.stop();
				Check(!r.Str("message").Contains(Token), "a transport error message never shows the token");
			}
			lock (log)
			{
				Check(log.Count >= 8, "verbose 2 logged the requests (" + log.Count.ToString(CultureInfo.InvariantCulture) + " lines)");
				Check(log.Any(l => l.Contains("/strategy/webhook/***")), "the webhook URL is logged with the token masked");
				Check(!log.Any(l => l.Contains(Token) || l.Contains(Uri.EscapeDataString(Token))), "no log line contains the token");
				Check(log.Any(l => l.Contains("SDK 1.0.0")), "the version is logged at construction");
			}
		}

		private static void WebhookQueueAndClose()
		{
			using (TinyHttpServer server = new TinyHttpServer())
			{
				OAStrategy hook = new OAStrategy(server.Url, webhook_token: Token);
				List<int> doneOrder = new List<int>();
				for (int i = 1; i <= 30; i++)
				{
					int leg = i;
					hook.enqueue(h => h.long_entry(leg_id: leg), r => { lock (doneOrder) doneOrder.Add(leg); });
				}
				OAJson last = hook.run_async(h => h.stop()).Result;
				Check(last.Str("status") == "success", "run_async result");
				List<RecordedRequest> reqs = server.Requests;
				bool ordered = reqs.Count == 31;
				for (int i = 0; i < 30 && ordered; i++)
					ordered = OAJson.Parse(reqs[i].Body).Int("leg_id") == i + 1;
				Check(ordered, "queued signals reach the server in submission order");
				lock (doneOrder)
					Check(doneOrder.SequenceEqual(Enumerable.Range(1, 30)), "on_done runs in submission order");
				Check(hook.queue_count == 0, "queue drained");
				Check(Throws<ArgumentNullException>(() => hook.enqueue(null)), "enqueue(null) throws ArgumentNullException");

				hook.close();
				Check(hook.closed, "closed");
				OAJson r = hook.stop();
				Check(r.Str("error_type") == "unknown_error"
					&& r.Str("message") == "An unexpected error occurred: Cannot send a request, as the client has been closed.", "a request after close returns the closed-client error");
				Check(hook.run_async(h => h.start("sandbox")).Result.Str("error_type") == "unknown_error", "a queued request after close returns the error");
				Check(server.Requests.Count == 31, "nothing sent after close");
				hook.close();
				hook.Dispose();
				Check(true, "close and Dispose are idempotent");
			}
			Check(Throws<ArgumentException>(() => new OAStrategy("http://127.0.0.1:5000")), "no token throws ArgumentException");
			Check(Throws<ArgumentNullException>(() => new OAStrategy(null, webhook_token: Token)), "a null host_url throws ArgumentNullException");
		}

		private static void StrategyApiGuardAndNamedArguments()
		{
			Owner owner = new Owner { historical = true };
			using (TinyHttpServer server = new TinyHttpServer())
			using (api client = new api(ApiKey, server.Url, owner: owner))
			{
				Check(client.strategystart(strategy_id: 7, mode: "live").Str("error_type") == "historical_blocked", "strategystart refused while historical");
				Check(server.Requests.Count == 0, "nothing reached the server");
				owner.historical = false;
				OAJson r = client.strategystart(strategy_id: 7, mode: "sandbox");
				Check(r.Str("status") == "success", "strategystart goes out when clear");
				Check(server.Requests[0].Target == "/api/v1/strategy/start"
					&& server.Requests[0].Body == "{\"apikey\":\"" + ApiKey + "\",\"strategy_id\":7,\"mode\":\"sandbox\"}", "strategystart body: " + server.Requests[0].Body);
				client.strategyevents(7, severity: "critical", limit: 50);
				Check(server.Requests[1].Body == "{\"apikey\":\"" + ApiKey + "\",\"strategy_id\":7,\"severity\":\"critical\",\"limit\":50}", "strategyevents body: " + server.Requests[1].Body);
				client.strategyorders(strategy_id: 7, run_id: 42);
				Check(server.Requests[2].Body == "{\"apikey\":\"" + ApiKey + "\",\"strategy_id\":7,\"run_id\":42}", "strategyorders body: " + server.Requests[2].Body);
				Task<OAJson> queued = client.run_async(c => c.strategystop(strategy_id: 7));
				Check(queued.Result.Str("status") == "success" && server.Requests[3].Target == "/api/v1/strategy/stop", "strategystop through the queue");
			}
		}

		private static void EndpointsNamedArgumentsAndSecrets()
		{
			List<string> log = new List<string>();
			Action<string> sink = s => { lock (log) log.Add(s); };
			using (TinyHttpServer server = new TinyHttpServer())
			using (api client = new api(ApiKey, server.Url, verbose: 2, log: sink))
			{
				// named arguments as a NinjaScript author writes them ("from" is a contextual keyword)
				client.ticker(symbol: "NSE:RELIANCE", from: "2026-07-01", to: "2026-07-10", interval: "D");
				RecordedRequest t = server.Requests[0];
				Check(t.Method == "GET" && t.Target.StartsWith("/api/v1/ticker/NSE:RELIANCE?apikey=", StringComparison.Ordinal)
					&& t.Target.EndsWith("&interval=D&from=2026-07-01&to=2026-07-10&format=json", StringComparison.Ordinal), "ticker request: " + t.Target);

				client.sectorrotation(instruments: new[] { new { symbol = "NIFTYIT", exchange = "NSE_INDEX", label = "IT" } });
				Check(server.Requests[1].Body == "{\"apikey\":\"" + ApiKey + "\",\"benchmark\":\"NIFTY\",\"timeframe\":\"daily\",\"source\":\"db\","
					+ "\"instruments\":[{\"symbol\":\"NIFTYIT\",\"exchange\":\"NSE_INDEX\",\"label\":\"IT\"}]}", "sectorrotation with anonymous types: " + server.Requests[1].Body);

				Dictionary<string, object> prefs = new Dictionary<string, object> { { "daily_summary", false } };
				client.telegrampreferences(123456789, prefs);
				Check(server.Requests[2].Body == "{\"apikey\":\"" + ApiKey + "\",\"telegram_id\":123456789,\"daily_summary\":false}", "telegrampreferences body: " + server.Requests[2].Body);
				Check(prefs.Count == 1 && !prefs.ContainsKey("apikey"), "the caller's dictionary is not changed");

				OAJson cfg = client.telegramconfig(new { token = BotToken, polling_mode = true });
				Check(cfg.Str("status") == "success" && server.Requests[3].Body.Contains(BotToken), "telegramconfig sends the bot token");

				OAJson html = client.portfoliotearsheet(new[] { new { symbol = "INFY", weight = 1 } }, "2021-01-01", "2026-01-01");
				Check(html.Str("status") == "success", "portfoliotearsheet JSON success passes through");

				OAJson refused = client.ticker("RELIANCE", "2026-07-01", "2026-07-02");
				Check(refused.Str("error_type") == "validation_error" && server.Requests.Count == 5, "a bad ticker symbol is refused without sending");
			}
			lock (log)
			{
				Check(!log.Any(l => l.Contains(BotToken)), "the bot token never reaches the log");
				Check(!log.Any(l => l.Contains(ApiKey)), "the API key never reaches the log");
				Check(log.Any(l => l.Contains("telegram/config (body withheld")), "the telegramconfig request is logged without its body");
				Check(log.Any(l => l.Contains("strategy/") || l.Contains("sectorrotation")), "other requests are logged at verbose 2");
			}
		}
	}
}
