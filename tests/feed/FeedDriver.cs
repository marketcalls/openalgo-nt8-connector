// OpenAlgo NinjaScript SDK: feed scenario driver.
// Runs the scenario of tests/feed/py_driver.py, step by step, through the C#
// SDK against the mock WebSocket server (tests/feed/ws_mock.py) and writes the
// same output shape; tests/feed/compare_feed.py compares the two. After the
// shared scenario it runs the C#-only checks (the NinjaTrader safety guard,
// close(), connect_async, the API key never logged, callbacks off the calling
// thread) in a separate mock run, so they never touch the compared frames.
//
// Usage: feeddriver.exe --ws ws://127.0.0.1:P --control http://127.0.0.1:C
//            --closed-port Q --key KEY --out OUT.json
#region Using declarations
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using NinjaTrader.NinjaScript.AddOns.OpenAlgo;
#endregion

namespace OpenAlgo.Tests.Feed
{
	internal sealed class FakeOwner : IOAOwnerState
	{
		public bool is_historical { get; set; }
		public bool is_playback { get; set; }
	}

	internal static class FeedDriver
	{
		private static readonly object sync = new object();
		private static readonly OAJson events = OAJson.NewArray();
		private static readonly Dictionary<string, int> counts = new Dictionary<string, int>();
		private static readonly List<string> logs = new List<string>();
		private static readonly List<string> checkLogs = new List<string>();
		private static readonly OAJson steps = OAJson.NewObject();
		private static readonly OAJson checks = OAJson.NewArray();
		private static readonly List<string> problems = new List<string>();
		private static readonly HttpClient control = new HttpClient(new HttpClientHandler { UseProxy = false });
		private static string controlUrl;
		private static int driverThread;
		private static int offThreadCallbacks;
		private static int onThreadCallbacks;

		private static int Main(string[] args)
		{
			string ws = null, outPath = null, key = null;
			int closedPort = 0;
			for (int i = 0; i + 1 < args.Length; i += 2)
			{
				if (args[i] == "--ws") ws = args[i + 1];
				else if (args[i] == "--control") controlUrl = args[i + 1].TrimEnd('/');
				else if (args[i] == "--closed-port") closedPort = int.Parse(args[i + 1], CultureInfo.InvariantCulture);
				else if (args[i] == "--key") key = args[i + 1];
				else if (args[i] == "--out") outPath = args[i + 1];
			}
			if (ws == null || controlUrl == null || key == null || outPath == null || closedPort == 0)
			{
				Console.WriteLine("usage: feeddriver.exe --ws URL --control URL --closed-port N --key KEY --out OUT.json");
				return 2;
			}
			driverThread = Thread.CurrentThread.ManagedThreadId;
			Action<string> sink = line => { lock (sync) logs.Add(line); };
			OAJson server;
			Control("/begin", "{\"run\": \"csharp\"}");

			Action<OAJson> cbLtp = Callback("ltp", "INFY");
			Action<OAJson> cbQuote = Callback("quote", null);
			Action<OAJson> cbDepth = Callback("depth", null);
			Action<OAJson> cbOrder = Callback("order", null);

			api a = new api(key, host: "http://127.0.0.1:9", ws_url: ws, verbose: 2, auto_reconnect: true, log: sink);
			a._feed_timing.backoff = new double[] { 0.3 };
			a._feed_timing.replay_ack = 1.5;
			Hooks(a, "A");

			Step("A.pre.subscribe_ltp", a.subscribe_ltp(new[] { new { exchange = "NSE", symbol = "PRE" } }, on_data_received: cbLtp));
			Step("A.pre.subscriptions", a.get_subscriptions());
			Step("A.connect", a.connect());
			Step("A.subscribe_ltp", a.subscribe_ltp(new object[]
			{
				new { exchange = "NSE", symbol = "RELIANCE" },
				new { exchange = "NSE", symbol = "INFY" },
				new { exchange = "NSE" },
				new { exchange = "NSE", exchange_token = "2885" },
				new { exchange = "NSE", symbol = "BAD" },
			}, cbLtp));
			Step("A.subscribe_quote", a.subscribe_quote(new[] { new { exchange = "NSE", symbol = "TCS" } }, cbQuote));
			Step("A.subscribe_depth", a.subscribe_depth(new[] { new { exchange = "NSE", symbol = "SBIN" } }, cbDepth));
			Step("A.subscribe_orders", a.subscribe_orders(cbOrder));
			Step("A.subscribe_ltp.again", a.subscribe_ltp(new[] { new { exchange = "NSE", symbol = "RELIANCE" } }));
			Expect("A", 13, "the ticks of the first connection");

			Step("A.get_ltp", a.get_ltp());
			Step("A.get_ltp.NSE", a.get_ltp(exchange: "NSE"));
			Step("A.get_ltp.NSE.INFY", a.get_ltp(exchange: "NSE", symbol: "INFY"));
			Step("A.get_ltp.BSE", a.get_ltp(exchange: "BSE"));
			Step("A.get_ltp.symbol.PRE", a.get_ltp(symbol: "PRE"));
			Step("A.get_quotes", a.get_quotes());
			Step("A.get_quotes.NSE.TCS", a.get_quotes(exchange: "NSE", symbol: "TCS"));
			Step("A.get_quotes.NSE.XYZ", a.get_quotes(exchange: "NSE", symbol: "XYZ"));
			Step("A.get_depth", a.get_depth());
			Step("A.get_depth.NSE", a.get_depth(exchange: "NSE"));
			Step("A.get_orders", a.get_orders());
			Step("A.get_subscriptions", a.get_subscriptions());
			Step("A.connected", a.connected);
			Step("A.authenticated", a.authenticated);

			Step("drop1", ControlJson("/drop", "{\"conn\": 1, \"how\": \"close\", \"code\": 1012, \"reason\": \"Broker credentials changed\"}"));
			Expect("A", 25, "the reconnect after the close frame");
			Step("A.after_close.subscriptions", a.get_subscriptions());
			Step("A.after_close.get_ltp", a.get_ltp());
			Step("A.after_close.connected", a.connected);

			Step("A.unsubscribe_ltp", a.unsubscribe_ltp(new[] { new { exchange = "NSE", symbol = "INFY" }, new { exchange = "NSE", symbol = "NOTSUB" } }));
			Step("A.unsubscribe_quote", a.unsubscribe_quote(new[] { new { exchange = "NSE", symbol = "TCS" } }));
			Step("A.unsubscribe_depth", a.unsubscribe_depth(new object[] { new { exchange = "NSE", symbol = "SBIN" }, new { symbol = "X" } }));
			Step("A.unsubscribe_orders", a.unsubscribe_orders());
			Expect("A", 27, "the unsubscribe replies");
			Step("A.after_unsubscribe.subscriptions", a.get_subscriptions());
			Step("A.after_unsubscribe.get_ltp", a.get_ltp());
			Step("A.after_unsubscribe.get_quotes", a.get_quotes());
			Step("A.after_unsubscribe.get_depth", a.get_depth());

			Step("drop2", ControlJson("/drop", "{\"conn\": -1, \"how\": \"abort\"}"));
			Expect("A", 34, "the reconnect after the lost connection");
			Step("A.after_abort.subscriptions", a.get_subscriptions());

			a.disconnect();
			Step("A.disconnect", null);
			Expect("A", 35, "the disconnect hook");
			Step("A.after_disconnect.connected", a.connected);
			Step("A.after_disconnect.subscriptions", a.get_subscriptions());
			Step("A.stopped.subscribe_ltp", a.subscribe_ltp(new[] { new { exchange = "NSE", symbol = "AFTER" } }, cbLtp));
			Step("A.stopped.subscriptions", a.get_subscriptions());
			Step("A.connect.again", a.connect());
			Expect("A", 37, "the second session");
			Step("inject", ControlJson("/inject", "{\"conn\": -1, \"set\": \"edge\"}"));
			if (!WaitSymbol("A", "SYNC2"))
				problems.Add("timed out waiting for the edge frames");
			Thread.Sleep(300);
			Step("A.final.get_ltp", a.get_ltp());
			Step("A.final.get_quotes", a.get_quotes());
			Step("A.final.get_orders", a.get_orders());
			int before = Count("A");
			a.disconnect();
			Step("A.disconnect.again", null);
			Expect("A", before + 1, "the second disconnect hook");
			Step("A.final.state", OAJson.NewObject().Set("connected", a.connected).Set("authenticated", a.authenticated));

			api b = new api("wrong-key-for-the-feed-test", host: "http://127.0.0.1:9", ws_url: ws, verbose: 2, auto_reconnect: false, log: sink);
			b._feed_timing.authenticate = 1.0;
			Hooks(b, "B");
			Step("B.connect", b.connect());
			Step("B.state", OAJson.NewObject().Set("connected", b.connected).Set("authenticated", b.authenticated));
			b.disconnect();
			Step("B.disconnect", null);
			Expect("B", 1, "the authentication error");

			string closedUrl = "ws://127.0.0.1:" + closedPort.ToString(CultureInfo.InvariantCulture);
			api c = new api(key, host: "http://127.0.0.1:9", ws_url: closedUrl, verbose: 2, auto_reconnect: false, log: sink);
			Step("C.subscribe_ltp", c.subscribe_ltp(new[] { new { exchange = "NSE", symbol = "X" } }));
			Step("C.connect", c.connect());
			Step("C.subscriptions", c.get_subscriptions());
			c.disconnect();
			Step("C.disconnect", null);

			Thread.Sleep(500);
			server = ControlJson("/log", null);

			foreach (KeyValuePair<string, OAJson> s in steps.Members)
				if ((s.Key.StartsWith("drop", StringComparison.Ordinal) || s.Key == "inject") && !s.Value.Bool("ok"))
					problems.Add(s.Key + " failed: " + s.Value.ToString());

			RunChecks(ws, key);
			a.close();
			b.close();
			c.close();

			List<string> lines;
			List<string> all;
			lock (sync)
			{
				lines = new List<string>(logs);
				all = new List<string>(logs);
				all.AddRange(checkLogs);
			}
			Check("the API key is never logged", !all.Exists(l => l.Contains(key) || l.Contains("wrong-key-for-the-feed-test")),
				all.Count.ToString(CultureInfo.InvariantCulture) + " lines");
			Check("data callbacks run on a feed thread, not the calling thread", onThreadCallbacks == 0 && offThreadCallbacks > 0,
				"off " + offThreadCallbacks.ToString(CultureInfo.InvariantCulture) + ", on " + onThreadCallbacks.ToString(CultureInfo.InvariantCulture));

			OAJson output = OAJson.NewObject();
			output.Set("runner", "csharp");
			output.Set("sdk", OpenAlgoSdk.Version);
			output.Set("steps", steps);
			output.Set("events", events);
			output.Set("server", server);
			OAJson logArray = output.SetArray("logs");
			foreach (string l in lines)
				logArray.Add(l);
			OAJson problemArray = output.SetArray("problems");
			foreach (string p in problems)
				problemArray.Add(p);
			output.Set("checks", checks);
			File.WriteAllText(outPath, output.Pretty(1), new UTF8Encoding(false));
			int failed = 0;
			foreach (OAJson ch in checks)
				if (!ch.Bool("ok"))
					failed++;
			Console.WriteLine("C# feed scenario: " + steps.Count.ToString(CultureInfo.InvariantCulture) + " steps, "
				+ events.Count.ToString(CultureInfo.InvariantCulture) + " events, "
				+ server["connections"].Count.ToString(CultureInfo.InvariantCulture) + " connections, "
				+ lines.Count.ToString(CultureInfo.InvariantCulture) + " log lines, "
				+ problems.Count.ToString(CultureInfo.InvariantCulture) + " problems, "
				+ checks.Count.ToString(CultureInfo.InvariantCulture) + " checks (" + failed.ToString(CultureInfo.InvariantCulture) + " failed)");
			foreach (string p in problems)
				Console.WriteLine("  " + p);
			return 0;
		}

		// ------------------------------------------------------------------
		// C#-only checks, in their own mock run
		// ------------------------------------------------------------------

		private static void RunChecks(string ws, string key)
		{
			Control("/begin", "{\"run\": \"csharp-checks\"}");
			Action<string> sink = line => { lock (sync) checkLogs.Add(line); };

			FakeOwner historical = new FakeOwner { is_historical = true };
			api g1 = new api(key, host: "http://127.0.0.1:9", ws_url: ws, owner: historical, log: sink);
			bool c1 = g1.connect();
			Check("guard: connect refused while the owner processes historical data", !c1 && g1.block_reason == "historical_blocked" && g1.feed_state == "idle",
				"connect " + c1 + ", block_reason " + g1.block_reason + ", state " + g1.feed_state);
			bool s1 = g1.subscribe_ltp(new[] { new { exchange = "NSE", symbol = "G1" } });
			Check("guard: a subscribe is recorded but not sent", !s1 && g1.get_subscriptions()["ltp"].Count == 1, "subscribe " + s1);
			g1.close();

			FakeOwner playback = new FakeOwner { is_playback = true };
			api g2 = new api(key, host: "http://127.0.0.1:9", ws_url: ws, owner: playback, auto_reconnect: true, log: sink);
			bool c2 = g2.connect();
			Check("guard: connect refused while the Playback connection is in use", !c2 && g2.block_reason == "playback_blocked", "connect " + c2 + ", block_reason " + g2.block_reason);
			g2.close();

			api g3 = new api(key, host: "http://127.0.0.1:9", ws_url: ws, owner: historical, allow_historical: true, log: sink);
			bool c3 = g3.connect();
			Check("guard: allow_historical lifts it", c3 && g3.authenticated && g3.block_reason == null, "connect " + c3);
			// the replacement for Python's pings: TCP keep-alive on the socket of the connection
			string keepAlive = KeepAliveState(g3, ws);
			Check("TCP keep-alive reaches the WebSocket's socket through the ServicePoint it uses",
				keepAlive == "socket SO_KEEPALIVE 1; http ServicePoint keep-alive True 20000/1000, 1 connection or more", keepAlive);
			g3.disconnect();
			g3.close();

			api g4 = new api(key, host: "http://127.0.0.1:9", ws_url: ws, log: sink);
			bool c4 = g4.connect();
			g4.close();
			bool afterClose = g4.connect();
			Check("close() disconnects the feed and a later connect is refused", c4 && !g4.connected && !afterClose && g4.feed_state == "stopped",
				"connect " + c4 + ", connected after close " + g4.connected + ", connect after close " + afterClose + ", state " + g4.feed_state);

			api g5 = new api(key, host: "http://127.0.0.1:9", ws_url: ws, log: sink);
			bool c5 = g5.connect_async().Result;
			Check("connect_async connects", c5 && g5.authenticated, "connect_async " + c5);
			g5.close();

			// a hook that throws is reported to the error hooks, and the feed carries on
			api g6 = new api(key, host: "http://127.0.0.1:9", ws_url: ws, log: sink);
			List<string> kinds = new List<string>();
			Action<OAJson> bad = p => { throw new InvalidOperationException("hook boom"); };
			g6.on_connect(bad);
			g6.on_error((e, ctx) => { lock (kinds) kinds.Add(ctx.Str("kind") + ":" + ctx.Str("callback") + ":" + e.Message); });
			bool c6 = g6.connect();
			Thread.Sleep(300);
			bool removed = g6.remove_hook(bad);
			bool removedAgain = g6.remove_hook(bad);
			string seen;
			lock (kinds)
				seen = string.Join("|", kinds.ToArray());
			Check("a failing hook is reported as kind hook and remove_hook removes it", c6 && seen == "hook:on_connect:hook boom" && removed && !removedAgain,
				"connect " + c6 + ", errors " + seen + ", removed " + removed + "/" + removedAgain);
			g6.close();

			// without an error hook, errors go to the log, and tick callback failures are rate limited
			List<string> plain = new List<string>();
			api g7 = new api(key, host: "http://127.0.0.1:9", ws_url: ws, log: line => { lock (plain) plain.Add(line); });
			g7._feed_timing.error_log = 1.0;
			g7.connect();
			g7.subscribe_ltp(new[] { new { exchange = "NSE", symbol = "E1" }, new { exchange = "NSE", symbol = "E2" }, new { exchange = "NSE", symbol = "E3" } },
				p => { throw new ArgumentException("tick boom"); });
			Thread.Sleep(1600);
			g7.close();
			int written, summary;
			lock (plain)
			{
				written = plain.FindAll(l => l.StartsWith("OpenAlgo feed: unhandled exception in the ltp callback: ArgumentException: tick boom", StringComparison.Ordinal)).Count;
				summary = plain.FindAll(l => l == "OpenAlgo feed: 2 more ArgumentException in the ltp callback in the last 1 s were not logged").Count;
			}
			Check("without an error hook a failing tick callback is logged once per window, then counted", written == 1 && summary == 1,
				"written " + written.ToString(CultureInfo.InvariantCulture) + ", summaries " + summary.ToString(CultureInfo.InvariantCulture));

			// the replay deadline: a reconnect whose replay the server does not answer in time
			api g8 = new api(key, host: "http://127.0.0.1:9", ws_url: ws, log: sink);
			g8._feed_timing.backoff = new double[] { 0.2 };
			g8._feed_timing.replay_ack = 0.5;
			List<string> g8events = new List<string>();
			g8.on_reconnect(p => { lock (g8events) g8events.Add("reconnect:" + p["subscriptions"].ToString()); });
			g8.on_error((e, ctx) => { lock (g8events) g8events.Add("error:" + e.Message + ":" + ctx["unanswered"].ToString()); });
			g8.connect();
			g8.subscribe_ltp(new[] { new { exchange = "NSE", symbol = "SILENT" } }); // the mock never answers it
			g8.subscribe_quote(new[] { new { exchange = "NSE", symbol = "R1" } });
			Thread.Sleep(300);
			ControlJson("/drop", "{\"conn\": -1, \"how\": \"abort\"}");
			Thread.Sleep(2000);
			string g8seen;
			lock (g8events)
				g8seen = string.Join("|", g8events.ToArray());
			Check("replay deadline: the reconnect hook lists what was accepted, then REPLAY_NOT_ACKNOWLEDGED names what was not",
				g8seen == "reconnect:{\"ltp\":[],\"quote\":[{\"symbol\":\"R1\",\"exchange\":\"NSE\"}],\"depth\":[],\"orders\":false}"
					+ "|error:REPLAY_NOT_ACKNOWLEDGED: the server did not answer:{\"ltp\":[{\"symbol\":\"SILENT\",\"exchange\":\"NSE\"}],\"quote\":[],\"depth\":[],\"orders\":false}",
				g8seen);
			g8.close();

			// a close code Windows accepts: reported with code and reason, answered with 1000
			api g9 = new api(key, host: "http://127.0.0.1:9", ws_url: ws, auto_reconnect: false, log: sink);
			List<OAJson> g9events = new List<OAJson>();
			g9.on_disconnect(p => { lock (g9events) g9events.Add(p); });
			bool c9 = g9.connect();
			ControlJson("/drop", "{\"conn\": -1, \"how\": \"close\", \"code\": 1001, \"reason\": \"Server shutting down\"}");
			Thread.Sleep(500);
			string g9seen;
			lock (g9events)
				g9seen = g9events.Count == 1 ? g9events[0].ToString() : g9events.Count.ToString(CultureInfo.InvariantCulture) + " events";
			string g9expected = "{\"event\":\"disconnect\",\"seq\":1,\"url\":\"" + ws + "\",\"code\":1001,\"reason\":\"Server shutting down\","
				+ "\"error\":null,\"requested\":false,\"will_reconnect\":false}";
			Check("a close frame Windows accepts (1001) is reported with its code and reason", c9 && g9seen == g9expected && !g9.connected, g9seen);
			g9.close();

			OAJson log = ControlJson("/log", null);
			// g3, g4, g5, g6, g7, g8 and its reconnect, g9: the guarded g1 and g2 open none
			int expected = 8;
			int seenConnections = log["connections"].Count;
			Check("guarded clients open no connection", seenConnections == expected,
				"connections " + seenConnections.ToString(CultureInfo.InvariantCulture) + ", expected " + expected.ToString(CultureInfo.InvariantCulture));
			OAJson last = log["connections"][seenConnections - 1];
			Check("the C# client answers a 1001 close frame with 1000", last["close"].ToString() == "{\"code\":1000,\"reason\":\"\"}", last["close"].ToString());
			bool originOk = true;
			string wsOrigin = "http://" + ws.Substring("ws://".Length);
			foreach (OAJson conn in log["connections"])
				if (conn.Str("origin") != wsOrigin || conn.Str("path") != "/")
					originOk = false;
			Check("the handshake sends Origin http://host:port and path /, as websocket-client does", originOk, wsOrigin);
		}

		private sealed class SameObject : IEqualityComparer<object>
		{
			bool IEqualityComparer<object>.Equals(object a, object b) { return ReferenceEquals(a, b); }
			int IEqualityComparer<object>.GetHashCode(object o) { return RuntimeHelpers.GetHashCode(o); }
		}

		// Reads, by reflection, the keep-alive state of the client's WebSocket connection: the
		// SO_KEEPALIVE option of its socket and the settings of the ServicePoint .NET used.
		private static string KeepAliveState(api client, string wsUrl)
		{
			try
			{
				const BindingFlags any = BindingFlags.NonPublic | BindingFlags.Instance;
				object feedSocket = typeof(api).GetField("_feed_ws", any).GetValue(client);
				object clientSocket = feedSocket.GetType().GetField("ws", any).GetValue(feedSocket);
				Socket socket = FindSocket(clientSocket, 0, new HashSet<object>(new SameObject()));
				string sock = socket == null ? "no socket found"
					: "socket SO_KEEPALIVE " + Convert.ToString(socket.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive), CultureInfo.InvariantCulture);
				ServicePoint sp = ServicePointManager.FindServicePoint(OAFeedSocket.ServicePointUri(new Uri(wsUrl)));
				Type t = typeof(ServicePoint);
				string spText = "http ServicePoint keep-alive " + Convert.ToString(t.GetField("m_UseTcpKeepAlive", any).GetValue(sp), CultureInfo.InvariantCulture)
					+ " " + Convert.ToString(t.GetField("m_TcpKeepAliveTime", any).GetValue(sp), CultureInfo.InvariantCulture)
					+ "/" + Convert.ToString(t.GetField("m_TcpKeepAliveInterval", any).GetValue(sp), CultureInfo.InvariantCulture)
					+ (sp.CurrentConnections >= 1 ? ", 1 connection or more" : ", no connection");
				return sock + "; " + spText;
			}
			catch (Exception e)
			{
				return "could not read it: " + e.GetType().Name + ": " + e.Message;
			}
		}

		private static Socket FindSocket(object o, int depth, HashSet<object> seen)
		{
			if (o == null || depth > 8 || o is string || o.GetType().IsPrimitive || !seen.Add(o))
				return null;
			Socket s = o as Socket;
			if (s != null)
				return s.Connected ? s : null;
			for (Type t = o.GetType(); t != null; t = t.BaseType)
			{
				foreach (FieldInfo f in t.GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
				{
					if (f.FieldType.IsValueType)
						continue;
					object v;
					try
					{
						v = f.GetValue(o);
					}
					catch (Exception)
					{
						continue;
					}
					Socket found = FindSocket(v, depth + 1, seen);
					if (found != null)
						return found;
				}
			}
			return null;
		}

		// ------------------------------------------------------------------
		// Recording
		// ------------------------------------------------------------------

		private static Action<OAJson> Callback(string kind, string raiseFor)
		{
			return p =>
			{
				if (Thread.CurrentThread.ManagedThreadId == driverThread)
					Interlocked.Increment(ref onThreadCallbacks);
				else
					Interlocked.Increment(ref offThreadCallbacks);
				Event("A", kind, OAJson.NewObject().Set("payload", p));
				if (raiseFor != null && p.Str("symbol") == raiseFor)
					throw new InvalidOperationException("boom " + raiseFor);
			};
		}

		private static void Hooks(api client, string name)
		{
			client.on_connect(p => Event(name, "connect", OAJson.NewObject().Set("payload", p)));
			client.on_disconnect(p => Event(name, "disconnect", OAJson.NewObject().Set("payload", p)));
			client.on_reconnect(p => Event(name, "reconnect", OAJson.NewObject().Set("payload", p)));
			client.on_error((e, ctx) =>
			{
				string kind = ctx.Str("kind");
				bool withText = kind == "server" || kind == "authentication" || kind == "callback";
				OAJson f = OAJson.NewObject();
				f.Set("kind", kind);
				f.Set("error", withText ? e.Message : null);
				f.Set("context", ctx);
				Event(name, "error", f);
			});
		}

		private static void Event(string client, string name, OAJson fields)
		{
			OAJson item = OAJson.NewObject();
			item.Set("client", client);
			item.Set("event", name);
			foreach (KeyValuePair<string, OAJson> m in fields.Members)
				item.Set(m.Key, m.Value);
			lock (sync)
			{
				events.Add(item);
				int n;
				counts.TryGetValue(client, out n);
				counts[client] = n + 1;
			}
		}

		private static int Count(string client)
		{
			lock (sync)
			{
				int n;
				counts.TryGetValue(client, out n);
				return n;
			}
		}

		private static void Expect(string client, int n, string what)
		{
			DateTime deadline = DateTime.UtcNow.AddSeconds(15);
			while (DateTime.UtcNow < deadline && Count(client) < n)
				Thread.Sleep(20);
			if (Count(client) < n)
				problems.Add("timed out waiting for " + what + ": " + Count(client).ToString(CultureInfo.InvariantCulture) + " of " + n.ToString(CultureInfo.InvariantCulture) + " events");
			Thread.Sleep(300);
		}

		private static bool WaitSymbol(string client, string symbol)
		{
			DateTime deadline = DateTime.UtcNow.AddSeconds(15);
			while (DateTime.UtcNow < deadline)
			{
				lock (sync)
				{
					foreach (OAJson e in events)
						if (e.Str("client") == client && e["payload"].IsObject && e["payload"].Str("symbol") == symbol)
							return true;
				}
				Thread.Sleep(20);
			}
			return false;
		}

		private static void Step(string name, object value)
		{
			steps.Set(name, value);
		}

		private static void Check(string name, bool ok, string detail)
		{
			checks.Add(OAJson.NewObject().Set("name", name).Set("ok", ok).Set("detail", detail));
		}

		private static string Control(string path, string body)
		{
			HttpResponseMessage resp = body == null
				? control.GetAsync(controlUrl + path).Result
				: control.PostAsync(controlUrl + path, new StringContent(body, Encoding.UTF8, "application/json")).Result;
			return resp.Content.ReadAsStringAsync().Result;
		}

		private static OAJson ControlJson(string path, string body)
		{
			return OAJson.Parse(Control(path, body));
		}
	}
}
