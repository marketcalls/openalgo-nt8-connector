// OpenAlgo NinjaScript SDK for NinjaTrader 8
// Core/Base.cs: the api client core (Python BaseAPI and api.__init__),
// response handling, the NinjaTrader safety guard, logging and the ordered
// background queue.
//
// Copyright (c) 2026 OpenAlgo. MIT licensed, see LICENSE.
//
// Every REST method returns a NEW OAJson and never throws for network, HTTP
// or server errors: it returns the error object the Python SDK 2.4.1 returns
// ({"status": "error", "message": ..., "error_type": ...}).
//
// Two response handlers exist because Python has two:
//   _make_request  Python OrderAPI._make_request, which every mixin method
//                  that calls self._make_request reaches on the api class
//                  (OrderAPI comes first in the MRO). A non-200 answer becomes
//                  "HTTP <code>: <text>" (http_error) and a 200 answer with
//                  status "error" becomes api_error.
//   _post          Python BaseAPI._post (GTT, strategy management, charges,
//                  Discord, Slack): a non-200 JSON object comes back as the
//                  server sent it, with "code" added.
//
// NinjaTrader-typed code is kept inside #if !OPENALGO_NO_NINJATRADER, so the
// Core and every module also compile into a plain .NET Framework 4.8 console
// (the test harness) with -define:OPENALGO_NO_NINJATRADER.
#region Using declarations
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
#endregion

namespace NinjaTrader.NinjaScript.AddOns.OpenAlgo
{
	/// <summary>Version information of the OpenAlgo NinjaScript SDK.</summary>
	public static class OpenAlgoSdk
	{
		/// <summary>The SDK version.</summary>
		public const string Version = "1.0.0";

		/// <summary>The OpenAlgo Python SDK version whose calls and payloads this SDK mirrors.</summary>
		public const string PythonSdkVersion = "2.4.1";
	}

	/// <summary>
	/// Lets an owner that is not a NinjaScript tell the safety guard when it replays or
	/// backtests (used by tests and by custom hosts). NinjaScript owners need nothing:
	/// their State and the Playback connection are read directly.
	/// </summary>
	public interface IOAOwnerState
	{
		/// <summary>True while the owner processes historical data (a backtest or a warm-up).</summary>
		bool is_historical { get; }

		/// <summary>True while the owner runs on replayed data.</summary>
		bool is_playback { get; }
	}

	/// <summary>
	/// Query string of a GET request, built as httpx builds params: True and False become
	/// "true" and "false", None becomes "", anything else Python str(); values are
	/// form-encoded (a space becomes "+").
	/// </summary>
	public sealed class OAQuery
	{
		private readonly List<KeyValuePair<string, string>> pairs = new List<KeyValuePair<string, string>>();

		/// <summary>Number of parameters.</summary>
		public int Count { get { return pairs.Count; } }

		/// <summary>Adds a parameter (httpx primitive_value_to_str). Returns this.</summary>
		public OAQuery Add(string key, object value)
		{
			pairs.Add(new KeyValuePair<string, string>(key ?? "", ValueText(value)));
			return this;
		}

		/// <summary>Adds a parameter unless value is null. Returns this.</summary>
		public OAQuery AddOpt(string key, object value)
		{
			if (value != null)
				Add(key, value);
			return this;
		}

		/// <summary>True when a parameter with this key exists.</summary>
		public bool Has(string key)
		{
			foreach (KeyValuePair<string, string> p in pairs)
				if (p.Key == key)
					return true;
			return false;
		}

		/// <summary>Puts a parameter first (used for apikey).</summary>
		internal OAQuery Prepend(string key, object value)
		{
			pairs.Insert(0, new KeyValuePair<string, string>(key ?? "", ValueText(value)));
			return this;
		}

		/// <summary>Converts an object (OAJson object, dictionary, anonymous type, OAQuery) to a query.</summary>
		public static OAQuery From(object value)
		{
			OAQuery q = value as OAQuery;
			if (q != null)
			{
				OAQuery copy = new OAQuery();
				copy.pairs.AddRange(q.pairs);
				return copy;
			}
			OAQuery result = new OAQuery();
			if (value == null)
				return result;
			OAJson j = OAJson.From(value);
			if (!j.IsObject)
				throw new OAJsonException("A query must be an object of names and values");
			foreach (KeyValuePair<string, OAJson> m in j.Members)
			{
				OAJson v = m.Value;
				if (v.IsArray)
				{
					// httpx repeats the key for a list value
					foreach (OAJson item in v)
						result.pairs.Add(new KeyValuePair<string, string>(m.Key, JsonValueText(item)));
				}
				else
				{
					result.pairs.Add(new KeyValuePair<string, string>(m.Key, JsonValueText(v)));
				}
			}
			return result;
		}

		private static string JsonValueText(OAJson v)
		{
			if (v.IsNull) return "";
			if (v.IsBool) return v.Bool() ? "true" : "false";
			return OAJson.PyStr(v);
		}

		private static string ValueText(object value)
		{
			if (value == null) return "";
			if (value is bool) return (bool)value ? "true" : "false";
			OAJson j = value as OAJson;
			if (j != null) return JsonValueText(j);
			return OAJson.PyStr(value);
		}

		/// <summary>The encoded query, without the leading "?".</summary>
		public override string ToString()
		{
			StringBuilder sb = new StringBuilder();
			for (int i = 0; i < pairs.Count; i++)
			{
				if (i > 0)
					sb.Append('&');
				sb.Append(QuotePlus(pairs[i].Key));
				sb.Append('=');
				sb.Append(QuotePlus(pairs[i].Value));
			}
			return sb.ToString();
		}

		/// <summary>Python urllib.parse.quote_plus: letters, digits and "_.-~" stay, a space becomes "+", the rest is %XX of UTF-8.</summary>
		public static string QuotePlus(string s)
		{
			if (string.IsNullOrEmpty(s))
				return "";
			const string hex = "0123456789ABCDEF";
			byte[] bytes = Encoding.UTF8.GetBytes(s);
			StringBuilder sb = new StringBuilder(bytes.Length * 3);
			foreach (byte b in bytes)
			{
				char c = (char)b;
				if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '.' || c == '-' || c == '~')
					sb.Append(c);
				else if (c == ' ')
					sb.Append('+');
				else
				{
					sb.Append('%');
					sb.Append(hex[b >> 4]);
					sb.Append(hex[b & 0xF]);
				}
			}
			return sb.ToString();
		}

		/// <summary>Python urllib.parse.quote with safe="/": for path segments.</summary>
		public static string Quote(string s, string safe = "/")
		{
			if (string.IsNullOrEmpty(s))
				return "";
			const string hex = "0123456789ABCDEF";
			byte[] bytes = Encoding.UTF8.GetBytes(s);
			StringBuilder sb = new StringBuilder(bytes.Length * 3);
			foreach (byte b in bytes)
			{
				char c = (char)b;
				if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '.' || c == '-' || c == '~'
					|| (b < 0x80 && safe != null && safe.IndexOf(c) >= 0))
					sb.Append(c);
				else
				{
					sb.Append('%');
					sb.Append(hex[b >> 4]);
					sb.Append(hex[b & 0xF]);
				}
			}
			return sb.ToString();
		}
	}

	/// <summary>How a response is turned into the returned OAJson.</summary>
	internal enum OAMode
	{
		/// <summary>Python OrderAPI._make_request / _handle_response.</summary>
		Legacy,
		/// <summary>Python BaseAPI._post.</summary>
		Base
	}

	/// <summary>Builds the response objects of the Python SDK. Shared by api and OAStrategy.</summary>
	internal static class OAResponses
	{
		/// <summary>{"status": "error", "message": message, "error_type": error_type}.</summary>
		internal static OAJson Error(string message, string errorType)
		{
			OAJson r = OAJson.NewObject();
			r.PutRaw("status", OAJson.StringValue("error"));
			r.PutRaw("message", OAJson.StringValue(message));
			if (errorType != null)
				r.PutRaw("error_type", OAJson.StringValue(errorType));
			return r;
		}

		/// <summary>The Python error for a transport failure (timeout, connection, HTTP, closed client).</summary>
		internal static OAJson Transport(OAHttpResult res)
		{
			OAJson r = Error(res.ErrorMessage, res.ErrorType);
			r.HttpStatus = -1;
			return r;
		}

		private static OAJson ParseBody(string text)
		{
			OAJson data;
			return OAJson.TryParse(text ?? "", out data) ? data : null;
		}

		/// <summary>Python OrderAPI._make_request semantics (see the file header).</summary>
		internal static OAJson Legacy(OAHttpResult res, bool textOk)
		{
			if (res.Failed)
				return Transport(res);
			OAJson r = LegacyCore(res, textOk);
			r.HttpStatus = res.Status;
			r.RawBody = res.Text;
			return r;
		}

		private static OAJson LegacyCore(OAHttpResult res, bool textOk)
		{
			string text = res.Text ?? "";
			if (res.Status != 200)
			{
				OAJson e = OAJson.NewObject();
				e.PutRaw("status", OAJson.StringValue("error"));
				e.PutRaw("message", OAJson.StringValue("HTTP " + res.Status.ToString(CultureInfo.InvariantCulture) + ": " + text));
				e.PutRaw("code", OAJson.NumberRaw(res.Status.ToString(CultureInfo.InvariantCulture), 0));
				e.PutRaw("error_type", OAJson.StringValue("http_error"));
				return e;
			}
			OAJson data = ParseBody(text);
			if (data == null)
			{
				if (textOk)
					return TextSuccess(text);
				OAJson e = OAJson.NewObject();
				e.PutRaw("status", OAJson.StringValue("error"));
				e.PutRaw("message", OAJson.StringValue("Invalid JSON response from server"));
				e.PutRaw("raw_response", OAJson.StringValue(text));
				e.PutRaw("error_type", OAJson.StringValue("json_error"));
				return e;
			}
			if (!data.IsObject)
			{
				if (textOk)
					return TextSuccess(text);
				// Python: data.get(...) on a list raises AttributeError, caught as unknown_error
				return Error("'" + OAJson.PyTypeName(data) + "' object has no attribute 'get'", "unknown_error");
			}
			if (data["status"].IsString && data.Str("status") == "error")
			{
				OAJson e = OAJson.NewObject();
				e.PutRaw("status", OAJson.StringValue("error"));
				e.PutRaw("message", data.Has("message") ? data["message"].Clone() : OAJson.StringValue("Unknown error"));
				e.PutRaw("code", OAJson.NumberRaw("200", 0));
				e.PutRaw("error_type", OAJson.StringValue("api_error"));
				return e;
			}
			return data;
		}

		/// <summary>Python BaseAPI._post semantics (see the file header).</summary>
		internal static OAJson Base(OAHttpResult res, bool textOk)
		{
			if (res.Failed)
				return Transport(res);
			OAJson r = BaseCore(res, textOk);
			r.HttpStatus = res.Status;
			r.RawBody = res.Text;
			return r;
		}

		private static OAJson BaseCore(OAHttpResult res, bool textOk)
		{
			string text = res.Text ?? "";
			string code = res.Status.ToString(CultureInfo.InvariantCulture);
			OAJson data = ParseBody(text);
			if (data == null)
			{
				if (textOk && res.Status == 200)
					return TextSuccess(text);
				OAJson e = OAJson.NewObject();
				e.PutRaw("status", OAJson.StringValue("error"));
				e.PutRaw("message", OAJson.StringValue(res.Status != 200 ? "HTTP " + code + ": " + text : "Invalid JSON response from server"));
				e.PutRaw("raw_response", OAJson.StringValue(text));
				e.PutRaw("code", OAJson.NumberRaw(code, 0));
				e.PutRaw("error_type", OAJson.StringValue(res.Status != 200 ? "http_error" : "json_error"));
				return e;
			}
			if (!data.IsObject)
			{
				if (textOk && res.Status == 200)
					return TextSuccess(text);
				OAJson e = OAJson.NewObject();
				e.PutRaw("status", OAJson.StringValue("error"));
				e.PutRaw("message", OAJson.StringValue("Unexpected JSON response from server"));
				e.PutRaw("raw_response", data);
				e.PutRaw("code", OAJson.NumberRaw(code, 0));
				e.PutRaw("error_type", OAJson.StringValue("json_error"));
				return e;
			}
			if (res.Status != 200)
			{
				if (!data.Has("status"))
					data.PutRaw("status", OAJson.StringValue("error"));
				data.PutRaw("code", OAJson.NumberRaw(code, 0));
			}
			return data;
		}

		/// <summary>
		/// Python Strategy.send (strategy.py) semantics, for the public strategy webhook: a body
		/// that is not JSON is always {"status": "error", "message": "HTTP code: text",
		/// "raw_response": text, "code": code, "error_type": "http_error"}, even with 200; a
		/// JSON value that is not an object is json_error; a non-200 JSON object comes back as
		/// sent with status defaulting to "error" and "code" added.
		/// </summary>
		internal static OAJson Webhook(OAHttpResult res)
		{
			if (res.Failed)
				return Transport(res);
			string text = res.Text ?? "";
			string code = res.Status.ToString(CultureInfo.InvariantCulture);
			OAJson data;
			OAJson r;
			if (!OAJson.TryParse(text, out data))
			{
				r = OAJson.NewObject();
				r.PutRaw("status", OAJson.StringValue("error"));
				r.PutRaw("message", OAJson.StringValue("HTTP " + code + ": " + text));
				r.PutRaw("raw_response", OAJson.StringValue(text));
				r.PutRaw("code", OAJson.NumberRaw(code, 0));
				r.PutRaw("error_type", OAJson.StringValue("http_error"));
			}
			else if (!data.IsObject)
			{
				r = OAJson.NewObject();
				r.PutRaw("status", OAJson.StringValue("error"));
				r.PutRaw("message", OAJson.StringValue("Unexpected JSON response from server"));
				r.PutRaw("raw_response", data);
				r.PutRaw("code", OAJson.NumberRaw(code, 0));
				r.PutRaw("error_type", OAJson.StringValue("json_error"));
			}
			else
			{
				r = data;
				if (res.Status != 200)
				{
					if (!r.Has("status"))
						r.PutRaw("status", OAJson.StringValue("error"));
					r.PutRaw("code", OAJson.NumberRaw(code, 0));
				}
			}
			r.HttpStatus = res.Status;
			r.RawBody = res.Text;
			return r;
		}

		/// <summary>{"status": "success", "data": text}, for routes that answer with text (CSV, HTML).</summary>
		internal static OAJson TextSuccess(string text)
		{
			OAJson r = OAJson.NewObject();
			r.PutRaw("status", OAJson.StringValue("success"));
			r.PutRaw("data", OAJson.StringValue(text));
			return r;
		}
	}

	/// <summary>
	/// The NinjaTrader safety guard, the twin of the MQL5 SDK's tester block: no request
	/// (and no feed connection) while the owner processes historical data or replays.
	/// </summary>
	internal static class OAGuard
	{
		internal const string Historical = "historical_blocked";
		internal const string Playback = "playback_blocked";

		// {0} is the class whose constructor takes the opt-in (api or OAStrategy)
		internal const string HistoricalMessage =
			"OpenAlgo requests are disabled while this NinjaScript processes historical data (State.Historical, "
			+ "a Strategy Analyzer backtest or an optimization), so a backtest never reaches a live account. "
			+ "Pass allow_historical: true to the {0} constructor to allow them.";

		internal const string PlaybackMessage =
			"OpenAlgo requests are disabled while the Playback connection (Market Replay) is in use, so a replay "
			+ "never reaches a live account. Pass allow_playback: true to the {0} constructor to allow them.";

		/// <summary>Null when requests may go out; otherwise historical_blocked or playback_blocked.</summary>
		internal static string Reason(object owner, bool allowHistorical, bool allowPlayback)
		{
			IOAOwnerState custom = owner as IOAOwnerState;
			if (custom != null)
			{
				if (!allowHistorical && custom.is_historical)
					return Historical;
				if (!allowPlayback && custom.is_playback)
					return Playback;
			}
#if !OPENALGO_NO_NINJATRADER
			string nt = NinjaTraderReason(owner, allowHistorical, allowPlayback);
			if (nt != null)
				return nt;
#endif
			return null;
		}

		/// <summary>The refusal message; owner_class names the constructor that takes the opt-in.</summary>
		internal static string Message(string reason, string owner_class = "api")
		{
			return string.Format(CultureInfo.InvariantCulture, reason == Playback ? PlaybackMessage : HistoricalMessage,
				string.IsNullOrEmpty(owner_class) ? "api" : owner_class);
		}

#if !OPENALGO_NO_NINJATRADER
		private static string NinjaTraderReason(object owner, bool allowHistorical, bool allowPlayback)
		{
			global::NinjaTrader.NinjaScript.NinjaScript script = owner as global::NinjaTrader.NinjaScript.NinjaScript;
			global::NinjaTrader.NinjaScript.StrategyBase strategy = owner as global::NinjaTrader.NinjaScript.StrategyBase;
			if (!allowHistorical && script != null)
			{
				try
				{
					if (script.State == global::NinjaTrader.NinjaScript.State.Historical)
						return Historical;
					if (strategy != null)
					{
						global::NinjaTrader.NinjaScript.Category c = strategy.Category;
						if (c == global::NinjaTrader.NinjaScript.Category.Backtest
							|| c == global::NinjaTrader.NinjaScript.Category.Optimize
							|| c == global::NinjaTrader.NinjaScript.Category.WalkForward
							|| c == global::NinjaTrader.NinjaScript.Category.WalkForwardAnchored
							|| c == global::NinjaTrader.NinjaScript.Category.MultiObjective)
							return Historical;
					}
				}
				catch (Exception)
				{
					// a script being torn down: its state no longer says anything
				}
			}
			if (!allowPlayback)
			{
				try
				{
					if (global::NinjaTrader.Cbi.Connection.PlaybackConnection != null)
						return Playback;
					if (strategy != null && strategy.Account != null
						&& strategy.Account.Provider == global::NinjaTrader.Cbi.Provider.Playback)
						return Playback;
				}
				catch (Exception)
				{
				}
			}
			return null;
		}
#endif
	}

	/// <summary>Log output: the sink when one is set, otherwise the NinjaScript Output window (or the console outside NinjaTrader).</summary>
	internal static class OALog
	{
		internal static void Emit(Action<string> sink, object owner, string line)
		{
			if (sink != null)
			{
				try
				{
					sink(line);
				}
				catch (Exception)
				{
				}
				return;
			}
#if !OPENALGO_NO_NINJATRADER
			try
			{
				global::NinjaTrader.NinjaScript.NinjaScript script = owner as global::NinjaTrader.NinjaScript.NinjaScript;
				if (script != null)
					script.Print(line);
				else
					global::NinjaTrader.Code.Output.Process(line, global::NinjaTrader.NinjaScript.PrintTo.OutputTab1);
			}
			catch (Exception)
			{
			}
#else
			try
			{
				Console.WriteLine(line);
			}
			catch (Exception)
			{
			}
#endif
		}

		/// <summary>Python feed log layout: "[CATEGORY]" padded to 8 characters, then the message.</summary>
		internal static string Format(string category, string message)
		{
			string cat = ("[" + category + "]").PadRight(8);
			return "OpenAlgo " + cat + " " + message;
		}
	}

	/// <summary>Runs queued calls one at a time, in submission order, on one background thread.</summary>
	internal sealed class OAWorkQueue
	{
		private sealed class Item
		{
			internal Func<OAJson> Call;
			internal OAJson Preset;               // result decided at submission (guard)
			internal Action<OAJson> OnDone;
			internal TaskCompletionSource<OAJson> Completion;
		}

		private readonly object sync = new object();
		private readonly Queue<Item> items = new Queue<Item>();
		private readonly string name;
		private readonly Action<string> report;
		private Thread worker;
		private bool running;
		private int pending;

		internal OAWorkQueue(string threadName, Action<string> report)
		{
			name = threadName;
			this.report = report;
		}

		/// <summary>Calls submitted and not finished yet.</summary>
		internal int Pending { get { return Volatile.Read(ref pending); } }

		internal void Submit(Func<OAJson> call, OAJson preset, Action<OAJson> onDone, TaskCompletionSource<OAJson> completion)
		{
			Item item = new Item { Call = call, Preset = preset, OnDone = onDone, Completion = completion };
			lock (sync)
			{
				items.Enqueue(item);
				Interlocked.Increment(ref pending);
				if (!running)
				{
					running = true;
					worker = new Thread(Run);
					worker.IsBackground = true;
					worker.Name = name;
					worker.Start();
				}
				else
				{
					Monitor.Pulse(sync);
				}
			}
		}

		private void Run()
		{
			while (true)
			{
				Item item;
				lock (sync)
				{
					while (items.Count == 0)
					{
						// an idle worker leaves after a minute; the next Submit starts a new one
						if (!Monitor.Wait(sync, 60000) && items.Count == 0)
						{
							running = false;
							worker = null;
							return;
						}
					}
					item = items.Dequeue();
				}
				OAJson result = item.Preset;
				if (result == null)
				{
					try
					{
						result = item.Call();
						if (result == null)
							result = OAResponses.Error("An unexpected error occurred: the queued call returned no response", "unknown_error");
					}
					catch (Exception e)
					{
						result = OAResponses.Error("An unexpected error occurred: " + e.Message, "unknown_error");
					}
				}
				if (item.OnDone != null)
				{
					try
					{
						item.OnDone(result);
					}
					catch (Exception e)
					{
						if (report != null)
							report("on_done callback failed: " + e.GetType().Name + ": " + e.Message);
					}
				}
				Interlocked.Decrement(ref pending);
				if (item.Completion != null)
					item.Completion.TrySetResult(result);
			}
		}
	}

	/// <summary>
	/// The OpenAlgo client: the twin of the Python SDK's <c>api</c> class. Method and
	/// parameter names are the Python ones, so named arguments read like Python keywords:
	/// <c>client.placeorder(strategy: "Python", symbol: "NHPC", action: "BUY", exchange: "NSE", price_type: "MARKET", product: "MIS", quantity: 1)</c>.
	/// The client is thread-safe. Calls block the calling thread; use <see cref="enqueue"/>
	/// or <see cref="run_async"/> to keep them off a NinjaScript event thread.
	/// </summary>
	public partial class api : IDisposable
	{
		private readonly string _api_key;
		private readonly string _host;
		private readonly string _version;
		private readonly string _base_url;
		private readonly double _timeout;
		// verbose and auto_reconnect may be changed at runtime, as Python's attributes can
		private volatile int _verbose;
		private readonly int _ws_port;
		private readonly string _ws_url;
		private readonly string _ws_host;
		private volatile bool _auto_reconnect;
		private readonly object _owner;
		private readonly bool _allow_historical;
		private readonly bool _allow_playback;
		private volatile Action<string> _log_sink;

		private readonly OAHttp _http;
		private readonly OAWorkQueue _queue;
		private readonly object _last_lock = new object();
		private OAJson _last_response;
		private int _last_status;
		private string _last_raw = "";
		private volatile bool _closed;

		/// <summary>
		/// Creates the client. The first eight parameters are Python's
		/// <c>api(api_key, host="http://127.0.0.1:5000", version="v1", timeout=120.0, ws_port=None, ws_url=None, verbose=False, auto_reconnect=True)</c>.
		/// </summary>
		/// <param name="api_key">Your OpenAlgo API key (OpenAlgo web UI, API Key page). It is never printed.</param>
		/// <param name="host">OpenAlgo server URL, e.g. "http://127.0.0.1:5000" or "https://yourdomain.com".</param>
		/// <param name="version">API version, part of the REST base URL {host}/api/{version}/.</param>
		/// <param name="timeout">Request timeout in seconds (0 waits without limit).</param>
		/// <param name="ws_port">WebSocket port; null means 8765 (and wss://host/ws for an https host).</param>
		/// <param name="ws_url">Full WebSocket URL; overrides host and ws_port for the feed.</param>
		/// <param name="verbose">0 silent, 1 basic (connection, failures), 2 full debug (every request).</param>
		/// <param name="auto_reconnect">Feed: reconnect and resubscribe after a drop.</param>
		/// <param name="owner">The calling NinjaScript (pass <c>this</c>): enables the safety guard and routes logs to its Output tab.</param>
		/// <param name="allow_historical">Lift the guard that refuses requests while the owner processes historical data (backtests included).</param>
		/// <param name="allow_playback">Lift the guard that refuses requests while the Playback connection (Market Replay) is in use.</param>
		/// <param name="log">Log sink; when set, every log line goes here instead of the Output window.</param>
		public api(string api_key, string host = "http://127.0.0.1:5000", string version = "v1", double timeout = 120.0,
			int? ws_port = null, string ws_url = null, int verbose = 0, bool auto_reconnect = true,
			object owner = null, bool allow_historical = false, bool allow_playback = false, Action<string> log = null)
		{
			_api_key = api_key;
			_host = host ?? "";
			_version = version ?? "";
			// NOTE: Python builds f"{host}/api/{version}/" without trimming; trailing slashes
			// of host are trimmed here so "http://host/" does not give "//api".
			string h = _host;
			while (h.Length > 0 && h[h.Length - 1] == '/' && !h.EndsWith("://", StringComparison.Ordinal))
				h = h.Substring(0, h.Length - 1);
			_base_url = h + "/api/" + _version + "/";
			_timeout = timeout;
			_verbose = verbose < 0 ? 0 : verbose;
			_ws_port = ws_port.HasValue ? ws_port.Value : OAFeedUrl.DefaultWsPort;
			if (!string.IsNullOrEmpty(ws_url))
			{
				_ws_url = ws_url;
				_ws_host = null;
			}
			else
			{
				string wsHost;
				_ws_url = OAFeedUrl.Derive(_host, ws_port, out wsHost);
				_ws_host = wsHost;
			}
			_auto_reconnect = auto_reconnect;
			_owner = owner;
			_allow_historical = allow_historical;
			_allow_playback = allow_playback;
			_log_sink = log;
			_http = new OAHttp(timeout);
			_queue = new OAWorkQueue("OpenAlgo queue", line => _log(0, "QUEUE", line));
			_log(1, "SDK", "OpenAlgo NinjaScript SDK " + OpenAlgoSdk.Version + ", REST " + _base_url + ", feed " + _ws_url);
			_feed_init();
		}

		// Feed.cs implements these; without it they compile to nothing.
		partial void _feed_init();
		partial void _feed_close();

		// ------------------------------------------------------------------
		// Python attributes
		// ------------------------------------------------------------------

		/// <summary>REST base URL, e.g. "http://127.0.0.1:5000/api/v1/".</summary>
		public string base_url { get { return _base_url; } }

		/// <summary>Request timeout in seconds.</summary>
		public double timeout { get { return _timeout; } }

		/// <summary>Logging level: 0 silent, 1 basic, 2 full debug. May be changed at any time (as Python's client.verbose); a negative value counts as 0.</summary>
		public int verbose
		{
			get { return _verbose; }
			set { _verbose = value < 0 ? 0 : value; }
		}

		/// <summary>WebSocket port (8765 unless one was passed).</summary>
		public int ws_port { get { return _ws_port; } }

		/// <summary>WebSocket URL of the feed.</summary>
		public string ws_url { get { return _ws_url; } }

		/// <summary>Host name the feed URL was derived from (null when ws_url was passed).</summary>
		public string ws_host { get { return _ws_host; } }

		/// <summary>Feed: reconnect and resubscribe after a drop. May be changed at any time (as Python's client.auto_reconnect); the feed reads it when a connection drops.</summary>
		public bool auto_reconnect
		{
			get { return _auto_reconnect; }
			set { _auto_reconnect = value; }
		}

		/// <summary>The owner passed to the constructor (the calling NinjaScript), or null.</summary>
		public object owner { get { return _owner; } }

		/// <summary>True when the guard for historical processing was lifted.</summary>
		public bool allow_historical { get { return _allow_historical; } }

		/// <summary>True when the guard for the Playback connection was lifted.</summary>
		public bool allow_playback { get { return _allow_playback; } }

		/// <summary>Log sink; null sends log lines to the NinjaScript Output window (the console outside NinjaTrader).</summary>
		public Action<string> log_sink
		{
			get { return _log_sink; }
			set { _log_sink = value; }
		}

		/// <summary>
		/// Null when requests may go out now; otherwise "historical_blocked" or
		/// "playback_blocked", the error_type every request would return.
		/// </summary>
		public string block_reason
		{
			get { return OAGuard.Reason(_owner, _allow_historical, _allow_playback); }
		}

		/// <summary>True after <see cref="close"/>.</summary>
		public bool closed { get { return _closed; } }

		// ------------------------------------------------------------------
		// Client methods (the MQL5 SDK's Client Methods)
		// ------------------------------------------------------------------

		/// <summary>
		/// Raw escape hatch: POSTs payload (OAJson object, dictionary, anonymous type, or null)
		/// as JSON to base_url + endpoint, adding "apikey" first when the payload has none.
		/// The response is handled as Python BaseAPI._post handles it.
		/// </summary>
		public OAJson post(string endpoint, object payload = null)
		{
			OAJson body;
			try
			{
				body = payload == null ? OAJson.NewObject() : OAJson.From(payload);
			}
			catch (OAJsonException e)
			{
				return _remember(OAResponses.Error("An unexpected error occurred: " + e.Message, "unknown_error"));
			}
			if (body.IsObject && !body.Has("apikey"))
			{
				OAJson withKey = _payload();
				foreach (KeyValuePair<string, OAJson> m in body.Members)
					withKey.PutRaw(m.Key, m.Value);
				body = withKey;
			}
			return _send("POST", endpoint, null, body, OAMode.Base, false);
		}

		/// <summary>
		/// Raw escape hatch: GETs base_url + endpoint with query (OAQuery, OAJson object,
		/// dictionary or anonymous type), adding "apikey" first when the query has none.
		/// A 200 answer that is not a JSON object comes back as {"status": "success", "data": "&lt;text&gt;"}.
		/// </summary>
		public OAJson get(string endpoint, object query = null)
		{
			OAQuery q;
			try
			{
				q = OAQuery.From(query);
			}
			catch (OAJsonException e)
			{
				return _remember(OAResponses.Error("An unexpected error occurred: " + e.Message, "unknown_error"));
			}
			if (!q.Has("apikey"))
				q.Prepend("apikey", _api_key);
			return _send("GET", endpoint, q, null, OAMode.Base, true);
		}

		/// <summary>The response of the last completed request of this client (on any thread), or null.</summary>
		public OAJson response()
		{
			lock (_last_lock)
				return _last_response;
		}

		/// <summary>HTTP status of the last completed request: the code, -1 when no answer arrived, 0 before the first request.</summary>
		public int last_status()
		{
			lock (_last_lock)
				return _last_status;
		}

		/// <summary>Raw body text of the last completed request ("" when none).</summary>
		public string last_raw()
		{
			lock (_last_lock)
				return _last_raw;
		}

		/// <summary>
		/// Python close(): releases the HTTP client and disconnects the feed. It does not wait
		/// for requests in flight (only for an open feed connection to close, up to 2 s, as
		/// disconnect() does). Later requests, queued ones that have not started included,
		/// return error_type unknown_error ("Cannot send a request, as the client has been
		/// closed.") and are never sent. A request already on the wire is not aborted: the
		/// server may act on it (place the order), so it returns the server's real answer (or
		/// its timeout error) to its caller or on_done, and the HTTP client is released when
		/// it ends.
		/// </summary>
		public void close()
		{
			if (_closed)
				return;
			_closed = true;
			try
			{
				_feed_close();
			}
			catch (Exception e)
			{
				_log(1, "SDK", "feed close failed: " + e.Message);
			}
			_http.Dispose();
			_log(1, "SDK", "client closed");
		}

		/// <summary>Same as <see cref="close"/> (Python's context manager exit).</summary>
		public void Dispose()
		{
			close();
		}

		// ------------------------------------------------------------------
		// Ordered background queue
		// ------------------------------------------------------------------

		/// <summary>
		/// Queues a call. Calls run one at a time, in submission order, on one background
		/// thread of this client, so two orders queued in sequence reach OpenAlgo in that
		/// sequence. on_done (optional) receives the response ON THAT BACKGROUND THREAD; do
		/// not touch charts or NinjaScript series from it without a dispatcher. The safety
		/// guard is checked when the call is queued (and again when it is sent), so a call
		/// queued while historical data is processed is refused even if it runs later.
		/// A call that throws completes with error_type unknown_error.
		/// </summary>
		public void enqueue(Func<api, OAJson> call, Action<OAJson> on_done = null)
		{
			_submit(call, on_done, null);
		}

		/// <summary>
		/// Queues a call (see <see cref="enqueue"/>) and returns a task that completes with its
		/// response. The task never faults: errors come back as error responses.
		/// </summary>
		public Task<OAJson> run_async(Func<api, OAJson> call)
		{
			TaskCompletionSource<OAJson> tcs = new TaskCompletionSource<OAJson>(TaskCreationOptions.RunContinuationsAsynchronously);
			_submit(call, null, tcs);
			return tcs.Task;
		}

		/// <summary>Calls queued with enqueue or run_async that have not finished yet.</summary>
		public int queue_count { get { return _queue.Pending; } }

		private void _submit(Func<api, OAJson> call, Action<OAJson> on_done, TaskCompletionSource<OAJson> tcs)
		{
			if (call == null)
				throw new ArgumentNullException("call");
			OAJson preset = null;
			string reason = OAGuard.Reason(_owner, _allow_historical, _allow_playback);
			if (reason != null)
				preset = _blocked(reason);
			api self = this;
			_queue.Submit(() => call(self), preset, on_done, tcs);
		}

		// ------------------------------------------------------------------
		// Request pipeline used by the modules
		// ------------------------------------------------------------------

		/// <summary>A new payload object holding "apikey" first, as every Python payload does.</summary>
		private OAJson _payload()
		{
			OAJson p = OAJson.NewObject();
			p.PutRaw("apikey", _api_key == null ? new OAJson() : OAJson.StringValue(_api_key));
			return p;
		}

		/// <summary>A new query holding "apikey" first.</summary>
		private OAQuery _query()
		{
			return new OAQuery().Add("apikey", _api_key);
		}

		/// <summary>POST with Python OrderAPI._make_request semantics.</summary>
		private OAJson _make_request(string endpoint, OAJson payload)
		{
			return _send("POST", endpoint, null, payload, OAMode.Legacy, false);
		}

		/// <summary>POST with Python BaseAPI._post semantics.</summary>
		private OAJson _post(string endpoint, OAJson payload)
		{
			return _send("POST", endpoint, null, payload, OAMode.Base, false);
		}

		/// <summary>
		/// GET with query. mode picks the response handling (Legacy for the Python mixin
		/// methods that call self._handle_response). text_ok turns a 200 answer that is not a
		/// JSON object into {"status": "success", "data": "&lt;text&gt;"}.
		/// </summary>
		private OAJson _get(string endpoint, OAQuery query, OAMode mode, bool text_ok = false)
		{
			return _send("GET", endpoint, query, null, mode, text_ok);
		}

		/// <summary>The validation error of Python's client-side checks; nothing is sent.</summary>
		private OAJson _validation_error(string message)
		{
			return _error(message, "validation_error");
		}

		/// <summary>{"status": "error", "message": message, "error_type": error_type}; nothing is sent.</summary>
		private OAJson _error(string message, string error_type)
		{
			return _remember(OAResponses.Error(message, error_type));
		}

		/// <summary>The error Python returns when an exception is raised while a request is built.</summary>
		private OAJson _unexpected(string message)
		{
			return _error("An unexpected error occurred: " + message, "unknown_error");
		}

		/// <summary>Null when requests may go out; otherwise the guard's error response. The feed calls it before connecting.</summary>
		private OAJson _guard()
		{
			string reason = OAGuard.Reason(_owner, _allow_historical, _allow_playback);
			return reason == null ? null : _blocked(reason);
		}

		private OAJson _blocked(string reason)
		{
			OAJson r = OAResponses.Error(OAGuard.Message(reason), reason);
			_log(1, "GUARD", reason + ": request refused");
			return r;
		}

		/// <summary>
		/// Sends one request (method, endpoint under base_url, optional query and JSON body) and
		/// maps the answer. withhold_body keeps the body out of the verbose 2 request log, for a
		/// body that may carry a credential (the Telegram bot token of telegramconfig).
		/// </summary>
		private OAJson _send(string method, string endpoint, OAQuery query, OAJson body, OAMode mode, bool text_ok,
			bool withhold_body = false)
		{
			OAJson blocked = _guard();
			if (blocked != null)
				return _remember(blocked);
			if (_closed)
				return _remember(OAResponses.Error(OAHttp.MsgClosed, "unknown_error"));

			string ep = endpoint ?? "";
			while (ep.Length > 0 && ep[0] == '/')
				ep = ep.Substring(1);
			string url = _base_url + ep;
			if (query != null && query.Count > 0)
				url += "?" + query.ToString();

			byte[] bytes = null;
			string wire = null;
			if (body != null)
			{
				try
				{
					wire = body.ToWire();
				}
				catch (OAJsonException e)
				{
					return _remember(OAResponses.Error("An unexpected error occurred: " + e.Message, "unknown_error"));
				}
				bytes = new UTF8Encoding(false).GetBytes(wire);
			}

			if (_verbose >= 2)
			{
				string shown = wire == null ? "" : withhold_body ? " (body withheld: it may carry a credential)" : " " + wire;
				_log(2, "HTTP", method + " " + url + shown);
			}
			OAHttpResult res = _http.Send(method, url, bytes, bytes != null ? "application/json" : null);
			if (res.Failed)
			{
				res.ErrorMessage = _mask(res.ErrorMessage);
				_log(1, "HTTP", method + " " + ep + " failed (" + res.ErrorType + "): " + res.ErrorMessage);
			}
			else if (_verbose >= 2)
			{
				_log(2, "HTTP", "HTTP " + res.Status.ToString(CultureInfo.InvariantCulture) + " from " + ep + ", "
					+ (res.Text ?? "").Length.ToString(CultureInfo.InvariantCulture) + " chars in "
					+ res.ElapsedMs.ToString(CultureInfo.InvariantCulture) + " ms");
			}
			else if (res.Status != 200)
			{
				_log(1, "HTTP", method + " " + ep + " answered HTTP " + res.Status.ToString(CultureInfo.InvariantCulture));
			}
			OAJson result = mode == OAMode.Legacy ? OAResponses.Legacy(res, text_ok) : OAResponses.Base(res, text_ok);
			return _remember(result);
		}

		private OAJson _remember(OAJson result)
		{
			lock (_last_lock)
			{
				_last_response = result;
				_last_status = result.HttpStatus;
				_last_raw = result.RawBody ?? "";
			}
			return result;
		}

		// ------------------------------------------------------------------
		// Logging
		// ------------------------------------------------------------------

		/// <summary>Writes "OpenAlgo [CATEGORY] message" when verbose >= level (level 0 always), with the API key masked.</summary>
		private void _log(int level, string category, string message)
		{
			if (_verbose < level)
				return;
			OALog.Emit(_log_sink, _owner, OALog.Format(category, _mask(message)));
		}

		/// <summary>Replaces the API key (as text, URL-encoded and JSON-escaped) with "***".</summary>
		private string _mask(string text)
		{
			if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(_api_key))
				return text;
			string t = text.Replace(_api_key, "***");
			string plus = OAQuery.QuotePlus(_api_key);
			if (plus != _api_key && plus.Length > 0)
				t = t.Replace(plus, "***");
			string escaped = Uri.EscapeDataString(_api_key);
			if (escaped != _api_key && escaped.Length > 0)
				t = t.Replace(escaped, "***");
			StringBuilder q = new StringBuilder();
			OAJson.AppendQuoted(q, _api_key);
			string json = q.ToString(1, q.Length - 2);
			if (json != _api_key && json.Length > 0)
				t = t.Replace(json, "***");
			return t;
		}
	}

	/// <summary>The WebSocket URL rules of Python openalgo 2.4.1 (_feed_url.derive_ws_url).</summary>
	internal static class OAFeedUrl
	{
		internal const int DefaultWsPort = 8765;
		internal const string TlsPath = "/ws";

		/// <summary>
		/// http://host or a host without a scheme gives ws://host:port (8765 unless ws_port was
		/// passed); https://host gives wss://host/ws unless ws_port was passed. Only the host
		/// name of host is used; its port and path belong to the REST API.
		/// </summary>
		internal static string Derive(string host, int? wsPort, out string wsHost)
		{
			string portText = (wsPort.HasValue ? wsPort.Value : DefaultWsPort).ToString(CultureInfo.InvariantCulture);
			host = host ?? "";
			string scheme;
			string netloc;
			if (!SplitUrl(host.IndexOf("://", StringComparison.Ordinal) >= 0 ? host : "//" + host, out scheme, out netloc))
			{
				wsHost = host;
				return "ws://" + host + ":" + portText;
			}
			string hostname = HostName(netloc);
			int start = netloc.ToLowerInvariant().LastIndexOf(hostname, StringComparison.Ordinal);
			string ws = (start >= 0 && hostname.Length > 0) ? netloc.Substring(start, hostname.Length) : hostname;
			if (hostname.Length == 0)
				ws = "";
			if (ws.IndexOf(':') >= 0)
				ws = "[" + ws + "]";
			wsHost = ws;
			if (scheme == "https" && !wsPort.HasValue)
				return "wss://" + ws + TlsPath;
			return "ws://" + ws + ":" + portText;
		}

		// urllib.parse.urlsplit, the parts the feed needs. False where Python raises ValueError.
		private static bool SplitUrl(string url, out string scheme, out string netloc)
		{
			scheme = "";
			netloc = "";
			// urlsplit strips leading C0 control characters and spaces and removes tab, CR, LF
			int lead = 0;
			while (lead < url.Length && url[lead] <= ' ')
				lead++;
			url = url.Substring(lead).Replace("\t", "").Replace("\r", "").Replace("\n", "");
			int colon = url.IndexOf(':');
			if (colon > 0 && url[0] < 0x80 && char.IsLetter(url[0]))
			{
				bool valid = true;
				for (int i = 0; i < colon; i++)
				{
					char c = url[i];
					bool ok = (c < 0x80 && char.IsLetterOrDigit(c)) || c == '+' || c == '-' || c == '.';
					if (!ok)
					{
						valid = false;
						break;
					}
				}
				if (valid)
				{
					scheme = url.Substring(0, colon).ToLowerInvariant();
					url = url.Substring(colon + 1);
				}
			}
			if (url.StartsWith("//", StringComparison.Ordinal))
			{
				int end = url.Length;
				foreach (char d in "/?#")
				{
					int k = url.IndexOf(d, 2);
					if (k >= 0 && k < end)
						end = k;
				}
				netloc = url.Substring(2, end - 2);
				bool open = netloc.IndexOf('[') >= 0;
				bool close = netloc.IndexOf(']') >= 0;
				if (open != close)
					return false;
				if (open)
				{
					int a = netloc.IndexOf('[');
					int b = netloc.IndexOf(']', a + 1);
					string bracketed = b > a ? netloc.Substring(a + 1, b - a - 1) : netloc.Substring(a + 1);
					if (!ValidBracketedHost(bracketed))
						return false;
				}
			}
			return true;
		}

		private static bool ValidBracketedHost(string h)
		{
			if (h.StartsWith("v", StringComparison.OrdinalIgnoreCase))
			{
				// IPvFuture: v<hex>.<chars>
				int dot = h.IndexOf('.');
				return dot > 1;
			}
			string addr = h;
			int zone = addr.IndexOf('%');
			if (zone >= 0)
				addr = addr.Substring(0, zone);
			System.Net.IPAddress ip;
			return System.Net.IPAddress.TryParse(addr, out ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6;
		}

		// SplitResult.hostname: user info dropped, brackets removed, lower-cased, zone kept.
		private static string HostName(string netloc)
		{
			int at = netloc.LastIndexOf('@');
			string hostinfo = at >= 0 ? netloc.Substring(at + 1) : netloc;
			string hostname;
			int open = hostinfo.IndexOf('[');
			if (open >= 0)
			{
				string bracketed = hostinfo.Substring(open + 1);
				int close = bracketed.IndexOf(']');
				hostname = close >= 0 ? bracketed.Substring(0, close) : bracketed;
			}
			else
			{
				int c = hostinfo.IndexOf(':');
				hostname = c >= 0 ? hostinfo.Substring(0, c) : hostinfo;
			}
			if (hostname.Length == 0)
				return "";
			int pct = hostname.IndexOf('%');
			if (pct >= 0)
				return hostname.Substring(0, pct).ToLowerInvariant() + hostname.Substring(pct);
			return hostname.ToLowerInvariant();
		}
	}
}
