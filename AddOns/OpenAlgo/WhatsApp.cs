// OpenAlgo NinjaScript SDK for NinjaTrader 8
// WhatsApp.cs: WhatsApp alerts, the twin of Python openalgo 2.4.1 whatsapp.py
// (WhatsAppAPI): whatsapp() sends text, an image or a document through the
// device paired on OpenAlgo's /whatsapp page, to yourself, to one number, to
// up to 5 numbers or to a linked OpenAlgo user. Same method name, same
// parameter names, the same JSON body on the wire.
//
// Copyright (c) 2026 OpenAlgo. MIT licensed, see LICENSE.
//
// The recipient is chosen exactly as Python chooses it: a non-empty username,
// else a list in "to" (sent as "phones"), else a string in "to" that is not
// blank (sent as "phone", unchanged), else "self": true. Blank means only
// whitespace by Python's str.strip() (the 29 characters Python's isspace()
// accepts). message, image, document, caption and filename are sent when they
// are not null (an empty string is sent, as Python sends ""), and
// wait_for_delivery is always sent.
//
// NOTE: Python whatsapp() forwards unknown **kwargs, but every field the
// server's notify route reads (self, username, phone, phones, message,
// image_path, document_path, caption, filename, wait_for_delivery) is already a
// named parameter, so no extra parameters are offered (as in the MQL5 SDK).
//
// NOTE: whatsapp.py has its own _handle_response that surfaces the JSON
// message of a non-200 answer, but on Python's api class self._make_request
// resolves to OrderAPI._make_request (OrderAPI comes first in the MRO), so
// Python 2.4.1 returns {"status": "error", "message": "HTTP <code>: <text>",
// "code": <code>, "error_type": "http_error"}. This SDK returns the same.
// With wait_for_delivery a send that reached nobody is answered HTTP 200 with
// "status": "error", which becomes error_type "api_error".
//
// NOTE: the Python docstring says broadcasts are limited to 5 per minute; the
// server applies only its WHATSAPP_RATE_LIMIT (default 30 per minute) to the
// notify route.
#region Using declarations
using System;
using System.Collections;
#endregion

namespace NinjaTrader.NinjaScript.AddOns.OpenAlgo
{
	public partial class api
	{
		/// <summary>
		/// Sends a WhatsApp message (text, image, document or any combination) through the
		/// device paired on OpenAlgo's /whatsapp page. POST /api/v1/whatsapp/notify.
		/// Image and document paths are read from the OpenAlgo server's disk (under its
		/// WHATSAPP_ATTACHMENT_ROOTS), not uploaded.
		/// Examples: client.whatsapp("Build #482 deployed") sends to yourself;
		/// client.whatsapp("Are you free for a quick call?", to: "919876543210") to one number;
		/// client.whatsapp("Server maintenance in 10 minutes", to: new[] { "919876543210", "919812345678" })
		/// to up to 5 numbers; client.whatsapp("Daily report attached", username: "alice",
		/// document: "/srv/reports/2026-05-17.pdf", filename: "summary.pdf") to a linked user.
		/// Response (wait_for_delivery true): {"status": "success", "message": "Delivered to 1, failed 0",
		/// "data": {"sent": ["&lt;self&gt;"], "failed": [], "skipped": 0}}.
		/// Response (wait_for_delivery false): {"status": "success", "message": "Queued for 1 recipient(s)", "queued": 1}.
		/// Errors (as "HTTP &lt;code&gt;: &lt;text&gt;"): 400 bad recipient, nothing to send, message over
		/// 4096 characters or an attachment path outside the allowlist; 401 invalid API key;
		/// 404 username not linked; 409 WhatsApp not paired or not connected; 429 rate limit.
		/// </summary>
		/// <param name="message">Text body, at most 4096 characters; null sends no text (then image or document is needed).</param>
		/// <param name="to">One E.164 digit string ("919876543210"), or a list of up to 5 of them (array, List, OAJson array) for a small broadcast; null or a blank string sends to yourself.</param>
		/// <param name="username">OpenAlgo username linked to WhatsApp; when not empty it wins over to.</param>
		/// <param name="image">Server-local path of an image (sent as "image_path"); the caption falls back to message.</param>
		/// <param name="document">Server-local path of a document, e.g. a PDF or CSV (sent as "document_path").</param>
		/// <param name="caption">Caption of the image, or follow-up text for the document.</param>
		/// <param name="filename">Display name of the document on the recipient's device.</param>
		/// <param name="wait_for_delivery">true (default) waits for WhatsApp and returns a per-recipient report; false queues and returns at once.</param>
		public OAJson whatsapp(string message = null, object to = null, string username = null, string image = null,
			string document = null, string caption = null, string filename = null, bool wait_for_delivery = true)
		{
			OAJson payload = _payload();

			if (!string.IsNullOrEmpty(username))
			{
				payload.Set("username", username);
			}
			else
			{
				OAJson recipient = null;
				if (to != null)
				{
					try
					{
						recipient = OAJson.From(to);
					}
					catch (OAJsonException e)
					{
						// Python puts list(to) into the body and fails when it encodes it;
						// any other value it cannot encode is never looked at
						if (_whatsapp_is_list(to))
							return _unexpected(e.Message);
						recipient = null;
					}
				}
				if (recipient != null && recipient.IsArray)
					payload.Set("phones", recipient);
				else if (recipient != null && recipient.IsString && !_whatsapp_is_blank(recipient.Str()))
					payload.Set("phone", recipient.Str());
				else
					payload.Set("self", true);
			}

			payload
				.SetOpt("message", message)
				.SetOpt("image_path", image)
				.SetOpt("document_path", document)
				.SetOpt("caption", caption)
				.SetOpt("filename", filename)
				.Set("wait_for_delivery", wait_for_delivery);
			return _make_request("whatsapp/notify", payload);
		}

		// A value Python would hold as a list or tuple: a sequence that is neither text
		// nor a dictionary.
		private static bool _whatsapp_is_list(object value)
		{
			return value is IEnumerable && !(value is string) && !(value is IDictionary) && !(value is OAJson);
		}

		// True when text.strip() would be empty in Python: every character is one that
		// Python's str.isspace() accepts (this set differs from char.IsWhiteSpace, which
		// leaves out U+001C to U+001F).
		private static bool _whatsapp_is_blank(string text)
		{
			for (int i = 0; i < text.Length; i++)
			{
				if (!_whatsapp_is_space(text[i]))
					return false;
			}
			return true;
		}

		private static bool _whatsapp_is_space(char c)
		{
			int u = c;
			if (u >= 0x09 && u <= 0x0D)
				return true;
			if (u >= 0x1C && u <= 0x20)
				return true;
			if (u >= 0x2000 && u <= 0x200A)
				return true;
			return u == 0x85 || u == 0xA0 || u == 0x1680 || u == 0x2028 || u == 0x2029
				|| u == 0x202F || u == 0x205F || u == 0x3000;
		}
	}
}
