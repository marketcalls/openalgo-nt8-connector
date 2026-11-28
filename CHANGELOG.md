# Changelog

All notable changes to the OpenAlgo NinjaScript SDK are listed here. The project follows
[Semantic Versioning](https://semver.org).

## 1.0.0 (2026-11-28)

First release of the OpenAlgo NinjaScript SDK, the NinjaTrader 8 twin of the OpenAlgo
Python SDK 2.4.1.

Download: [OpenAlgo-NT8-v1.0.0.zip](https://github.com/marketcalls/openalgo-nt8-connector/releases/download/v1.0.0/OpenAlgo-NT8-v1.0.0.zip)

### Added

- `using NinjaTrader.NinjaScript.AddOns.OpenAlgo;` and `class api`, with the Python
  `api` constructor (`api_key`, `host`, `version`, `timeout`, `ws_port`, `ws_url`,
  `verbose`, `auto_reconnect`) plus the NinjaTrader options `owner`, `allow_historical`,
  `allow_playback` and `log`. Python method names and parameter names, Python defaults
  as optional parameters (so C# named arguments read like Python keywords), and the
  JSON payloads of Python 2.4.1, key by key and type by type.
- Order API: `placeorder`, `placesmartorder`, `basketorder`, `splitorder`,
  `orderstatus`, `openposition`, `modifyorder`, `cancelorder`, `closeposition`,
  `cancelallorder`.
- GTT API: `placegttorder`, `modifygttorder`, `cancelgttorder`, `gttorderbook`.
- Data API: `quotes`, `multiquotes`, `depth`, `symbol`, `search`, `history`,
  `intervals`, `interval`, `expiry`, `instruments`, `syntheticfuture`. `history` and
  `instruments` return the API's JSON with the rows as an array (Python returns pandas
  DataFrames); `history` rows are sorted and de-duplicated as pandas does, timestamps
  stay Unix epoch seconds.
- Account API: `ping`, `funds`, `orderbook`, `tradebook`, `positionbook`, `holdings`,
  `analyzerstatus`, `analyzertoggle`, `margin`, `charges`.
- Options API: `optiongreeks`, `optionsorder`, `optionsymbol`, `optionsmultiorder`,
  `optionchain`.
- Strategy management API: `strategylist`, `strategystatus`, `strategystart`,
  `strategystop`, `strategycloseall`, `strategycloseleg`, `strategyruns`,
  `strategyorders`, `strategyevents`.
- Strategy webhook class `OAStrategy` (Python `Strategy`; renamed because `Strategy` is
  NinjaTrader's strategy base class): `send`, `start`, `stop`, `signal`, `long_entry`,
  `long_exit`, `short_entry`, `short_exit`, with the same safety guard and queue as
  `api`. The `oaws_` token is never printed.
- Alerts: `telegram`, `whatsapp`, `discord`, `slack`.
- Utilities: `holidays`, `timings`.
- API-only endpoints (the set the MQL5 SDK 1.0.0 added, named after their endpoint
  paths): `ticker`, `pnlsymbols`, `chart`, `multioptiongreeks`, the Telegram bot
  management calls (`telegramconfig`, `telegramstart`, `telegramstop`, `telegramusers`,
  `telegrambroadcast`, `telegramstats`, `telegrampreferences`), the SIP backtester
  (`sipfrequencies`, `sipbacktest`), portfolio analytics (`portfoliobenchmarks`,
  `portfoliobacktest`, `portfoliotearsheet`, `portfolioholdings`) and sector rotation
  (`sectorrotationoptions`, `sectorrotation`).
- Client methods: `post` and `get` (raw calls for any endpoint), `response`,
  `last_status`, `last_raw`, `close`. `close()` does not wait for requests in flight and
  never aborts one: a request already on the wire returns the server's real answer;
  queued calls that have not started are not sent.
- WebSocket feed (Python feed.py): `connect`, `connect_async`, `disconnect`, LTP, quote,
  depth and order-update subscriptions with callbacks, the `get_*` caches, the
  `on_connect`, `on_disconnect`, `on_reconnect` and `on_error` hooks, automatic reconnect
  with backoff and subscription replay. Data callbacks run on a feed thread; the samples
  show how to move work to the NinjaScript thread with `TriggerCustomEvent`. As in
  Python, `disconnect()` and `close()` run the disconnect hook on the calling thread
  before they return.
- Ordered background queue: `enqueue` and `run_async` run calls one at a time, in
  submission order, so `OnBarUpdate` never waits for the network and orders reach
  OpenAlgo in the order they were placed.
- `OAJson`: the SDK's own JSON parser and writer (no Newtonsoft, no System.Text.Json),
  path readers (`r.Num("data.bids[0].price")`), enumeration, raw number text, and
  Python's exact float text on the wire (shortest round-trip digits, correctly rounded
  parsing). Reads have no side effects, so several threads may read one response.
- Errors never throw: transport, HTTP and server failures come back as Python's error
  objects (`connection_error`, `timeout_error`, `http_error`, `api_error`, `json_error`,
  `validation_error`, `unknown_error`), with Python's messages; Python's client-side
  checks return the same validation errors.
- Safety guard (the twin of the MQL5 SDK's Strategy Tester block): with `owner: this`,
  no request and no feed connection while the script processes historical data
  (including Strategy Analyzer backtests and optimizations) or while the Playback
  connection is in use (`historical_blocked`, `playback_blocked`).
- Logging at `verbose` 0, 1 or 2 to the NinjaScript Output window or a custom sink; the
  API key is never printed.
- Samples: `OpenAlgoSelfTest` (read-only checks), `OpenAlgoEMACrossover` (prints
  signals until `Enable orders` is true), `OpenAlgoOrderExamples` (needs `Confirm live
  orders`, and refuses live mode unless `Allow live mode` is true) and the
  `OpenAlgoFeedLTP` indicator.
- Release zip in the NinjaScript export archive layout (`Info.xml` plus the files at their
  `bin\Custom` paths), for a manual copy or NinjaTrader's importer.
- Tooling: `tools/compile.ps1`, `tools/parity.ps1` (request parity with Python 2.4.1
  against a mock server), `tools/feed-test.ps1` (WebSocket scenario parity),
  `tools/unit.ps1`, `tools/nt-compile.ps1` (compiles in a copy of `bin\Custom` as
  NinjaTrader does), `tools/package.ps1`.

### Known limitations

- The .NET WebSocket client cannot send pings, so a server that stays reachable but stops
  answering is not detected (TCP keep-alive detects a dead network path). Windows refuses
  the close codes 1012 to 1014; such a close arrives as a lost connection and the feed
  reconnects as usual.
- `history` and `instruments` return JSON, not DataFrames (see above).
