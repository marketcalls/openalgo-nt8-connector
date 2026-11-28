// OpenAlgo NinjaScript SDK for NinjaTrader 8
// Telegram.cs: Telegram alerts, the twin of Python openalgo 2.4.1 telegram.py
// (TelegramAPI): telegram() sends a message to an OpenAlgo user linked to the
// Telegram bot. Same method name, same parameter names, the same JSON body.
//
// Copyright (c) 2026 OpenAlgo. MIT licensed, see LICENSE.
//
// NOTE: Python telegram() copies its **kwargs into the body (raw values, None
// left out). The server's notify route reads one more field,
// "wait_for_delivery" (declared in its request model), so it is an explicit
// optional parameter here: null leaves it out, as Python does when it is not
// passed. The server reads no other field.
//
// NOTE: the Python docstring says a stopped bot gives "Failed to send
// notification"; the server answers HTTP 409 "Telegram bot is stopped. Start
// the bot to send notifications." (see the server route).
//
// Responses follow Python OrderAPI._make_request (OrderAPI comes first in the
// MRO of Python's api class, so TelegramAPI's own copy is not reached): a
// non-200 answer becomes {"status": "error", "message": "HTTP <code>: <text>",
// "code": <code>, "error_type": "http_error"}.
//
// The rest of the /telegram namespace (config, start, stop, users, broadcast,
// stats, preferences) is API-only and lives in Endpoints.cs.
#region Using declarations
using System;
#endregion

namespace NinjaTrader.NinjaScript.AddOns.OpenAlgo
{
	public partial class api
	{
		/// <summary>
		/// Sends an alert message to an OpenAlgo user linked to the Telegram bot. The bot must
		/// be running (OpenAlgo Telegram settings) and the user linked with /link in Telegram.
		/// POST /api/v1/telegram/notify.
		/// Example: client.telegram(username: "openalgo_user", message: "NIFTY crossed 24000", priority: 8).
		/// Response: {"status": "success", "message": "Notification queued for delivery"}
		/// (with wait_for_delivery true and a delivered message: "Notification sent successfully").
		/// Errors (as "HTTP &lt;code&gt;: &lt;text&gt;"): 400 "Username and message are required",
		/// 401 "Invalid or missing API key", 404 "User not found or not linked to Telegram",
		/// 409 the bot is stopped, 429 more than 30 requests per minute.
		/// </summary>
		/// <param name="username">OpenAlgo login username (not the Telegram username), case-sensitive.</param>
		/// <param name="message">Alert text, up to 4096 characters (Telegram's limit); markdown and line breaks ("\n") work.</param>
		/// <param name="priority">1 to 10, higher is more urgent (sent as a JSON integer; the server uses 5 for a value outside 1 to 10).</param>
		/// <param name="wait_for_delivery">null leaves it out (the server queues the message and returns at once); true waits for one delivery attempt, false queues.</param>
		public OAJson telegram(string username, string message, int priority = 5, bool? wait_for_delivery = null)
		{
			OAJson payload = _payload()
				.Set("username", username)
				.Set("message", message)
				.Set("priority", priority)
				.SetOpt("wait_for_delivery", wait_for_delivery);
			return _make_request("telegram/notify", payload);
		}
	}
}
