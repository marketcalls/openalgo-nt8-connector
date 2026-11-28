// OpenAlgo NinjaScript SDK for NinjaTrader 8
// StrategyApi.cs: the API-key surface of the OpenAlgo /strategy module
// (multi-leg options strategies with end-to-end risk management, plus the
// signal-driven mode), the twin of Python openalgo 2.4.1 strategy_api.py
// (StrategyAPI). Same method names, same parameter names, the same JSON body
// on the wire.
//
// Copyright (c) 2026 OpenAlgo. MIT licensed, see LICENSE.
//
// Lifecycle plus reads only. Building a strategy stays in the browser wizard
// at /strategy: nothing here can create a strategy, edit its configuration,
// enable live trading, rotate a webhook token or delete anything.
//
// Five rules worth knowing before calling anything in this module:
// 1. mode on strategystart is required and is never defaulted, here or on the
//    server. It is a parameter without a default, so leaving it out does not
//    compile.
// 2. Live is opt-in per strategy. A strategy is created sandbox-only and
//    mode "live" is refused with a 409 until the operator enables live
//    trading on the strategy page.
// 3. A strategy that is not yours answers 404, identical to one that does not
//    exist, so the id space cannot be probed.
// 4. An accepted stop is not proof of flatness. Read stop_pending and the
//    per-leg outcomes; a 200 with stop_pending true means the exits were
//    accepted and are still working.
// 5. No endpoint returns a webhook token. Only its SHA-256 digest is stored,
//    and the plaintext is shown once in the browser at creation and rotation.
//
// Every route is a POST under /api/v1/strategy/ with the identifiers in the
// JSON body. Responses follow Python BaseAPI._post: a non-200 JSON answer is
// returned as the server sent it (stop_pending, the per-leg exits, a message
// object keyed by field name) with "status" defaulting to "error" and the
// HTTP status attached as "code".
//
// NOTE: Python 2.4.1 defines RUN_MODES, STRATEGY_STATUSES and
// EVENT_SEVERITIES but checks none of them on the client: an out-of-
// vocabulary value reaches the server and is refused there with a 400. That
// is mirrored: the vocabularies are offered as read-only lists, and nothing is
// refused locally.
// NOTE: Python passes **kwargs "for future API extensions" into every body.
// The server schemas (strategy_schema.py) declare only the fields offered
// here and answer any other field with HTTP 400, so no extra parameters are
// offered; the raw post() client method covers future fields.
// NOTE: ids are long (Python int(strategy_id), int(leg_id)); limit is int.
// Python None for run_id, limit, status, q, kind and severity is null here and
// leaves the field out of the body, as Python's _strategy_request does.
#region Using declarations
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
#endregion

namespace NinjaTrader.NinjaScript.AddOns.OpenAlgo
{
	public partial class api
	{
		/// <summary>
		/// Run modes of strategystart: "live" and "sandbox". Exact and case-sensitive on the
		/// server: "LIVE" is not "live", and a near miss is refused rather than read as sandbox.
		/// (Python strategy_api.RUN_MODES.)
		/// </summary>
		public static readonly ReadOnlyCollection<string> RUN_MODES =
			new ReadOnlyCollection<string>(new[] { "live", "sandbox" });

		/// <summary>
		/// Strategy statuses accepted by the status filter of strategylist: "stopped",
		/// "running", "paused", "errored". (Python strategy_api.STRATEGY_STATUSES.)
		/// </summary>
		public static readonly ReadOnlyCollection<string> STRATEGY_STATUSES =
			new ReadOnlyCollection<string>(new[] { "stopped", "running", "paused", "errored" });

		/// <summary>
		/// Event severities accepted by strategyevents: "info", "warn", "critical".
		/// (Python strategy_api.EVENT_SEVERITIES.)
		/// </summary>
		public static readonly ReadOnlyCollection<string> EVENT_SEVERITIES =
			new ReadOnlyCollection<string>(new[] { "info", "warn", "critical" });

		/// <summary>Python StrategyAPI._strategy_request: POST payload to strategy/&lt;endpoint&gt;.</summary>
		private OAJson _strategy_request(string endpoint, OAJson payload)
		{
			return _post("strategy/" + endpoint, payload);
		}

		/// <summary>
		/// Lists the strategies this API key owns, newest first. POST /api/v1/strategy/list.
		/// The list omits legs; call strategystatus for one strategy's legs. For a stopped
		/// strategy, last_finalized_run.pnl_realized is the durable final P&amp;L.
		/// Response: {"status": "success", "data": [{"id": 7, "name": "NIFTY Short Straddle",
		/// "strategy_kind": "batch", "direction": "both", "underlying": "NIFTY", "product": "NRML",
		/// "overall_sl_mtm": -5000.0, "overall_target_mtm": 8000.0, "live_enabled": false,
		/// "status": "running", "current_run_id": 42, "last_finalized_run": {"id": 41,
		/// "pnl_realized": 1250.0, "stopped_at": "2026-08-29T09:40:11.482913+00:00"}}]}.
		/// </summary>
		/// <param name="status">Filter by status: "stopped", "running", "paused" or "errored" (see STRATEGY_STATUSES). An out-of-vocabulary value is a 400, not an empty list. Null sends no filter.</param>
		/// <param name="q">Case-insensitive substring of the strategy name, at most 100 characters. Null sends no filter.</param>
		public OAJson strategylist(string status = null, string q = null)
		{
			OAJson payload = _payload()
				.SetOpt("status", status)
				.SetOpt("q", q);
			return _strategy_request("list", payload);
		}

		/// <summary>
		/// One strategy's full configuration including legs, and its current run.
		/// POST /api/v1/strategy/status. "run" is null whenever the strategy has no current
		/// run, the normal state of a stopped strategy. A populated run.stop_requested_reason
		/// means a stop is durable but not yet confirmed flat. Prefer "run" over the strategy's
		/// own status to know whether anything is open.
		/// Response: {"status": "success", "data": {"id": 7, "name": "NIFTY Short Straddle",
		/// "status": "running", "current_run_id": 42, "legs": [{"id": 1, "segment": "options",
		/// "position": "S", "lots": 1, "option_type": "CE", "expiry": "weekly"}]}, "run": {"id": 42,
		/// "mode": "sandbox", "broker": "sandbox", "started_at": "2026-08-30T03:50:11.402118+00:00",
		/// "stopped_at": null, "pnl_realized": 0.0, "resolved_expiries": {"1": "04-SEP-26"}}}.
		/// </summary>
		/// <param name="strategy_id">Strategy id, a positive integer.</param>
		public OAJson strategystatus(long strategy_id)
		{
			OAJson payload = _payload()
				.Set("strategy_id", strategy_id);
			return _strategy_request("status", payload);
		}

		/// <summary>
		/// Starts a run of a batch strategy: every leg's entry order is placed.
		/// POST /api/v1/strategy/start. Partial success is a 200: check legs[].ok rather than
		/// assuming every leg reached the market. ok true with acknowledged false is a real
		/// order whose id could not be written back (it reconciles itself). A run whose
		/// entries were all rejected is closed and answers 400; a second start while running
		/// answers 409. A signal strategy has no start: its first signal opens the run.
		/// Response: {"status": "success", "run_id": 42, "mode": "sandbox", "legs": [{"leg_id": 1,
		/// "ok": true, "acknowledged": true, "symbol": "NIFTY04SEP2624500CE",
		/// "broker_order_id": "26083004118201", "error": null}]}.
		/// </summary>
		/// <param name="strategy_id">Strategy id, a positive integer.</param>
		/// <param name="mode">"live" or "sandbox" (see RUN_MODES). Required, exact and case-sensitive, sent exactly as given: there is no default anywhere, because the default a hurried reader would reach for is the one that places real orders.</param>
		public OAJson strategystart(long strategy_id, string mode)
		{
			OAJson payload = _payload()
				.Set("strategy_id", strategy_id)
				// passed through exactly as given: not lower-cased or otherwise normalised, so
				// the server's strictness stands and a typo is refused, not read as sandbox
				.Set("mode", mode);
			return _strategy_request("start", payload);
		}

		/// <summary>
		/// Stops the strategy's current run: exits every owned position at market. The run is
		/// resolved from the strategy; a caller never supplies a run id.
		/// POST /api/v1/strategy/stop. An accepted stop is not necessarily flat: stop_pending
		/// true means the exits were accepted and the run stays open and managed until fills
		/// prove every position flat. Never infer flatness from the HTTP status. A 409 answers
		/// when nothing is running, and can also carry stop_pending true: retry the stop then.
		/// Response: {"status": "success", "run_id": 42, "stop_pending": true, "exits": [{"leg_id": 1,
		/// "ok": true, "position_ref": "969bc536b1c14d15992f730c2c136d7a", "exit_owner": "live",
		/// "error": null}]}.
		/// </summary>
		/// <param name="strategy_id">Strategy id, a positive integer.</param>
		public OAJson strategystop(long strategy_id)
		{
			OAJson payload = _payload()
				.Set("strategy_id", strategy_id);
			return _strategy_request("stop", payload);
		}

		/// <summary>
		/// Closes every leg of the current run, recording an operator's intent: the same stop
		/// mechanics as strategystop, but a close_all_manual event is written before the stop
		/// persists. That event proves an operator asked for a flatten, not that the account
		/// became flat (run_stopped is that evidence). POST /api/v1/strategy/close_all.
		/// Response: {"status": "success", "run_id": 42, "stop_pending": true, "exits": [{"leg_id": 1,
		/// "ok": true, "position_ref": "969bc536b1c14d15992f730c2c136d7a", "exit_owner": "live",
		/// "error": null}]}.
		/// </summary>
		/// <param name="strategy_id">Strategy id, a positive integer.</param>
		public OAJson strategycloseall(long strategy_id)
		{
			OAJson payload = _payload()
				.Set("strategy_id", strategy_id);
			return _strategy_request("close_all", payload);
		}

		/// <summary>
		/// Exits one leg of the current run at market; the run continues with the other legs.
		/// POST /api/v1/strategy/close_leg. run_stopped reports only what this call could prove:
		/// even the last accepted exit normally returns false and the fill finalises the run
		/// later. A refused exit is a failure, not a close: read the per-leg ok. A leg_id that
		/// names no open leg is a 409, not a 404.
		/// Response: {"status": "success", "run_id": 42, "leg_id": 2, "run_stopped": false,
		/// "exits": [{"leg_id": 2, "ok": true, "position_ref": "80bb5fc9333f4922a582229f06a0fe45",
		/// "exit_owner": "live", "error": null}]}.
		/// </summary>
		/// <param name="strategy_id">Strategy id, a positive integer.</param>
		/// <param name="leg_id">The leg's id within the strategy (legs[].id of strategystatus). Not an order id and not a run id.</param>
		public OAJson strategycloseleg(long strategy_id, long leg_id)
		{
			OAJson payload = _payload()
				.Set("strategy_id", strategy_id)
				.Set("leg_id", leg_id);
			return _strategy_request("close_leg", payload);
		}

		/// <summary>
		/// Every activation of a strategy, newest first. POST /api/v1/strategy/runs.
		/// The top row is the current run only while stopped_at is null. pnl_peak and
		/// pnl_trough are authoritative only once the run has stopped. Market exits fill at the
		/// available bid or ask, so pnl_realized can differ from the threshold that caused a stop.
		/// Response: {"status": "success", "data": [{"id": 42, "strategy_id": 7, "mode": "sandbox",
		/// "broker": "sandbox", "started_at": "2026-08-30T03:50:11.402118+00:00",
		/// "stopped_at": "2026-08-30T09:40:02.771905+00:00", "stop_reason": "overall_target",
		/// "pnl_realized": 3140.5, "pnl_peak": 4880.0, "pnl_trough": -1220.25,
		/// "trigger_source": "manual", "resolved_expiries": {"1": "04-SEP-26"}}]}.
		/// </summary>
		/// <param name="strategy_id">Strategy id, a positive integer.</param>
		/// <param name="limit">How many runs to return, 1 to 500 (a value outside the range is a 400, not a clamp). Null leaves it out: the server default is 100.</param>
		public OAJson strategyruns(long strategy_id, int? limit = null)
		{
			OAJson payload = _payload()
				.Set("strategy_id", strategy_id)
				.SetOpt("limit", limit);
			return _strategy_request("runs", payload);
		}

		/// <summary>
		/// Every order the engine placed across a strategy's runs, OLDEST first (an entry always
		/// precedes its exit). POST /api/v1/strategy/orders. A row is written before the order
		/// is answered, so an order can appear with status "pending" and a null broker_order_id.
		/// A positive filled_qty proves exposure in every status, cancelled and rejected
		/// included. There is no limit: narrow with run_id.
		/// Response: {"status": "success", "data": [{"id": 318, "run_id": 42, "leg_id": 1,
		/// "kind": "entry", "broker_order_id": "26083004118201", "symbol": "NIFTY04SEP2624500CE",
		/// "exchange": "NFO", "action": "SELL", "qty": 65, "product": "NRML", "pricetype": "MARKET",
		/// "price": 0.0, "status": "complete", "avg_fill_price": 142.35, "filled_qty": 65,
		/// "reject_reason": null}]}.
		/// </summary>
		/// <param name="strategy_id">Strategy id, a positive integer.</param>
		/// <param name="run_id">Narrow the result to one run (a run of another strategy matches nothing). Null returns every run.</param>
		public OAJson strategyorders(long strategy_id, long? run_id = null)
		{
			OAJson payload = _payload()
				.Set("strategy_id", strategy_id)
				.SetOpt("run_id", run_id);
			return _strategy_request("orders", payload);
		}

		/// <summary>
		/// The risk-event audit trail of a strategy, newest first. POST /api/v1/strategy/events.
		/// The trail is append-only. payload is free-form JSON and null on most events. Kinds an
		/// operator should not ignore: run_stop_requested (info, the stop is durable, not proof
		/// of flatness), run_stop_failed (critical, exits refused and positions still held),
		/// order_ack_unrecorded (critical, it reconciles itself), leg_expiry_fallback (warn) and
		/// flip_outgoing_exit_rejected (critical).
		/// Response: {"status": "success", "data": [{"id": 2041, "run_id": 42, "strategy_id": 7,
		/// "ts": "2026-08-30T06:21:40.104112+00:00", "kind": "run_stop_failed", "severity": "critical",
		/// "leg_id": null, "message": "Stop requested but an owned position remains managed",
		/// "payload": null}]}.
		/// </summary>
		/// <param name="strategy_id">Strategy id, a positive integer.</param>
		/// <param name="run_id">Narrow the result to one run; configuration events carry run_id null, so this filter excludes them. Null sends no filter.</param>
		/// <param name="kind">Filter by event kind; it must be a member of the server's event-kind vocabulary, anything else is a 400. Null sends no filter.</param>
		/// <param name="severity">"info", "warn" or "critical" (see EVENT_SEVERITIES). Null sends no filter.</param>
		/// <param name="limit">How many events to return, 1 to 1000 (a value outside the range is a 400, not a clamp). Null leaves it out: the server default is 500.</param>
		public OAJson strategyevents(long strategy_id, long? run_id = null, string kind = null,
			string severity = null, int? limit = null)
		{
			OAJson payload = _payload()
				.Set("strategy_id", strategy_id)
				.SetOpt("run_id", run_id)
				.SetOpt("kind", kind)
				.SetOpt("severity", severity)
				.SetOpt("limit", limit);
			return _strategy_request("events", payload);
		}
	}
}
