# OpenAlgo NinjaScript SDK: design and contributor conventions

This file is the contract for everyone who adds or changes SDK code. The SDK is the
NinjaTrader 8 twin of the published OpenAlgo Python SDK **2.4.1** (`pip install
openalgo==2.4.1`), exactly as the OpenAlgo MQL5 SDK is its MetaTrader 5 twin. When this
file and the Python SDK disagree about what goes on the wire, the Python SDK wins.

Source of truth for every method: the installed Python 2.4.1 package
(`site-packages/openalgo/*.py`). Never the development checkout of the Python library,
which holds unreleased work.

## 1. Layout

```
AddOns/OpenAlgo/Core/Json.cs     OAJson (value, parser, writer), OANumbers, OABigNum
AddOns/OpenAlgo/Core/Http.cs     OAHttp transport, OAHttpResult
AddOns/OpenAlgo/Core/Base.cs     OpenAlgoSdk, IOAOwnerState, OAQuery, OAResponses, OAGuard,
                                 OALog, OAWorkQueue, OAFeedUrl, and the api core
AddOns/OpenAlgo/<Module>.cs      one file per Python module (see the table below)
AddOns/OpenAlgo/OAStrategy.cs    the webhook class (Python Strategy)
Strategies/OpenAlgo/, Indicators/OpenAlgo/   samples (see 6.6)
tests/parity/                    mock server, Python runner, C# harness, comparator, cases
tests/unit/                      Core unit checks
tests/feed/                      WebSocket mock, Python and C# scenario drivers, comparator
tests/strategy-endpoints/        GET-route and OAStrategy checks the parity cases cannot express
tools/                           compile.ps1, parity.ps1, unit.ps1, nt-compile.ps1,
                                 feed-test.ps1, package.ps1
dist/                            the release zip (tools/package.ps1)
```

Installed into NinjaTrader as `Documents\NinjaTrader 8\bin\Custom\AddOns\OpenAlgo\...`
(and `Strategies\OpenAlgo`, `Indicators\OpenAlgo`). NinjaTrader compiles every `.cs`
under `bin\Custom` into one `NinjaTrader.Custom.dll`, so `internal` members are visible
to user scripts too; that is accepted.

| File | Python module | Python class | Response handler |
|---|---|---|---|
| Orders.cs | orders.py | OrderAPI | `_make_request` |
| Gtt.cs | gtt.py | GTTAPI | `_post` |
| Options.cs | options.py | OptionsAPI | `_make_request` |
| Data.cs | data.py | DataAPI | `_make_request`; GET instruments: `_get(..., OAMode.Legacy)` |
| Account.cs | account.py | AccountAPI | `_make_request`; `charges`: `_post` |
| Utilities.cs | utilities.py | UtilitiesAPI | `_make_request` |
| Telegram.cs | telegram.py | TelegramAPI | `_make_request` |
| WhatsApp.cs | whatsapp.py | WhatsAppAPI | `_make_request` (see 6.1) |
| Discord.cs | discord.py | DiscordAPI | `_post` |
| Slack.cs | slack.py | SlackAPI | `_post` |
| StrategyApi.cs | strategy_api.py | StrategyAPI | `_post` |
| Endpoints.cs | (none: API-only endpoints, the set MT5 SDK 1.0.0 added) | | `_post` / `_get(..., OAMode.Base)` |
| Feed.cs | feed.py, _feed_*.py | FeedAPI | WebSocket |
| OAStrategy.cs | strategy.py | Strategy | `OAResponses.Webhook` |

## 2. Hard rules

1. Namespace `NinjaTrader.NinjaScript.AddOns.OpenAlgo`. The client is
   `public partial class api`; each module file adds methods to it. The webhook class is
   `OAStrategy` (never `Strategy`: it would collide with NinjaTrader's Strategy). The
   response type is `OAJson`.
2. **A module depends only on Core**, never on another module. It must compile with
   `tools/compile.ps1 -Modules <Module>` alone. Shared helpers go into Core (ask for them
   rather than calling a sibling module).
3. NinjaTrader-typed code (anything from `NinjaTrader.Cbi`, `NinjaTrader.Gui`,
   `NinjaTrader.NinjaScript.State`, ...) only inside `#if !OPENALGO_NO_NINJATRADER`,
   written with `global::NinjaTrader...` names. Verify every NinjaTrader member you use
   by reflecting over `C:\Program Files\NinjaTrader 8\bin\NinjaTrader.Core.dll` (or by
   finding it in NinjaTrader's own scripts in `bin\Custom`); never guess.
4. Allowed references: mscorlib, System, System.Core, System.Net.Http (and, in NT-only
   blocks, the NinjaTrader assemblies). No Newtonsoft, no System.Text.Json, no
   System.Web.Extensions, no System.Numerics, no System.Runtime.Serialization, no
   `dynamic` (Microsoft.CSharp). C# features must work on .NET Framework 4.8 with
   LangVersion 13: no `init` accessors, no records, no ranges/indices on strings, no
   default interface methods, no nullable reference annotations.
5. REST methods **never throw** for network, HTTP, server or argument problems: they
   return an OAJson error (section 5). Each call returns a NEW OAJson.
6. The API key is never printed, not even at verbose 2. Log through `_log` only (it masks
   the key). Treat the `oaws_` webhook token and `telegramconfig` replies as secrets too.
7. Text style everywhere (code, comments, logs, docs): no emoji or icon glyphs, no em or
   en dashes, never name a specific Indian broker, call OpenAlgo's simulated mode
   "analyzer mode (sandbox)" and give it no other name, say "real" or "latest" data
   rather than "live" in trader prose (a streaming feed may say "live ticks"). Keep
   source files ASCII; write non-ASCII test text with `\uXXXX` escapes.
8. Never write to `Documents\NinjaTrader 8` and never launch NinjaTrader. Never send a
   request to the real server at `http://127.0.0.1:5000` (parity uses the mock).

## 3. Signatures

Method names and parameter names are exactly Python's (snake_case), so named arguments
read like Python keywords:

```csharp
client.placeorder(strategy: "Python", symbol: "NHPC", action: "BUY", exchange: "NSE",
                  price_type: "MARKET", product: "MIS", quantity: 1);
```

Python methods are keyword-only, so there is no positional order to keep. In C#:

1. **Required parameters first, in Python order**, then **optional parameters, in Python
   order**, then the `**kwargs` fields the server accepts, as explicit optional
   parameters (check the server schema in `openalgo/restx_api/` and what the MQL5 SDK
   1.0.0 offers; a docstring kwarg the schema rejects is not offered, with a NOTE).
2. Python defaults become C# defaults. Python `None` defaults become `null`.
3. Types:

| Python parameter | C# type | Example |
|---|---|---|
| str | `string` (null = None) | `symbol`, `exchange`, `expiry_date` |
| str with a default | `string x = "Python"` | `strategy` |
| optional str (None) | `string x = null` | `underlying_symbol` |
| price, rate, any float | `double`, optional `double? x = null` | `price`, `interest_rate` |
| quantity (fractional on crypto) | `double` | `quantity`, `position_size` |
| count, size, limit, year, days, port | `int`, optional `int? x = null` | `splitsize`, `strike_count` |
| id (strategy, run, leg, telegram) | `long`, optional `long? x = null` | `strategy_id`, `leg_id` |
| bool | `bool`, optional `bool? x = null` | `wait_for_delivery` |
| list or dict | `object` | `orders`, `legs`, `symbols`, `positions`, `instruments` |
| a value that may be str or list (`to` of whatsapp) | `object` | |

4. `object` parameters accept OAJson, IDictionary, IEnumerable and arrays, anonymous
   types and POCOs (public properties and fields), strings, bools, numbers and null.
   Convert with `OAJson.From(value)` inside a try/catch of `OAJsonException` and return
   `_unexpected(e.Message)` on failure. Never modify the caller's value.
5. No overloads that differ only by parameter type: the harness binds by name and the
   C# caller writes named arguments. Where the MQL5 SDK has a read and a write overload
   (`chart()` / `chart(preferences)`), use one method with an optional `object`
   parameter whose null selects the read form.
6. Python attributes become C# properties with the Python name (`base_url`, `ws_url`).
   C#-only additions also use snake_case (`enqueue`, `run_async`, `block_reason`).
7. Every public member gets an XML doc comment: the endpoint (`POST /api/v1/<path>`),
   one line per parameter, and the example response from the Python docs. Doc comments
   must be well-formed XML (NinjaTrader's project builds documentation; escape `<` as
   `&lt;`).

## 4. Building the JSON body

The body must equal Python's for the same arguments: the same keys, the same JSON value
types and the same values (key order follows Python insertion order; the comparison
itself ignores order). Build it from `_payload()` (a new object holding `"apikey"`
first) and chain the OAJson setters, one per Python line, in Python's order:

| Python | C# |
|---|---|
| `"k": v` | `.Set("k", v)` |
| `"k": str(v)` | `.SetStr("k", v)` |
| `if v is not None: payload["k"] = v` | `.SetOpt("k", v)` |
| `if v is not None: payload["k"] = str(v)` (the kwargs loops) | `.SetStrOpt("k", v)` |
| `if v: payload["k"] = v` (truthiness) | `if (!string.IsNullOrEmpty(v)) payload.Set("k", v);` (and `!= 0`, `== true` for numbers and bools: mirror the truthiness exactly) |
| `"k": float(v)` | `.Set("k", v)` with `v` typed `double` |
| `"k": int(v)` | `.Set("k", (long)v)` or an `int` parameter |
| `"k": [..]`, `"k": {..}` | `.Set("k", OAJson.From(list))`, or build with `SetArray` / `AddObject` |

Number text, the part that is easy to get wrong:

- `.Set("k", double)` writes the JSON number as Python's json module writes a float:
  `1.0`, `16.5`, `1e-05`. `.Set("k", int)` / `long` writes an integer.
- `.SetStr("k", double)` is Python `str()` of a **typed number parameter**: a whole value
  prints as an integer (`"1"`, `"-5"`, `"24500"`), as Python prints the int a caller
  passes (Python's defaults are ints: `quantity=1`), any other value as Python prints a
  float (`"16.5"`, `"2695.0550000000003"`, `"nan"`). A C# double cannot carry whether the
  caller wrote `100` or `100.0`; the SDK sends `"100"` (Python would send `"100.0"` for a
  float); the server reads both the same way.
- `.SetStr("k", object)` / `OAJson.PyStr(value)` is Python `str()` of a value as Python
  would hold it: `None`, `True`, `1`, `1.0`, `0.1`, `[1, 'a']`, `{'k': 1}`. A JSON number
  inside an OAJson keeps its kind: an integer literal is a Python int (`"1"`), any other
  literal a Python float (`1.0` gives `"1.0"`, `1e2` gives `"100.0"`). Use this for values
  inside caller lists (basketorder converts each int or float with `str()`).
- Shortest round-trip digits are computed exactly (`OANumbers.PyRepr`), and parsing is
  correctly rounded (`OANumbers.TryParseJsonNumber`); both match CPython on 220000 test
  values. Never use `double.ToString()` or `double.Parse` for wire text: .NET Framework's
  16 and 17 digit formatting and parsing are not exact.
- NaN and infinities cannot be sent: the writer raises the error Python's HTTP client
  raises, and the request returns `unknown_error` "An unexpected error occurred: Out of
  range float values are not JSON compliant: nan" without sending. `str()` of NaN is
  `"nan"` and is sent as text, as Python does.

GET requests: build the query with `_query()` (an `OAQuery` holding `apikey` first),
`.Add(key, value)` and `.AddOpt(key, value)`. Values follow httpx: True/False become
`true`/`false`, None becomes an empty value, anything else Python `str()`; encoding is
`quote_plus`. Path pieces go through `OAQuery.Quote(text)`.

## 5. Responses and errors

Python's `api` class reaches two response handlers, and the SDK mirrors both (the module
table in section 1 says which one a module uses):

- `_make_request(endpoint, payload)`: Python `OrderAPI._make_request`. Every mixin method
  that calls `self._make_request` reaches OrderAPI's version on the `api` class
  (OrderAPI comes first in the MRO), whatever its own module defines. Non-200 gives
  `{"status": "error", "message": "HTTP <code>: <body text>", "code": <code>,
  "error_type": "http_error"}`; a 200 with `"status": "error"` gives
  `{"status": "error", "message": <server message or "Unknown error">, "code": 200,
  "error_type": "api_error"}`; a body that is not JSON gives `json_error` with
  `raw_response`; a JSON value that is not an object gives `unknown_error`
  "'list' object has no attribute 'get'" (the Python AttributeError text).
- `_post(endpoint, payload)`: Python `BaseAPI._post`. A non-200 JSON object comes back
  as the server sent it, with `status` defaulting to `"error"` and `code` set.
- `_get(endpoint, query, OAMode.Legacy | OAMode.Base, text_ok)`: GET with the handler of
  your choice; `text_ok: true` turns a 200 answer that is not a JSON object into
  `{"status": "success", "data": "<text>"}` (CSV, HTML, plain text routes).
- `_send(method, endpoint, query, body, mode, text_ok)`: the general form (for a POST
  that may answer with text).
- `OAResponses.Webhook(OAHttpResult)`: Python `Strategy.send` (strategy.py), for
  OAStrategy.

Transport failures, the same types and messages as Python:

| error_type | message |
|---|---|
| `timeout_error` | Request timed out. The server took too long to respond. |
| `connection_error` | Failed to connect to the server. Please check if the server is running. |
| `http_error` | HTTP error occurred: <detail> (also a URL without http:// or https://) |
| `unknown_error` | An unexpected error occurred: <detail> (also every request that starts after `close()`; a request already on the wire is never aborted by `close()` and returns its real answer) |

Client-side checks:

- A check Python performs and answers with a dict (`{"status": "error", "error_type":
  "validation_error", ...}`) is `return _validation_error("<Python's exact message>");`.
  Other Python-built error dicts (`no_data`, `processing_error`) use
  `_error(message, error_type)` with Python's message and key set.
- Where Python raises while building the request (TypeError, AttributeError, ValueError
  from arguments), the C# method sends nothing and returns
  `_unexpected("<Python's exception text>")` (error_type `unknown_error`); use
  `OAJson.PyTypeName(value)` to build texts such as "'NoneType' object is not iterable".
  Python's `warnings.warn` deprecations become `_log(1, "SDK", "...")` lines.
- Guard refusals (section 7) return `historical_blocked` or `playback_blocked`.

Where Python returns a pandas DataFrame (`history`, `instruments`), return the API's JSON
with the rows as an array, as the MQL5 SDK does, and state it in the doc comment.

## 6. Module notes

1. WhatsApp: whatsapp.py has its own `_handle_response` that surfaces the JSON message of
   a non-200 answer, but on the `api` class `self._make_request` resolves to OrderAPI's,
   so Python 2.4.1 actually returns `"HTTP <code>: <text>"`. Mirror what the `api` class
   does (use `_make_request`).
2. Python methods that loop over `**kwargs` "for future API extensions" (orderstatus,
   cancelorder, ...) get no extra parameters unless the server schema accepts a field.
   The raw `post` / `get` client methods cover future fields and endpoints.
3. Feed.cs implements the partial hooks Core declares: `partial void _feed_init()` (end
   of the constructor) and `partial void _feed_close()` (in `close()`). The feed reads
   `_ws_url`, `_ws_port`, `_auto_reconnect`, `_verbose`, calls `_guard()` before opening a
   connection (a non-null result means: do not connect, return that error), logs through
   `_log(level, category, message)` with Python's categories (WS, AUTH, SUB, LTP, QUOTE,
   DEPTH, ERROR), and uses System.Net.WebSockets.ClientWebSocket (System.dll). Callbacks
   run on the feed's background thread; document it. Python's `websockets` 16.0 package
   is installed for a WebSocket mock.
4. OAStrategy.cs builds its own `OAHttp(timeout)` (default 30 s), posts to
   `host_url.rstrip('/') + "/strategy/webhook/" + token` (no apikey), maps answers with
   `OAResponses.Webhook`, checks `OAGuard.Reason(owner, allow_historical,
   allow_playback)` before sending (refusals use `OAGuard.Message(reason, "OAStrategy")`)
   and logs with `OALog.Emit(sink, owner, OALog.Format(category, text))`, masking the
   token itself.
5. Feed threading. Every feed data callback runs on the socket thread of the connection,
   never on the NinjaScript instrument thread or the UI thread. Hooks run on the feed
   thread that delivers them (the socket thread, the reconnect thread or a timer thread
   for a late reconnect hook), with one exception, as in Python 2.4.1: `disconnect()`
   (and `close()`, which calls it) drains the hook queue on the calling thread, so the
   disconnect hook (and any hook still queued) runs there before it returns. Inside a
   NinjaScript that is the OnStateChange thread (State.Terminated): document that such
   a hook must not block, wait for a `run_async` task, or call TriggerCustomEvent or
   Dispatcher.Invoke. Callbacks and hooks are delivered one at a time, in the order
   things happened, and no SDK lock is held while they run, so a callback may call any
   feed method; keep it short, as the socket processes no ticks while it runs.
   Never touch `Close[0]`, series, Draw objects or NinjaTrader orders from a callback. In
   a Strategy or Indicator, hand the work to the script thread with
   `TriggerCustomEvent(o => { ... }, payload)` (NinjaScriptBase.TriggerCustomEvent(
   Action<object>, object) and (Action<object>, int barsIndex, object), verified by
   reflection on NinjaTrader.Core.dll 8.1.9.1); or store values (lock, volatile,
   Interlocked) and read them in OnBarUpdate. `get_ltp`, `get_quotes`, `get_depth`,
   `get_orders` and `get_subscriptions` are thread-safe copies and can be read from
   OnBarUpdate. An AddOn updates its window through its Dispatcher
   (`Dispatcher.InvokeAsync`). `connect()` blocks until the API key is accepted (up to
   about 10 s): from OnStateChange use `connect_async()`; call `disconnect()` or
   `close()` in State.Terminated. With `owner: this`, `connect()` returns false and opens
   no socket while the guard blocks (State.Historical, Strategy Analyzer, Playback).
6. Samples (Strategies/OpenAlgo, Indicators/OpenAlgo). Namespace
   `NinjaTrader.NinjaScript.Strategies.OpenAlgo` or
   `NinjaTrader.NinjaScript.Indicators.OpenAlgo` (the folder). Create the client in
   State.Realtime (or State.DataLoaded) with `owner: this`, never in State.SetDefaults,
   and close it in State.Terminated. Do the network work through `enqueue`, `run_async`
   or `connect_async`, never blocking OnBarUpdate or OnStateChange. Secrets (API key) and
   the host are plain `[Display]` inputs, the key with `[PasswordPropertyText(true)]` (as
   NinjaTrader's own ShareServices do), and never `[NinjaScriptProperty]`, which would
   print them in the chart and strategy labels. Anything that sends an order is off by
   default (`EnableOrders`, `ConfirmLiveOrders`). An indicator carries the "NinjaScript
   generated code" region in NinjaTrader's exact form; with the sub-namespace the cache
   type is `OpenAlgo.<Name>` inside `NinjaTrader.NinjaScript.Indicators` and
   `Indicators.OpenAlgo.<Name>` in the MarketAnalyzerColumn and Strategy partials.

## 7. Core services available to modules

Private members of `api` (usable from any module file):

| Member | Use |
|---|---|
| `_api_key`, `_base_url`, `_timeout`, `_verbose`, `_ws_url`, `_ws_port`, `_ws_host`, `_auto_reconnect`, `_owner` | configuration |
| `OAJson _payload()` | new body with `apikey` first |
| `OAQuery _query()` | new query with `apikey` first |
| `OAJson _make_request(string endpoint, OAJson payload)` | POST, OrderAPI handler |
| `OAJson _post(string endpoint, OAJson payload)` | POST, BaseAPI handler |
| `OAJson _get(string endpoint, OAQuery query, OAMode mode, bool text_ok = false)` | GET |
| `OAJson _send(string method, string endpoint, OAQuery query, OAJson body, OAMode mode, bool text_ok, bool withhold_body = false)` | anything else; `withhold_body` keeps a body that may carry a credential out of the verbose 2 log (telegramconfig) |
| `OAJson _validation_error(string message)` | Python validation_error |
| `OAJson _error(string message, string error_type)` | any Python-built error |
| `OAJson _unexpected(string message)` | Python exception before sending |
| `OAJson _guard()` | null, or the guard's error (feed: check before connecting) |
| `void _log(int level, string category, string message)` | log (level 0 always, 1 basic, 2 debug), key masked |

`_verbose` and `_auto_reconnect` are volatile fields: the public `verbose` and
`auto_reconnect` properties are settable at runtime, as Python's attributes are, so read
the field each time rather than caching it.

Public Core helpers for modules (shared code goes here, never into a sibling module):

| Helper | Use |
|---|---|
| `OANumbers.IntText(double)` | Python `int()` of a float as exact decimal text, also beyond the long range (`int(1e20)`); null for NaN or an infinity |
| `OAJson.PyRepr(string)` | Python `repr()` of a string, for Python's error texts (`'abc'`, `"it's"`) |
| `OAJson.PyStr(object)`, `OAJson.PyTypeName(object)` | Python `str()` and the Python type name of a value |
| `OAGuard.Message(reason, owner_class = "api")` | the guard's refusal text, naming the constructor that takes the opt-in |

The safety guard (`OAGuard`): with `owner: this` (any NinjaScript), every request and
the feed are refused while `owner.State == State.Historical`, while a strategy runs in
the Strategy Analyzer (`Category` Backtest, Optimize, WalkForward, WalkForwardAnchored,
MultiObjective), and while the Playback connection is in use
(`Connection.PlaybackConnection != null`, or the strategy's account is a Playback
account). `allow_historical: true` / `allow_playback: true` lift it. Queued calls are
checked when queued and again when sent. Non-NinjaScript owners may implement
`IOAOwnerState` (the unit checks do).

OAJson: every read (indexers, `Str`/`Num`/`Int`/`Bool`, `Has`, `Path`, enumeration,
`ToString`, `Clone`) is free of side effects, so one value may be read by many threads
at once. Keep it that way: any cache (the key index of a large object, the parsed
double of a number) is built by the writers or published only when complete
(`Volatile.Write`), never half-built on a read. The unit checks run concurrent first
reads ("json concurrent reads").

Closing: `OAHttp.Dispose` (behind `close()`) never cancels a request already sent. It
refuses new requests (MsgClosed) and releases the `HttpClient` when the last request in
flight ends, so a request the server may have acted on always returns its real answer.

Threading: one `HttpClient` per client (keep-alive, thread-safe). `enqueue` and
`run_async` run calls one at a time, in submission order, on one background thread per
client (idle for a minute, the thread ends; the next call starts a new one). `on_done`
runs on that thread. Never wait on a `run_async` task from inside a queued call or an
`on_done` callback (the worker would wait for itself).

## 8. Parity cases

Every module has `tests/parity/cases/<module>.json` (lower-case file name: Orders gives
`orders.json`, StrategyApi gives `strategyapi.json`). `core.json` always runs too. Cover
every public method, with optional parameters both unset and set, plus the error paths
your module adds (validation errors with `"compare_result": true`).

```json
{"id": "placeorder-sl-all-kwargs", "method": "placeorder",
 "kwargs": {"symbol": "INFY", "action": "BUY", "exchange": "NSE", "price_type": "SL",
            "price": 1500.5, "trigger_price": 1499.05, "disclosed_quantity": 5}}
```

| Field | Meaning |
|---|---|
| `id` | unique across all case files |
| `method`, `kwargs` | the call; Python gets the kwargs, C# binds them by parameter name |
| `py_method` / `cs_method`, `py_kwargs` / `cs_kwargs` | when the two sides differ (e.g. Python `_post`, C# `post`) |
| `init`, `py_init`, `cs_init` | constructor kwargs besides api_key and host (both sides; `py_init` replaces `init` for Python; `cs_init` is merged into `init` for C#) |
| `py_class`, `cs_class` | build another SDK class instead of `api` (`"py_class": "Strategy", "cs_class": "OAStrategy"`); it gets only the init kwargs, so pass `"host_url": "$HOST"` there; it is closed with `close()` (or Dispose) |
| `expect_exception` | both sides must raise (only for constructors that Python lets raise, e.g. `Strategy` without a token) |
| `reply` | the mock's answer: `{"status": 200, "json": {...}}` or `{"status": 500, "body": "text", "content_type": "text/plain"}` |
| `compare_result` | also compare the returned JSON (use it for error shapes and validation errors) |
| `attrs` | compare these attributes after construction (no call when `method` is absent) |
| `cs_only` | skip on the Python side (rare; explain why in the id) |

Strings `$APIKEY` and `$HOST` are replaced by the test key and the mock URL. NaN and
Infinity are allowed in case files. The JSON value of each kwarg must fit the C# type:
a number for `double`, an integer literal for `int`/`long`, a string for `string`; when
Python accepts another type (e.g. `quantity="1"`) put the Python form in `py_kwargs`
and the C# form in `cs_kwargs`. Do not use whole float literals (`100.0`) for parameters
sent with `str()`: Python would send `"100.0"`, the SDK sends `"100"` (section 4). A case
whose method takes an `object` parameter runs twice on the C# side (OAJson values, then
plain .NET lists and dictionaries, `<id>#native`); both must match.

The comparison: same number of requests; per request the same method, path, query
(decoded, order-insensitive), Content-Type, and body keys and value types (numbers by
value, strings exactly, bools never numbers). A C# exception always fails.

## 9. Gates

Run from the repository root (PowerShell 5.1 or Git Bash):

```
powershell -NoProfile -ExecutionPolicy Bypass -File tools/compile.ps1 -Modules <Module>
powershell -NoProfile -ExecutionPolicy Bypass -File tools/parity.ps1 -Modules <Module>
powershell -NoProfile -ExecutionPolicy Bypass -File tools/nt-compile.ps1 -Modules <Module>
powershell -NoProfile -ExecutionPolicy Bypass -File tools/unit.ps1      (after Core changes)
```

All must be green: compile `Result: 0 errors, 0 warnings`; parity `0 different`;
nt-compile `Result (our files): 0 errors, 0 warnings` and exit 0 (the user's own files'
warnings are reported separately and are not ours to fix); unit `0 failed`.

nt-compile lists CS0436 "conflicts with the imported type" warnings in our files under
their own heading and does not count them: they come from referenced assemblies that
carry their own copies of NinjaScript types (NinjaTrader's NinjaTrader.Vendor.dll and
compiled third-party add-ons), and NinjaTrader's own scripts get the same warnings.
`-Clean` compiles against NinjaTrader's own scripts only, without third-party
references.

Release gate (all from the repository root):

```
powershell -NoProfile -ExecutionPolicy Bypass -File tools/compile.ps1 -Full -Target none
powershell -NoProfile -ExecutionPolicy Bypass -File tools/unit.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tools/parity.ps1 -Full -RunName parity-full
python -I tests/parity/gtt_options_raise_texts.py tests/out/parity-full
python -I tests/parity/data_tidy_check.py tests/out/parity-full/csharp.json tests/parity/cases/data.json
powershell -NoProfile -ExecutionPolicy Bypass -File tools/feed-test.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tests/strategy-endpoints/run.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tools/nt-compile.ps1 -Full
powershell -NoProfile -ExecutionPolicy Bypass -File tools/nt-compile.ps1 -Full -Clean
powershell -NoProfile -ExecutionPolicy Bypass -File tools/package.ps1
```

`gtt_options_raise_texts.py` checks the error texts C# returns where Python raises
(GTT and options), `data_tidy_check.py` the pandas-like ordering of `history` rows;
both read the output of the parity run named in their arguments.
Outputs go to `tests/out/<RunName>/` (defaults: `compile-<modules>-harness`,
`parity-<modules>`, `nt-<modules>`, `unit`), so parallel runs for different modules
never collide; pass `-RunName` when two runs would share a name.
