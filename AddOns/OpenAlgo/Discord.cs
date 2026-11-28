// OpenAlgo NinjaScript SDK for NinjaTrader 8
// Discord.cs: Discord alerts, the twin of Python openalgo 2.4.1 discord.py
// (DiscordAPI): discord() posts a message to your Discord channel through
// OpenAlgo. Same method name, same parameter names, the same JSON body.
//
// Copyright (c) 2026 OpenAlgo. MIT licensed, see LICENSE.
//
// OpenAlgo posts the message through the Discord channel webhook saved on its
// /discord page; the SDK talks only to OpenAlgo (POST /api/v1/discord/notify)
// and never to Discord itself. As in Python, the SDK leaves the checks to the
// server: the message is sent as given, so an empty message or one over 2000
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
		/// Posts a message to your Discord channel through OpenAlgo, using the channel webhook
		/// saved on OpenAlgo's /discord page. Messages post only while Discord is switched on at
		/// OpenAlgo's /alerts page (the event groups chosen there apply to the automatic order
		/// alerts, not to messages sent here). 30 requests per minute; a failed post is not
		/// retried. POST /api/v1/discord/notify.
		/// Example: client.discord("**NIFTY breakout** above 24,200").
		/// Response (queued, the default): {"status": "success", "message": "Notification queued."}.
		/// Response (wait_for_delivery true): {"status": "success", "message": "Message sent to Discord."}.
		/// Errors come back as the server's JSON body with the HTTP status in "code": 400 missing,
		/// empty or too long message; 401 "Invalid or missing API key"; 409 Discord switched off
		/// on /alerts or no webhook saved, e.g. {"status": "error", "message": "Discord alerts are
		/// turned off. Turn them on from the Alerts page in OpenAlgo.", "code": 409}; 429 more
		/// than 30 requests in a minute; 502 Discord refused the message or could not be reached
		/// (wait_for_delivery); 503 too many messages already waiting.
		/// </summary>
		/// <param name="message">The text, at most 2000 characters (Discord's limit). Discord markdown is kept; mentions (@everyone, @here, users, roles) never ping anybody.</param>
		/// <param name="wait_for_delivery">false (default) queues the message and returns at once; true posts it first and reports whether Discord accepted it.</param>
		public OAJson discord(string message, bool wait_for_delivery = false)
		{
			OAJson payload = _payload()
				.Set("message", message)
				.Set("wait_for_delivery", wait_for_delivery);
			return _post("discord/notify", payload);
		}
	}
}
