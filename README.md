# OpenAlgo NinjaScript SDK for NinjaTrader 8

![OpenAlgo NinjaScript SDK](assets/openalgo-nt8-connector-banner.png)

The OpenAlgo NinjaScript SDK is the NinjaTrader 8 twin of the
[OpenAlgo Python SDK](https://github.com/marketcalls/openalgo-python-library) 2.4.1, as the
[OpenAlgo MQL5 SDK](https://github.com/marketcalls/openalgo-mt5-connector) is its
MetaTrader 5 twin. Strategies, indicators and add-ons written in NinjaScript can place and
manage orders, read the account, fetch market data, run option analytics, send alerts and
stream the WebSocket feed of your self-hosted [OpenAlgo](https://www.openalgo.in) server,
which routes everything to your Indian broker.

You keep NinjaTrader's charts, indicators, bar types and order flow tools for the
analysis, and OpenAlgo does the trading: a signal on a NinjaTrader chart becomes an order
in your broker account, in analyzer mode (sandbox) first and live when you are ready.

It mirrors the Python `api` class:

- the same method names (`placeorder`, `quotes`, `optionchain`, `subscribe_ltp`, ...),
- the same parameter names, so C# named arguments read like Python keywords,
- the same JSON payloads on the wire, checked request by request against Python 2.4.1,
- the same error objects: calls never throw for network, HTTP or server errors,
- every REST endpoint of the OpenAlgo API documentation, the WebSocket feed and the public
  strategy webhook (`OAStrategy`, the Python `Strategy` class).

Python:

```python
from openalgo import api

client = api(api_key="your_api_key_here", host="http://127.0.0.1:5000")
response = client.placeorder(strategy="Python", symbol="NHPC", action="BUY", exchange="NSE",
                             price_type="MARKET", product="MIS", quantity=1)
print(response)        # {'orderid': '250408000989443', 'status': 'success'}
```

NinjaScript (C#):

```csharp
using NinjaTrader.NinjaScript.AddOns.OpenAlgo;

api client = new api(api_key: "your_api_key_here", host: "http://127.0.0.1:5000", owner: this);
OAJson response = client.placeorder(strategy: "Python", symbol: "NHPC", action: "BUY", exchange: "NSE",
                                    price_type: "MARKET", product: "MIS", quantity: 1);
Print(response.ToString());        // {"orderid":"250408000989443","status":"success"}
string orderid = response.Str("orderid");
```

Version 1.0.0. MIT licensed. Source and releases:
https://github.com/marketcalls/openalgo-nt8-connector

## Contents

- [What it covers](#what-it-covers)
- [Requirements](#requirements)
- [Installation](#installation)
- [Quick start inside a strategy](#quick-start-inside-a-strategy)
- [How Python calls map to C#](#how-python-calls-map-to-c)
- [Responses: OAJson](#responses-oajson)
- [Threading and the ordered queue](#threading-and-the-ordered-queue)
- [Safety](#safety)
- [Function reference](#function-reference)
- [WebSocket feed](#websocket-feed)
- [Strategy webhook](#strategy-webhook)
- [Samples](#samples)
- [Troubleshooting](#troubleshooting)
- [Building and testing](#building-and-testing)
- [Links](#links)
- [License](#license)

## What it covers

| Area | Python module | Methods |
|---|---|---|
| Orders | orders.py | `placeorder`, `placesmartorder`, `basketorder`, `splitorder`, `orderstatus`, `openposition`, `modifyorder`, `cancelorder`, `closeposition`, `cancelallorder` |
| GTT orders | gtt.py | `placegttorder`, `modifygttorder`, `cancelgttorder`, `gttorderbook` |
| Options | options.py | `optiongreeks`, `optionsorder`, `optionsymbol`, `optionsmultiorder`, `optionchain` |
| Market data | data.py | `quotes`, `multiquotes`, `depth`, `symbol`, `search`, `history`, `intervals`, `interval`, `expiry`, `instruments`, `syntheticfuture` |
| Account | account.py | `ping`, `funds`, `orderbook`, `tradebook`, `positionbook`, `holdings`, `analyzerstatus`, `analyzertoggle`, `margin`, `charges` |
| Utilities | utilities.py | `holidays`, `timings` |
| Alerts | telegram.py, whatsapp.py, discord.py, slack.py | `telegram`, `whatsapp`, `discord`, `slack` |
| Strategy module | strategy_api.py | `strategylist`, `strategystatus`, `strategystart`, `strategystop`, `strategycloseall`, `strategycloseleg`, `strategyruns`, `strategyorders`, `strategyevents` |
| Strategy webhook | strategy.py (`Strategy`) | class `OAStrategy`: `send`, `start`, `stop`, `signal`, `long_entry`, `long_exit`, `short_entry`, `short_exit` |
| WebSocket feed | feed.py | `connect`, `disconnect`, `subscribe_ltp`, `subscribe_quote`, `subscribe_depth`, `subscribe_orders` (and the unsubscribes), `get_ltp`, `get_quotes`, `get_depth`, `get_orders`, `get_subscriptions`, `on_connect`, `on_disconnect`, `on_reconnect`, `on_error` |
| API-only endpoints | (not in the Python SDK) | `ticker`, `pnlsymbols`, `chart`, `multioptiongreeks`, the Telegram bot management calls, the SIP backtester, portfolio analytics and sector rotation (the set the MQL5 SDK 1.0.0 added, named after their endpoint paths) |
| Client methods | base.py | `post`, `get` (raw calls for any endpoint), `response`, `last_status`, `last_raw`, `close`, plus `enqueue` and `run_async` |

## Requirements

- NinjaTrader 8 (built and checked against 8.1.9.1).
- A running OpenAlgo server and its API key (OpenAlgo web UI, API Key page).
- Nothing else: the SDK is plain NinjaScript source that uses only .NET Framework
  assemblies NinjaTrader already references. No DLL, no Newtonsoft, no extra install.

## Installation

Download the release zip:
[OpenAlgo-NT8-v1.0.0.zip](https://github.com/marketcalls/openalgo-nt8-connector/releases/download/v1.0.0/OpenAlgo-NT8-v1.0.0.zip)

The zip holds source files at their NinjaScript paths:

```
Info.xml                                     NinjaScript archive marker (used by the import route)
AddOns/OpenAlgo/Core/Base.cs, Http.cs, Json.cs   the client core, HTTP transport and OAJson
AddOns/OpenAlgo/*.cs                         one file per Python module (Orders.cs, Data.cs, Feed.cs, ...)
AddOns/OpenAlgo/LICENSE.txt                  the MIT license
Strategies/OpenAlgo/OpenAlgoEMACrossover.cs  sample strategy
Strategies/OpenAlgo/OpenAlgoSelfTest.cs      sample strategy (read-only checks)
Strategies/OpenAlgo/OpenAlgoOrderExamples.cs sample strategy (order examples, opt-in)
Indicators/OpenAlgo/OpenAlgoFeedLTP.cs       sample indicator (WebSocket LTP)
```

### Option A: copy the folders (recommended)

1. Close any open NinjaScript Editor window.
2. Extract the zip.
3. Copy its `AddOns`, `Strategies` and `Indicators` folders into your NinjaScript folder,
   `Documents\NinjaTrader 8\bin\Custom`, and merge them with the folders that are already
   there (only an `OpenAlgo` subfolder is added to each).
4. In NinjaTrader open **New > NinjaScript Editor** and press **F5** to compile (or
   restart NinjaTrader).

The samples are listed as OpenAlgoSelfTest, OpenAlgoEMACrossover and OpenAlgoOrderExamples
(strategies) and OpenAlgoFeedLTP (indicator).

### Option B: NinjaTrader's importer

The zip uses the layout of a NinjaTrader 8 NinjaScript export archive (an `Info.xml` at
the root, the files at their `bin\Custom` paths), the format **Tools > Import >
NinjaScript Add-On...** reads: choose the downloaded zip, confirm NinjaTrader's third-party
warning, and NinjaTrader copies the files and compiles them. If the import reports an error,
use Option A, which needs nothing but a file copy.

### Updating and removing

- Update: delete the three `OpenAlgo` folders (`bin\Custom\AddOns\OpenAlgo`,
  `bin\Custom\Strategies\OpenAlgo`, `bin\Custom\Indicators\OpenAlgo`), copy the new ones,
  press F5. Remove the samples from charts and the Strategies tab first.
- Remove: delete the same three folders and press F5 in the NinjaScript Editor.

NinjaTrader compiles every script in `bin\Custom` into one assembly, so a compile error
in any other script stops the whole compile. Fix or remove that script first (the
NinjaScript Editor lists the errors).

## Quick start inside a strategy

```csharp
#region Using declarations
using System;
using System.ComponentModel.DataAnnotations;
using NinjaTrader.NinjaScript.AddOns.OpenAlgo;
#endregion

namespace NinjaTrader.NinjaScript.Strategies
{
	public class MyOpenAlgoStrategy : Strategy
	{
		private api client;

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Name = "MyOpenAlgoStrategy";
				Calculate = Calculate.OnBarClose;
				ApiKey = "";
			}
			else if (State == State.Realtime)
			{
				// owner: this refuses every request while the strategy is historical,
				// in the Strategy Analyzer or on the Playback connection
				client = new api(ApiKey, "http://127.0.0.1:5000", owner: this);

				// a read-only call on the ordered queue: OnStateChange does not wait for it
				client.enqueue(c => c.funds(), r => Print("cash " + r.Str("data.availablecash")));
			}
			else if (State == State.Terminated)
			{
				if (client != null)
					client.close();
			}
		}

		protected override void OnBarUpdate()
		{
			if (State != State.Realtime || client == null || CurrentBar < 1)
				return;
			if (Close[0] > High[1])
			{
				// target a long position of 1; OpenAlgo trades only the difference
				client.enqueue(c => c.placesmartorder(strategy: "NinjaTrader", symbol: "RELIANCE", action: "BUY",
					exchange: "NSE", price_type: "MARKET", product: "MIS", quantity: 1, position_size: 1),
					r => Print("order: " + r.ToString()));
			}
		}

		[Display(Name = "API key", GroupName = "OpenAlgo", Order = 1)]
		public string ApiKey { get; set; }
	}
}
```

- Create the client in `State.Realtime` (or `State.DataLoaded`) and close it in
  `State.Terminated`. NinjaTrader calls `OnStateChange` for many instances that never run
  (the property grid, the strategy list), so do not create clients in `State.SetDefaults`.
- The chart's instrument produces the signal; the order goes to the OpenAlgo symbol you
  name. The instrument and the OpenAlgo symbol do not have to be the same.
- No NinjaTrader order is placed: the position lives in your broker account through
  OpenAlgo. Read it with `openposition`, `positionbook` or the order feed.

## How Python calls map to C#

1. Method names and parameter names are the Python ones (`price_type`, `position_size`,
   `order_id`, `expiry_date`, ...). Write named arguments and the call reads like Python:
   `client.splitorder(symbol: "YESBANK", exchange: "NSE", action: "SELL", quantity: 105, splitsize: 20)`.
2. The Python methods are keyword-only, so C# lists the required parameters first (in
   Python order) and the optional ones after them, with Python's defaults. With named
   arguments the order never matters.
3. Fields Python takes through `**kwargs` and the server accepts (`price`,
   `trigger_price`, `disclosed_quantity`, `splitsize`, ...) are explicit optional
   parameters.
4. Python `None` is C# `null`. An optional parameter left at `null` is left out of the
   request, exactly as Python leaves out `None`.
5. Python lists and dicts (`orders`, `legs`, `symbols`, `positions`, `instruments`, `to`)
   are `object` parameters: pass anonymous types, arrays, lists, dictionaries, your own
   classes (public properties) or `OAJson`:

```csharp
// Python: client.basketorder(orders=[{"symbol": "BHEL", "exchange": "NSE", "action": "BUY",
//                                     "quantity": 1, "pricetype": "MARKET", "product": "MIS"}, ...])
client.basketorder(orders: new[] {
    new { symbol = "BHEL",   exchange = "NSE", action = "BUY",  quantity = 1, pricetype = "MARKET", product = "MIS" },
    new { symbol = "ZOMATO", exchange = "NSE", action = "SELL", quantity = 1, pricetype = "MARKET", product = "MIS" } });

// Python: client.multiquotes(symbols=[{"symbol": "RELIANCE", "exchange": "NSE"}, {"symbol": "INFY", "exchange": "NSE"}])
OAJson q = client.multiquotes(symbols: new[] {
    new { symbol = "RELIANCE", exchange = "NSE" },
    new { symbol = "INFY", exchange = "NSE" } });
```

The wire format follows Python too: `placeorder` sends `"quantity": "1"` as a JSON string,
as Python's `str(quantity)` does, numbers keep every digit (`2450.05 * 1.1` is sent as
`2695.0550000000003`, as Python sends it), and the key order follows Python's.

Where Python returns a pandas DataFrame (`history`, `instruments`), the SDK returns the
API's JSON with the rows as an array under `"data"`. `history` rows are sorted by
timestamp with duplicates dropped, as pandas does, and `timestamp` stays Unix epoch
seconds (UTC); for Indian time use
`DateTimeOffset.FromUnixTimeSeconds(bar.Int("timestamp")).ToOffset(TimeSpan.FromHours(5.5))`.
`instruments()` without an exchange downloads all nine exchanges one by one, as Python
does; pass an exchange for a faster answer.

## Responses: OAJson

Every call returns a new `OAJson`. Reading never throws; a missing value gives the default:

```csharp
OAJson r = client.depth(symbol: "SBIN", exchange: "NSE");
double bestBid = r.Num("data.bids[0].price");       // or "data.bids.0.price"
long   volume  = r.Int("data.volume");               // numeric strings are parsed
string status  = r.Str("status");
bool   ok      = r.Bool("some.flag", false);
foreach (OAJson level in r["data"]["asks"])         // arrays and objects enumerate
    Print(level.Num("price") + " x " + level.Int("quantity"));
Print(r.Pretty());                                   // indented JSON
```

| Purpose | Members |
|---|---|
| Read | `Str(path, def)`, `Num(path, def)`, `Dbl(path, def)`, `Int(path, def)`, `Bool(path, def)`, `Path(path)`, indexers `r["key"]` and `r[0]`, `Has(key)`, `Count` / `Size()`, `Keys`, `Members`, `KeyAt(i)`, enumeration |
| Type | `Type`, `IsNull`, `IsBool`, `IsNumber`, `IsString`, `IsArray`, `IsObject`, `IsMissing` |
| Build | `OAJson.NewObject()`, `OAJson.NewArray()`, `OAJson.From(value)`, `Set(key, value)`, `SetOpt`, `SetStr`, `SetObject`, `SetArray`, `Add(value)`, `AddObject()`, `AddArray()`, `Remove`, `RemoveAt`, `Clear`, `Clone` |
| Text | `OAJson.Parse(text)`, `OAJson.TryParse(text, out value)`, `ToString()` (one line), `Pretty()` |
| Transport | `HttpStatus` (the HTTP status, -1 when no answer arrived), `RawBody` (the raw answer) |

Numbers keep their raw text, so `"availablecash": "320.66"` and `"ltp": 1187.75` both read
with `Num`, and a long order id never loses digits. `client.response()`,
`client.last_status()` and `client.last_raw()` describe the last completed request.

Reading an `OAJson` never changes it, so any number of threads may read the same response
at once (for example one an `on_done` callback stored and `OnBarUpdate` reads). Changing
one (`Set`, `Add`, `Remove`, `Clear`) while another thread reads it needs your own lock.

Errors come back as objects, with Python's types and messages:

```json
{"status": "error", "message": "Failed to connect to the server. Please check if the server is running.", "error_type": "connection_error"}
```

| `error_type` | Meaning |
|---|---|
| `connection_error`, `timeout_error`, `http_error` | Transport failures, with the Python messages; `http_error` also covers a non-200 answer (`"HTTP 403: ..."`, `code` set) |
| `api_error` | The server answered 200 with `"status": "error"` |
| `json_error` | The server did not answer with JSON |
| `validation_error` | A client-side check Python also makes failed; nothing was sent |
| `historical_blocked`, `playback_blocked` | Refused by the safety guard (see [Safety](#safety)); nothing was sent |
| `unknown_error` | Anything else, including a request that starts after `close()` (it is never sent) |

GTT, strategy management, `charges`, Discord and Slack return a non-200 JSON answer as the
server sent it, with `status` defaulting to `"error"` and `code` set, as Python's `_post`
does.

## Threading and the ordered queue

A call blocks the calling thread until OpenAlgo answers (120 s timeout by default, as in
Python). In `OnBarUpdate` and `OnStateChange` that stalls NinjaTrader's instrument
thread, so the client also has an ordered background queue:

```csharp
// fire and forget, with an optional callback
client.enqueue(c => c.placeorder(symbol: "NHPC", action: "BUY", exchange: "NSE"),
               r => Print("order: " + r.Str("orderid")));

// a Task for async code
Task<OAJson> t = client.run_async(c => c.orderstatus(order_id: "250828000185002"));
```

- Queued calls run one at a time, in submission order, on one background thread of the
  client, so two orders queued in sequence reach OpenAlgo in that sequence.
- `on_done` runs on that background thread. Print is fine there; do not touch series,
  `Draw` objects or NinjaTrader orders from it. Store the result and read it in
  `OnBarUpdate`, or hand it to the script's thread with `TriggerCustomEvent`.
- Never wait for a `run_async` task inside a queued call or an `on_done` callback (the
  worker would wait for itself), and never call `.Result` on it from `OnBarUpdate`.
- A queued call that throws completes with `error_type` `unknown_error`; the task never
  faults.
- `close()` does not wait for requests in flight (it waits up to 2 s for an open feed
  connection to close). A request already on the wire when it is called is not aborted
  (the server may already have placed the order): it finishes and returns the server's
  real answer to its caller or `on_done`. Queued calls that have not started return
  `unknown_error` "Cannot send a request, as the client has been closed." and are never
  sent. (Python's `close()` tears the connection down under a request in flight on
  another thread, which then reports an `http_error`.)
- The client itself is thread-safe and keeps one keep-alive connection pool. TLS 1.2 (and
  1.3 where Windows offers it) is enabled for `https` hosts.

## Safety

- **Backtests and Market Replay can never reach a live account.** Pass `owner: this`
  (the calling strategy, indicator or add-on). While the owner processes historical data
  (`State.Historical`, Strategy Analyzer backtests, optimizations and walk-forward runs)
  and while the Playback connection is in use, every request is refused with
  `error_type` `historical_blocked` or `playback_blocked`, and the WebSocket feed opens no
  connection. A call queued while historical stays refused even when it runs later.
  `allow_historical: true` and `allow_playback: true` lift the guard; leave them off
  unless you are sure.
- **Analyzer mode (sandbox):** test with OpenAlgo in analyzer mode first, so orders are
  simulated: the Analyzer toggle in the OpenAlgo web UI, or `client.analyzertoggle(mode: true)`.
  `client.analyzerstatus()` tells you which mode is active.
- **Account-wide calls:** `closeposition` and `cancelallorder` act on the whole account,
  not on one strategy.
- **Samples need explicit opt-in:** `OpenAlgoEMACrossover` only prints signals until
  `Enable orders` is true; `OpenAlgoOrderExamples` sends nothing until `Confirm live
  orders` is true, and then only while OpenAlgo is in analyzer mode unless `Allow live
  mode` is also true. The other samples are read-only.
- **Secrets:** the API key is never printed, not even at `verbose: 2` (it is masked in
  logged URLs and bodies). The samples mask it in the property grid, but NinjaTrader saves
  strategy and indicator inputs in your workspace and template files like any other
  input, so keep those files private. Treat the `oaws_` webhook token and the
  `telegramconfig()` answer as passwords too.
- **Logging:** `verbose: 0` is silent, `1` prints connection and failure lines, `2` every
  request. Lines go to the NinjaScript Output window (the owner's Output tab), or to your
  own sink with `log: line => ...`.

## Function reference

All methods below are members of `api` (except `OAStrategy`). Every endpoint is under
`<host>/api/v1/` unless noted. "API-only" marks endpoints of the OpenAlgo API that have no
Python SDK method; they are named after the endpoint path.

### Client (Python api and BaseAPI)

| Member | C# signature |
|---|---|
| constructor | `api(string api_key, string host = "http://127.0.0.1:5000", string version = "v1", double timeout = 120.0, int? ws_port = null, string ws_url = null, int verbose = 0, bool auto_reconnect = true, object owner = null, bool allow_historical = false, bool allow_playback = false, Action<string> log = null)` |
| `post` (raw call) | `OAJson post(string endpoint, object payload = null)` |
| `get` (raw call) | `OAJson get(string endpoint, object query = null)` |
| `enqueue` | `void enqueue(Func<api, OAJson> call, Action<OAJson> on_done = null)` |
| `run_async` | `Task<OAJson> run_async(Func<api, OAJson> call)` |
| `response`, `last_status`, `last_raw` | `OAJson response()`, `int last_status()`, `string last_raw()` |
| `close` (also `Dispose`) | `void close()` |
| properties | `base_url`, `timeout`, `verbose` (settable), `auto_reconnect` (settable), `ws_url`, `ws_port`, `ws_host`, `owner`, `allow_historical`, `allow_playback`, `block_reason`, `closed`, `queue_count`, `log_sink` |
| version | `OpenAlgoSdk.Version` ("1.0.0"), `OpenAlgoSdk.PythonSdkVersion` ("2.4.1") |

The first eight constructor parameters are Python's `api(api_key, host, version, timeout,
ws_port, ws_url, verbose, auto_reconnect)`; the last four are the NinjaTrader additions.
`post` and `get` add `apikey` when it is missing, so a future endpoint needs no SDK
update: `client.post("someendpoint", new { symbol = "SBIN" })`.

### Order API (orders.py)

| Method | Endpoint | C# signature |
|---|---|---|
| `placeorder` | POST `placeorder` | `OAJson placeorder(string symbol, string action, string exchange, string strategy = "Python", string price_type = "MARKET", string product = "MIS", double quantity = 1, double? price = null, double? trigger_price = null, int? disclosed_quantity = null)` |
| `placesmartorder` | POST `placesmartorder` | `OAJson placesmartorder(string symbol, string action, string exchange, double position_size, string strategy = "Python", string price_type = "MARKET", string product = "MIS", double quantity = 1, double? price = null, double? trigger_price = null, int? disclosed_quantity = null)` |
| `basketorder` | POST `basketorder` | `OAJson basketorder(object orders, string strategy = "Python")` |
| `splitorder` | POST `splitorder` | `OAJson splitorder(string symbol, string action, string exchange, double quantity, int splitsize, string strategy = "Python", string price_type = "MARKET", string product = "MIS", double? price = null, double? trigger_price = null, int? disclosed_quantity = null)` |
| `orderstatus` | POST `orderstatus` | `OAJson orderstatus(string order_id, string strategy = "Python")` |
| `openposition` | POST `openposition` | `OAJson openposition(string symbol, string exchange, string product, string strategy = "Python")` |
| `modifyorder` | POST `modifyorder` | `OAJson modifyorder(string order_id, string symbol, string action, string exchange, string product, double quantity, double price, string strategy = "Python", string price_type = "LIMIT", int disclosed_quantity = 0, double trigger_price = 0)` |
| `cancelorder` | POST `cancelorder` | `OAJson cancelorder(string order_id, string strategy = "Python")` |
| `closeposition` | POST `closeposition` | `OAJson closeposition(string strategy = "Python")` |
| `cancelallorder` | POST `cancelallorder` | `OAJson cancelallorder(string strategy = "Python")` |

### GTT API (gtt.py)

| Method | Endpoint | C# signature |
|---|---|---|
| `placegttorder` | POST `placegttorder` | `OAJson placegttorder(string symbol, string action, string exchange, string strategy = "Python", string trigger_type = "SINGLE", string product = "CNC", double quantity = 1, string price_type = "LIMIT", double price = 0, double triggerprice_sl = 0, double triggerprice_tg = 0, double? stoploss = null, double? target = null, string expires_at = null)` |
| `modifygttorder` | POST `modifygttorder` | `OAJson modifygttorder(string trigger_id, string symbol, string action, string exchange, string strategy = "Python", string trigger_type = "SINGLE", string product = "CNC", double quantity = 1, string price_type = "LIMIT", double price = 0, double triggerprice_sl = 0, double triggerprice_tg = 0, double? stoploss = null, double? target = null)` |
| `cancelgttorder` | POST `cancelgttorder` | `OAJson cancelgttorder(string trigger_id, string strategy = "Python")` |
| `gttorderbook` | POST `gttorderbook` | `OAJson gttorderbook(string status = null)` |

### Data API (data.py)

| Method | Endpoint | C# signature |
|---|---|---|
| `quotes` | POST `quotes` | `OAJson quotes(string symbol, string exchange)` |
| `multiquotes` | POST `multiquotes` | `OAJson multiquotes(object symbols)` |
| `depth` | POST `depth` | `OAJson depth(string symbol, string exchange)` |
| `symbol` | POST `symbol` | `OAJson symbol(string symbol, string exchange)` |
| `search` | POST `search` | `OAJson search(string query, string exchange = null)` |
| `history` | POST `history` | `OAJson history(string symbol, string exchange, string interval, string start_date, string end_date, string source = "api")` |
| `intervals` | POST `intervals` | `OAJson intervals()` |
| `interval` | POST `intervals` | `OAJson interval()` |
| `expiry` | POST `expiry` | `OAJson expiry(string symbol, string exchange, string instrumenttype)` |
| `instruments` | GET `instruments` | `OAJson instruments(string exchange = null)` |
| `syntheticfuture` | POST `syntheticfuture` | `OAJson syntheticfuture(string underlying, string exchange, string expiry_date)` |

### Account API (account.py)

| Method | Endpoint | C# signature |
|---|---|---|
| `ping` | POST `ping` | `OAJson ping()` |
| `funds` | POST `funds` | `OAJson funds()` |
| `orderbook` | POST `orderbook` | `OAJson orderbook()` |
| `tradebook` | POST `tradebook` | `OAJson tradebook()` |
| `positionbook` | POST `positionbook` | `OAJson positionbook()` |
| `holdings` | POST `holdings` | `OAJson holdings()` |
| `analyzerstatus` | POST `analyzer` | `OAJson analyzerstatus()` |
| `analyzertoggle` | POST `analyzer/toggle` | `OAJson analyzertoggle(bool mode)` |
| `margin` | POST `margin` | `OAJson margin(object positions)` |
| `charges` | POST `charges` | `OAJson charges(string symbol, string exchange, string action, string product, double quantity, double price)` |

### Options API (options.py)

| Method | Endpoint | C# signature |
|---|---|---|
| `optiongreeks` | POST `optiongreeks` | `OAJson optiongreeks(string symbol, string exchange, double? interest_rate = null, double? forward_price = null, string underlying_symbol = null, string underlying_exchange = null, string expiry_time = null)` |
| `optionsorder` | POST `optionsorder` | `OAJson optionsorder(string underlying, string exchange, string offset, string option_type, string action, double quantity, string strategy = "Python", int? strike_int = null, string expiry_date = null, string price_type = "MARKET", string product = "MIS", int? splitsize = null, double? price = null, double? trigger_price = null, int? disclosed_quantity = null)` |
| `optionsymbol` | POST `optionsymbol` | `OAJson optionsymbol(string underlying, string exchange, string offset, string option_type, string strategy = null, int? strike_int = null, string expiry_date = null)` |
| `optionsmultiorder` | POST `optionsmultiorder` | `OAJson optionsmultiorder(string strategy, string underlying, string exchange, object legs, string expiry_date = null, int? strike_int = null)` |
| `optionchain` | POST `optionchain` | `OAJson optionchain(string underlying, string exchange, string expiry_date = null, int? strike_count = null, bool? with_greeks = null, double? interest_rate = null)` |

### Strategy management API (strategy_api.py)

| Method | Endpoint | C# signature |
|---|---|---|
| `strategylist` | POST `strategy/list` | `OAJson strategylist(string status = null, string q = null)` |
| `strategystatus` | POST `strategy/status` | `OAJson strategystatus(long strategy_id)` |
| `strategystart` | POST `strategy/start` | `OAJson strategystart(long strategy_id, string mode)` |
| `strategystop` | POST `strategy/stop` | `OAJson strategystop(long strategy_id)` |
| `strategycloseall` | POST `strategy/close_all` | `OAJson strategycloseall(long strategy_id)` |
| `strategycloseleg` | POST `strategy/close_leg` | `OAJson strategycloseleg(long strategy_id, long leg_id)` |
| `strategyruns` | POST `strategy/runs` | `OAJson strategyruns(long strategy_id, int? limit = null)` |
| `strategyorders` | POST `strategy/orders` | `OAJson strategyorders(long strategy_id, long? run_id = null)` |
| `strategyevents` | POST `strategy/events` | `OAJson strategyevents(long strategy_id, long? run_id = null, string kind = null, string severity = null, int? limit = null)` |

### Telegram API (telegram.py)

| Method | Endpoint | C# signature |
|---|---|---|
| `telegram` | POST `telegram/notify` | `OAJson telegram(string username, string message, int priority = 5, bool? wait_for_delivery = null)` |

### WhatsApp, Discord and Slack APIs (whatsapp.py, discord.py, slack.py)

| Method | Endpoint | C# signature |
|---|---|---|
| `whatsapp` | POST `whatsapp/notify` | `OAJson whatsapp(string message = null, object to = null, string username = null, string image = null, string document = null, string caption = null, string filename = null, bool wait_for_delivery = true)` |
| `discord` | POST `discord/notify` | `OAJson discord(string message, bool wait_for_delivery = false)` |
| `slack` | POST `slack/notify` | `OAJson slack(string message, bool wait_for_delivery = false)` |

### Utilities API (utilities.py)

| Method | Endpoint | C# signature |
|---|---|---|
| `holidays` | POST `market/holidays` | `OAJson holidays(int? year = null)` |
| `timings` | POST `market/timings` | `OAJson timings(string date = null)` |

### API-only endpoints (Endpoints.cs)

| Method | Endpoint | C# signature |
|---|---|---|
| `ticker` (API-only) | GET `ticker/<EXCHANGE:SYMBOL>` | `OAJson ticker(string symbol, string from, string to, string interval = null, string format = "json")` |
| `pnlsymbols` (API-only) | POST `pnl/symbols` | `OAJson pnlsymbols()` |
| `chart` (API-only) | GET `chart`, POST `chart` | `OAJson chart(object preferences = null)` |
| `multioptiongreeks` (API-only) | POST `multioptiongreeks` | `OAJson multioptiongreeks(object symbols, double? interest_rate = null, string expiry_time = null)` |
| `telegramconfig` (API-only) | GET `telegram/config`, POST `telegram/config` | `OAJson telegramconfig(object config = null)` |
| `telegramstart` (API-only) | POST `telegram/start` | `OAJson telegramstart()` |
| `telegramstop` (API-only) | POST `telegram/stop` | `OAJson telegramstop()` |
| `telegramusers` (API-only) | GET `telegram/users` | `OAJson telegramusers(string broker = null, bool? notifications_enabled = null)` |
| `telegrambroadcast` (API-only) | POST `telegram/broadcast` | `OAJson telegrambroadcast(string message)` |
| `telegramstats` (API-only) | GET `telegram/stats` | `OAJson telegramstats(int days = 7)` |
| `telegrampreferences` (API-only) | GET `telegram/preferences`, POST `telegram/preferences` | `OAJson telegrampreferences(long telegram_id, object preferences = null)` |
| `sipfrequencies` (API-only) | GET `sip/frequencies` | `OAJson sipfrequencies()` |
| `sipbacktest` (API-only) | POST `sip/backtest` | `OAJson sipbacktest(string symbol, string start_date, string end_date, double amount, string exchange = "NSE", string frequency = "monthly", int day_of_month = 1, double step_up_percent = 0, string cost_model = "indian_equity", string cost_exchange = "NSE", double brokerage_percent = 0, double brokerage_flat = 0, object charges = null, double? gst_rate = null, double cost_bps = 0, double slippage = 0, string benchmark = null, string benchmark_exchange = "NSE_INDEX", string source = "db", bool include_grids = true)` |
| `portfoliobenchmarks` (API-only) | GET `portfolio/benchmarks` | `OAJson portfoliobenchmarks()` |
| `portfoliobacktest` (API-only) | POST `portfolio/backtest` | `OAJson portfoliobacktest(object holdings, string start_date, string end_date, string benchmark = null, string benchmark_exchange = "NSE_INDEX", string rebalance = "never", double drift_band = 0, string cost_model = "indian_equity", double brokerage_pct = 0, string cost_exchange = "NSE", object charges = null, double? gst_rate = null, double cost_bps = 0, double slippage = 0, double initial_capital = 100000, double risk_free_rate = 0, string source = "db")` |
| `portfoliotearsheet` (API-only) | POST `portfolio/tearsheet` | `OAJson portfoliotearsheet(object holdings, string start_date, string end_date, string benchmark = null, string benchmark_exchange = "NSE_INDEX", string rebalance = "never", double drift_band = 0, string cost_model = "indian_equity", double brokerage_pct = 0, string cost_exchange = "NSE", object charges = null, double? gst_rate = null, double cost_bps = 0, double slippage = 0, double initial_capital = 100000, double risk_free_rate = 0, string source = "db")` |
| `portfolioholdings` (API-only) | POST `portfolio/holdings` | `OAJson portfolioholdings(int lookback_days = 365, string benchmark = "NIFTY", string benchmark_exchange = "NSE_INDEX", double risk_free_rate = 0, string source = "db")` |
| `sectorrotationoptions` (API-only) | GET `sectorrotation/options` | `OAJson sectorrotationoptions()` |
| `sectorrotation` (API-only) | POST `sectorrotation` | `OAJson sectorrotation(string benchmark = "NIFTY", string timeframe = "daily", string source = "db", object instruments = null)` |

### Strategy webhook (strategy.py, class OAStrategy)

Posts to `<host>/strategy/webhook/<token>` (not under `/api/v1`, no API key).

| Method | C# signature |
|---|---|
| constructor | `OAStrategy(string host_url, string webhook_id = null, string webhook_token = null, double timeout = 30.0, object owner = null, bool allow_historical = false, bool allow_playback = false, int verbose = 0, Action<string> log = null)` |
| `send` | `OAJson send(object payload)` |
| `start` | `OAJson start(string mode)` |
| `stop` | `OAJson stop()` |
| `signal` | `OAJson signal(string action, long? leg_id = null, string symbol = null, string exchange = null)` |
| `long_entry`, `long_exit`, `short_entry`, `short_exit` | `OAJson long_entry(long? leg_id = null, string symbol = null, string exchange = null)` (the same for the other three) |
| `strategyorder` (removed in Python) | marked obsolete: a call does not compile |
| `enqueue`, `run_async` | `void enqueue(Func<OAStrategy, OAJson> call, Action<OAJson> on_done = null)`, `Task<OAJson> run_async(Func<OAStrategy, OAJson> call)` |
| `response`, `last_status`, `last_raw`, `close` | as on `api` |
| properties | `host_url`, `webhook_url`, `timeout`, `verbose`, `owner`, `allow_historical`, `allow_playback`, `block_reason`, `closed`, `queue_count`; vocabularies `OAStrategy.BATCH_ACTIONS`, `SIGNAL_ACTIONS`, `RUN_MODES` |

### WebSocket feed (feed.py)

| Method | Frame | C# signature |
|---|---|---|
| `connect` | WS open + `{"action": "authenticate"}` | `bool connect()` |
| `connect_async` (C# only) | as `connect`, on a thread-pool thread | `Task<bool> connect_async()` |
| `disconnect` | WS close | `void disconnect()` |
| `subscribe_ltp` | `subscribe`, mode 1 | `bool subscribe_ltp(object instruments, Action<OAJson> on_data_received = null)` |
| `subscribe_quote` | `subscribe`, mode 2 | `bool subscribe_quote(object instruments, Action<OAJson> on_data_received = null)` |
| `subscribe_depth` | `subscribe`, mode 3 | `bool subscribe_depth(object instruments, Action<OAJson> on_data_received = null)` |
| `unsubscribe_ltp`, `unsubscribe_quote`, `unsubscribe_depth` | `unsubscribe` | `bool unsubscribe_ltp(object instruments)` (and the others) |
| `subscribe_orders`, `unsubscribe_orders` | `subscribe_orders`, `unsubscribe_orders` | `bool subscribe_orders(Action<OAJson> on_order_update = null)`, `bool unsubscribe_orders()` |
| `get_ltp`, `get_quotes`, `get_depth` | none (local cache) | `OAJson get_ltp(string exchange = null, string symbol = null)` (and the others) |
| `get_orders`, `get_subscriptions` | none (local) | `OAJson get_orders()`, `OAJson get_subscriptions()` |
| `on_connect`, `on_disconnect`, `on_reconnect` | none (hooks) | `Action<OAJson> on_connect(Action<OAJson> callback)` (and the others) |
| `on_error` | none (hook) | `Action<Exception, OAJson> on_error(Action<Exception, OAJson> callback)` |
| `remove_hook` | none | `bool remove_hook(Delegate callback)` |
| properties | none | `connected`, `authenticated`, `feed_state`, `ltp_data`, `quotes_data`, `depth_data`, `order_data`, `ltp_callback`, `quote_callback`, `depth_callback`, `order_callback` |

## WebSocket feed

```csharp
// in State.Realtime of an indicator or strategy
client = new api(ApiKey, "http://127.0.0.1:5000", owner: this);   // feed: ws://127.0.0.1:8765
client.subscribe_ltp(new[] { new { exchange = "NSE", symbol = "RELIANCE" } }, tick =>
{
    // feed thread: {"type": "market_data", "symbol": "RELIANCE", "exchange": "NSE", "mode": 1,
    //               "data": {"ltp": 1424.0, "timestamp": 1712345678901}}
    double ltp = tick.Num("data.ltp");
    TriggerCustomEvent(o => { Value[0] = (double)o; }, ltp);   // runs on the script's thread
});
client.connect_async();     // connect() blocks up to about 10 s; never block OnStateChange

// in State.Terminated
client.close();             // also disconnects the feed
```

- The feed URL comes from `host` as in Python 2.4.1: `http://host` gives
  `ws://host:8765`, `https://host` gives `wss://host/ws`; `ws_port` or `ws_url` override it.
- Every data callback (`subscribe_ltp`, `subscribe_quote`, `subscribe_depth`,
  `subscribe_orders`) runs on the socket thread of the feed, never on the NinjaScript
  instrument thread or the UI thread. Hooks (`on_connect`, `on_disconnect`,
  `on_reconnect`, `on_error`) run on a feed thread too (the socket thread, the reconnect
  thread or a timer thread), with one exception, as in Python: `disconnect()`, and
  `close()` which calls it, run the disconnect hook (and any hook still queued) on the
  thread that called them, before they return. In a NinjaScript that is `OnStateChange`
  (State.Terminated), so a hook that can run there must return quickly and must not
  block, wait for a `run_async` task, or call `TriggerCustomEvent` or `Dispatcher.Invoke`
  (the script is shutting down). `Print` is fine.
- Callbacks and hooks arrive one at a time, in the order things happened, and no SDK lock
  is held while they run, so a callback may call any feed method. Keep them short: the
  socket processes no ticks while one runs.
- Never touch `Close[0]`, series, `Draw` objects or NinjaTrader orders from a callback. In
  a strategy or indicator hand the work to the script's thread with
  `TriggerCustomEvent(o => { ... }, payload)`, or store values (lock, `volatile`,
  `Interlocked`) and read them in `OnBarUpdate`. `get_ltp`, `get_quotes`, `get_depth`,
  `get_orders` and `get_subscriptions` return thread-safe copies and can be read from
  `OnBarUpdate`. An add-on updates its window through its `Dispatcher`.
- Subscriptions made before `connect()` are sent once the key is accepted. With
  `auto_reconnect` (the default) a dropped connection is retried with a backoff of 1, 2,
  5, 10, 30 and 60 s and the subscriptions are replayed; `on_reconnect` fires when the
  session is restored (missed ticks are not replayed by the server).
- With `owner: this`, `connect()` returns false and opens no socket while the guard
  blocks (historical processing, Strategy Analyzer, Playback).
- Windows limits: the .NET WebSocket client cannot send pings, so a server that stays
  reachable but stops answering is not detected. A dead network path is: the feed turns
  on TCP keep-alive (20 s idle, 1 s probes) for the socket of its connection. The close
  codes 1012 to 1014 (the OpenAlgo server sends 1012 when the broker session changes)
  are refused by Windows and arrive as a lost connection; the feed reconnects and
  resubscribes as usual.

## Strategy webhook

```csharp
OAStrategy strategy = new OAStrategy(host_url: "http://127.0.0.1:5000",
                                     webhook_token: "oaws_your_webhook_token_here", owner: this);

// batch strategy: mode is required on start
Print(strategy.start(mode: "sandbox").ToString());
// {"status":"success","result":"ok","message":"Strategy start accepted","strategy_id":7,"run_id":42}
Print(strategy.stop().ToString());

// signal strategy: name the leg by id, or by symbol and exchange
strategy.long_entry(leg_id: 1);
strategy.long_exit(leg_id: 1);
strategy.short_entry(symbol: "RELIANCE", exchange: "NSE");
strategy.short_exit(symbol: "RELIANCE", exchange: "NSE");
```

The `oaws_` token is the whole credential: treat it (and `webhook_url`) as a password; the
SDK never prints it. Every documented outcome is returned, not raised; read `result`
(`ok`, `rejected_dedupe`, `rejected_cooling_off`, `rejected_live_disabled`, ...).
`OAStrategy` has the same safety guard, queue and logging options as `api`.

## Samples

| File | What it does |
|---|---|
| `Strategies/OpenAlgo/OpenAlgoSelfTest.cs` | Read-only checks printed to the Output window: SDK version, `ping`, `funds`, `analyzerstatus` and `quotes` for one symbol, with PASS or FAIL per check. Sends no order |
| `Strategies/OpenAlgo/OpenAlgoEMACrossover.cs` | EMA crossover on the chart's bars that sends `placesmartorder` with `position_size` (long on a bullish cross, short or flat on a bearish cross) for the OpenAlgo symbol you set. Acts only on bars that close in real time, once per bar, through `client.enqueue`. Prints signals only until `Enable orders` is true |
| `Strategies/OpenAlgo/OpenAlgoOrderExamples.cs` | One example of each order call with the Python documentation's values: `placeorder` (MARKET, LIMIT, SL, SL-M), `placesmartorder`, `modifyorder`, `cancelorder`, `basketorder`, `splitorder`, `optionsorder`, `optionsmultiorder`, `placegttorder`, `cancelgttorder`, and with `Run close and cancel all` also `closeposition` and `cancelallorder`. Sends nothing until `Confirm live orders` is true, and refuses to send unless OpenAlgo is in analyzer mode or `Allow live mode` is true |
| `Indicators/OpenAlgo/OpenAlgoFeedLTP.cs` | Subscribes to the LTP of one OpenAlgo symbol over the WebSocket feed and plots it in its own panel, moving each tick to the indicator's thread with `TriggerCustomEvent`; disconnects in `State.Terminated` |

To run a sample strategy: open a chart (any instrument), right-click, **Strategies...**,
add it from the list, fill in the API key and host, tick **Enabled** and
press OK. The output appears in **New > NinjaScript Output**. The samples act when the
strategy reaches real time, after the chart's historical bars are processed.

## Troubleshooting

| Symptom | Cause and fix |
|---|---|
| `historical_blocked` | The call was made while the script processed historical data or ran in the Strategy Analyzer. Make live calls from `State.Realtime` or later. |
| `playback_blocked` | The Playback connection is connected. Disconnect it (Connections menu) for live trading, or pass `allow_playback: true` if you really mean to send requests while replaying. |
| `connection_error` | OpenAlgo is not running at `host`, or a firewall blocks it. Open the host URL in a browser on the same PC. |
| `http_error` "HTTP 403: ... Invalid openalgo apikey" | Wrong API key. Copy it again from the OpenAlgo API Key page. |
| `http_error` "Request URL is missing an 'http://' or 'https://' protocol" | Write the host with its scheme: `http://127.0.0.1:5000`. |
| `timeout_error` | The server took longer than `timeout` seconds (120 by default). |
| The feed never connects | The WebSocket server listens on port 8765 by default; behind an https reverse proxy the feed is `wss://host/ws`. Pass `ws_url` when your server uses another URL, and set `verbose: 1` to see the connection lines. |
| NinjaTrader freezes while a call runs | A blocking call ran on the instrument or UI thread. Use `enqueue` or `run_async`, and do not wait on the task there. |
| Compile error "The type or namespace name 'api' could not be found" | Add `using NinjaTrader.NinjaScript.AddOns.OpenAlgo;` at the top of your script. |
| Compile errors in files that are not OpenAlgo's | NinjaTrader compiles every script together; fix or remove the broken script, then press F5. |
| Compile error about a duplicate `OpenAlgo...` type | An older copy of the SDK or the samples is still in `bin\Custom`; delete it. |
| Warning CS0436 "conflicts with the imported type" | Harmless: NinjaTrader's own `NinjaTrader.Vendor.dll` and compiled add-ons carry copies of NinjaScript types, and NinjaTrader's own scripts get the same warning. |
| Nothing in the Output window | Logging is off by default (`verbose: 0`); print the responses yourself, or pass `verbose: 1`. |

## Building and testing

The repository's tools check the SDK without NinjaTrader running and without a real
OpenAlgo account:

```
powershell -NoProfile -ExecutionPolicy Bypass -File tools/compile.ps1 -Full
powershell -NoProfile -ExecutionPolicy Bypass -File tools/parity.ps1 -Full
powershell -NoProfile -ExecutionPolicy Bypass -File tools/feed-test.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tools/unit.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tests/strategy-endpoints/run.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tools/nt-compile.ps1 -Full
powershell -NoProfile -ExecutionPolicy Bypass -File tools/package.ps1
```

- `compile.ps1` builds the SDK into a plain .NET Framework 4.8 console
  (`-define:OPENALGO_NO_NINJATRADER`), one module or all of them.
- `parity.ps1` runs the cases in `tests/parity/cases/` (every public method, optional
  parameters unset and set, error paths) through the published Python SDK 2.4.1 and
  through this SDK against a local mock server, and compares every request: method, path,
  query, and body keys and value types. It needs Python with `openalgo==2.4.1`.
- `feed-test.ps1` runs the same WebSocket scenario (subscribe, ticks, server errors,
  drops, reconnect and replay, edge frames) through Python 2.4.1 and this SDK against a
  mock WebSocket server and compares steps, events, frames and log lines. It needs the
  Python `websockets` package.
- `unit.ps1` runs the Core checks (JSON, exact number text against CPython, the queue,
  the guard, the HTTP pipeline).
- `tests/strategy-endpoints/run.ps1` checks the GET routes of the API-only endpoints and
  the webhook class beyond what the shared parity cases express.
- `nt-compile.ps1` compiles the SDK and the samples in a copy of your `bin\Custom` folder
  exactly as NinjaTrader does (same references, language version and platform) and
  reports the SDK's own errors and warnings; your own folder is only read.
- `package.ps1` builds `dist/OpenAlgo-NT8-v1.0.0.zip`.

Contributor conventions (layout, signature rules, payload building, gates): [DESIGN.md](DESIGN.md).

## Links

- Source and releases: https://github.com/marketcalls/openalgo-nt8-connector
- OpenAlgo documentation: https://docs.openalgo.in
- OpenAlgo API documentation: https://docs.openalgo.in/api-documentation/v1
- OpenAlgo Python SDK: https://github.com/marketcalls/openalgo-python-library
- OpenAlgo MQL5 SDK (MetaTrader 5 twin): https://github.com/marketcalls/openalgo-mt5-connector

## Openflare Technologies Ecosystem

This project is part of the **Openflare Technologies Ecosystem**, created by **Rajandran R** and developed and maintained by **Openflare Technologies**.

Website: [openflare.in](https://openflare.in)

## License

MIT. See [LICENSE](LICENSE).
