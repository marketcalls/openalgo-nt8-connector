// OpenAlgo NinjaScript SDK for NinjaTrader 8
// Utilities.cs: market calendar (holidays and timings), the twin of Python
// openalgo 2.4.1 utilities.py (UtilitiesAPI). Same method names, same
// parameter names, the same JSON body on the wire.
//
// Copyright (c) 2026 OpenAlgo. MIT licensed, see LICENSE.
//
// NOTE: utilities.py defines its own _make_request and _handle_response, but
// on the api class self._make_request reaches OrderAPI's (OrderAPI comes
// first in the MRO), so that is what this module mirrors: a non-200 answer
// becomes {"status": "error", "message": "HTTP <code>: <text>", "code":
// <code>, "error_type": "http_error"} and a 200 answer with status "error"
// becomes error_type "api_error".
//
// NOTE: the server's API docs list date as mandatory for market/timings;
// Python makes it optional and sends today's local date (datetime.now()) when
// it is None. Python is followed. The SIP, portfolio and sector rotation
// endpoints the MQL5 SDK groups with the utilities are API-only and live in
// Endpoints.cs.
#region Using declarations
using System;
using System.Globalization;
#endregion

namespace NinjaTrader.NinjaScript.AddOns.OpenAlgo
{
	public partial class api
	{
		/// <summary>
		/// Market holidays of a year, with the exchanges closed and the ones that stay open.
		/// POST /api/v1/market/holidays. Times are epoch milliseconds.
		/// Response: {"status": "success", "year": 2025, "timezone": "Asia/Kolkata", "data": [{"date": "2025-02-26", "description": "Maha Shivaratri", "holiday_type": "TRADING_HOLIDAY", "closed_exchanges": ["NSE", "BSE", "NFO", "BFO", "CDS", "BCD"], "open_exchanges": [{"exchange": "MCX", "start_time": 1740549000000, "end_time": 1740602700000}]}, ...]}.
		/// </summary>
		/// <param name="year">Year, 2020 to 2050; null (the default) is not sent and the server uses the current year.</param>
		public OAJson holidays(int? year = null)
		{
			OAJson payload = _payload()
				.SetOpt("year", year);
			return _make_request("market/holidays", payload);
		}

		/// <summary>
		/// Market timings of every exchange for one date. POST /api/v1/market/timings.
		/// Times are epoch milliseconds; an empty "data" array means the market is closed
		/// (a holiday).
		/// Response: {"status": "success", "data": [{"exchange": "NSE", "start_time": 1745984700000, "end_time": 1746007200000}, {"exchange": "BSE", "start_time": 1745984700000, "end_time": 1746007200000}, {"exchange": "MCX", "start_time": 1745983800000, "end_time": 1746037500000}]}.
		/// </summary>
		/// <param name="date">Date "YYYY-MM-DD"; null (the default) sends today's date on this computer's clock, as Python's datetime.now() does.</param>
		public OAJson timings(string date = null)
		{
			if (date == null)
				date = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
			OAJson payload = _payload()
				.Set("date", date);
			return _make_request("market/timings", payload);
		}
	}
}
