// OpenAlgo NinjaScript SDK for NinjaTrader 8
// Feed.cs: the WebSocket feed (LTP, quote and depth ticks, order updates),
// the twin of Python openalgo 2.4.1 feed.py (FeedAPI) and its helpers
// _feed_errors.py, _feed_hooks.py, _feed_replay.py, _feed_state.py and
// _feed_ticks.py. The URL rules of _feed_url.py live in Core (OAFeedUrl).
//
// Copyright (c) 2026 OpenAlgo. MIT licensed, see LICENSE.
//
// Same public names and parameters as Python: connect, disconnect,
// subscribe_ltp / quote / depth / orders and their unsubscribe twins,
// get_ltp, get_quotes, get_depth, get_orders, get_subscriptions, on_connect,
// on_disconnect, on_reconnect, on_error and remove_hook. The frames sent to
// the server are Python's: {"action": "authenticate", "api_key": ...},
// {"action": "subscribe", "symbols": [...], "mode": 1, "depth": 5},
// {"action": "unsubscribe", "symbols": [{"symbol", "exchange", "mode"}]},
// {"action": "subscribe_orders"} and {"action": "unsubscribe_orders"}. The
// caches, their nesting and the normalised quote and depth fields are
// Python's too.
//
// Threading (read this before using the feed from a NinjaScript):
//  - Every data callback (LTP, quote, depth, order update) runs on the socket
//    thread of the connection, never on the NinjaScript instrument thread or
//    the UI thread. Hooks run on the feed thread that delivers them (the
//    socket thread, the reconnect thread or a timer thread), with one
//    exception, as in Python: disconnect(), and close() which calls it,
//    deliver the disconnect hook (and any hook still queued) on the thread
//    that called them, before they return. Inside a NinjaScript that is the
//    thread running OnStateChange (State.Terminated), so a hook that can run
//    there must return quickly and must not block, wait for a run_async task,
//    or call TriggerCustomEvent or Dispatcher.Invoke.
//  - Callbacks and hooks are delivered one at a time, in the order things
//    happened. No SDK lock is held while user code runs, so a callback may
//    call any feed method.
//  - Keep callbacks short: the socket processes no ticks while one runs.
//  - Do not touch Close[0], series, Draw objects or NinjaTrader orders from a
//    callback. In a Strategy or Indicator, hand the work to the NinjaScript
//    thread with TriggerCustomEvent(o => { ... }, payload), which runs the
//    delegate with the bars and series of the script synchronised; or store
//    the value (lock, volatile or Interlocked) and read it in OnBarUpdate. The
//    get_ltp / get_quotes / get_depth / get_orders snapshots are thread-safe
//    copies and can be read from OnBarUpdate directly. An AddOn updates its
//    window through its Dispatcher (Dispatcher.InvokeAsync).
//  - connect() blocks until the server accepted the API key (up to about
//    10 s). Call it from OnStateChange (State.Realtime) or use connect_async;
//    call disconnect() (or close()) in State.Terminated.
//
// The NinjaTrader safety guard: with owner: this, connect() refuses (returns
// false, opens no socket) while the owner processes historical data and while
// the Playback connection is in use, exactly as every REST call is refused;
// allow_historical / allow_playback lift it. The automatic reconnect checks
// it before every attempt as well.
//
// Differences from Python 2.4.1:
//  - The disconnect hook reports the close code and reason of a server close
//    frame, as Python documents it. websocket-client 1.9.0, which Python uses,
//    hands the close frame to on_error and None to on_close, so Python 2.4.1
//    itself reports code None and the frame's repr as the reason there.
//  - The Windows WebSocket stack behind .NET Framework's ClientWebSocket
//    refuses the close codes 1012, 1013 and 1014 (registered after RFC 6455)
//    as invalid frames and aborts the socket. The OpenAlgo server closes with
//    1012 when the broker session changes, so such a close arrives as a lost
//    connection: code null, the error text as reason, no close frame sent
//    back. The reconnect and the replay are the same as Python's.
//  - The "error" field of the disconnect hook is the text of the transport
//    exception (Python passes the exception object); hooks get OAJson.
//  - ClientWebSocket cannot send WebSocket pings, so Python's ping_interval 20
//    / ping_timeout 10 has no exact twin: TCP keep-alive (20 s idle, 1 s
//    probes) is set on the ServicePoint ClientWebSocket connects through (the
//    http:// or https:// form of the feed URL), so the socket of the
//    connection carries it and a connection whose network path died ends; and
//    ClientWebSocket sends a keep-alive frame every 20 s. A server that stays
//    reachable but stops answering is not detected.
//  - get_depth reads a price, quantity or order count that Python's float()
//    or int() refuses (and a depth side or level that is not a list or a
//    dict) as 0, where Python raises from get_depth.
//  - close() also disconnects the feed (Python's close() leaves it running).
#region Using declarations
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
#endregion

namespace NinjaTrader.NinjaScript.AddOns.OpenAlgo
{
	/// <summary>
	/// The server rejected a feed request (Python FeedServerError): an API key the server
	/// refused, a subscription it did not accept, or any frame with "status": "error".
	/// Message is "CODE: text", as Python's str(error).
	/// </summary>
	public sealed class OAFeedServerError : Exception
	{
		private readonly OAJson rawCode;

		/// <summary>Creates the error for a server code and its message.</summary>
		/// <param name="code">The server's error code, e.g. "AUTHENTICATION_ERROR".</param>
		/// <param name="message">The server's message.</param>
		public OAFeedServerError(string code, string message)
			: this(OAJson.From(code), message)
		{
		}

		internal OAFeedServerError(OAJson code, string message)
			: base(OAJson.PyStr(code) + ": " + message)
		{
			rawCode = code == null ? new OAJson() : code.Clone();
			this.code = OAJson.PyStr(code);
			server_message = message;
		}

		/// <summary>The server's error code (Python error.code), e.g. "AUTHENTICATION_ERROR" or "SUBSCRIBE_REJECTED".</summary>
		public string code { get; private set; }

		/// <summary>The server's message (Python error.message).</summary>
		public string server_message { get; private set; }

		internal OAJson RawCode { get { return rawCode; } }
	}

	/// <summary>A Python exception the feed mirrors (TypeError, AttributeError, KeyError) while it processes a frame.</summary>
	internal sealed class OAFeedPyError : Exception
	{
		internal OAFeedPyError(string pyType, string message) : base(message)
		{
			PyType = pyType;
		}

		internal string PyType { get; private set; }
	}

	/// <summary>Python semantics the feed needs: truthiness, ==, hashing, format(), "in", [], .get().</summary>
	internal static class OAFeedPy
	{
		internal static OAJson Text(string s)
		{
			return OAJson.StringValue(s);
		}

		internal static OAJson Integer(long v)
		{
			return OAJson.From(v);
		}

		internal static bool IsStr(OAJson v, string s)
		{
			return v != null && v.IsString && v.Str() == s;
		}

		/// <summary>Python bool(value).</summary>
		internal static bool Truthy(OAJson v)
		{
			if (v == null)
				return false;
			switch (v.Type)
			{
				case OAJsonType.Null:
					return false;
				case OAJsonType.Bool:
					return v.Bool();
				case OAJsonType.Number:
					return v.Num() != 0.0;
				case OAJsonType.String:
					return v.Str().Length > 0;
				default:
					return v.Count > 0;
			}
		}

		/// <summary>The number Python would compare (1, 1.0 and True are equal), as text.</summary>
		internal static string NumKey(OAJson v)
		{
			if (v.IsBool)
				return v.Bool() ? "1" : "0";
			if (v.IsIntegerNumber)
			{
				long l;
				if (long.TryParse(v.Str(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out l))
					return l.ToString(CultureInfo.InvariantCulture);
				return v.Str();
			}
			double d = v.Num();
			if (!double.IsNaN(d) && !double.IsInfinity(d) && Math.Floor(d) == d && Math.Abs(d) < 9e15)
				return ((long)d).ToString(CultureInfo.InvariantCulture);
			return OANumbers.PyRepr(d);
		}

		/// <summary>Python a == b for JSON values.</summary>
		internal static bool Eq(OAJson a, OAJson b)
		{
			if (a == null || b == null)
				return a == b;
			bool an = a.IsNumber || a.IsBool;
			bool bn = b.IsNumber || b.IsBool;
			if (an || bn)
				return an && bn && NumKey(a) == NumKey(b);
			if (a.Type != b.Type)
				return false;
			switch (a.Type)
			{
				case OAJsonType.Null:
					return true;
				case OAJsonType.String:
					return a.Str() == b.Str();
				case OAJsonType.Array:
					if (a.Count != b.Count)
						return false;
					for (int i = 0; i < a.Count; i++)
						if (!Eq(a[i], b[i]))
							return false;
					return true;
				default:
					if (a.Count != b.Count)
						return false;
					foreach (KeyValuePair<string, OAJson> m in a.Members)
						if (!b.Has(m.Key) || !Eq(m.Value, b[m.Key]))
							return false;
					return true;
			}
		}

		/// <summary>A dictionary key equal for values Python hashes as equal. Lists and dicts are unhashable.</summary>
		internal static string HashKey(OAJson v)
		{
			switch (v.Type)
			{
				case OAJsonType.Null:
					return "z";
				case OAJsonType.Bool:
				case OAJsonType.Number:
					return "n" + NumKey(v);
				case OAJsonType.String:
					return "s" + v.Str();
				default:
					throw new OAFeedPyError("TypeError", "cannot use 'tuple' as a dict key (unhashable type: '" + OAJson.PyTypeName(v) + "')");
			}
		}

		/// <summary>The key of an (exchange, symbol) tuple.</summary>
		internal static string PairKey(OAJson exchange, OAJson symbol)
		{
			return HashKey(exchange) + "\u0000" + HashKey(symbol);
		}

		/// <summary>Python f"{value:&lt;width}": left aligned; None, lists and dicts cannot be formatted with a width.</summary>
		internal static string FormatLeft(OAJson v, int width)
		{
			switch (v.Type)
			{
				case OAJsonType.Null:
				case OAJsonType.Array:
				case OAJsonType.Object:
				{
					string t = OAJson.PyTypeName(v);
					throw new OAFeedPyError("TypeError", "unsupported format string passed to " + t + ".__format__");
				}
				case OAJsonType.Bool:
					// format(True, "<10") formats the int: "1"
					return (v.Bool() ? "1" : "0").PadRight(width);
				default:
					return OAJson.PyStr(v).PadRight(width);
			}
		}

		/// <summary>Python item in container, for a str item.</summary>
		internal static bool Contains(OAJson container, string item)
		{
			switch (container.Type)
			{
				case OAJsonType.Object:
					return container.Has(item);
				case OAJsonType.Array:
					foreach (OAJson e in container)
						if (IsStr(e, item))
							return true;
					return false;
				case OAJsonType.String:
					return container.Str().IndexOf(item, StringComparison.Ordinal) >= 0;
				default:
					throw new OAFeedPyError("TypeError", "argument of type '" + OAJson.PyTypeName(container) + "' is not a container or iterable");
			}
		}

		/// <summary>Python container[key], for a str key.</summary>
		internal static OAJson GetItem(OAJson container, string key)
		{
			switch (container.Type)
			{
				case OAJsonType.Object:
					if (container.Has(key))
						return container[key];
					throw new OAFeedPyError("KeyError", "'" + key + "'");
				case OAJsonType.Array:
					throw new OAFeedPyError("TypeError", "list indices must be integers or slices, not str");
				case OAJsonType.String:
					throw new OAFeedPyError("TypeError", "string indices must be integers, not 'str'");
				default:
					throw new OAFeedPyError("TypeError", "'" + OAJson.PyTypeName(container) + "' object is not subscriptable");
			}
		}

		/// <summary>Python d.get(key, def): def (which may be C# null for "no default given") when the key is missing.</summary>
		internal static OAJson Get(OAJson d, string key, OAJson def)
		{
			if (!d.IsObject)
				throw new OAFeedPyError("AttributeError", "'" + OAJson.PyTypeName(d) + "' object has no attribute 'get'");
			return d.Has(key) ? d[key] : def;
		}

		/// <summary>Python d.get(key): JSON null when missing.</summary>
		internal static OAJson GetOrNone(OAJson d, string key)
		{
			OAJson v = Get(d, key, null);
			return v ?? new OAJson();
		}

		/// <summary>Python for item in value.</summary>
		internal static List<OAJson> Iterate(OAJson v)
		{
			List<OAJson> items = new List<OAJson>();
			switch (v.Type)
			{
				case OAJsonType.Array:
					foreach (OAJson e in v)
						items.Add(e);
					return items;
				case OAJsonType.Object:
					foreach (string k in v.Keys)
						items.Add(Text(k));
					return items;
				case OAJsonType.String:
				{
					string s = v.Str();
					for (int i = 0; i < s.Length; i++)
						items.Add(Text(s.Substring(i, 1)));
					return items;
				}
				default:
					throw new OAFeedPyError("TypeError", "'" + OAJson.PyTypeName(v) + "' object is not iterable");
			}
		}

		/// <summary>Python mode == 1 / 2 / 3 for the mode of a frame (1.0 and True compare equal too); 0 otherwise.</summary>
		internal static int ModeOf(OAJson mode)
		{
			if (mode == null)
				return 0;
			if (mode.IsBool)
				return mode.Bool() ? 1 : 0;
			if (!mode.IsNumber)
				return 0;
			double d = mode.Num();
			if (d == 1.0) return 1;
			if (d == 2.0) return 2;
			if (d == 3.0) return 3;
			return 0;
		}

		/// <summary>float(value or 0), reading what Python's float() refuses as 0.0.</summary>
		internal static double ToFloat(OAJson v)
		{
			if (!Truthy(v))
				return 0.0;
			if (v.IsNumber || v.IsBool)
				return v.Num();
			if (v.IsString)
			{
				double d;
				if (OANumbers.TryParseLoose(Underscores(v.Str()), out d))
					return d;
			}
			return 0.0;
		}

		/// <summary>int(value or 0) as a JSON integer, reading what Python's int() refuses as 0.</summary>
		internal static OAJson ToInt(OAJson v)
		{
			if (!Truthy(v))
				return Integer(0);
			if (v.IsBool)
				return Integer(1);
			if (v.IsNumber)
			{
				if (v.IsIntegerNumber)
				{
					long l;
					if (long.TryParse(v.Str(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out l))
						return Integer(l);
					return OAJson.NumberRaw(v.Str(), 0);
				}
				return Integer(OANumbers.TruncateToLong(v.Num(), 0));
			}
			if (v.IsString)
			{
				long l;
				if (long.TryParse(Underscores(v.Str()).Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out l))
					return Integer(l);
			}
			return Integer(0);
		}

		// Python number literals in str allow one underscore between two digits ("1_000").
		private static string Underscores(string s)
		{
			if (s.IndexOf('_') < 0)
				return s;
			StringBuilder sb = new StringBuilder(s.Length);
			for (int i = 0; i < s.Length; i++)
			{
				char c = s[i];
				if (c == '_' && i > 0 && i + 1 < s.Length && char.IsDigit(s[i - 1]) && char.IsDigit(s[i + 1]))
					continue;
				sb.Append(c);
			}
			return sb.ToString();
		}
	}

	/// <summary>The market data the feed stores and hands to callbacks (Python _feed_ticks.py).</summary>
	internal static class OAFeedTicks
	{
		private static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

		// The quote fields in their order, each with the names the server may send it under.
		private static readonly string[][] QuoteSources =
		{
			new[] { "open", "open" },
			new[] { "high", "high" },
			new[] { "low", "low" },
			new[] { "close", "close" },
			new[] { "ltp", "ltp" },
			new[] { "volume", "volume" },
			new[] { "last_trade_quantity", "last_quantity", "last_trade_quantity" },
			new[] { "avg_trade_price", "average_price", "avg_trade_price" },
			new[] { "change", "change" },
			new[] { "change_percent", "change_percent" },
			new[] { "ltt", "ltt" },
			new[] { "total_buy_quantity", "total_buy_quantity" },
			new[] { "total_sell_quantity", "total_sell_quantity" },
			new[] { "oi", "oi" },
		};

		/// <summary>int(time.time() * 1000).</summary>
		internal static OAJson NowMs()
		{
			return OAFeedPy.Integer((long)Math.Floor((DateTime.UtcNow - Epoch).TotalMilliseconds));
		}

		/// <summary>The server's timestamp, or the local time in milliseconds when it sent none.</summary>
		internal static OAJson Timestamp(OAJson marketData)
		{
			OAJson v = OAFeedPy.Get(marketData, "timestamp", null);
			return v != null ? v.Clone() : NowMs();
		}

		/// <summary>The "data" of an LTP update: price, timestamp, and the last trade time if any.</summary>
		internal static OAJson LtpUpdate(OAJson marketData)
		{
			OAJson update = OAJson.NewObject();
			update.PutRaw("ltp", OAFeedPy.GetOrNone(marketData, "ltp").Clone());
			update.PutRaw("timestamp", Timestamp(marketData));
			// The last trade time arrives at the top level, or nested one level down.
			if (OAFeedPy.Contains(marketData, "ltt"))
			{
				update.PutRaw("ltt", marketData["ltt"].Clone());
			}
			else
			{
				OAJson inner = OAFeedPy.Get(marketData, "data", null) ?? OAJson.NewObject();
				if (OAFeedPy.Contains(inner, "ltt"))
					update.PutRaw("ltt", OAFeedPy.GetItem(OAFeedPy.GetItem(marketData, "data"), "ltt").Clone());
			}
			return update;
		}

		/// <summary>The "data" of a quote update: the quote fields (0 when the server left one out) and the timestamp.</summary>
		internal static OAJson QuoteUpdate(OAJson marketData)
		{
			OAJson update = OAJson.NewObject();
			foreach (string[] source in QuoteSources)
			{
				OAJson value = null;
				for (int i = 1; i < source.Length; i++)
				{
					if (OAFeedPy.Contains(marketData, source[i]))
					{
						value = OAFeedPy.GetItem(marketData, source[i]).Clone();
						break;
					}
				}
				update.PutRaw(source[0], value ?? OAFeedPy.Integer(0));
			}
			update.PutRaw("timestamp", Timestamp(marketData));
			return update;
		}

		/// <summary>The "data" of a depth update: price, timestamp and the two sides of the book.</summary>
		internal static OAJson DepthUpdate(OAJson marketData)
		{
			OAJson update = OAJson.NewObject();
			OAJson ltp = OAFeedPy.Get(marketData, "ltp", null);
			update.PutRaw("ltp", ltp != null ? ltp.Clone() : OAFeedPy.Integer(0));
			update.PutRaw("timestamp", Timestamp(marketData));
			OAJson depth = OAFeedPy.Get(marketData, "depth", null);
			if (depth != null)
			{
				update.PutRaw("depth", depth.Clone());
			}
			else
			{
				OAJson empty = OAJson.NewObject();
				empty.SetArray("buy");
				empty.SetArray("sell");
				update.PutRaw("depth", empty);
			}
			return update;
		}

		/// <summary>The clean market data update a data callback receives.</summary>
		internal static OAJson CallbackMessage(OAJson message, OAJson data)
		{
			OAJson m = OAJson.NewObject();
			m.PutRaw("type", OAFeedPy.Text("market_data"));
			m.PutRaw("symbol", OAFeedPy.GetItem(message, "symbol").Clone());
			m.PutRaw("exchange", OAFeedPy.GetItem(message, "exchange").Clone());
			m.PutRaw("mode", OAFeedPy.GetOrNone(message, "mode").Clone());
			m.PutRaw("data", data);
			return m;
		}

		/// <summary>The buy and sell levels side by side: the lines verbose level 2 prints.</summary>
		internal static List<string> DepthLadder(OAJson depthData)
		{
			OAJson depth = OAFeedPy.Get(depthData, "depth", null) ?? OAJson.NewObject();
			OAJson buy = OAFeedPy.Get(depth, "buy", null) ?? OAJson.NewArray();
			OAJson sell = OAFeedPy.Get(depth, "sell", null) ?? OAJson.NewArray();
			List<OAJson> buyLevels = OAFeedPy.Iterate(buy);
			List<OAJson> sellLevels = OAFeedPy.Iterate(sell);
			string heading = "Price".PadRight(10) + " " + "Qty".PadRight(10) + " " + "Orders".PadRight(8);
			List<string> lines = new List<string>();
			lines.Add("BUY".PadRight(30) + " | " + "SELL".PadRight(30));
			lines.Add(heading + " | " + heading);
			lines.Add(new string('-', 62));
			int rows = Math.Max(Math.Max(buyLevels.Count, sellLevels.Count), 1);
			for (int i = 0; i < rows; i++)
			{
				string[] sides = new string[2];
				for (int s = 0; s < 2; s++)
				{
					List<OAJson> levels = s == 0 ? buyLevels : sellLevels;
					OAJson level = i < levels.Count ? levels[i] : OAJson.NewObject();
					string price = Cell(level, "price");
					string quantity = Cell(level, "quantity");
					string orders = Cell(level, "orders");
					sides[s] = price.PadRight(10) + " " + quantity.PadRight(10) + " " + orders.PadRight(8);
				}
				lines.Add(sides[0] + " | " + sides[1]);
			}
			for (int i = 0; i < lines.Count; i++)
				lines[i] = "         " + lines[i];
			return lines;
		}

		private static string Cell(OAJson level, string name)
		{
			OAJson v = OAFeedPy.Get(level, name, null);
			return v == null ? "-" : OAJson.PyStr(v);
		}
	}

	/// <summary>
	/// The listeners of each hook event and the one path on which events reach them
	/// (Python _feed_hooks.HookRegistry). Post queues an event and Drain delivers what is
	/// queued; only one thread delivers at a time, so events reach the listeners one at a
	/// time and in the order they were posted. No lock is held while a listener runs.
	/// </summary>
	internal sealed class OAFeedHooks
	{
		private sealed class Item
		{
			internal string Event;
			internal object[] Args;
			internal Func<bool> StillCurrent;
			internal Action<object[]> Unheard;
		}

		private readonly object sync = new object();
		private readonly Dictionary<string, Delegate[]> listeners = new Dictionary<string, Delegate[]>();
		private readonly Queue<Item> queue = new Queue<Item>();
		private readonly Action<string, Exception, object[]> onFailure;
		private bool delivering;

		internal OAFeedHooks(string[] events, Action<string, Exception, object[]> onFailure)
		{
			foreach (string e in events)
				listeners[e] = new Delegate[0];
			this.onFailure = onFailure;
		}

		internal void Add(string ev, Delegate callback)
		{
			if (callback == null)
				throw new ArgumentNullException("callback", "on_" + ev + " expects a callable, got NoneType");
			lock (sync)
			{
				Delegate[] old = listeners[ev];
				Delegate[] grown = new Delegate[old.Length + 1];
				Array.Copy(old, grown, old.Length);
				grown[old.Length] = callback;
				listeners[ev] = grown;
			}
		}

		internal bool Remove(Delegate callback)
		{
			bool removed = false;
			lock (sync)
			{
				List<string> events = new List<string>(listeners.Keys);
				foreach (string ev in events)
				{
					Delegate[] old = listeners[ev];
					List<Delegate> kept = new List<Delegate>(old.Length);
					foreach (Delegate d in old)
						if (!Equals(d, callback))
							kept.Add(d);
					if (kept.Count != old.Length)
						removed = true;
					listeners[ev] = kept.ToArray();
				}
			}
			return removed;
		}

		/// <summary>
		/// Queues an event. stillCurrent, when given, is asked before each listener: once it
		/// answers false the remaining listeners are skipped. unheard, when given, receives
		/// the arguments instead when no listener is registered (now, or by the event's turn).
		/// </summary>
		internal void Post(string ev, object[] args, Func<bool> stillCurrent, Action<object[]> unheard)
		{
			bool heard;
			lock (sync)
			{
				heard = listeners[ev].Length > 0;
				if (heard)
					queue.Enqueue(new Item { Event = ev, Args = args, StillCurrent = stillCurrent, Unheard = unheard });
			}
			if (!heard && unheard != null)
				unheard(args);
		}

		/// <summary>Delivers the queued events, unless another thread is already doing so.</summary>
		internal void Drain()
		{
			lock (sync)
			{
				if (delivering)
					return;
				delivering = true;
			}
			try
			{
				while (true)
				{
					Item item;
					Delegate[] ls;
					lock (sync)
					{
						if (queue.Count == 0)
						{
							delivering = false;
							return;
						}
						item = queue.Dequeue();
						ls = listeners[item.Event];
					}
					if (ls.Length > 0 || item.Unheard == null)
						Deliver(item, ls);
					else
						item.Unheard(item.Args);
				}
			}
			catch
			{
				lock (sync)
					delivering = false;
				throw;
			}
		}

		private void Deliver(Item item, Delegate[] ls)
		{
			foreach (Delegate listener in ls)
			{
				if (item.StillCurrent != null && !item.StillCurrent())
					return;
				try
				{
					// every listener gets its own copy: one cannot alter what the next receives
					Invoke(listener, FreshCopy(item.Args));
				}
				catch (Exception exc)
				{
					try
					{
						onFailure(item.Event, exc, item.Args);
					}
					catch (Exception)
					{
					}
				}
			}
		}

		private static object[] FreshCopy(object[] args)
		{
			object[] copy = new object[args.Length];
			for (int i = 0; i < args.Length; i++)
			{
				OAJson j = args[i] as OAJson;
				copy[i] = j != null ? j.Clone() : args[i];
			}
			return copy;
		}

		private static void Invoke(Delegate listener, object[] args)
		{
			Action<OAJson> one = listener as Action<OAJson>;
			if (one != null)
			{
				one((OAJson)args[0]);
				return;
			}
			Action<Exception, OAJson> two = listener as Action<Exception, OAJson>;
			if (two != null)
			{
				two((Exception)args[0], (OAJson)args[1]);
				return;
			}
			listener.DynamicInvoke(args);
		}
	}

	/// <summary>
	/// Takes every error the feed catches to the error hooks, or writes it to the log when
	/// no error hook is registered (Python _feed_errors.ErrorReporter). In the log, a
	/// failing tick callback (LTP, quote, depth) is written once and then only counted for
	/// a window of seconds per callback and exception type.
	/// </summary>
	internal sealed class OAFeedErrors
	{
		private readonly OAFeedHooks hooks;
		private readonly Func<double> window;
		private readonly Action<string> write;
		private readonly object sync = new object();
		private readonly Dictionary<string, int> skipped = new Dictionary<string, int>();

		internal OAFeedErrors(OAFeedHooks hooks, Func<double> window, Action<string> write)
		{
			this.hooks = hooks;
			this.window = window;
			this.write = write;
		}

		internal void Report(Exception error, OAJson context)
		{
			hooks.Post("error", new object[] { error, context }, null, args => Log(error, context));
			hooks.Drain();
		}

		internal static string TypeName(Exception error)
		{
			OAFeedPyError py = error as OAFeedPyError;
			return py != null ? py.PyType : error.GetType().Name;
		}

		internal void Log(Exception error, OAJson context)
		{
			OAJson cb = context["callback"];
			string callback = cb.IsString ? cb.Str() : null;
			bool rateLimited = OAFeedPy.IsStr(context["kind"], "callback")
				&& (callback == "ltp" || callback == "quote" || callback == "depth");
			string typeName = TypeName(error);
			if (rateLimited && !OpenWindow(callback, typeName))
				return;
			string line = "OpenAlgo feed: " + Describe(context) + ": " + typeName + ": " + error.Message;
			if (!(error is OAFeedPyError) && !string.IsNullOrEmpty(error.StackTrace))
				line += Environment.NewLine + error.StackTrace;
			write(line);
		}

		private bool OpenWindow(string callback, string typeName)
		{
			string key = callback + "\u0000" + typeName;
			lock (sync)
			{
				int n;
				if (skipped.TryGetValue(key, out n))
				{
					skipped[key] = n + 1;
					return false;
				}
				skipped[key] = 0;
			}
			double seconds = window();
			Thread t = new Thread(() =>
			{
				try
				{
					Thread.Sleep(OAFeedTiming.Ms(seconds));
				}
				catch (Exception)
				{
				}
				CloseWindow(key, callback, typeName, seconds);
			});
			t.IsBackground = true;
			t.Name = "OpenAlgo feed error window";
			t.Start();
			return true;
		}

		private void CloseWindow(string key, string callback, string typeName, double seconds)
		{
			int n;
			lock (sync)
			{
				if (!skipped.TryGetValue(key, out n))
					n = 0;
				skipped.Remove(key);
			}
			if (n > 0)
			{
				write("OpenAlgo feed: " + n.ToString(CultureInfo.InvariantCulture) + " more " + typeName + " in the "
					+ callback + " callback in the last " + OANumbers.NumStr(seconds) + " s were not logged");
			}
		}

		private static string Describe(OAJson context)
		{
			OAJson kind = context["kind"];
			if (OAFeedPy.IsStr(kind, "callback"))
				return "unhandled exception in the " + OAJson.PyStr(context["callback"]) + " callback";
			if (OAFeedPy.IsStr(kind, "hook"))
				return "unhandled exception in an " + OAJson.PyStr(context["callback"]) + " hook";
			if (OAFeedPy.IsStr(kind, "authentication"))
				return "the server rejected the API key";
			if (OAFeedPy.IsStr(kind, "server"))
				return "the server reported an error";
			return "a message from the server could not be processed";
		}
	}

	/// <summary>Which subscriptions the server accepted after a replay (Python _feed_replay.ReplayTracker).</summary>
	internal sealed class OAFeedReplayTracker
	{
		private static readonly string[] Keys = { "ltp", "quote", "depth" };
		private readonly Dictionary<string, List<OAJson[]>> waiting = new Dictionary<string, List<OAJson[]>>();
		private bool ordersWaiting;
		private readonly OAJson accepted;

		internal OAFeedReplayTracker(OAJson requested)
		{
			foreach (string key in Keys)
			{
				List<OAJson[]> list = new List<OAJson[]>();
				foreach (OAJson entry in requested[key])
					list.Add(new[] { entry["exchange"].Clone(), entry["symbol"].Clone() });
				waiting[key] = list;
			}
			ordersWaiting = OAFeedPy.Truthy(requested["orders"]);
			accepted = OAJson.NewObject();
			accepted.SetArray("ltp");
			accepted.SetArray("quote");
			accepted.SetArray("depth");
			accepted.PutRaw("orders", OAJson.BoolValue(false));
		}

		/// <summary>The accepted subscriptions, in the get_subscriptions() format.</summary>
		internal OAJson Accepted { get { return accepted; } }

		/// <summary>True once every instrument (and the order stream when requested) has been answered.</summary>
		internal bool Done
		{
			get
			{
				if (ordersWaiting)
					return false;
				foreach (string key in Keys)
					if (waiting[key].Count > 0)
						return false;
				return true;
			}
		}

		/// <summary>Takes in a reply of type "subscribe".</summary>
		internal void SubscribeReply(OAJson reply)
		{
			OAJson entries = OAFeedPy.Get(reply, "subscriptions", null);
			if (!OAFeedPy.Truthy(entries))
				return;
			foreach (OAJson entry in OAFeedPy.Iterate(entries))
			{
				OAJson[] instrument = { OAFeedPy.GetOrNone(entry, "exchange"), OAFeedPy.GetOrNone(entry, "symbol") };
				string key = AnsweredKey(instrument, OAFeedPy.Get(entry, "mode", null));
				if (key == null)
					continue;
				List<OAJson[]> list = waiting[key];
				list.RemoveAt(IndexOf(list, instrument));
				if (OAFeedPy.IsStr(OAFeedPy.GetOrNone(entry, "status"), "success"))
				{
					OAJson a = accepted[key].AddObject();
					a.PutRaw("symbol", instrument[1].Clone());
					a.PutRaw("exchange", instrument[0].Clone());
				}
			}
		}

		/// <summary>Takes in a reply of type "subscribe_orders".</summary>
		internal void OrdersReply(OAJson reply)
		{
			if (ordersWaiting)
			{
				ordersWaiting = false;
				accepted.PutRaw("orders", OAJson.BoolValue(OAFeedPy.IsStr(OAFeedPy.GetOrNone(reply, "status"), "success")));
			}
		}

		/// <summary>What the server has not answered yet, in the get_subscriptions() format.</summary>
		internal OAJson Unanswered()
		{
			OAJson result = OAJson.NewObject();
			foreach (string key in Keys)
			{
				OAJson list = result.SetArray(key);
				foreach (OAJson[] pair in waiting[key])
				{
					OAJson e = list.AddObject();
					e.PutRaw("symbol", pair[1].Clone());
					e.PutRaw("exchange", pair[0].Clone());
				}
			}
			result.PutRaw("orders", OAJson.BoolValue(ordersWaiting));
			return result;
		}

		private static int IndexOf(List<OAJson[]> list, OAJson[] instrument)
		{
			for (int i = 0; i < list.Count; i++)
				if (OAFeedPy.Eq(list[i][0], instrument[0]) && OAFeedPy.Eq(list[i][1], instrument[1]))
					return i;
			return -1;
		}

		// The mode an entry answers, or null. The server names the mode only on an accepted
		// entry; a refused one counts for the first mode still waiting for that instrument.
		private string AnsweredKey(OAJson[] instrument, OAJson mode)
		{
			if (mode != null && !mode.IsNull)
			{
				string key = KeyByLabel(OAJson.PyStr(mode).ToLowerInvariant());
				return key != null && IndexOf(waiting[key], instrument) >= 0 ? key : null;
			}
			foreach (string key in Keys)
				if (IndexOf(waiting[key], instrument) >= 0)
					return key;
			return null;
		}

		private static string KeyByLabel(string label)
		{
			switch (label)
			{
				case "ltp":
				case "1":
					return "ltp";
				case "quote":
				case "2":
					return "quote";
				case "depth":
				case "3":
					return "depth";
				default:
					return null;
			}
		}
	}

	/// <summary>A replay whose replies the feed awaits before it fires the reconnect hook.</summary>
	internal sealed class OAFeedPendingReplay
	{
		internal OAFeedReplayTracker Tracker;
		internal OAJson Payload;
		internal Func<bool> StillLive;
	}

	/// <summary>Where the connection of the feed stands (Python _feed_state.Phase).</summary>
	internal enum OAFeedPhase
	{
		/// <summary>No socket: never connected, between attempts, or dropped and not retried.</summary>
		Idle,
		/// <summary>No socket, and disconnect() asked for none: attempts are refused.</summary>
		Stopped,
		/// <summary>A socket is being opened.</summary>
		Connecting,
		/// <summary>The socket is open and the API key was sent.</summary>
		Open,
		/// <summary>The server accepted the API key.</summary>
		Live
	}

	/// <summary>The connection state, replaced as a whole with the state lock held (Python _feed_state.Link).</summary>
	internal sealed class OAFeedLink
	{
		internal readonly OAFeedPhase Phase;
		internal readonly long Seq;
		internal readonly bool Restoring;

		internal OAFeedLink(OAFeedPhase phase, long seq, bool restoring)
		{
			Phase = phase;
			Seq = seq;
			Restoring = restoring;
		}

		/// <summary>The socket is open.</summary>
		internal bool Connected { get { return Phase == OAFeedPhase.Open || Phase == OAFeedPhase.Live; } }

		/// <summary>The socket is open and the server accepted the API key.</summary>
		internal bool Live { get { return Phase == OAFeedPhase.Live; } }
	}

	/// <summary>How long the feed waits, in seconds (Python _feed_state.Timing). The one seam for tests.</summary>
	internal sealed class OAFeedTiming
	{
		internal double poll = 0.1;
		internal double connect = 5;
		internal double authenticate = 5;
		internal double disconnect = 2;
		internal double[] backoff = { 1, 2, 5, 10, 30, 60 };
		internal double backoff_slice = 0.2;
		internal double replay_ack = 10;
		internal double error_log = 10;

		internal static int Ms(double seconds)
		{
			if (double.IsNaN(seconds) || seconds <= 0)
				return 0;
			double ms = seconds * 1000.0;
			return ms >= int.MaxValue ? int.MaxValue : (int)Math.Ceiling(ms);
		}
	}

	/// <summary>
	/// One WebSocket connection on its own background thread (the part of Python's
	/// websocket-client WebSocketApp the feed uses): open, receive, send, close. Events are
	/// reported through the four callbacks on the socket's thread.
	/// </summary>
	internal sealed class OAFeedSocket
	{
		// WEB_SOCKET_E_INVALID_DATA of websocket.dll: also the answer to close codes 1012 to 1014
		private const int InvalidFrame = unchecked((int)0x83760002);

		internal readonly string Url;
		internal Thread Worker;

		private readonly Action<OAFeedSocket> onOpen;
		private readonly Action<OAFeedSocket, string> onMessage;
		private readonly Action<OAFeedSocket, Exception> onError;
		private readonly Action<OAFeedSocket, int?, string> onClose;
		private readonly Action<string> fatal;
		private readonly object sync = new object();
		private readonly object sendLock = new object();
		private readonly CancellationTokenSource connecting = new CancellationTokenSource();
		private readonly ManualResetEvent finished = new ManualResetEvent(false);
		private ClientWebSocket ws;
		private volatile bool closeRequested;
		private int tornDown;

		internal OAFeedSocket(string url, Action<OAFeedSocket> onOpen, Action<OAFeedSocket, string> onMessage,
			Action<OAFeedSocket, Exception> onError, Action<OAFeedSocket, int?, string> onClose, Action<string> fatal)
		{
			Url = url;
			this.onOpen = onOpen;
			this.onMessage = onMessage;
			this.onError = onError;
			this.onClose = onClose;
			this.fatal = fatal;
		}

		/// <summary>The text of an exception, with the innermost cause (as Python's str(error) names the cause).</summary>
		internal static string ErrorText(Exception e)
		{
			if (e == null)
				return "";
			AggregateException agg = e as AggregateException;
			if (agg != null && agg.InnerExceptions.Count == 1)
				e = agg.InnerExceptions[0];
			string text = e.Message;
			WebSocketException wse = e as WebSocketException;
			if (wse != null && wse.NativeErrorCode == InvalidFrame)
				text += " (Windows refuses some frames, among them the close codes 1012 to 1014 a server sends when it restarts or renews the broker session)";
			Exception inner = e.InnerException;
			while (inner != null && inner.InnerException != null)
				inner = inner.InnerException;
			if (inner != null && !string.IsNullOrEmpty(inner.Message) && inner.Message != text)
				text += " (" + inner.Message + ")";
			return text;
		}

		/// <summary>The thread body (Python run_forever).</summary>
		internal void RunForever()
		{
			try
			{
				RunCore();
			}
			catch (Exception e)
			{
				try
				{
					fatal("WebSocket thread failed: " + ErrorText(e));
				}
				catch (Exception)
				{
				}
			}
			finally
			{
				finished.Set();
			}
		}

		// Python's websocket-client parses the URL before its loop and lets the thread end
		// with the exception, without calling on_error or on_close.
		private static string CheckUrl(string url, out Uri uri)
		{
			uri = null;
			int colon = url == null ? -1 : url.IndexOf(':');
			if (colon < 0)
				return "url is invalid";
			string scheme = url.Substring(0, colon);
			if (scheme != "ws" && scheme != "wss")
				return "scheme " + scheme + " is invalid";
			if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || string.IsNullOrEmpty(uri.Host))
			{
				uri = null;
				return "hostname is invalid";
			}
			return null;
		}

		private void RunCore()
		{
			Uri uri;
			string bad = CheckUrl(Url, out uri);
			if (bad != null)
			{
				fatal("WebSocket thread failed: " + bad + ": " + Url);
				return;
			}
			ClientWebSocket socket;
			try
			{
				OAHttp.EnsureTls();
				Tune(uri);
				socket = new ClientWebSocket();
				socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
			}
			catch (Exception e)
			{
				Callback(() => onError(this, e));
				Teardown(null, null);
				return;
			}
			try
			{
				socket.Options.SetRequestHeader("Origin", Origin(uri));
			}
			catch (Exception)
			{
				// the handshake works without it
			}
			lock (sync)
				ws = socket;
			if (closeRequested)
			{
				Teardown(null, null);
				return;
			}
			try
			{
				socket.ConnectAsync(uri, connecting.Token).GetAwaiter().GetResult();
			}
			catch (Exception e)
			{
				Callback(() => onError(this, e));
				Teardown(null, null);
				return;
			}
			Callback(() => onOpen(this));
			Receive(socket);
		}

		// websocket-client: "Origin: http://host:port" (https for wss), the port left out for 80 and 443
		private static string Origin(Uri uri)
		{
			string host = uri.Host;
			int port = uri.Port;
			string hostport = (port == 80 || port == 443 || port < 0) ? host : host + ":" + port.ToString(CultureInfo.InvariantCulture);
			return (uri.Scheme == "wss" ? "https://" : "http://") + hostport;
		}

		// TCP keep-alive in place of the WebSocket ping Python sends every 20 s. .NET
		// Framework's ClientWebSocket opens its connection as an HttpWebRequest to the
		// http:// (https:// for wss://) form of the URL, so the ServicePoint it uses is the
		// one of that URL, not of the ws:// URL itself. Set before ConnectAsync, the
		// keep-alive reaches the socket of the connection (SO_KEEPALIVE, checked by the
		// feed test).
		internal static Uri ServicePointUri(Uri uri)
		{
			UriBuilder b = new UriBuilder(uri);
			b.Scheme = uri.Scheme == "wss" ? Uri.UriSchemeHttps : Uri.UriSchemeHttp;
			return b.Uri;
		}

		private static void Tune(Uri uri)
		{
			try
			{
				ServicePoint sp = ServicePointManager.FindServicePoint(ServicePointUri(uri));
				sp.SetTcpKeepAlive(true, 20000, 1000);
				if (sp.ConnectionLimit < 64)
					sp.ConnectionLimit = 64;
			}
			catch (Exception)
			{
				// tuning is optional
			}
		}

		private void Receive(ClientWebSocket socket)
		{
			byte[] buffer = new byte[16384];
			MemoryStream message = new MemoryStream();
			UTF8Encoding utf8 = new UTF8Encoding(false, true);
			while (true)
			{
				WebSocketReceiveResult r;
				try
				{
					r = socket.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None).GetAwaiter().GetResult();
				}
				catch (Exception e)
				{
					if (!closeRequested)
						Callback(() => onError(this, e));
					Teardown(null, null);
					return;
				}
				if (r.MessageType == WebSocketMessageType.Close)
				{
					int? code = null;
					string reason = null;
					if (r.CloseStatus.HasValue && r.CloseStatus.Value != WebSocketCloseStatus.Empty)
					{
						code = (int)r.CloseStatus.Value;
						reason = r.CloseStatusDescription ?? "";
					}
					ReplyClose(socket);
					Teardown(code, reason);
					return;
				}
				message.Write(buffer, 0, r.Count);
				if (!r.EndOfMessage)
					continue;
				string text;
				try
				{
					text = utf8.GetString(message.GetBuffer(), 0, (int)message.Length);
				}
				catch (Exception e)
				{
					Callback(() => onError(this, e));
					Teardown(null, null);
					return;
				}
				message.SetLength(0);
				Callback(() => onMessage(this, text));
			}
		}

		// The answer to the server's close frame: 1000 and no reason, as websocket-client sends.
		private void ReplyClose(ClientWebSocket socket)
		{
			try
			{
				if (socket.State == WebSocketState.CloseReceived)
				{
					lock (sendLock)
					{
						using (CancellationTokenSource t = new CancellationTokenSource(3000))
							socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", t.Token).GetAwaiter().GetResult();
					}
				}
			}
			catch (Exception)
			{
			}
		}

		// websocket-client _callback: an exception a callback raises goes to on_error.
		private void Callback(Action a)
		{
			try
			{
				a();
			}
			catch (Exception e)
			{
				try
				{
					onError(this, e);
				}
				catch (Exception)
				{
				}
			}
		}

		private void Teardown(int? code, string reason)
		{
			if (Interlocked.Exchange(ref tornDown, 1) != 0)
				return;
			ClientWebSocket socket;
			lock (sync)
				socket = ws;
			if (socket != null)
			{
				try
				{
					socket.Abort();
				}
				catch (Exception)
				{
				}
				try
				{
					socket.Dispose();
				}
				catch (Exception)
				{
				}
			}
			Callback(() => onClose(this, code, reason));
		}

		/// <summary>Sends one text frame (Python ws.send). Throws when the socket is not open.</summary>
		internal void Send(string text)
		{
			ClientWebSocket socket;
			lock (sync)
				socket = ws;
			if (socket == null || Volatile.Read(ref tornDown) != 0 || socket.State != WebSocketState.Open)
				throw new InvalidOperationException("Connection is already closed.");
			byte[] bytes = Encoding.UTF8.GetBytes(text);
			lock (sendLock)
			{
				using (CancellationTokenSource t = new CancellationTokenSource(10000))
					socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, t.Token).GetAwaiter().GetResult();
			}
		}

		/// <summary>
		/// Python WebSocketApp.close(): sends the close frame (1000, no reason) and lets the
		/// server answer it; an attempt still connecting is cancelled. wait: block until the
		/// socket thread has finished (up to 3 s, then the socket is aborted).
		/// </summary>
		internal void Close(bool wait)
		{
			closeRequested = true;
			try
			{
				connecting.Cancel();
			}
			catch (Exception)
			{
			}
			ClientWebSocket socket;
			lock (sync)
				socket = ws;
			if (socket == null)
				return;
			try
			{
				WebSocketState st = socket.State;
				if (st == WebSocketState.Open || st == WebSocketState.CloseReceived)
				{
					lock (sendLock)
					{
						using (CancellationTokenSource t = new CancellationTokenSource(3000))
							socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", t.Token).GetAwaiter().GetResult();
					}
				}
			}
			catch (Exception)
			{
			}
			Thread worker = Worker;
			if (wait && worker != null && worker != Thread.CurrentThread && worker.IsAlive)
			{
				if (!finished.WaitOne(3000))
					Abort(socket);
			}
			else
			{
				// a server that never answers the close frame does not keep the thread alive
				Task.Delay(3000).ContinueWith(_ =>
				{
					if (!finished.WaitOne(0))
						Abort(socket);
				});
			}
		}

		private static void Abort(ClientWebSocket socket)
		{
			try
			{
				socket.Abort();
			}
			catch (Exception)
			{
			}
		}
	}

	public partial class api
	{
		private const int FeedOrderHistory = 500;
		private static readonly string[] FeedModeLabels = { null, "LTP", "Quote", "Depth" };
		private static readonly string[] FeedModeKeys = { null, "ltp", "quote", "depth" };

		// _feed_state_lock guards _feed_link, _feed_ws, _feed_ws_thread and the requested
		// subscriptions, and is held while their frames are sent, so a request cannot
		// overtake a replay. It is never held while user code runs.
		private readonly object _feed_state_lock = new object();
		// Python self.lock: guards the caches and the order history.
		private readonly object _feed_data_lock = new object();
		private readonly object _feed_reconnect_lock = new object();
		// pulsed on every change of _feed_link, so the waits of connect() wake at once
		private readonly object _feed_signal = new object();

		private volatile OAFeedLink _feed_link = new OAFeedLink(OAFeedPhase.Idle, 0, false);
		private volatile OAFeedSocket _feed_ws;
		private volatile Thread _feed_ws_thread;
		private Exception _feed_transport_error;
		private OAFeedPendingReplay _feed_replay;
		private Thread _feed_reconnect_thread;
		internal OAFeedTiming _feed_timing = new OAFeedTiming();
		private OAFeedHooks _feed_hooks;
		private OAFeedErrors _feed_errors;

		// requested subscriptions per mode (1..3): (exchange, symbol) key -> {"symbol", "exchange"}
		private readonly OAJson[] _feed_subs = { null, OAJson.NewObject(), OAJson.NewObject(), OAJson.NewObject() };
		private bool _feed_orders_subscribed;

		// latest values: "EXCHANGE:SYMBOL" -> data
		private readonly OAJson _feed_ltp_data = OAJson.NewObject();
		private readonly OAJson _feed_quotes_data = OAJson.NewObject();
		private readonly OAJson _feed_depth_data = OAJson.NewObject();
		private readonly List<OAJson> _feed_order_data = new List<OAJson>();

		private volatile Action<OAJson> _feed_ltp_callback;
		private volatile Action<OAJson> _feed_quote_callback;
		private volatile Action<OAJson> _feed_depth_callback;
		private volatile Action<OAJson> _feed_order_callback;

		partial void _feed_init()
		{
			_feed_hooks = new OAFeedHooks(new[] { "connect", "disconnect", "reconnect", "error" }, _feed_hook_failed);
			_feed_errors = new OAFeedErrors(_feed_hooks, () => _feed_timing.error_log, _feed_write);
		}

		partial void _feed_close()
		{
			disconnect();
		}

		// ------------------------------------------------------------------
		// Python attributes
		// ------------------------------------------------------------------

		/// <summary>True while the WebSocket is open (Python connected).</summary>
		public bool connected { get { return _feed_link.Connected; } }

		/// <summary>True while the WebSocket is open and the server accepted the API key (Python authenticated).</summary>
		public bool authenticated { get { return _feed_link.Live; } }

		/// <summary>The connection state: "idle", "stopped", "connecting", "open" or "live".</summary>
		public string feed_state { get { return _feed_link.Phase.ToString().ToLowerInvariant(); } }

		/// <summary>The LTP data callback (Python ltp_callback); set by subscribe_ltp. Runs on the feed thread.</summary>
		public Action<OAJson> ltp_callback
		{
			get { return _feed_ltp_callback; }
			set { _feed_ltp_callback = value; }
		}

		/// <summary>The quote data callback (Python quote_callback); set by subscribe_quote. Runs on the feed thread.</summary>
		public Action<OAJson> quote_callback
		{
			get { return _feed_quote_callback; }
			set { _feed_quote_callback = value; }
		}

		/// <summary>The depth data callback (Python depth_callback); set by subscribe_depth. Runs on the feed thread.</summary>
		public Action<OAJson> depth_callback
		{
			get { return _feed_depth_callback; }
			set { _feed_depth_callback = value; }
		}

		/// <summary>The order-update callback (Python order_callback); set by subscribe_orders. Runs on the feed thread.</summary>
		public Action<OAJson> order_callback
		{
			get { return _feed_order_callback; }
			set { _feed_order_callback = value; }
		}

		/// <summary>A copy of the LTP cache (Python ltp_data): {"EXCHANGE:SYMBOL": {"price": ..., "timestamp": ...}}.</summary>
		public OAJson ltp_data { get { lock (_feed_data_lock) return _feed_ltp_data.Clone(); } }

		/// <summary>A copy of the quote cache (Python quotes_data): {"EXCHANGE:SYMBOL": {quote fields, "timestamp"}}.</summary>
		public OAJson quotes_data { get { lock (_feed_data_lock) return _feed_quotes_data.Clone(); } }

		/// <summary>A copy of the depth cache (Python depth_data): {"EXCHANGE:SYMBOL": {"ltp", "timestamp", "depth": {"buy": [...], "sell": [...]}}}.</summary>
		public OAJson depth_data { get { lock (_feed_data_lock) return _feed_depth_data.Clone(); } }

		/// <summary>A copy of the order updates received (Python order_data), most recent first, at most 500.</summary>
		public OAJson order_data
		{
			get
			{
				lock (_feed_data_lock)
				{
					OAJson a = OAJson.NewArray();
					foreach (OAJson o in _feed_order_data)
						a.AppendRaw(o.Clone());
					return a;
				}
			}
		}

		// ------------------------------------------------------------------
		// Hooks
		// ------------------------------------------------------------------

		/// <summary>
		/// Registers a hook for "the feed is usable": it fires once for every connection,
		/// automatic reconnects included, when the server has accepted the API key and the
		/// requested subscriptions have been sent. Receives {"event": "connect", "seq":
		/// &lt;connection number&gt;, "url": ..., "reconnect": &lt;true when this connection restores
		/// a lost session&gt;, "broker": ..., "user_id": ...}. Hooks are delivered one at a time,
		/// in the order things happened, on a feed thread (see the file header); they must
		/// return quickly. Returns the callback.
		/// </summary>
		/// <param name="callback">The hook; it receives its own copy of the payload.</param>
		public Action<OAJson> on_connect(Action<OAJson> callback)
		{
			_feed_hooks.Add("connect", callback);
			return callback;
		}

		/// <summary>
		/// Registers a hook for "the feed is down": once for every connection the server had
		/// accepted, whether the socket dropped or disconnect() was called. Receives
		/// {"event": "disconnect", "seq", "url", "code": &lt;close code or null&gt;, "reason":
		/// &lt;close reason, else the transport error text&gt;, "error": &lt;transport error text, null
		/// for a clean close&gt;, "requested": &lt;true when disconnect() caused it&gt;,
		/// "will_reconnect": &lt;true when the SDK reconnects by itself&gt;}. connected is already
		/// false. A close with code 1012 to 1014 (the OpenAlgo server sends 1012 when the broker
		/// session changes) arrives as a lost connection with code null: Windows refuses those
		/// codes. When disconnect() or close() causes it, the hook runs on the thread that called
		/// them, before they return (as in Python): in a NinjaScript that is OnStateChange, so
		/// it must not block or call TriggerCustomEvent. Returns the callback.
		/// </summary>
		/// <param name="callback">The hook.</param>
		public Action<OAJson> on_disconnect(Action<OAJson> callback)
		{
			_feed_hooks.Add("disconnect", callback);
			return callback;
		}

		/// <summary>
		/// Registers a hook for "the session is restored": after a lost connection, a new one
		/// is up and the server has answered the replay of the requested subscriptions (or 10
		/// seconds passed without an answer). It follows the connect hooks of that connection.
		/// Receives the connect payload with "event": "reconnect" plus "subscriptions": what the
		/// server accepted, in the get_subscriptions() format. The server does not replay the
		/// ticks and order updates that were missed: resynchronise here. Returns the callback.
		/// </summary>
		/// <param name="callback">The hook.</param>
		public Action<OAJson> on_reconnect(Action<OAJson> callback)
		{
			_feed_hooks.Add("reconnect", callback);
			return callback;
		}

		/// <summary>
		/// Registers a hook that receives every error the feed catches; the feed stays up.
		/// Called as callback(error, context). context["kind"] is "callback" (a data callback
		/// threw; context["callback"] is "ltp", "quote", "depth" or "order" and
		/// context["message"] the server message), "hook" (a hook threw), "frame" (a frame
		/// could not be processed; context["message"] is the raw text), "authentication" (the
		/// server refused the API key) or "server" (the server rejected something else; error
		/// is an <see cref="OAFeedServerError"/>, context["code"] the server code, and a
		/// subscribe or unsubscribe reply adds context["rejected"]). Every context carries
		/// "seq". Without an error hook the errors are written to the log (always shown).
		/// Returns the callback.
		/// </summary>
		/// <param name="callback">The hook.</param>
		public Action<Exception, OAJson> on_error(Action<Exception, OAJson> callback)
		{
			_feed_hooks.Add("error", callback);
			return callback;
		}

		/// <summary>Removes a callback registered with on_connect, on_disconnect, on_reconnect or on_error. True if it was registered.</summary>
		/// <param name="callback">The registered delegate.</param>
		public bool remove_hook(Delegate callback)
		{
			return _feed_hooks.Remove(callback);
		}

		// ------------------------------------------------------------------
		// Connection
		// ------------------------------------------------------------------

		/// <summary>
		/// Connects to the WebSocket server (ws_url) and authenticates with the API key. Returns
		/// true when the server accepted the key; true at once when already connected. Blocks
		/// up to about 10 s (see connect_async). The requested subscriptions are sent as soon
		/// as the key is accepted. With auto_reconnect, a connection that drops (or a first
		/// attempt that fails) is retried with backoff 1, 2, 5, 10, 30, 60 s. Refused (false,
		/// no socket) while the safety guard blocks the owner (historical or Playback).
		/// </summary>
		public bool connect()
		{
			if (_closed)
			{
				_log(0, "ERROR", "Feed connection refused: the client has been closed.");
				return false;
			}
			// a user connect after disconnect() arms the automatic reconnect again
			lock (_feed_state_lock)
			{
				if (_feed_link.Phase == OAFeedPhase.Stopped)
					_feed_set_link(OAFeedPhase.Idle, null, null);
			}
			return _feed_do_connect(0);
		}

		/// <summary>connect() on a thread-pool thread, for NinjaScript event handlers that must not block.</summary>
		public Task<bool> connect_async()
		{
			return Task.Run(() => connect());
		}

		/// <summary>
		/// Disconnects from the WebSocket server. Stops the automatic reconnect and forgets
		/// the requested subscriptions: after a later connect() nothing is subscribed until
		/// the application subscribes again. The caches keep their last values.
		/// </summary>
		public void disconnect()
		{
			OAFeedSocket ws;
			Thread thread;
			OAFeedLink was;
			lock (_feed_state_lock)
			{
				ws = _feed_ws;
				thread = _feed_ws_thread;
				was = _feed_link;
				// a graceful shutdown: the close does not trigger the reconnect
				_feed_set_link(OAFeedPhase.Stopped, null, false);
				_feed_ws = null;
				_feed_replay = null;
				_feed_clear_requests();
				if (was.Phase == OAFeedPhase.Live)
					_feed_post_disconnect(was.Seq, null, "disconnect() called", null, false);
			}
			_feed_hooks.Drain();
			if (ws != null)
			{
				bool wasOpen = was.Phase == OAFeedPhase.Open || was.Phase == OAFeedPhase.Live;
				bool ownThread = thread == Thread.CurrentThread;
				ws.Close(wasOpen && !ownThread);
				if (wasOpen && thread != null && !ownThread)
					thread.Join(OAFeedTiming.Ms(_feed_timing.disconnect));
			}
		}

		private void _feed_set_link(OAFeedPhase phase, long? seq, bool? restoring)
		{
			OAFeedLink old = _feed_link;
			_feed_link = new OAFeedLink(phase, seq.HasValue ? seq.Value : old.Seq, restoring.HasValue ? restoring.Value : old.Restoring);
			lock (_feed_signal)
				Monitor.PulseAll(_feed_signal);
		}

		// Waits while condition holds, up to seconds.
		private void _feed_wait(Func<bool> condition, double seconds)
		{
			Stopwatch sw = Stopwatch.StartNew();
			int total = OAFeedTiming.Ms(seconds);
			int poll = Math.Max(1, OAFeedTiming.Ms(_feed_timing.poll));
			lock (_feed_signal)
			{
				while (condition())
				{
					long left = total - sw.ElapsedMilliseconds;
					if (left <= 0)
						return;
					Monitor.Wait(_feed_signal, (int)Math.Min(left, poll));
				}
			}
		}

		// Opens one connection, starts its thread and waits for the authentication. Used by
		// connect() (level 0: a refusal is always logged) and the reconnect loop (level 1).
		private bool _feed_do_connect(int refusalLevel)
		{
			OAJson blocked = _guard();
			if (blocked != null)
			{
				_log(refusalLevel, "ERROR", "Feed connection refused: " + blocked.Str("message"));
				return false;
			}
			if (_closed)
			{
				_log(refusalLevel, "ERROR", "Feed connection refused: the client has been closed.");
				return false;
			}
			try
			{
				OAFeedSocket replaced;
				Thread thread;
				lock (_feed_state_lock)
				{
					OAFeedPhase phase = _feed_link.Phase;
					if (phase == OAFeedPhase.Live)
						return true;
					if (phase == OAFeedPhase.Stopped)
						return false; // disconnect() ran after this attempt was decided: stay down
					// an attempt that is still under way is replaced
					replaced = phase == OAFeedPhase.Idle ? null : _feed_ws;
					OAFeedSocket ws = new OAFeedSocket(_ws_url, _feed_on_ws_open, _feed_on_ws_message, _feed_on_ws_error,
						_feed_on_ws_close, line => _log(0, "ERROR", line));
					thread = new Thread(ws.RunForever);
					thread.IsBackground = true;
					thread.Name = "OpenAlgo feed";
					ws.Worker = thread;
					_feed_ws = ws;
					_feed_ws_thread = thread;
					_feed_transport_error = null;
					_feed_set_link(OAFeedPhase.Connecting, _feed_link.Seq + 1, null);
				}
				thread.Start();
				if (replaced != null)
					_feed_close_unused(replaced);

				// wait while the socket is being opened; refused, closed or disconnect() ends it at once
				_feed_wait(() => _feed_link.Phase == OAFeedPhase.Connecting, _feed_timing.connect);
				if (!connected)
				{
					_log(1, "ERROR", "Failed to connect to WebSocket server at " + _ws_url
						+ ". If the feed is served at another URL, pass ws_url= to the client.");
					return false;
				}
				// wait for the authentication
				_feed_wait(() => !authenticated && connected, _feed_timing.authenticate);
				return authenticated;
			}
			catch (Exception e)
			{
				_log(1, "ERROR", "Error connecting to WebSocket: " + e.Message);
				return false;
			}
		}

		private void _feed_close_unused(OAFeedSocket ws)
		{
			try
			{
				ws.Close(false);
			}
			catch (Exception e)
			{
				_log(2, "WS", "Ignored an error while closing an unused socket: " + e.Message);
			}
		}

		private void _feed_on_ws_open(OAFeedSocket ws)
		{
			bool current;
			lock (_feed_state_lock)
			{
				current = ws == _feed_ws && _feed_link.Phase == OAFeedPhase.Connecting;
				if (current)
					_feed_set_link(OAFeedPhase.Open, null, null);
			}
			if (!current)
			{
				// opened after it was replaced, or after disconnect(): drop it
				_feed_close_unused(ws);
				return;
			}
			_log(1, "WS", "Connected to " + _ws_url);
			_feed_authenticate();
		}

		private void _feed_on_ws_message(OAFeedSocket ws, string message)
		{
			if (ws == _feed_ws)
				_feed_process_message(message);
		}

		private void _feed_on_ws_error(OAFeedSocket ws, Exception error)
		{
			if (ws == _feed_ws)
				_feed_transport_error = error;
			_log(1, "ERROR", "WebSocket error: " + OAFeedSocket.ErrorText(error));
		}

		private void _feed_on_ws_close(OAFeedSocket ws, int? code, string reason)
		{
			_log(1, "WS", "Disconnected from " + _ws_url);
			bool retry;
			lock (_feed_state_lock)
			{
				OAFeedLink was = _feed_link;
				if (ws != _feed_ws || was.Phase == OAFeedPhase.Idle || was.Phase == OAFeedPhase.Stopped)
					return; // replaced by a newer attempt, or disconnect() already reported it
				retry = _auto_reconnect;
				bool wasLive = was.Phase == OAFeedPhase.Live;
				_feed_set_link(OAFeedPhase.Idle, null, retry && (wasLive || was.Restoring));
				_feed_replay = null;
				if (!retry)
				{
					// nothing restores this session: what was requested is not sent by a later connect()
					_feed_clear_requests();
				}
				if (wasLive)
				{
					Exception error = code.HasValue ? null : _feed_transport_error;
					string why = !string.IsNullOrEmpty(reason) ? reason : (error != null ? OAFeedSocket.ErrorText(error) : null);
					_feed_post_disconnect(was.Seq, code, why, error, retry);
				}
			}
			if (retry)
				_feed_schedule_reconnect();
			_feed_hooks.Drain();
		}

		// Queues the disconnect hook. The caller holds the state lock and drains afterwards.
		private void _feed_post_disconnect(long seq, int? code, string reason, Exception error, bool willReconnect)
		{
			OAJson p = OAJson.NewObject();
			p.PutRaw("event", OAFeedPy.Text("disconnect"));
			p.PutRaw("seq", OAFeedPy.Integer(seq));
			p.PutRaw("url", OAFeedPy.Text(_ws_url));
			p.PutRaw("code", code.HasValue ? OAFeedPy.Integer(code.Value) : new OAJson());
			p.PutRaw("reason", reason != null ? OAFeedPy.Text(reason) : new OAJson());
			p.PutRaw("error", error != null ? OAFeedPy.Text(OAFeedSocket.ErrorText(error)) : new OAJson());
			// only disconnect() leaves the feed stopped, and it never reconnects
			p.PutRaw("requested", OAJson.BoolValue(_feed_link.Phase == OAFeedPhase.Stopped));
			p.PutRaw("will_reconnect", OAJson.BoolValue(willReconnect));
			_feed_hooks.Post("disconnect", new object[] { p }, null, null);
		}

		// The server accepted the API key. Runs on the socket thread: mark the connection
		// live, send the requested subscriptions, queue the connect hook, and the reconnect
		// hook when a session is being restored.
		private void _feed_on_authenticated(OAJson message)
		{
			lock (_feed_state_lock)
			{
				bool onCurrentSocket = Thread.CurrentThread == _feed_ws_thread;
				if (!onCurrentSocket || _feed_link.Phase != OAFeedPhase.Open)
					return;
				bool restoring = _feed_link.Restoring;
				_feed_set_link(OAFeedPhase.Live, null, false);
				OAFeedLink live = _feed_link;
				Func<bool> stillLive = () => ReferenceEquals(_feed_link, live);

				// the requested subscriptions are sent whenever a connection authenticates,
				// under the lock every request takes: a request is neither lost nor overtaken
				OAJson requested = get_subscriptions();
				_feed_replay_subscriptions();
				OAJson payload = OAJson.NewObject();
				payload.PutRaw("event", OAFeedPy.Text("connect"));
				payload.PutRaw("seq", OAFeedPy.Integer(live.Seq));
				payload.PutRaw("url", OAFeedPy.Text(_ws_url));
				payload.PutRaw("reconnect", OAJson.BoolValue(restoring));
				payload.PutRaw("broker", OAFeedPy.GetOrNone(message, "broker").Clone());
				payload.PutRaw("user_id", OAFeedPy.GetOrNone(message, "user_id").Clone());
				_feed_hooks.Post("connect", new object[] { payload }, stillLive, null);
				if (restoring)
				{
					OAFeedReplayTracker tracker = new OAFeedReplayTracker(requested);
					OAJson again = payload.Clone();
					again.PutRaw("event", OAFeedPy.Text("reconnect"));
					OAFeedPendingReplay replay = new OAFeedPendingReplay { Tracker = tracker, Payload = again, StillLive = stillLive };
					_feed_replay = replay;
					if (!tracker.Done)
					{
						// do not wait for ever for a server that does not answer
						int ms = OAFeedTiming.Ms(_feed_timing.replay_ack);
						Thread deadline = new Thread(() =>
						{
							Thread.Sleep(ms);
							_feed_settle_replay(replay);
						});
						deadline.IsBackground = true;
						deadline.Name = "OpenAlgo feed replay deadline";
						deadline.Start();
					}
				}
			}
			_feed_settle_replay(null);
		}

		// Queues the reconnect hook once the server has answered the whole replay, or when
		// the wait is over (expired is the replay that was waited for), and delivers the hooks.
		private void _feed_settle_replay(OAFeedPendingReplay expired)
		{
			OAJson unanswered = null;
			lock (_feed_state_lock)
			{
				OAFeedPendingReplay replay = _feed_replay;
				if (replay != null && (replay.Tracker.Done || replay == expired))
				{
					_feed_replay = null;
					if (!replay.Tracker.Done)
						unanswered = replay.Tracker.Unanswered();
					OAJson p = replay.Payload.Clone();
					p.PutRaw("subscriptions", replay.Tracker.Accepted.Clone());
					_feed_hooks.Post("reconnect", new object[] { p }, replay.StillLive, null);
				}
			}
			if (unanswered != null)
			{
				OAFeedServerError error = new OAFeedServerError(OAFeedPy.Text("REPLAY_NOT_ACKNOWLEDGED"), "the server did not answer");
				OAJson ctx = OAJson.NewObject();
				ctx.PutRaw("kind", OAFeedPy.Text("server"));
				ctx.PutRaw("callback", new OAJson());
				ctx.PutRaw("code", error.RawCode.Clone());
				ctx.PutRaw("message", new OAJson());
				ctx.PutRaw("unanswered", unanswered);
				_feed_report(error, "Server error: " + error.Message, ctx);
			}
			_feed_hooks.Drain();
		}

		// Starts the reconnect thread unless one runs, auto_reconnect is off or disconnect() was called.
		private void _feed_schedule_reconnect()
		{
			lock (_feed_reconnect_lock)
			{
				if (_feed_link.Phase == OAFeedPhase.Stopped || !_auto_reconnect)
					return;
				if (_feed_reconnect_thread != null && _feed_reconnect_thread.IsAlive)
					return;
				Thread t = new Thread(_feed_reconnect_loop);
				t.IsBackground = true;
				t.Name = "openalgo-ws-reconnect";
				_feed_reconnect_thread = t;
				t.Start();
			}
		}

		// Reconnects with backoff until the feed is live again or no longer wanted; the
		// requested subscriptions are replayed as soon as a connection authenticates.
		private void _feed_reconnect_loop()
		{
			double[] backoffs = _feed_timing.backoff;
			int attempt = 0;
			while (!_feed_reconnect_finished())
			{
				double delay = backoffs[Math.Min(attempt, backoffs.Length - 1)];
				_log(1, "WS", "Reconnect attempt " + (attempt + 1).ToString(CultureInfo.InvariantCulture) + " in " + OANumbers.NumStr(delay) + "s...");
				// sleep in small slices so a disconnect() is responsive
				double slept = 0.0;
				double slice = _feed_timing.backoff_slice;
				while (slept < delay && _feed_link.Phase != OAFeedPhase.Stopped)
				{
					Thread.Sleep(Math.Max(1, OAFeedTiming.Ms(slice)));
					slept += slice;
				}
				try
				{
					// refused, without opening a socket, if disconnect() ran meanwhile
					if (_feed_do_connect(1))
						_log(1, "WS", "Reconnected and re-authenticated.");
				}
				catch (Exception e)
				{
					_log(1, "ERROR", "Reconnect attempt " + (attempt + 1).ToString(CultureInfo.InvariantCulture) + " failed: " + e.Message);
				}
				attempt++;
			}
		}

		// True when the reconnect loop has nothing left to do. The decision and the release of
		// the thread slot happen under the lock _feed_schedule_reconnect takes.
		private bool _feed_reconnect_finished()
		{
			lock (_feed_reconnect_lock)
			{
				OAFeedPhase phase = _feed_link.Phase;
				bool finished = phase == OAFeedPhase.Live || phase == OAFeedPhase.Stopped || !_auto_reconnect;
				if (finished && _feed_reconnect_thread == Thread.CurrentThread)
					_feed_reconnect_thread = null;
				return finished;
			}
		}

		// Forgets the requested subscriptions. The caller holds the state lock.
		private void _feed_clear_requests()
		{
			for (int mode = 1; mode <= 3; mode++)
				_feed_subs[mode] = OAJson.NewObject();
			_feed_orders_subscribed = false;
		}

		// Re-issues every requested subscription, one bulk frame per mode, then the order stream.
		private void _feed_replay_subscriptions()
		{
			for (int mode = 1; mode <= 3; mode++)
			{
				OAJson store = _feed_subs[mode];
				if (store.Count == 0)
					continue;
				List<OAJson> instruments = new List<OAJson>();
				foreach (OAJson entry in store)
					instruments.Add(entry);
				_log(1, "SUB", "Replaying " + instruments.Count.ToString(CultureInfo.InvariantCulture) + " " + FeedModeLabels[mode] + " subscription(s) after reconnect");
				_feed_send_subscribe_msg(mode, instruments, 5);
			}
			OAFeedSocket ws = _feed_ws;
			if (_feed_orders_subscribed && ws != null)
			{
				_log(1, "SUB", "Replaying order-update subscription after reconnect");
				try
				{
					ws.Send(_feed_action("subscribe_orders"));
				}
				catch (Exception e)
				{
					_log(1, "ERROR", "Error replaying order subscription: " + OAFeedSocket.ErrorText(e));
				}
			}
		}

		private static string _feed_action(string action)
		{
			OAJson m = OAJson.NewObject();
			m.PutRaw("action", OAFeedPy.Text(action));
			return m.ToString();
		}

		// One bulk subscribe frame with the symbols array. True when the frame was sent.
		private bool _feed_send_subscribe_msg(int mode, List<OAJson> instruments, int depth)
		{
			OAFeedSocket ws = _feed_ws;
			if (ws == null)
				return false;
			OAJson msg = OAJson.NewObject();
			msg.PutRaw("action", OAFeedPy.Text("subscribe"));
			OAJson symbols = msg.SetArray("symbols");
			foreach (OAJson i in instruments)
				symbols.AppendRaw(i.Clone());
			msg.PutRaw("mode", OAFeedPy.Integer(mode));
			msg.PutRaw("depth", OAFeedPy.Integer(depth));
			try
			{
				ws.Send(msg.ToString());
				return true;
			}
			catch (Exception e)
			{
				_log(1, "ERROR", "Error sending bulk subscribe: " + OAFeedSocket.ErrorText(e));
				return false;
			}
		}

		// One bulk unsubscribe frame; each entry carries its own mode, as the server requires.
		private bool _feed_send_unsubscribe_msg(int mode, List<OAJson> instruments)
		{
			OAFeedSocket ws = _feed_ws;
			if (ws == null)
				return false;
			OAJson msg = OAJson.NewObject();
			msg.PutRaw("action", OAFeedPy.Text("unsubscribe"));
			OAJson symbols = msg.SetArray("symbols");
			foreach (OAJson i in instruments)
			{
				OAJson e = symbols.AddObject();
				e.PutRaw("symbol", i["symbol"].Clone());
				e.PutRaw("exchange", i["exchange"].Clone());
				e.PutRaw("mode", OAFeedPy.Integer(mode));
			}
			try
			{
				ws.Send(msg.ToString());
				return true;
			}
			catch (Exception e)
			{
				_log(1, "ERROR", "Error sending bulk unsubscribe: " + OAFeedSocket.ErrorText(e));
				return false;
			}
		}

		// Sends the API key. No part of the key is printed.
		private void _feed_authenticate()
		{
			if (!connected)
			{
				_log(1, "ERROR", "Cannot authenticate: not connected");
				return;
			}
			OAJson auth = OAJson.NewObject();
			auth.PutRaw("action", OAFeedPy.Text("authenticate"));
			auth.PutRaw("api_key", _api_key == null ? new OAJson() : OAFeedPy.Text(_api_key));
			_log(1, "AUTH", "Authenticating with the API key...");
			OAFeedSocket ws = _feed_ws;
			if (ws == null)
				throw new OAFeedPyError("AttributeError", "'NoneType' object has no attribute 'send'");
			ws.Send(auth.ToString());
		}

		// ------------------------------------------------------------------
		// Incoming frames
		// ------------------------------------------------------------------

		private void _feed_process_message(string text)
		{
			OAJson message;
			try
			{
				message = OAJson.Parse(text);
			}
			catch (OAJsonException e)
			{
				string head = text.Length > 100 ? text.Substring(0, 100) : text;
				_feed_report(e, "Invalid JSON message: " + head + "...", _feed_context("frame", null, OAFeedPy.Text(text)));
				return;
			}
			try
			{
				_feed_surface_rejection(message);
				OAJson kind = OAFeedPy.Get(message, "type", null);
				if (OAFeedPy.IsStr(kind, "auth"))
					_feed_on_auth_reply(message);
				else if (OAFeedPy.IsStr(kind, "subscribe_orders") || OAFeedPy.IsStr(kind, "unsubscribe_orders"))
					_feed_on_orders_reply(message);
				else if (OAFeedPy.IsStr(kind, "order_update"))
					_feed_on_order_update(message);
				else if (OAFeedPy.IsStr(kind, "subscribe"))
					_feed_on_subscribe_reply(message);
				else if (OAFeedPy.IsStr(kind, "market_data"))
					_feed_on_market_data(message);
			}
			catch (Exception e)
			{
				_feed_report(e, "Error handling message: " + e.Message, _feed_context("frame", null, OAFeedPy.Text(text)));
			}
		}

		private static OAJson _feed_context(string kind, string callback, OAJson message)
		{
			OAJson c = OAJson.NewObject();
			c.PutRaw("kind", OAFeedPy.Text(kind));
			c.PutRaw("callback", callback == null ? new OAJson() : OAFeedPy.Text(callback));
			c.PutRaw("message", message ?? new OAJson());
			return c;
		}

		// Prints the verbose line of an error, then hands it to the error hooks or the log.
		private void _feed_report(Exception error, string line, OAJson context)
		{
			_log(1, "ERROR", line);
			OAJson full = OAJson.NewObject();
			full.PutRaw("seq", OAFeedPy.Integer(_feed_link.Seq));
			foreach (KeyValuePair<string, OAJson> m in context.Members)
				full.PutRaw(m.Key, m.Value);
			_feed_errors.Report(error, full);
		}

		// A record of the error log (Python's "openalgo.feed" logger): always written.
		private void _feed_write(string line)
		{
			OALog.Emit(_log_sink, _owner, _mask(line));
		}

		// A hook threw. The hook registry calls this on the delivering thread.
		private void _feed_hook_failed(string ev, Exception error, object[] args)
		{
			OAJson ctx = _feed_context("hook", "on_" + ev, args[args.Length - 1] as OAJson);
			if (ev == "error")
				_feed_errors.Log(error, ctx); // a failing error hook is not handed to the error hooks again
			else
				_feed_report(error, "on_" + ev + " hook error: " + error.Message, ctx);
		}

		// Python _feed_errors.server_rejection: whether a frame rejects something.
		private static bool _feed_server_rejection(OAJson frame, out string kind, out OAFeedServerError error, out OAJson details)
		{
			kind = null;
			error = null;
			details = OAJson.NewObject();
			if (!frame.IsObject)
				return false;
			OAJson frameType = OAFeedPy.GetOrNone(frame, "type");
			OAJson msg = OAFeedPy.GetOrNone(frame, "message");
			string text = OAFeedPy.Truthy(msg) ? OAJson.PyStr(msg) : "Unknown error";
			if (OAFeedPy.IsStr(frameType, "auth"))
			{
				if (OAFeedPy.IsStr(OAFeedPy.GetOrNone(frame, "status"), "success"))
					return false;
				OAJson c = OAFeedPy.GetOrNone(frame, "code");
				kind = "authentication";
				error = new OAFeedServerError(OAFeedPy.Truthy(c) ? c : OAFeedPy.Text("AUTHENTICATION_ERROR"), text);
				return true;
			}

			OAJson rejectedValue = null;
			List<OAJson> rejected = new List<OAJson>();
			if (OAFeedPy.IsStr(frameType, "subscribe"))
			{
				OAJson entries = OAFeedPy.GetOrNone(frame, "subscriptions");
				rejectedValue = OAJson.NewArray();
				if (OAFeedPy.Truthy(entries))
				{
					foreach (OAJson entry in OAFeedPy.Iterate(entries))
					{
						if (OAFeedPy.IsStr(OAFeedPy.GetOrNone(entry, "status"), "error"))
						{
							rejected.Add(entry);
							rejectedValue.AppendRaw(entry);
						}
					}
				}
			}
			else if (OAFeedPy.IsStr(frameType, "unsubscribe"))
			{
				OAJson failed = OAFeedPy.GetOrNone(frame, "failed");
				if (OAFeedPy.Truthy(failed))
				{
					rejectedValue = failed;
					rejected = OAFeedPy.Iterate(failed);
				}
			}
			if (rejected.Count > 0)
			{
				StringBuilder names = new StringBuilder();
				for (int i = 0; i < rejected.Count; i++)
				{
					if (i > 0)
						names.Append(", ");
					names.Append(OAJson.PyStr(OAFeedPy.GetOrNone(rejected[i], "exchange")));
					names.Append(':');
					names.Append(OAJson.PyStr(OAFeedPy.GetOrNone(rejected[i], "symbol")));
				}
				kind = "server";
				error = new OAFeedServerError(OAFeedPy.Text(frameType.Str().ToUpperInvariant() + "_REJECTED"), "not accepted: " + names.ToString());
				details.PutRaw("rejected", rejectedValue);
				return true;
			}

			if (!OAFeedPy.IsStr(OAFeedPy.GetOrNone(frame, "status"), "error"))
				return false;
			OAJson code = OAFeedPy.GetOrNone(frame, "code");
			if (!OAFeedPy.Truthy(code))
				code = OAFeedPy.Text("SERVER_ERROR");
			kind = OAFeedPy.IsStr(code, "AUTHENTICATION_ERROR") ? "authentication" : "server";
			error = new OAFeedServerError(code, text);
			return true;
		}

		// Reports a frame in which the server rejects something. Nothing else is done about it.
		private void _feed_surface_rejection(OAJson message)
		{
			string kind;
			OAFeedServerError error;
			OAJson details;
			if (!_feed_server_rejection(message, out kind, out error, out details))
				return;
			string line = kind == "authentication" ? "Authentication failed: " + error.server_message : "Server error: " + error.Message;
			OAJson ctx = OAJson.NewObject();
			ctx.PutRaw("kind", OAFeedPy.Text(kind));
			ctx.PutRaw("callback", new OAJson());
			ctx.PutRaw("code", error.RawCode.Clone());
			ctx.PutRaw("message", message);
			foreach (KeyValuePair<string, OAJson> m in details.Members)
				ctx.PutRaw(m.Key, m.Value);
			_feed_report(error, line, ctx);
		}

		// Hands payload to a user data callback; what it throws is reported and never stops the feed.
		private void _feed_deliver(string label, Action<OAJson> callback, OAJson payload, OAJson message)
		{
			try
			{
				callback(payload);
			}
			catch (Exception e)
			{
				_feed_report(e, label + " callback error: " + e.Message, _feed_context("callback", label.ToLowerInvariant(), message));
			}
		}

		private void _feed_on_auth_reply(OAJson message)
		{
			if (!OAFeedPy.IsStr(OAFeedPy.GetOrNone(message, "status"), "success"))
				return; // a refusal was reported by _feed_surface_rejection
			OAJson broker = OAFeedPy.Get(message, "broker", OAFeedPy.Text("unknown"));
			OAJson userId = OAFeedPy.Get(message, "user_id", OAFeedPy.Text("unknown"));
			if (_verbose >= 1)
				_log(1, "AUTH", "Success | Broker: " + OAJson.PyStr(broker) + " | User: " + OAJson.PyStr(userId));
			if (_verbose >= 2)
				_log(2, "AUTH", "Full response: " + OAJson.PyStr(message));
			_feed_on_authenticated(message);
		}

		private void _feed_on_orders_reply(OAJson message)
		{
			OAJson type = OAFeedPy.GetOrNone(message, "type");
			if (_verbose >= 1)
				_log(1, "SUB", "Order updates | " + OAJson.PyStr(type) + " | Status: " + OAJson.PyStr(OAFeedPy.Get(message, "status", OAFeedPy.Text("?"))));
			if (_verbose >= 2)
				_log(2, "SUB", "Full response: " + OAJson.PyStr(message));
			if (OAFeedPy.IsStr(type, "subscribe_orders"))
				_feed_note_replay_reply(t => t.OrdersReply(message));
		}

		private void _feed_on_subscribe_reply(OAJson message)
		{
			OAJson subs = OAFeedPy.Get(message, "subscriptions", null) ?? OAJson.NewArray();
			foreach (OAJson sub in OAFeedPy.Iterate(subs))
			{
				OAJson sym = OAFeedPy.Get(sub, "symbol", OAFeedPy.Text("?"));
				OAJson exch = OAFeedPy.Get(sub, "exchange", OAFeedPy.Text("?"));
				OAJson status = OAFeedPy.Get(sub, "status", OAFeedPy.Text("?"));
				OAJson mode = OAFeedPy.Get(sub, "mode", OAFeedPy.Integer(0));
				// the server names the mode ("LTP"); older ones number it
				string modeName;
				int m = OAFeedPy.ModeOf(mode);
				if (m > 0)
					modeName = FeedModeLabels[m];
				else if (mode.IsArray || mode.IsObject)
				{
					string t = OAJson.PyTypeName(mode);
					throw new OAFeedPyError("TypeError", "cannot use '" + t + "' as a dict key (unhashable type: '" + t + "')");
				}
				else
					modeName = OAFeedPy.Truthy(mode) ? OAJson.PyStr(mode) : "Unknown";
				if (_verbose >= 1)
					_log(1, "SUB", OAJson.PyStr(exch) + ":" + OAJson.PyStr(sym) + " | Mode: " + modeName + " | Status: " + OAJson.PyStr(status));
			}
			if (_verbose >= 2)
				_log(2, "SUB", "Full response: " + OAJson.PyStr(message));
			_feed_note_replay_reply(t => t.SubscribeReply(message));
		}

		// Lets the replay that waits for replies, if there is one, take this reply in.
		private void _feed_note_replay_reply(Action<OAFeedReplayTracker> takeIn)
		{
			lock (_feed_state_lock)
			{
				if (_feed_replay != null)
					takeIn(_feed_replay.Tracker);
			}
			_feed_settle_replay(null);
		}

		// Order updates are account-level: no symbol subscription is involved.
		private void _feed_on_order_update(OAJson message)
		{
			lock (_feed_data_lock)
			{
				_feed_order_data.Insert(0, message);
				if (_feed_order_data.Count > FeedOrderHistory)
					_feed_order_data.RemoveRange(FeedOrderHistory, _feed_order_data.Count - FeedOrderHistory);
			}
			// Python formats this line at every verbose level: a value it cannot format raises here
			string symbol = OAFeedPy.FormatLeft(OAFeedPy.Get(message, "symbol", OAFeedPy.Text("?")), 20);
			string status = OAFeedPy.FormatLeft(OAFeedPy.Get(message, "order_status", OAFeedPy.Text("?")), 10);
			if (_verbose >= 2)
			{
				_log(2, "ORDER", symbol + " | " + status + " | Qty: "
					+ OAJson.PyStr(OAFeedPy.Get(message, "filled_quantity", OAFeedPy.Integer(0))) + "/"
					+ OAJson.PyStr(OAFeedPy.Get(message, "quantity", OAFeedPy.Integer(0)))
					+ " | Avg: " + OAJson.PyStr(OAFeedPy.Get(message, "average_price", OAFeedPy.Integer(0)))
					+ " | ID: " + OAJson.PyStr(OAFeedPy.Get(message, "orderid", OAFeedPy.Text("?"))));
			}
			// the callback gets its own copy: an edit must not change get_orders()
			Action<OAJson> callback = _feed_order_callback;
			if (callback != null)
				_feed_deliver("Order", callback, message.Clone(), message);
		}

		// Market data: store the latest values, then call the callback of the mode.
		private void _feed_on_market_data(OAJson message)
		{
			if (!OAFeedPy.Truthy(OAFeedPy.Get(message, "exchange", null)) || !OAFeedPy.Truthy(OAFeedPy.Get(message, "symbol", null)))
				return;
			OAJson mode = OAFeedPy.Get(message, "mode", null);
			OAJson marketData = OAFeedPy.Get(message, "data", null) ?? OAJson.NewObject();
			string symbolKey = OAJson.PyStr(message["exchange"]) + ":" + OAJson.PyStr(message["symbol"]);
			int m = OAFeedPy.ModeOf(mode);
			OAJson update;
			Action<OAJson> callback;
			if (m == 1 && OAFeedPy.Contains(marketData, "ltp"))
			{
				update = OAFeedTicks.LtpUpdate(marketData);
				lock (_feed_data_lock)
				{
					OAJson entry = OAJson.NewObject();
					entry.PutRaw("price", update["ltp"].Clone());
					entry.PutRaw("timestamp", update["timestamp"].Clone());
					_feed_ltp_data.PutRaw(symbolKey, entry);
					if (_verbose >= 2)
						_log(2, "LTP", symbolKey.PadRight(20) + " | LTP: " + OAJson.PyStr(update["ltp"]));
				}
				callback = _feed_ltp_callback;
			}
			else if (m == 2)
			{
				update = OAFeedTicks.QuoteUpdate(marketData);
				lock (_feed_data_lock)
				{
					_feed_quotes_data.PutRaw(symbolKey, update);
					// formatted at every verbose level in Python: a value it cannot format raises here
					string o = OAFeedPy.FormatLeft(update["open"], 10);
					string h = OAFeedPy.FormatLeft(update["high"], 10);
					string l = OAFeedPy.FormatLeft(update["low"], 10);
					string c = OAFeedPy.FormatLeft(update["close"], 10);
					if (_verbose >= 2)
						_log(2, "QUOTE", symbolKey.PadRight(20) + " | O: " + o + " H: " + h + " L: " + l + " C: " + c + " LTP: " + OAJson.PyStr(update["ltp"]));
				}
				callback = _feed_quote_callback;
			}
			else if (m == 3 && OAFeedPy.Contains(marketData, "depth"))
			{
				update = OAFeedTicks.DepthUpdate(marketData);
				lock (_feed_data_lock)
				{
					_feed_depth_data.PutRaw(symbolKey, update);
					if (_verbose >= 2)
					{
						_log(2, "DEPTH", symbolKey.PadRight(20) + " | LTP: " + OAJson.PyStr(update["ltp"]));
						foreach (string line in OAFeedTicks.DepthLadder(update))
							_feed_write(line);
					}
				}
				callback = _feed_depth_callback;
			}
			else
			{
				return;
			}
			// the callback gets a clean copy of what was stored, all the way down
			if (callback != null)
			{
				OAJson clean = OAFeedTicks.CallbackMessage(message, update.Clone());
				_feed_deliver(FeedModeLabels[m], callback, clean, message);
			}
		}

		// ------------------------------------------------------------------
		// Subscriptions
		// ------------------------------------------------------------------

		private static OAJson _feed_instrument_list(object instruments)
		{
			try
			{
				return OAJson.From(instruments);
			}
			catch (OAJsonException e)
			{
				throw new ArgumentException(e.Message, "instruments");
			}
		}

		// Yields a {"symbol", "exchange"} entry for each instrument that has both (a symbol may
		// come from exchange_token); the others are logged and skipped. Python raises for a
		// value it cannot iterate or an instrument that is not a dict, part way through.
		private IEnumerable<OAJson> _feed_valid_instruments(OAJson instruments)
		{
			foreach (OAJson instrument in OAFeedPy.Iterate(instruments))
			{
				OAJson exchange = OAFeedPy.GetOrNone(instrument, "exchange");
				OAJson symbol = OAFeedPy.GetOrNone(instrument, "symbol");
				OAJson token = OAFeedPy.GetOrNone(instrument, "exchange_token");
				if (!OAFeedPy.Truthy(symbol) && OAFeedPy.Truthy(token))
					symbol = token;
				if (!OAFeedPy.Truthy(exchange) || !OAFeedPy.Truthy(symbol))
				{
					_log(1, "ERROR", "Invalid instrument: " + OAJson.PyStr(instrument));
					continue;
				}
				OAJson entry = OAJson.NewObject();
				entry.PutRaw("symbol", symbol.Clone());
				entry.PutRaw("exchange", exchange.Clone());
				yield return entry;
			}
		}

		// Why a frame cannot be sent now: no socket, or not authenticated.
		private void _feed_log_not_ready()
		{
			if (!connected)
				_log(1, "ERROR", "Not connected to WebSocket server");
			else
				_log(1, "ERROR", "Not authenticated with WebSocket server");
		}

		private void _feed_set_callback(int mode, Action<OAJson> callback)
		{
			if (mode == 1) _feed_ltp_callback = callback;
			else if (mode == 2) _feed_quote_callback = callback;
			else _feed_depth_callback = callback;
		}

		private OAJson _feed_cache(int mode)
		{
			return mode == 1 ? _feed_ltp_data : (mode == 2 ? _feed_quotes_data : _feed_depth_data);
		}

		// subscribe_ltp / quote / depth: the request is recorded first, then the frame is sent
		// if the feed is live, both under the state lock the replay also takes.
		private bool _feed_subscribe(int mode, object instruments, Action<OAJson> callback)
		{
			OAJson list = _feed_instrument_list(instruments);
			try
			{
				lock (_feed_state_lock)
				{
					bool live = _feed_link.Phase == OAFeedPhase.Live;
					if (!live)
						_feed_log_not_ready();
					if (callback != null)
						_feed_set_callback(mode, callback);
					List<OAJson> valid = new List<OAJson>();
					foreach (OAJson entry in _feed_valid_instruments(list))
					{
						OAJson exchange = entry["exchange"];
						OAJson symbol = entry["symbol"];
						valid.Add(entry);
						_feed_subs[mode].PutRaw(OAFeedPy.PairKey(exchange, symbol), entry);
						if (live)
							_log(1, "SUB", "Subscribing " + OAJson.PyStr(exchange) + ":" + OAJson.PyStr(symbol) + " " + FeedModeLabels[mode] + "...");
					}
					if (!live || valid.Count == 0)
						return false;
					// one bulk frame for all instruments
					return _feed_send_subscribe_msg(mode, valid, 5);
				}
			}
			catch (OAFeedPyError e)
			{
				throw new ArgumentException(e.Message, "instruments");
			}
		}

		private bool _feed_unsubscribe(int mode, object instruments)
		{
			OAJson list = _feed_instrument_list(instruments);
			try
			{
				lock (_feed_state_lock)
				{
					List<OAJson> valid = new List<OAJson>();
					foreach (OAJson entry in _feed_valid_instruments(list))
					{
						OAJson exchange = entry["exchange"];
						OAJson symbol = entry["symbol"];
						_log(1, "UNSUB", "Unsubscribing " + OAJson.PyStr(exchange) + ":" + OAJson.PyStr(symbol) + " " + FeedModeLabels[mode]);
						valid.Add(entry);
						// not replayed after a reconnect (dict.pop on an empty dict hashes nothing)
						if (_feed_subs[mode].Count > 0)
							_feed_subs[mode].Remove(OAFeedPy.PairKey(exchange, symbol));
						lock (_feed_data_lock)
							_feed_cache(mode).Remove(OAJson.PyStr(exchange) + ":" + OAJson.PyStr(symbol));
					}
					if (valid.Count == 0 || _feed_link.Phase != OAFeedPhase.Live)
						return false;
					return _feed_send_unsubscribe_msg(mode, valid);
				}
			}
			catch (OAFeedPyError e)
			{
				throw new ArgumentException(e.Message, "instruments");
			}
		}

		/// <summary>
		/// Subscribes to LTP updates. Frame: {"action": "subscribe", "symbols": [{"symbol",
		/// "exchange"}, ...], "mode": 1, "depth": 5}. Returns true when the frame was sent,
		/// false otherwise (for example while the socket is down); the requested set is updated
		/// either way and sent whenever a connection authenticates, so also after a reconnect.
		/// The callback receives {"type": "market_data", "symbol", "exchange", "mode": 1,
		/// "data": {"ltp", "timestamp", "ltt" (when sent)}} on the feed thread.
		/// Example: instruments: new[] { new { exchange = "NSE", symbol = "RELIANCE" } }.
		/// Throws ArgumentException where Python raises (instruments not a list of dicts).
		/// </summary>
		/// <param name="instruments">A list of {exchange, symbol} objects (exchange_token may stand in for symbol).</param>
		/// <param name="on_data_received">Callback for the updates; null keeps the current one.</param>
		public bool subscribe_ltp(object instruments, Action<OAJson> on_data_received = null)
		{
			return _feed_subscribe(1, instruments, on_data_received);
		}

		/// <summary>
		/// Unsubscribes from LTP updates and drops the cached values of the instruments.
		/// Frame: {"action": "unsubscribe", "symbols": [{"symbol", "exchange", "mode": 1}]}.
		/// Returns true when the frame was sent; the requested set is updated either way.
		/// </summary>
		/// <param name="instruments">A list of {exchange, symbol} objects.</param>
		public bool unsubscribe_ltp(object instruments)
		{
			return _feed_unsubscribe(1, instruments);
		}

		/// <summary>
		/// Subscribes to quote updates (mode 2). The callback and get_quotes() see open,
		/// high, low, close, ltp, volume, last_trade_quantity, avg_trade_price, change,
		/// change_percent, ltt, total_buy_quantity, total_sell_quantity, oi (0 when the server
		/// left one out; average_price and last_quantity are read into avg_trade_price and
		/// last_trade_quantity) and timestamp. Returns true when the frame was sent.
		/// </summary>
		/// <param name="instruments">A list of {exchange, symbol} objects.</param>
		/// <param name="on_data_received">Callback for the updates; null keeps the current one.</param>
		public bool subscribe_quote(object instruments, Action<OAJson> on_data_received = null)
		{
			return _feed_subscribe(2, instruments, on_data_received);
		}

		/// <summary>Unsubscribes from quote updates (mode 2). Returns true when the frame was sent.</summary>
		/// <param name="instruments">A list of {exchange, symbol} objects.</param>
		public bool unsubscribe_quote(object instruments)
		{
			return _feed_unsubscribe(2, instruments);
		}

		/// <summary>
		/// Subscribes to market depth updates (mode 3, 5 levels). The callback receives
		/// "data": {"ltp", "timestamp", "depth": {"buy": [{"price", "quantity", "orders"}, ...],
		/// "sell": [...]}}. Returns true when the frame was sent.
		/// </summary>
		/// <param name="instruments">A list of {exchange, symbol} objects.</param>
		/// <param name="on_data_received">Callback for the updates; null keeps the current one.</param>
		public bool subscribe_depth(object instruments, Action<OAJson> on_data_received = null)
		{
			return _feed_subscribe(3, instruments, on_data_received);
		}

		/// <summary>Unsubscribes from market depth updates (mode 3). Returns true when the frame was sent.</summary>
		/// <param name="instruments">A list of {exchange, symbol} objects.</param>
		public bool unsubscribe_depth(object instruments)
		{
			return _feed_unsubscribe(3, instruments);
		}

		/// <summary>
		/// Subscribes to the order updates of the account (fills, partial fills, rejections,
		/// cancellations, in analyzer mode (sandbox) too). Frame: {"action": "subscribe_orders"}.
		/// The callback receives {"type": "order_update", "orderid", "symbol", "exchange",
		/// "action", "quantity", "pricetype", "product", "order_status", "filled_quantity",
		/// "pending_quantity", "average_price", "rejection_reason", "broker"}. Returns true when
		/// the frame was sent; the request is recorded either way and replayed like a
		/// market-data subscription.
		/// </summary>
		/// <param name="on_order_update">Callback for the updates; null keeps the current one.</param>
		public bool subscribe_orders(Action<OAJson> on_order_update = null)
		{
			lock (_feed_state_lock)
			{
				bool live = _feed_link.Phase == OAFeedPhase.Live;
				if (!live)
					_feed_log_not_ready();
				if (on_order_update != null)
					_feed_order_callback = on_order_update;
				_feed_orders_subscribed = true;
				if (!live)
					return false;
				_log(1, "SUB", "Subscribing to order updates...");
				try
				{
					_feed_ws.Send(_feed_action("subscribe_orders"));
					return true;
				}
				catch (Exception e)
				{
					_log(1, "ERROR", "Error sending order subscription: " + OAFeedSocket.ErrorText(e));
					return false;
				}
			}
		}

		/// <summary>Unsubscribes from order updates. Frame: {"action": "unsubscribe_orders"}. Returns true when the frame was sent.</summary>
		public bool unsubscribe_orders()
		{
			lock (_feed_state_lock)
			{
				_feed_orders_subscribed = false;
				if (_feed_link.Phase != OAFeedPhase.Live)
					return false;
				_log(1, "UNSUB", "Unsubscribing from order updates");
				try
				{
					_feed_ws.Send(_feed_action("unsubscribe_orders"));
					return true;
				}
				catch (Exception e)
				{
					_log(1, "ERROR", "Error sending order unsubscription: " + OAFeedSocket.ErrorText(e));
					return false;
				}
			}
		}

		// ------------------------------------------------------------------
		// Snapshots
		// ------------------------------------------------------------------

		/// <summary>
		/// The requested subscriptions: what subscribe and unsubscribe calls asked for so far,
		/// whether or not their frames could be sent; what the SDK sends whenever a connection
		/// authenticates. disconnect() empties it. Thread-safe.
		/// Returns {"ltp": [{"symbol", "exchange"}, ...], "quote": [...], "depth": [...], "orders": &lt;bool&gt;}.
		/// </summary>
		public OAJson get_subscriptions()
		{
			lock (_feed_state_lock)
			{
				OAJson result = OAJson.NewObject();
				for (int mode = 1; mode <= 3; mode++)
				{
					OAJson list = result.SetArray(FeedModeKeys[mode]);
					foreach (OAJson entry in _feed_subs[mode])
						list.AppendRaw(entry.Clone());
				}
				result.PutRaw("orders", OAJson.BoolValue(_feed_orders_subscribed));
				return result;
			}
		}

		/// <summary>The order updates received so far, most recent first (at most 500): {"orders": [...]}, copies.</summary>
		public OAJson get_orders()
		{
			lock (_feed_data_lock)
			{
				OAJson result = OAJson.NewObject();
				OAJson list = result.SetArray("orders");
				foreach (OAJson o in _feed_order_data)
					list.AppendRaw(o.Clone());
				return result;
			}
		}

		// The nested snapshot of one cache: {"EXCHANGE": {"SYMBOL": item}} under root, filtered.
		private OAJson _feed_nested(string root, OAJson cache, string exchange, string symbol, Func<OAJson, OAJson> item)
		{
			lock (_feed_data_lock)
			{
				OAJson result = OAJson.NewObject();
				OAJson nested = result.SetObject(root);
				foreach (KeyValuePair<string, OAJson> m in cache.Members)
				{
					string key = m.Key;
					if (key.IndexOf(':') < 0)
						continue;
					string[] parts = key.Split(':');
					string ex = parts[0];
					string sym = parts[1];
					if (!string.IsNullOrEmpty(exchange) && ex != exchange)
						continue;
					if (!string.IsNullOrEmpty(symbol) && sym != symbol)
						continue;
					if (!nested.Has(ex))
						nested.SetObject(ex);
					nested[ex].PutRaw(sym, item(m.Value));
				}
				return result;
			}
		}

		/// <summary>
		/// The latest LTP of the subscribed instruments, nested:
		/// {"ltp": {"EXCHANGE": {"SYMBOL": {"timestamp": ..., "ltp": ...}}}}. Thread-safe copy.
		/// </summary>
		/// <param name="exchange">Only this exchange; null for all.</param>
		/// <param name="symbol">Only this symbol; null for all.</param>
		public OAJson get_ltp(string exchange = null, string symbol = null)
		{
			return _feed_nested("ltp", _feed_ltp_data, exchange, symbol, data =>
			{
				OAJson v = OAJson.NewObject();
				v.PutRaw("timestamp", data["timestamp"].Clone());
				v.PutRaw("ltp", data["price"].Clone());
				return v;
			});
		}

		/// <summary>
		/// The latest quotes, nested: {"quote": {"EXCHANGE": {"SYMBOL": {"timestamp", "open",
		/// "high", "low", "close", "ltp", "volume", "last_trade_quantity", "avg_trade_price",
		/// "change", "change_percent", "ltt", "total_buy_quantity", "total_sell_quantity",
		/// "oi"}}}}. A field the server did not send is 0. Thread-safe copy.
		/// </summary>
		/// <param name="exchange">Only this exchange; null for all.</param>
		/// <param name="symbol">Only this symbol; null for all.</param>
		public OAJson get_quotes(string exchange = null, string symbol = null)
		{
			return _feed_nested("quote", _feed_quotes_data, exchange, symbol, data =>
			{
				OAJson v = OAJson.NewObject();
				v.PutRaw("timestamp", data["timestamp"].Clone());
				v.PutRaw("open", data["open"].Clone());
				v.PutRaw("high", data["high"].Clone());
				v.PutRaw("low", data["low"].Clone());
				v.PutRaw("close", data["close"].Clone());
				v.PutRaw("ltp", data["ltp"].Clone());
				foreach (string f in new[] { "volume", "last_trade_quantity", "avg_trade_price", "change", "change_percent", "ltt", "total_buy_quantity", "total_sell_quantity", "oi" })
					v.PutRaw(f, data.Has(f) ? data[f].Clone() : OAFeedPy.Integer(0));
				return v;
			});
		}

		/// <summary>
		/// The latest market depth, nested: {"depth": {"EXCHANGE": {"SYMBOL": {"timestamp",
		/// "ltp", "buyBook": {"1": {"price": float, "qty": int, "orders": int}, ... "5"},
		/// "sellBook": {...}}}}}, padded to 5 levels a side with zeros. Thread-safe copy.
		/// </summary>
		/// <param name="exchange">Only this exchange; null for all.</param>
		/// <param name="symbol">Only this symbol; null for all.</param>
		public OAJson get_depth(string exchange = null, string symbol = null)
		{
			return _feed_nested("depth", _feed_depth_data, exchange, symbol, data =>
			{
				OAJson v = OAJson.NewObject();
				v.PutRaw("timestamp", data.Has("timestamp") ? data["timestamp"].Clone() : OAFeedTicks.NowMs());
				v.PutRaw("ltp", data.Has("ltp") ? data["ltp"].Clone() : OAFeedPy.Integer(0));
				OAJson depth = data["depth"];
				v.PutRaw("buyBook", _feed_book(depth.IsObject ? depth["buy"] : null));
				v.PutRaw("sellBook", _feed_book(depth.IsObject ? depth["sell"] : null));
				return v;
			});
		}

		private static OAJson _feed_book(OAJson side)
		{
			OAJson book = OAJson.NewObject();
			int n = 0;
			if (side != null && side.IsArray)
			{
				foreach (OAJson level in side)
				{
					n++;
					OAJson entry = book.SetObject(n.ToString(CultureInfo.InvariantCulture));
					bool obj = level.IsObject;
					entry.Set("price", OAFeedPy.ToFloat(obj ? level["price"] : null));
					entry.PutRaw("qty", OAFeedPy.ToInt(obj ? level["quantity"] : null));
					entry.PutRaw("orders", OAFeedPy.ToInt(obj ? level["orders"] : null));
				}
			}
			// fewer than 5 levels: empty levels complete the structure
			for (int i = n; i < 5; i++)
			{
				OAJson entry = book.SetObject((i + 1).ToString(CultureInfo.InvariantCulture));
				entry.Set("price", 0.0);
				entry.PutRaw("qty", OAFeedPy.Integer(0));
				entry.PutRaw("orders", OAFeedPy.Integer(0));
			}
			return book;
		}
	}
}
