// OpenAlgo NinjaScript SDK for NinjaTrader 8
// OAStrategy.cs: sends signals to an OpenAlgo strategy through its public
// webhook, the twin of the Python openalgo 2.4.1 Strategy class
// (strategy.py). Named OAStrategy because Strategy is NinjaTrader's own
// strategy base class.
//
// Copyright (c) 2026 OpenAlgo. MIT licensed, see LICENSE.
//
// It posts to POST <host>/strategy/webhook/<token>, which is not under
// /api/v1 and takes no API key: the oaws_ token in the URL is the whole of
// the credential, so treat it the way you would treat a password. The token
// is shown once in the browser when the strategy is created or its token is
// rotated; no endpoint returns it. This class never prints it: log lines show
// "***" in its place.
//
// Two vocabularies, and each strategy kind refuses the other's:
// - batch: start(mode) and stop(). A multi-leg spread entered and exited as
//   a unit.
// - signal: long_entry, long_exit, short_entry and short_exit. One alert
//   moves one leg. There is no start and no mode: the first signal after the
//   platform session boundary opens the run, and the mode comes from the
//   strategy's own live opt-in.
//
// Every documented outcome is returned rather than raised, rejections
// included, because the "result" label is the contract: ok (200),
// rejected_token (404), rejected_locked (403), rejected_ip (403),
// rejected_payload (400), rejected_invalid_action (400),
// rejected_live_disabled (403), rejected_dedupe (200, a success),
// rejected_cooling_off (409), rejected_engine_error (500), rate_limited (429).
// A non-200 JSON answer comes back as the server sent it, with "status"
// defaulting to "error" and "code" attached. Only a transport failure or a
// body that is not JSON produces a locally built error (Python Strategy.send).
//
// NOTE: Python raises (instead of returning) in three cases that return an
// error object here, as every SDK request does: a payload that cannot be sent
// as JSON (NaN, infinities: error_type unknown_error, the Python message), a
// request after close() (unknown_error, "Cannot send a request, as the client
// has been closed.") and the removed strategyorder() (error_type
// not_implemented, the Python message). strategyorder() is also marked
// obsolete as an error, so a call to it does not compile.
// NOTE: a transport error message is returned with the token masked as
// "***"; Python returns the httpx text unchanged.
// NOTE: the constructor throws ArgumentException (Python ValueError) when no
// token is given, with Python's message. As in Python, webhook_token wins
// over webhook_id whenever it is not null, even when it is "".
// NOTE: owner, allow_historical, allow_playback, verbose and log are
// NinjaTrader additions after Python's parameters: the same safety guard and
// logging as the api client. Python's Strategy class does not log.
#region Using declarations
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Threading.Tasks;
#endregion

namespace NinjaTrader.NinjaScript.AddOns.OpenAlgo
{
	/// <summary>
	/// Sends signals to an OpenAlgo strategy through its public webhook (the twin of the
	/// Python SDK's <c>Strategy</c> class). The oaws_ token is the whole credential and is
	/// never printed. Calls block the calling thread; use <see cref="enqueue"/> or
	/// <see cref="run_async"/> to keep them off a NinjaScript event thread.
	/// Example: <c>var hook = new OAStrategy("http://127.0.0.1:5000", webhook_token: "oaws_...", owner: this);</c>
	/// then <c>hook.long_entry(leg_id: 1)</c> or <c>hook.start("sandbox")</c>.
	/// </summary>
	public sealed class OAStrategy : IDisposable
	{
		/// <summary>Actions a batch strategy accepts: "start", "stop". (Python strategy.BATCH_ACTIONS.)</summary>
		public static readonly ReadOnlyCollection<string> BATCH_ACTIONS =
			new ReadOnlyCollection<string>(new[] { "start", "stop" });

		/// <summary>Actions a signal strategy accepts: "long_entry", "long_exit", "short_entry", "short_exit". (Python strategy.SIGNAL_ACTIONS.)</summary>
		public static readonly ReadOnlyCollection<string> SIGNAL_ACTIONS =
			new ReadOnlyCollection<string>(new[] { "long_entry", "long_exit", "short_entry", "short_exit" });

		/// <summary>Run modes of a batch start: "live", "sandbox". (Python strategy.RUN_MODES.)</summary>
		public static readonly ReadOnlyCollection<string> RUN_MODES =
			new ReadOnlyCollection<string>(new[] { "live", "sandbox" });

		// Python's exact texts (the hyphen in "oaws_...' - the" is a plain hyphen)
		private const string MsgTokenRequired =
			"A webhook token is required. Pass webhook_token='oaws_...' - the "
			+ "value shown once in the browser when the strategy was created or "
			+ "its token rotated.";

		private const string MsgOrderRemoved =
			"Strategy.strategyorder() was removed: the webhook it posted to no longer "
			+ "exists. Use start(mode)/stop() for a batch strategy, or long_entry()/"
			+ "long_exit()/short_entry()/short_exit() for a signal strategy.";

		private readonly string _host_url;
		private readonly string _webhook_id;
		private readonly string _webhook_url;
		private readonly double _timeout;
		private readonly object _owner;
		private readonly bool _allow_historical;
		private readonly bool _allow_playback;
		private readonly int _verbose;
		private volatile Action<string> _log_sink;

		private readonly OAHttp _http;
		private readonly OAWorkQueue _queue;
		private readonly object _last_lock = new object();
		private OAJson _last_response;
		private int _last_status;
		private string _last_raw = "";
		private volatile bool _closed;

		/// <summary>
		/// Creates the webhook sender. The first four parameters are Python's
		/// <c>Strategy(host_url, webhook_id=None, *, webhook_token=None, timeout=30.0)</c>.
		/// Throws ArgumentException (Python ValueError) when no token is given under either name.
		/// </summary>
		/// <param name="host_url">OpenAlgo server URL, e.g. "http://127.0.0.1:5000" (trailing slashes are removed).</param>
		/// <param name="webhook_id">The strategy's webhook token, the oaws_ value shown once in the browser. Named webhook_id for compatibility with earlier releases.</param>
		/// <param name="webhook_token">The same value under its accurate name. Wins over webhook_id whenever it is not null.</param>
		/// <param name="timeout">Request timeout in seconds (0 waits without limit).</param>
		/// <param name="owner">The calling NinjaScript (pass <c>this</c>): enables the safety guard and routes logs to its Output tab.</param>
		/// <param name="allow_historical">Lift the guard that refuses requests while the owner processes historical data (backtests included).</param>
		/// <param name="allow_playback">Lift the guard that refuses requests while the Playback connection (Market Replay) is in use.</param>
		/// <param name="verbose">0 silent, 1 basic (refusals, failures), 2 full debug (every request). The token is never printed.</param>
		/// <param name="log">Log sink; when set, every log line goes here instead of the Output window.</param>
		public OAStrategy(string host_url, string webhook_id = null, string webhook_token = null, double timeout = 30.0,
			object owner = null, bool allow_historical = false, bool allow_playback = false, int verbose = 0,
			Action<string> log = null)
		{
			string token = webhook_token != null ? webhook_token : webhook_id;
			if (string.IsNullOrEmpty(token))
				throw new ArgumentException(MsgTokenRequired);
			if (host_url == null)
				throw new ArgumentNullException("host_url", "host_url is required, e.g. \"http://127.0.0.1:5000\".");
			_host_url = host_url.TrimEnd('/');
			_webhook_id = token;
			_webhook_url = _host_url + "/strategy/webhook/" + token;
			_timeout = timeout;
			_owner = owner;
			_allow_historical = allow_historical;
			_allow_playback = allow_playback;
			_verbose = verbose < 0 ? 0 : verbose;
			_log_sink = log;
			_http = new OAHttp(timeout);
			_queue = new OAWorkQueue("OpenAlgo webhook queue", line => _log(0, "QUEUE", line));
			_log(1, "SDK", "OpenAlgo NinjaScript SDK " + OpenAlgoSdk.Version + ", strategy webhook at " + _host_url + "/strategy/webhook/***");
		}

		// ------------------------------------------------------------------
		// Attributes
		// ------------------------------------------------------------------

		/// <summary>The OpenAlgo server URL with trailing slashes removed.</summary>
		public string host_url { get { return _host_url; } }

		/// <summary>
		/// "&lt;host&gt;/strategy/webhook/&lt;token&gt;". The URL embeds the token, so it is a
		/// credential in its own right: do not log it or paste it anywhere it will be recorded.
		/// </summary>
		public string webhook_url { get { return _webhook_url; } }

		/// <summary>Request timeout in seconds.</summary>
		public double timeout { get { return _timeout; } }

		/// <summary>The owner passed to the constructor (the calling NinjaScript), or null.</summary>
		public object owner { get { return _owner; } }

		/// <summary>True when the guard for historical processing was lifted.</summary>
		public bool allow_historical { get { return _allow_historical; } }

		/// <summary>True when the guard for the Playback connection was lifted.</summary>
		public bool allow_playback { get { return _allow_playback; } }

		/// <summary>Logging level: 0 silent, 1 basic, 2 full debug.</summary>
		public int verbose { get { return _verbose; } }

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

		/// <summary>Calls queued with enqueue or run_async that have not finished yet.</summary>
		public int queue_count { get { return _queue.Pending; } }

		/// <summary>The response of the last completed request of this object (on any thread), or null.</summary>
		public OAJson response()
		{
			lock (_last_lock)
				return _last_response;
		}

		/// <summary>HTTP status of the last completed request: the code, -1 when no answer arrived, 0 before the first request or when nothing was sent.</summary>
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

		/// <summary>Python __repr__: the host and "&lt;redacted&gt;" in place of the token.</summary>
		public override string ToString()
		{
			return "OAStrategy(host_url=" + PyRepr(_host_url) + ", webhook_token=<redacted>)";
		}

		// ------------------------------------------------------------------
		// Sending
		// ------------------------------------------------------------------

		/// <summary>
		/// Posts a raw payload to the webhook and returns the parsed response. Every documented
		/// outcome is returned rather than raised, including the rejections: a 409
		/// rejected_cooling_off and a 200 rejected_dedupe both need reading. The response
		/// carries status, result, message and, where they apply, strategy_id, run_id,
		/// stop_pending and exits, with "code" attached when the HTTP status was not 200.
		/// POST &lt;host&gt;/strategy/webhook/&lt;token&gt;.
		/// Example: <c>send(new { action = "start", mode = "sandbox" })</c>.
		/// Response: {"status": "success", "result": "ok", "message": "Strategy start accepted", "strategy_id": 7, "run_id": 42}.
		/// </summary>
		/// <param name="payload">The JSON body: OAJson, dictionary, anonymous type or POCO. Null sends a request without a body, as Python json=None does.</param>
		public OAJson send(object payload)
		{
			OAJson body = null;
			if (payload != null)
			{
				try
				{
					body = OAJson.From(payload);
				}
				catch (OAJsonException e)
				{
					return _remember(OAResponses.Error("An unexpected error occurred: " + e.Message, "unknown_error"));
				}
			}
			return _send(body);
		}

		/// <summary>
		/// Starts a batch strategy: enters every leg. Sends {"action": "start", "mode": mode}.
		/// Live is opt-in per strategy: "live" on a strategy without live trading enabled answers
		/// 403 rejected_live_disabled. Two identical starts within 60 seconds are one signal
		/// (rejected_dedupe, reported as a success); a strategy stopped within the last 30
		/// seconds refuses a start with 409 rejected_cooling_off. start against a signal strategy
		/// is rejected_invalid_action.
		/// Response: {"status": "success", "result": "ok", "message": "Strategy start accepted", "strategy_id": 7, "run_id": 42}.
		/// </summary>
		/// <param name="mode">"live" or "sandbox" (see RUN_MODES). Required: there is no default, because the default a hurried reader would reach for is the one that places real orders.</param>
		public OAJson start(string mode)
		{
			OAJson payload = OAJson.NewObject()
				.Set("action", "start")
				.Set("mode", mode);
			return _send(payload);
		}

		/// <summary>
		/// Stops a batch strategy: exits every owned position at market. Sends {"action": "stop"}.
		/// "Strategy stop accepted" means the durable request reached the engine, not that the
		/// account is flat: stop_pending true keeps the run current and managed until exit fills
		/// confirm every position flat. A stop is never blocked by the cooling-off window.
		/// Response: {"status": "success", "result": "ok", "message": "Strategy stop accepted", "strategy_id": 7,
		/// "run_id": 42, "stop_pending": true, "exits": [{"leg_id": 1, "ok": true,
		/// "position_ref": "969bc536b1c14d15992f730c2c136d7a", "exit_owner": "live", "error": null}]}.
		/// </summary>
		public OAJson stop()
		{
			OAJson payload = OAJson.NewObject()
				.Set("action", "stop");
			return _send(payload);
		}

		/// <summary>
		/// Sends a signal-strategy action, naming the leg by id or by symbol. Sends
		/// {"action": action} plus leg_id, symbol and exchange when they are not null.
		/// A signal that does nothing is a success with a note, not a failure ("Signal accepted
		/// (already_long)"; the notes are already_long, already_short, no_matching_position,
		/// outside_entry_window and outside_trading_window): do not retry it. A signal blocked by
		/// the strategy's direction, or naming a leg that does not exist, answers 400
		/// rejected_invalid_action. An opposite entry squares the existing side first, then
		/// opens. A leg on a derivatives exchange must name an exact listed contract.
		/// Response: {"status": "success", "result": "ok", "message": "Signal accepted", "strategy_id": 7, "run_id": 42}.
		/// </summary>
		/// <param name="action">"long_entry", "long_exit", "short_entry" or "short_exit" (see SIGNAL_ACTIONS).</param>
		/// <param name="leg_id">Which leg the signal targets; wins over symbol and exchange when both are given.</param>
		/// <param name="symbol">Leg symbol, used when leg_id is absent.</param>
		/// <param name="exchange">Exchange of symbol.</param>
		public OAJson signal(string action, long? leg_id = null, string symbol = null, string exchange = null)
		{
			OAJson payload = OAJson.NewObject()
				.Set("action", action)
				.SetOpt("leg_id", leg_id)
				.SetOpt("symbol", symbol)
				.SetOpt("exchange", exchange);
			return _send(payload);
		}

		/// <summary>Opens or reverses into a long on one leg (signal "long_entry"). See <see cref="signal"/>.</summary>
		/// <param name="leg_id">Which leg the signal targets; wins over symbol and exchange.</param>
		/// <param name="symbol">Leg symbol, used when leg_id is absent.</param>
		/// <param name="exchange">Exchange of symbol.</param>
		public OAJson long_entry(long? leg_id = null, string symbol = null, string exchange = null)
		{
			return signal("long_entry", leg_id, symbol, exchange);
		}

		/// <summary>Closes a long on one leg (signal "long_exit"). See <see cref="signal"/>.</summary>
		/// <param name="leg_id">Which leg the signal targets; wins over symbol and exchange.</param>
		/// <param name="symbol">Leg symbol, used when leg_id is absent.</param>
		/// <param name="exchange">Exchange of symbol.</param>
		public OAJson long_exit(long? leg_id = null, string symbol = null, string exchange = null)
		{
			return signal("long_exit", leg_id, symbol, exchange);
		}

		/// <summary>Opens or reverses into a short on one leg (signal "short_entry"). See <see cref="signal"/>.</summary>
		/// <param name="leg_id">Which leg the signal targets; wins over symbol and exchange.</param>
		/// <param name="symbol">Leg symbol, used when leg_id is absent.</param>
		/// <param name="exchange">Exchange of symbol.</param>
		public OAJson short_entry(long? leg_id = null, string symbol = null, string exchange = null)
		{
			return signal("short_entry", leg_id, symbol, exchange);
		}

		/// <summary>Closes a short on one leg (signal "short_exit"). See <see cref="signal"/>.</summary>
		/// <param name="leg_id">Which leg the signal targets; wins over symbol and exchange.</param>
		/// <param name="symbol">Leg symbol, used when leg_id is absent.</param>
		/// <param name="exchange">Exchange of symbol.</param>
		public OAJson short_exit(long? leg_id = null, string symbol = null, string exchange = null)
		{
			return signal("short_exit", leg_id, symbol, exchange);
		}

		/// <summary>
		/// Removed: the webhook it posted to no longer exists. A call does not compile. Use
		/// start(mode) and stop() for a batch strategy, or long_entry, long_exit, short_entry
		/// and short_exit for a signal strategy (BUY is long_entry on a flat leg and short_exit
		/// on a short one, so there is no mapping this method could make on its own). Invoked
		/// anyway (by reflection) it sends nothing and returns error_type "not_implemented"
		/// with Python's message.
		/// </summary>
		/// <param name="symbol">Unused.</param>
		/// <param name="action">Unused.</param>
		/// <param name="position_size">Unused.</param>
		[Obsolete(MsgOrderRemoved, true)]
		public OAJson strategyorder(string symbol, string action, double? position_size = null)
		{
			return _remember(OAResponses.Error(MsgOrderRemoved, "not_implemented"));
		}

		// ------------------------------------------------------------------
		// Ordered background queue
		// ------------------------------------------------------------------

		/// <summary>
		/// Queues a call. Calls run one at a time, in submission order, on one background
		/// thread of this object, so two signals queued in sequence reach OpenAlgo in that
		/// sequence. on_done (optional) receives the response ON THAT BACKGROUND THREAD; do not
		/// touch charts or NinjaScript series from it without a dispatcher. The safety guard is
		/// checked when the call is queued and again when it is sent.
		/// Example: <c>hook.enqueue(h =&gt; h.long_entry(leg_id: 1), r =&gt; Print(r.ToString()));</c>
		/// </summary>
		/// <param name="call">The call to run, e.g. <c>h =&gt; h.stop()</c>.</param>
		/// <param name="on_done">Receives the response, on the queue's thread.</param>
		public void enqueue(Func<OAStrategy, OAJson> call, Action<OAJson> on_done = null)
		{
			_submit(call, on_done, null);
		}

		/// <summary>
		/// Queues a call (see <see cref="enqueue"/>) and returns a task that completes with its
		/// response. The task never faults: errors come back as error responses. Never wait on
		/// it from inside a queued call or an on_done callback.
		/// </summary>
		/// <param name="call">The call to run, e.g. <c>h =&gt; h.start("sandbox")</c>.</param>
		public Task<OAJson> run_async(Func<OAStrategy, OAJson> call)
		{
			TaskCompletionSource<OAJson> tcs = new TaskCompletionSource<OAJson>(TaskCreationOptions.RunContinuationsAsynchronously);
			_submit(call, null, tcs);
			return tcs.Task;
		}

		private void _submit(Func<OAStrategy, OAJson> call, Action<OAJson> on_done, TaskCompletionSource<OAJson> tcs)
		{
			if (call == null)
				throw new ArgumentNullException("call");
			OAJson preset = null;
			string reason = OAGuard.Reason(_owner, _allow_historical, _allow_playback);
			if (reason != null)
				preset = _blocked(reason);
			OAStrategy self = this;
			_queue.Submit(() => call(self), preset, on_done, tcs);
		}

		// ------------------------------------------------------------------
		// Closing
		// ------------------------------------------------------------------

		/// <summary>
		/// Python close(): releases the HTTP client and its pooled connections. It does not
		/// wait. Later requests, queued ones that have not started included, return error_type
		/// unknown_error ("Cannot send a request, as the client has been closed.") and are never
		/// sent. A request already on the wire is not aborted: it returns the server's real
		/// answer (or its timeout error), and the HTTP client is released when it ends.
		/// </summary>
		public void close()
		{
			if (_closed)
				return;
			_closed = true;
			_http.Dispose();
			_log(1, "SDK", "webhook client closed");
		}

		/// <summary>Same as <see cref="close"/> (Python's context manager exit).</summary>
		public void Dispose()
		{
			close();
		}

		// ------------------------------------------------------------------
		// Internals
		// ------------------------------------------------------------------

		private OAJson _send(OAJson body)
		{
			string reason = OAGuard.Reason(_owner, _allow_historical, _allow_playback);
			if (reason != null)
				return _remember(_blocked(reason));
			if (_closed)
				return _remember(OAResponses.Error(OAHttp.MsgClosed, "unknown_error"));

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
				_log(2, "HTTP", "POST " + _webhook_url + (wire != null ? " " + wire : ""));
			OAHttpResult res = _http.Send("POST", _webhook_url, bytes, bytes != null ? "application/json" : null);
			if (res.Failed)
			{
				res.ErrorMessage = _mask(res.ErrorMessage);
				_log(1, "HTTP", "POST strategy webhook failed (" + res.ErrorType + "): " + res.ErrorMessage);
			}
			else if (_verbose >= 2)
			{
				_log(2, "HTTP", "HTTP " + res.Status.ToString(CultureInfo.InvariantCulture) + " from the strategy webhook, "
					+ (res.Text ?? "").Length.ToString(CultureInfo.InvariantCulture) + " chars in "
					+ res.ElapsedMs.ToString(CultureInfo.InvariantCulture) + " ms");
			}
			else if (res.Status != 200)
			{
				_log(1, "HTTP", "POST strategy webhook answered HTTP " + res.Status.ToString(CultureInfo.InvariantCulture));
			}
			return _remember(OAResponses.Webhook(res));
		}

		private OAJson _blocked(string reason)
		{
			string message = OAGuard.Message(reason, "OAStrategy");
			OAJson r = OAResponses.Error(message, reason);
			_log(1, "GUARD", reason + ": webhook request refused");
			return r;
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

		/// <summary>Writes "OpenAlgo [CATEGORY] message" when verbose >= level (level 0 always), with the token masked.</summary>
		private void _log(int level, string category, string message)
		{
			if (_verbose < level)
				return;
			OALog.Emit(_log_sink, _owner, OALog.Format(category, _mask(message)));
		}

		/// <summary>Replaces the webhook token (as text and URL-encoded) with "***".</summary>
		private string _mask(string text)
		{
			if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(_webhook_id))
				return text;
			string t = text.Replace(_webhook_id, "***");
			string escaped = Uri.EscapeDataString(_webhook_id);
			if (escaped != _webhook_id && escaped.Length > 0)
				t = t.Replace(escaped, "***");
			string plus = OAQuery.QuotePlus(_webhook_id);
			if (plus != _webhook_id && plus.Length > 0)
				t = t.Replace(plus, "***");
			return t;
		}

		// Python repr() of a str, for ToString.
		private static string PyRepr(string s)
		{
			if (s == null)
				return "None";
			char quote = (s.IndexOf('\'') >= 0 && s.IndexOf('"') < 0) ? '"' : '\'';
			StringBuilder sb = new StringBuilder(s.Length + 2);
			sb.Append(quote);
			foreach (char c in s)
			{
				if (c == quote || c == '\\')
					sb.Append('\\').Append(c);
				else if (c == '\n')
					sb.Append("\\n");
				else if (c == '\r')
					sb.Append("\\r");
				else if (c == '\t')
					sb.Append("\\t");
				else if (c < 0x20 || c == 0x7F)
					sb.Append("\\x").Append(((int)c).ToString("x2", CultureInfo.InvariantCulture));
				else
					sb.Append(c);
			}
			sb.Append(quote);
			return sb.ToString();
		}
	}
}
