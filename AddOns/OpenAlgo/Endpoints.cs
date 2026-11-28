// OpenAlgo NinjaScript SDK for NinjaTrader 8
// Endpoints.cs: the OpenAlgo REST endpoints the Python SDK 2.4.1 does not
// wrap, the same set the OpenAlgo MQL5 SDK 1.0.0 added: ticker, pnlsymbols,
// chart preferences, multioptiongreeks, Telegram bot management, the SIP
// backtester, portfolio analytics and sector rotation.
//
// Copyright (c) 2026 OpenAlgo. MIT licensed, see LICENSE.
//
// Method names join the path segments, as the Python SDK names its own
// routes (analyzer/toggle -> analyzertoggle): pnl/symbols -> pnlsymbols,
// telegram/config -> telegramconfig, sip/backtest -> sipbacktest,
// portfolio/benchmarks -> portfoliobenchmarks, sectorrotation/options ->
// sectorrotationoptions. Where one path serves a read (GET) and a write
// (POST), one method does both: chart(), telegramconfig() and
// telegrampreferences() read, and write when given their object argument.
//
// The bodies are the MQL5 SDK 1.0.0 payloads, checked against the server
// schemas in openalgo/restx_api (chart_api.py, pnl_symbols.py, ticker.py,
// multi_option_greeks.py, telegram_bot.py, sip.py, portfolio.py,
// sector_rotation.py). As in the MQL5 SDK, a string parameter that is null
// or "" is left out (the server default applies), a double? that is null is
// left out, and every other number and bool is always sent.
//
// Responses follow Python BaseAPI._post: a non-200 JSON answer comes back as
// the server sent it with "code" attached. Routes that answer with text
// (ticker with format "txt", portfoliotearsheet) return a 200 text answer as
// {"status": "success", "data": "<text>"}.
//
// None of these place orders. GET /api/v1/sip/frequencies and GET
// /api/v1/sectorrotation/options need no API key, so none is sent with them.
//
// NOTE: POST /telegram/webhook is not wrapped: Telegram itself calls it,
// authenticated by a secret header, not by the OpenAlgo API key.
// NOTE: the broadcast route's Swagger model lists "filters", but the route
// never reads it, so it is not a parameter of telegrambroadcast.
// NOTE: the ticker route's Swagger metadata lists "adjusted" and "sort", but
// the route never reads them, so they are not parameters of ticker.
// NOTE: GET /telegram/config masks "bot_token" but the server also returns
// the token unmasked under "token". The SDK never logs response bodies; do
// not log that response yourself. A telegramconfig() write that carries a
// "token" is logged at verbose 2 without its body.
#region Using declarations
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
#endregion

namespace NinjaTrader.NinjaScript.AddOns.OpenAlgo
{
	public partial class api
	{
		// ------------------------------------------------------------------
		// Market data and account
		// ------------------------------------------------------------------

		/// <summary>
		/// History in a ticker-compatible shape, as JSON or text, read from the broker.
		/// GET /api/v1/ticker/&lt;EXCHANGE:SYMBOL&gt;?apikey=...&amp;interval=...&amp;from=...&amp;to=...&amp;format=...
		/// The server trims long ranges (30 days intraday, 10 years for D, W and M). With format
		/// "txt" the text answer comes back as {"status": "success", "data": "&lt;text&gt;"}, one
		/// row per line, e.g. "NSE:RELIANCE,2026-07-01,1510.5,1532.0,1504.1,1528.4,6234100"
		/// (intraday rows add the time after the date).
		/// Response (json): {"status": "success", "data": [{"timestamp": 1783296000, "open": 1510.5,
		/// "high": 1532.0, "low": 1504.1, "close": 1528.4, "volume": 6234100}]}.
		/// API-only: not in the Python SDK.
		/// </summary>
		/// <param name="symbol">"EXCHANGE:SYMBOL", e.g. "NSE:RELIANCE", with exactly one colon. Anything else returns a validation_error without sending, because the server would silently answer with NSE:RELIANCE.</param>
		/// <param name="from">Start date "YYYY-MM-DD".</param>
		/// <param name="to">End date "YYYY-MM-DD".</param>
		/// <param name="interval">A history() interval, e.g. "D", "5m"; null leaves it out and the server uses "D".</param>
		/// <param name="format">"json" or "txt"; null leaves it out (the server default is json).</param>
		public OAJson ticker(string symbol, string from, string to, string interval = null, string format = "json")
		{
			string[] parts = symbol == null ? new string[0] : symbol.Split(':');
			if (parts.Length != 2 || parts[0].Length == 0 || parts[1].Length == 0)
				return _validation_error("symbol must be in EXCHANGE:SYMBOL form, for example NSE:RELIANCE");
			string path = "ticker/" + OAQuery.Quote(parts[0], "") + ":" + OAQuery.Quote(parts[1], "");
			OAQuery query = _query();
			if (!string.IsNullOrEmpty(interval))
				query.Add("interval", interval);
			query.Add("from", @from);
			query.Add("to", to);
			if (!string.IsNullOrEmpty(format))
				query.Add("format", format);
			return _get(path, query, OAMode.Base, true);
		}

		/// <summary>
		/// Today's realized and unrealized P&amp;L of the open sandbox positions, by symbol.
		/// Analyzer mode (sandbox) only: in live mode the server answers HTTP 400 "This endpoint
		/// is only available in sandbox/analyzer mode". POST /api/v1/pnl/symbols.
		/// Response: {"status": "success", "data": [{"symbol": "RELIANCE", "exchange": "NSE",
		/// "product": "MIS", "quantity": 10, "pnl": 125.5, "unrealized_pnl": 100.0,
		/// "today_realized_pnl": 25.5, "total_pnl_today": 125.5}], "total_pnl": 125.5,
		/// "total_unrealized_pnl": 100.0, "total_today_realized_pnl": 25.5, "total_pnl_today": 125.5,
		/// "mode": "analyze"}.
		/// API-only: not in the Python SDK.
		/// </summary>
		public OAJson pnlsymbols()
		{
			return _post("pnl/symbols", _payload());
		}

		/// <summary>
		/// Reads (preferences null) or updates the stored chart (TradingView workspace)
		/// preferences of this API key. An update is partial: only the keys sent are written.
		/// Read: GET /api/v1/chart?apikey=... (the key is read from the query string only).
		/// Response: {"status": "success", "data": {"tv_theme": "dark", "tv_chart_layout": {"interval": "15m"}}}.
		/// Update: POST /api/v1/chart {"apikey": "...", "tv_theme": "dark", "tv_chart_layout": {"interval": "15m"}}.
		/// Response: {"status": "success", "message": "Preferences updated successfully"}.
		/// Example: <c>client.chart(new { tv_theme = "dark" })</c>.
		/// API-only: not in the Python SDK.
		/// </summary>
		/// <param name="preferences">Null reads. Otherwise an object (OAJson, dictionary, anonymous type or POCO) of at most 50 keys of up to 50 characters, each value at most 1 MiB as JSON; its members are sent next to "apikey" (a member named "apikey" is ignored). An empty or non-object value sends no preference, and the server answers HTTP 400.</param>
		public OAJson chart(object preferences = null)
		{
			if (preferences == null)
				return _get("chart", _query(), OAMode.Base);
			OAJson payload;
			string err = _ep_merge(preferences, "apikey", null, out payload);
			if (err != null)
				return _unexpected(err);
			return _post("chart", payload);
		}

		/// <summary>
		/// Greeks and implied volatility of 1 to 50 options in one request (Black-76).
		/// POST /api/v1/multioptiongreeks. The top-level status is "success", "partial" or
		/// "error", all with HTTP 200: read "summary" and each item's "status". Failed items carry
		/// only status, symbol, exchange and message.
		/// Example: <c>symbols: new[] { new { symbol = "NIFTY30JUL2625000CE", exchange = "NFO" } }</c>.
		/// Response: {"status": "success", "data": [{"status": "success", "symbol": "NIFTY30JUL2625000CE",
		/// "exchange": "NFO", "underlying": "NIFTY", "strike": 25000.0, "option_type": "CE",
		/// "expiry_date": "30-Jul-2026", "days_to_expiry": 28.5071, "spot_price": 25966.05,
		/// "option_price": 435, "interest_rate": 7.0, "implied_volatility": 15.25, "greeks": {"delta": 0.52,
		/// "gamma": 0.0001, "theta": -4.97, "vega": 30.76, "rho": 0.001}}], "summary": {"total": 1,
		/// "success": 1, "failed": 0}}.
		/// API-only: not in the Python SDK.
		/// </summary>
		/// <param name="symbols">List of {"symbol", "exchange"} objects, each with optional "underlying_symbol" and "underlying_exchange" (no other keys); exchange is NFO, BFO, MCX, CDS, NCO, BCD, NCDEX or CRYPTO.</param>
		/// <param name="interest_rate">Common annual rate in percent, 0 to 100; null leaves it out.</param>
		/// <param name="expiry_time">Common expiry time "HH:MM"; null leaves it out.</param>
		public OAJson multioptiongreeks(object symbols, double? interest_rate = null, string expiry_time = null)
		{
			OAJson list;
			string err = _ep_json(symbols, out list);
			if (err != null)
				return _unexpected(err);
			OAJson payload = _payload()
				.Set("symbols", list)
				.SetOpt("interest_rate", interest_rate);
			_ep_text(payload, "expiry_time", expiry_time);
			return _post("multioptiongreeks", payload);
		}

		// ------------------------------------------------------------------
		// Telegram bot management
		// ------------------------------------------------------------------

		/// <summary>
		/// Reads (config null) or updates the Telegram bot configuration.
		/// Read: GET /api/v1/telegram/config?apikey=...
		/// Response: {"status": "success", "data": {"bot_token": "1234567890...", "token": "...",
		/// "is_active": true, "bot_username": "my_openalgo_bot", "max_message_length": 4096,
		/// "rate_limit_per_minute": 30, "broadcast_enabled": true, "created_at": "...", "updated_at": "..."}}.
		/// The read answer carries the bot token under "token": never print it to a shared log.
		/// Update: POST /api/v1/telegram/config {"apikey": "...", "polling_mode": true}.
		/// Response: {"status": "success", "message": "Bot configuration updated"}.
		/// Errors: 401 "Invalid or missing API key", 400 "rate_limit_per_minute must be between 1 and 120".
		/// API-only: not in the Python SDK.
		/// </summary>
		/// <param name="config">Null reads. Otherwise an object with any of "token" (string), "webhook_url" (string), "polling_mode" (bool), "broadcast_enabled" (bool), "rate_limit_per_minute" (integer 1 to 120); its members are sent next to "apikey" (a member named "apikey" is ignored).</param>
		public OAJson telegramconfig(object config = null)
		{
			if (config == null)
				return _get("telegram/config", _query(), OAMode.Base);
			OAJson payload;
			string err = _ep_merge(config, "apikey", null, out payload);
			if (err != null)
				return _unexpected(err);
			// the body may carry the bot token: keep it out of the verbose 2 request log
			return _send("POST", "telegram/config", null, payload, OAMode.Base, false, withhold_body: true);
		}

		/// <summary>
		/// Starts the Telegram bot from the stored configuration (polling mode, or initializes it
		/// for webhook mode). POST /api/v1/telegram/start.
		/// Errors: 400 "Bot token not configured", 500 when the bot cannot start.
		/// Response: {"status": "success", "message": "&lt;message from the bot service&gt;"}.
		/// API-only: not in the Python SDK.
		/// </summary>
		public OAJson telegramstart()
		{
			return _post("telegram/start", _payload());
		}

		/// <summary>
		/// Stops the Telegram bot. While it is stopped, telegram() alerts are refused with HTTP 409.
		/// POST /api/v1/telegram/stop.
		/// Response: {"status": "success", "message": "&lt;message from the bot service&gt;"}.
		/// API-only: not in the Python SDK.
		/// </summary>
		public OAJson telegramstop()
		{
			return _post("telegram/stop", _payload());
		}

		/// <summary>
		/// Lists the linked Telegram users.
		/// GET /api/v1/telegram/users?apikey=...&amp;broker=...&amp;notifications_enabled=...
		/// Response: {"status": "success", "data": [{"id": 1, "telegram_id": 123456789,
		/// "openalgo_username": "openalgo-user", "first_name": "...", "last_name": "...",
		/// "telegram_username": "...", "broker": "...", "notifications_enabled": true,
		/// "created_at": "...", "last_command_at": "..."}], "count": 1}.
		/// API-only: not in the Python SDK.
		/// </summary>
		/// <param name="broker">Filter on the user's broker; null (or "") lists every user.</param>
		/// <param name="notifications_enabled">Filter: true or false (sent as "true" or "false"); null lists every user.</param>
		public OAJson telegramusers(string broker = null, bool? notifications_enabled = null)
		{
			OAQuery query = _query();
			if (!string.IsNullOrEmpty(broker))
				query.Add("broker", broker);
			if (notifications_enabled.HasValue)
				query.Add("notifications_enabled", notifications_enabled.Value);
			return _get("telegram/users", query, OAMode.Base);
		}

		/// <summary>
		/// Broadcasts a message to the linked users. The server validates the request (message
		/// required, at most 4096 characters, broadcast enabled) but currently delivers to nobody
		/// and reports zero. Limited to 5 requests per minute. POST /api/v1/telegram/broadcast.
		/// Response: {"status": "success", "message": "Broadcast sent to 0 users, failed for 0 users",
		/// "success_count": 0, "fail_count": 0}.
		/// API-only: not in the Python SDK.
		/// </summary>
		/// <param name="message">The text to broadcast.</param>
		public OAJson telegrambroadcast(string message)
		{
			OAJson payload = _payload()
				.Set("message", message);
			return _post("telegram/broadcast", payload);
		}

		/// <summary>
		/// Telegram bot command statistics. GET /api/v1/telegram/stats?apikey=...&amp;days=7
		/// Response: {"status": "success", "data": {"total_commands": 42, "commands_by_type":
		/// {"orderbook": 20, "positions": 22}, "active_users": 1, "top_users": [["my_handle", 42]],
		/// "period_days": 7}}.
		/// API-only: not in the Python SDK.
		/// </summary>
		/// <param name="days">Period in days, 1 to 365 (the server clamps it).</param>
		public OAJson telegramstats(int days = 7)
		{
			OAQuery query = _query()
				.Add("days", days);
			return _get("telegram/stats", query, OAMode.Base);
		}

		/// <summary>
		/// Reads (preferences null) or updates a linked user's notification preferences.
		/// Read: GET /api/v1/telegram/preferences?apikey=...&amp;telegram_id=123456789
		/// Response: {"status": "success", "data": {"order_notifications": true, "trade_notifications": true,
		/// "pnl_notifications": true, "daily_summary": true, "summary_time": "18:00", "language": "en",
		/// "timezone": "Asia/Kolkata"}}.
		/// Update: POST /api/v1/telegram/preferences {"apikey": "...", "telegram_id": 123456789, "daily_summary": false}.
		/// Response: {"status": "success", "message": "Preferences updated successfully"}.
		/// API-only: not in the Python SDK.
		/// </summary>
		/// <param name="telegram_id">The user's numeric Telegram ID (sent as a JSON integer in an update).</param>
		/// <param name="preferences">Null reads. Otherwise an object with any of "order_notifications", "trade_notifications", "pnl_notifications", "daily_summary" (bools), "summary_time" ("HH:MM"), "language", "timezone" (strings); members named "apikey" or "telegram_id" are ignored.</param>
		public OAJson telegrampreferences(long telegram_id, object preferences = null)
		{
			if (preferences == null)
			{
				OAQuery query = _query()
					.Add("telegram_id", telegram_id);
				return _get("telegram/preferences", query, OAMode.Base);
			}
			OAJson payload;
			string err = _ep_merge(preferences, "apikey", "telegram_id", out payload, "telegram_id", telegram_id);
			if (err != null)
				return _unexpected(err);
			return _post("telegram/preferences", payload);
		}

		// ------------------------------------------------------------------
		// SIP backtester
		// ------------------------------------------------------------------

		/// <summary>
		/// The SIP schedules the backtester accepts. No API key is needed or sent.
		/// GET /api/v1/sip/frequencies.
		/// Response: {"status": "success", "data": [{"value": "weekly", "label": "Weekly"},
		/// {"value": "fortnightly", "label": "Fortnightly"}, {"value": "monthly", "label": "Monthly"},
		/// {"value": "quarterly", "label": "Quarterly"}]}.
		/// API-only: not in the Python SDK.
		/// </summary>
		public OAJson sipfrequencies()
		{
			return _get("sip/frequencies", null, OAMode.Base);
		}

		/// <summary>
		/// Backtests a systematic investment plan on history and compares it with a lumpsum over
		/// the same window. Never places orders. With source "db" it reads the data stored by
		/// Historify (no broker session needed). POST /api/v1/sip/backtest.
		/// Example: <c>client.sipbacktest("RELIANCE", "2020-01-01", "2025-01-01", 10000, step_up_percent: 10, benchmark: "NIFTY")</c>.
		/// Response (keys from the server; the docs give no example): {"status": "success", "request": {...},
		/// "headline": {...}, "underwater": ..., "drawdown": ..., "yearly": ..., "monthly_heatmap": ...,
		/// "lumpsum": ..., "charges": {...}, "frequency_comparison": ..., "curves": {"value": [...],
		/// "invested": [...]}, "installments": [...], "warnings": [...]}, plus "rolling_xirr",
		/// "start_date_heatmap", "crisis" and "sip_date_heatmap" with include_grids, and "benchmark"
		/// with a benchmark.
		/// API-only: not in the Python SDK.
		/// </summary>
		/// <param name="symbol">Instrument, 1 to 64 characters.</param>
		/// <param name="start_date">"YYYY-MM-DD": the first installment lands on it or the next session.</param>
		/// <param name="end_date">"YYYY-MM-DD" (the span is at most 30 years).</param>
		/// <param name="amount">Installment amount, 1 to 10,000,000.</param>
		/// <param name="exchange">"NSE" or "BSE".</param>
		/// <param name="frequency">"monthly", "fortnightly", "weekly" or "quarterly".</param>
		/// <param name="day_of_month">Installment day, 1 to 28.</param>
		/// <param name="step_up_percent">Annual increase of the installment, 0 to 100.</param>
		/// <param name="cost_model">"indian_equity" or "flat_bps".</param>
		/// <param name="cost_exchange">"NSE" or "BSE": whose charge schedule applies.</param>
		/// <param name="brokerage_percent">Percentage points, 0 to 5.</param>
		/// <param name="brokerage_flat">Flat brokerage per order, 0 to 10,000.</param>
		/// <param name="charges">Optional charge overrides object (the portfolio format, e.g. new { stt = new { rate = 0.001 } }); null leaves it out.</param>
		/// <param name="gst_rate">GST rate 0 to 1; null leaves it out (the built-in rate).</param>
		/// <param name="cost_bps">Basis points for "flat_bps", 0 to 1000.</param>
		/// <param name="slippage">Fraction, 0 to 0.1.</param>
		/// <param name="benchmark">Index symbol to compare against; null compares with none.</param>
		/// <param name="benchmark_exchange">"NSE_INDEX", "BSE_INDEX" or "GLOBAL_INDEX".</param>
		/// <param name="source">"db" (local Historify data) or "api" (broker history, needs a broker session).</param>
		/// <param name="include_grids">Include the start-date sensitivity grids.</param>
		public OAJson sipbacktest(string symbol, string start_date, string end_date, double amount,
			string exchange = "NSE", string frequency = "monthly", int day_of_month = 1, double step_up_percent = 0,
			string cost_model = "indian_equity", string cost_exchange = "NSE", double brokerage_percent = 0,
			double brokerage_flat = 0, object charges = null, double? gst_rate = null, double cost_bps = 0,
			double slippage = 0, string benchmark = null, string benchmark_exchange = "NSE_INDEX",
			string source = "db", bool include_grids = true)
		{
			OAJson chargesJson = null;
			if (charges != null)
			{
				string err = _ep_json(charges, out chargesJson);
				if (err != null)
					return _unexpected(err);
			}
			OAJson payload = _payload();
			_ep_text(payload, "symbol", symbol);
			_ep_text(payload, "exchange", exchange);
			_ep_text(payload, "start_date", start_date);
			_ep_text(payload, "end_date", end_date);
			payload.Set("amount", amount);
			_ep_text(payload, "frequency", frequency);
			payload.Set("day_of_month", day_of_month);
			payload.Set("step_up_percent", step_up_percent);
			_ep_text(payload, "cost_model", cost_model);
			_ep_text(payload, "cost_exchange", cost_exchange);
			payload.Set("brokerage_percent", brokerage_percent);
			payload.Set("brokerage_flat", brokerage_flat);
			if (chargesJson != null)
				payload.Set("charges", chargesJson);
			payload.SetOpt("gst_rate", gst_rate);
			payload.Set("cost_bps", cost_bps);
			payload.Set("slippage", slippage);
			_ep_text(payload, "benchmark", benchmark);
			_ep_text(payload, "benchmark_exchange", benchmark_exchange);
			_ep_text(payload, "source", source);
			payload.Set("include_grids", include_grids);
			return _post("sip/backtest", payload);
		}

		// ------------------------------------------------------------------
		// Portfolio analytics
		// ------------------------------------------------------------------

		/// <summary>
		/// Index symbols usable as a portfolio benchmark, read from the downloaded instrument
		/// master (they vary with the instrument master). GET /api/v1/portfolio/benchmarks?apikey=...
		/// Response: {"status": "success", "data": [{"symbol": "NIFTY", "exchange": "NSE_INDEX", "name": "Nifty 50"}]}.
		/// API-only: not in the Python SDK.
		/// </summary>
		public OAJson portfoliobenchmarks()
		{
			return _get("portfolio/benchmarks", _query(), OAMode.Base);
		}

		/// <summary>
		/// Backtests a weighted portfolio and returns the full analysis. Read-only: it never
		/// places orders. POST /api/v1/portfolio/backtest.
		/// Example: <c>client.portfoliobacktest(new[] { new { symbol = "INFY", exchange = "NSE", weight = 40 }, new { symbol = "HDFCBANK", exchange = "NSE", weight = 60 } }, "2021-01-01", "2026-01-01", benchmark: "NIFTY", rebalance: "quarterly")</c>.
		/// Response: the analysis fields at the top level (not under "data"): "meta" (with
		/// total_return_basis "price" and data_warnings), equity, benchmark, metrics, holding
		/// contributions, correlations, diversification, allocation, costs, rebalancing,
		/// walk-forward, Monte Carlo, crisis, health and insight sections. The docs give no example.
		/// API-only: not in the Python SDK.
		/// </summary>
		/// <param name="holdings">List of 1 to 50 unique {"symbol": "INFY", "exchange": "NSE", "weight": 40} objects; exchange is optional ("NSE" or "BSE"); weights are normalized by ratio.</param>
		/// <param name="start_date">Start date, e.g. "2021-01-01".</param>
		/// <param name="end_date">End date, e.g. "2026-01-01".</param>
		/// <param name="benchmark">Index symbol; null compares with none.</param>
		/// <param name="benchmark_exchange">"NSE_INDEX", "BSE_INDEX" or "GLOBAL_INDEX".</param>
		/// <param name="rebalance">"never", "monthly", "quarterly" or "yearly".</param>
		/// <param name="drift_band">Fraction 0 to 0.99 of drift that forces a rebalance.</param>
		/// <param name="cost_model">"indian_equity" or "flat_bps".</param>
		/// <param name="brokerage_pct">Brokerage as a fraction, 0 to 0.05.</param>
		/// <param name="cost_exchange">"NSE" or "BSE".</param>
		/// <param name="charges">Optional per-charge overrides, e.g. new { brokerage = new { flat = 10, cap = 20 }, stt = new { rate = 0.001 } }; null leaves it out.</param>
		/// <param name="gst_rate">Fraction 0 to 1; null leaves it out.</param>
		/// <param name="cost_bps">0 to 1000 basis points.</param>
		/// <param name="slippage">Fraction 0 to 0.1.</param>
		/// <param name="initial_capital">At least 1.</param>
		/// <param name="risk_free_rate">Fraction 0 to 0.5.</param>
		/// <param name="source">"db" (Historify) or "api" (broker history).</param>
		public OAJson portfoliobacktest(object holdings, string start_date, string end_date, string benchmark = null,
			string benchmark_exchange = "NSE_INDEX", string rebalance = "never", double drift_band = 0,
			string cost_model = "indian_equity", double brokerage_pct = 0, string cost_exchange = "NSE",
			object charges = null, double? gst_rate = null, double cost_bps = 0, double slippage = 0,
			double initial_capital = 100000, double risk_free_rate = 0, string source = "db")
		{
			OAJson payload;
			string err = _ep_portfolio(holdings, start_date, end_date, benchmark, benchmark_exchange, rebalance,
				drift_band, cost_model, brokerage_pct, cost_exchange, charges, gst_rate, cost_bps, slippage,
				initial_capital, risk_free_rate, source, out payload);
			if (err != null)
				return _unexpected(err);
			return _post("portfolio/backtest", payload);
		}

		/// <summary>
		/// The same request as portfoliobacktest, answered with a self-contained HTML tearsheet
		/// (an attachment named "portfolio-tearsheet.html"). The HTML comes back as
		/// {"status": "success", "data": "&lt;!DOCTYPE html&gt;..."} (also in last_raw()); errors come
		/// back as JSON as usual. Save it with System.IO.File.WriteAllText. Limited to 5 requests
		/// per minute. POST /api/v1/portfolio/tearsheet (the same body as /portfolio/backtest).
		/// API-only: not in the Python SDK.
		/// </summary>
		/// <param name="holdings">As portfoliobacktest.</param>
		/// <param name="start_date">As portfoliobacktest.</param>
		/// <param name="end_date">As portfoliobacktest.</param>
		/// <param name="benchmark">As portfoliobacktest.</param>
		/// <param name="benchmark_exchange">As portfoliobacktest.</param>
		/// <param name="rebalance">As portfoliobacktest.</param>
		/// <param name="drift_band">As portfoliobacktest.</param>
		/// <param name="cost_model">As portfoliobacktest.</param>
		/// <param name="brokerage_pct">As portfoliobacktest.</param>
		/// <param name="cost_exchange">As portfoliobacktest.</param>
		/// <param name="charges">As portfoliobacktest.</param>
		/// <param name="gst_rate">As portfoliobacktest.</param>
		/// <param name="cost_bps">As portfoliobacktest.</param>
		/// <param name="slippage">As portfoliobacktest.</param>
		/// <param name="initial_capital">As portfoliobacktest.</param>
		/// <param name="risk_free_rate">As portfoliobacktest.</param>
		/// <param name="source">As portfoliobacktest.</param>
		public OAJson portfoliotearsheet(object holdings, string start_date, string end_date, string benchmark = null,
			string benchmark_exchange = "NSE_INDEX", string rebalance = "never", double drift_band = 0,
			string cost_model = "indian_equity", double brokerage_pct = 0, string cost_exchange = "NSE",
			object charges = null, double? gst_rate = null, double cost_bps = 0, double slippage = 0,
			double initial_capital = 100000, double risk_free_rate = 0, string source = "db")
		{
			OAJson payload;
			string err = _ep_portfolio(holdings, start_date, end_date, benchmark, benchmark_exchange, rebalance,
				drift_band, cost_model, brokerage_pct, cost_exchange, charges, gst_rate, cost_bps, slippage,
				initial_capital, risk_free_rate, source, out payload);
			if (err != null)
				return _unexpected(err);
			// the success body is HTML: text_ok wraps it as {"status": "success", "data": "<html>"}
			return _send("POST", "portfolio/tearsheet", null, payload, OAMode.Base, true);
		}

		/// <summary>
		/// Analyses the holdings actually held at the broker (needs an active broker session) as
		/// a historical scenario of today's allocation. POST /api/v1/portfolio/holdings.
		/// Response: a current-holdings summary and analysis (the docs give no example); 403
		/// without a broker session, 422 without usable holdings.
		/// API-only: not in the Python SDK.
		/// </summary>
		/// <param name="lookback_days">History window, 60 to 3650.</param>
		/// <param name="benchmark">Index symbol; null (or "") is sent as JSON null, meaning no benchmark.</param>
		/// <param name="benchmark_exchange">"NSE_INDEX", "BSE_INDEX" or "GLOBAL_INDEX".</param>
		/// <param name="risk_free_rate">Fraction 0 to 0.5.</param>
		/// <param name="source">"db" or "api": where the price history comes from.</param>
		public OAJson portfolioholdings(int lookback_days = 365, string benchmark = "NIFTY",
			string benchmark_exchange = "NSE_INDEX", double risk_free_rate = 0, string source = "db")
		{
			OAJson payload = _payload()
				.Set("lookback_days", lookback_days);
			// the server default is NIFTY, so "no benchmark" has to be sent as null
			payload.Set("benchmark", string.IsNullOrEmpty(benchmark) ? null : benchmark);
			_ep_text(payload, "benchmark_exchange", benchmark_exchange);
			payload.Set("risk_free_rate", risk_free_rate);
			_ep_text(payload, "source", source);
			return _post("portfolio/holdings", payload);
		}

		// ------------------------------------------------------------------
		// Sector rotation
		// ------------------------------------------------------------------

		/// <summary>
		/// The benchmarks, timeframes, exchanges and sectors the rotation map supports. No API
		/// key is needed or sent. GET /api/v1/sectorrotation/options.
		/// Response: {"status": "success", "data": {"benchmarks": [{"symbol": "NIFTY", "exchange": "NSE_INDEX",
		/// "label": "..."}], "timeframes": ["daily", "weekly"], "exchanges": [...], "max_instruments": 40,
		/// "sectors": [...], "optional_sectors": [...], "max_tail": 30}}.
		/// API-only: not in the Python SDK.
		/// </summary>
		public OAJson sectorrotationoptions()
		{
			return _get("sectorrotation/options", null, OAMode.Base);
		}

		/// <summary>
		/// Relative rotation map (ratio, momentum, quadrant, run length and trail) of sectors or
		/// symbols against a benchmark. Without instruments the default NSE sector set is mapped.
		/// POST /api/v1/sectorrotation. Check "unavailable" even on success: a sector without
		/// history is listed there instead of failing the whole map; 422 when nothing can be placed.
		/// Example: <c>client.sectorrotation(instruments: new[] { new { symbol = "NIFTYIT", exchange = "NSE_INDEX", label = "IT" } })</c>.
		/// Response: {"status": "success", "data": {"benchmark": "NIFTY", "benchmark_exchange": "NSE_INDEX",
		/// "benchmark_label": "...", "timeframe": "daily", "source": "db", "as_of": "...", "max_tail": 30,
		/// "instruments": [...], "unavailable": [...]}}.
		/// API-only: not in the Python SDK.
		/// </summary>
		/// <param name="benchmark">"NIFTY", "NIFTY500", "BANKNIFTY", "SENSEX", "NIFTYNXT50", "MIDCPNIFTY" or "FINNIFTY" (its exchange is implied).</param>
		/// <param name="timeframe">"daily" or "weekly".</param>
		/// <param name="source">"db" (Historify) or "api" (broker history).</param>
		/// <param name="instruments">Null maps the default sector set. Otherwise a list of up to 40 {"symbol": "NIFTYIT", "exchange": "NSE_INDEX", "label": "IT"} objects; exchange is NSE, BSE, NSE_INDEX, BSE_INDEX, MCX_INDEX or GLOBAL_INDEX; label is optional. An empty list also maps the default set.</param>
		public OAJson sectorrotation(string benchmark = "NIFTY", string timeframe = "daily", string source = "db",
			object instruments = null)
		{
			OAJson list = null;
			if (instruments != null)
			{
				string err = _ep_json(instruments, out list);
				if (err != null)
					return _unexpected(err);
			}
			OAJson payload = _payload();
			_ep_text(payload, "benchmark", benchmark);
			_ep_text(payload, "timeframe", timeframe);
			_ep_text(payload, "source", source);
			if (list != null)
				payload.Set("instruments", list);
			return _post("sectorrotation", payload);
		}

		// ------------------------------------------------------------------
		// Helpers of this module
		// ------------------------------------------------------------------

		// Sets key to value unless it is null or "" (the MQL5 SDK's "not passed").
		private static void _ep_text(OAJson payload, string key, string value)
		{
			if (!string.IsNullOrEmpty(value))
				payload.Set(key, value);
		}

		// Converts a caller value to a new OAJson; null on success, else the error text.
		private static string _ep_json(object value, out OAJson json)
		{
			try
			{
				json = OAJson.From(value);
				return null;
			}
			catch (OAJsonException e)
			{
				json = null;
				return e.Message;
			}
		}

		// A payload holding "apikey" first, then (optionally) one fixed member, then the members
		// of value (an object) except the names skip1 and skip2. Null on success, else the error.
		private string _ep_merge(object value, string skip1, string skip2, out OAJson payload,
			string fixedKey = null, long fixedValue = 0)
		{
			payload = null;
			OAJson src;
			string err = _ep_json(value, out src);
			if (err != null)
				return err;
			OAJson p = _payload();
			if (fixedKey != null)
				p.Set(fixedKey, fixedValue);
			foreach (KeyValuePair<string, OAJson> m in src.Members)
			{
				if (m.Key == skip1 || m.Key == skip2)
					continue;
				p.Set(m.Key, m.Value);
			}
			payload = p;
			return null;
		}

		// The shared body of portfoliobacktest and portfoliotearsheet (the MQL5 _portfolio_fill).
		private string _ep_portfolio(object holdings, string start_date, string end_date, string benchmark,
			string benchmark_exchange, string rebalance, double drift_band, string cost_model, double brokerage_pct,
			string cost_exchange, object charges, double? gst_rate, double cost_bps, double slippage,
			double initial_capital, double risk_free_rate, string source, out OAJson payload)
		{
			payload = null;
			OAJson holdingsJson;
			string err = _ep_json(holdings, out holdingsJson);
			if (err != null)
				return err;
			OAJson chargesJson = null;
			if (charges != null)
			{
				err = _ep_json(charges, out chargesJson);
				if (err != null)
					return err;
			}
			OAJson p = _payload()
				.Set("holdings", holdingsJson);
			_ep_text(p, "start_date", start_date);
			_ep_text(p, "end_date", end_date);
			_ep_text(p, "benchmark", benchmark);
			_ep_text(p, "benchmark_exchange", benchmark_exchange);
			_ep_text(p, "rebalance", rebalance);
			p.Set("drift_band", drift_band);
			_ep_text(p, "cost_model", cost_model);
			p.Set("brokerage_pct", brokerage_pct);
			_ep_text(p, "cost_exchange", cost_exchange);
			if (chargesJson != null)
				p.Set("charges", chargesJson);
			p.SetOpt("gst_rate", gst_rate);
			p.Set("cost_bps", cost_bps);
			p.Set("slippage", slippage);
			p.Set("initial_capital", initial_capital);
			p.Set("risk_free_rate", risk_free_rate);
			_ep_text(p, "source", source);
			payload = p;
			return null;
		}
	}
}
