// OpenAlgo NinjaScript SDK for NinjaTrader 8
// Slack.cs: Slack alerts, the twin of Python openalgo 2.4.1 slack.py
// (SlackAPI): slack() posts a message to your Slack channel through OpenAlgo.
// Same method name, same parameter names, the same JSON body.
//
// Copyright (c) 2026 OpenAlgo. MIT licensed, see LICENSE.
//
// OpenAlgo posts the message through the Slack incoming webhook saved on its
// /slack page; the SDK talks only to OpenAlgo (POST /api/v1/slack/notify) and
// never to Slack itself. As in Python, the SDK leaves the checks to the
// server: the message is sent as given, so an empty message or one over 4000
// characters comes back as the server's 400 answer naming the field.
//
// Responses follow Python BaseAPI._post: a non-200 JSON object comes back as
// the server sent it, with "code" added.
#region Using declarations
using System;
#endregion

namespace NinjaTrader.NinjaScript.AddOns.OpenAlgo
{
	public partial class api
	{
		/// <summary>
		/// Posts a message to your Slack channel through OpenAlgo, using the incoming webhook
		/// saved on OpenAlgo's /slack page. Messages post only while Slack is switched on at
		/// OpenAlgo's /alerts page (the event groups chosen there apply to the automatic order
		/// alerts, not to messages sent here). 30 requests per minute; a failed post is not
		/// retried. POST /api/v1/slack/notify.
		/// Example: client.slack("*NIFTY breakout* above 24,200", wait_for_delivery: true).
		/// Response (queued, the default): {"status": "success", "message": "Notification queued."}.
		/// Response (wait_for_delivery true): {"status": "success", "message": "Message sent to Slack."}.
		/// Errors come back as the server's JSON body with the HTTP status in "code": 400 missing,
		/// empty or too long message; 401 "Invalid or missing API key"; 409 Slack switched off on
		/// /alerts or no webhook saved; 429 more than 30 requests in a minute; 502 Slack refused
		/// the message or could not be reached (wait_for_delivery); 503 too many messages already
		/// waiting.
		/// </summary>
		/// <param name="message">The text, at most 4000 characters. Slack bold (*text*) works. The server escapes '&amp;', '&lt;' and '&gt;', so mentions and link markup show as text: send the message as written, not escaped.</param>
		/// <param name="wait_for_delivery">false (default) queues the message and returns at once; true posts it first and reports whether Slack accepted it.</param>
		public OAJson slack(string message, bool wait_for_delivery = false)
		{
			OAJson payload = _payload()
				.Set("message", message)
				.Set("wait_for_delivery", wait_for_delivery);
			return _post("slack/notify", payload);
		}
	}
}
