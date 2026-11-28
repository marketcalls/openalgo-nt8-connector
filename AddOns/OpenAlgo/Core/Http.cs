// OpenAlgo NinjaScript SDK for NinjaTrader 8
// Core/Http.cs: the HTTP transport (System.Net.Http.HttpClient) and the
// mapping of its failures to the error types and messages of the Python SDK.
//
// Copyright (c) 2026 OpenAlgo. MIT licensed, see LICENSE.
//
// One OAHttp holds one HttpClient (keep-alive, thread-safe) for the life of
// a client, like the httpx.Client of the Python SDK. Calls are synchronous:
// the SDK blocks the calling thread until the answer arrives or the timeout
// passes. Redirects are not followed and cookies are kept per client, as
// httpx does by default.
//
// NOTE: closing never aborts a request that is already on the wire. The
// server may act on such a request (place the order), so it finishes and
// returns its real answer (or its own timeout); the HttpClient is released
// when the last such request ends. Only a request that starts after the
// close gets the closed-client error. Python's close() tears the connection
// down under a request in flight on another thread, which then reports an
// http_error although the server may have acted on it.
#region Using declarations
using System;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
#endregion

namespace NinjaTrader.NinjaScript.AddOns.OpenAlgo
{
	/// <summary>The outcome of one HTTP exchange.</summary>
	internal sealed class OAHttpResult
	{
		/// <summary>HTTP status code, or -1 when no response arrived.</summary>
		internal int Status = -1;
		/// <summary>Body decoded as text (null when no response arrived).</summary>
		internal string Text;
		/// <summary>Content-Type of the response, or null.</summary>
		internal string ContentType;
		/// <summary>Null for a response; otherwise timeout_error, connection_error, http_error or unknown_error.</summary>
		internal string ErrorType;
		/// <summary>The message the Python SDK returns for that failure.</summary>
		internal string ErrorMessage;
		/// <summary>Time the exchange took.</summary>
		internal long ElapsedMs;

		internal bool Failed { get { return ErrorType != null; } }

		internal static OAHttpResult Failure(string errorType, string message)
		{
			OAHttpResult r = new OAHttpResult();
			r.ErrorType = errorType;
			r.ErrorMessage = message;
			return r;
		}
	}

	/// <summary>HTTP transport shared by the SDK clients.</summary>
	internal sealed class OAHttp : IDisposable
	{
		internal const string MsgTimeout = "Request timed out. The server took too long to respond.";
		internal const string MsgConnect = "Failed to connect to the server. Please check if the server is running.";
		internal const string MsgClosed = "An unexpected error occurred: Cannot send a request, as the client has been closed.";
		internal const string MsgMissingProtocol = "HTTP error occurred: Request URL is missing an 'http://' or 'https://' protocol.";

		private static readonly object tlsLock = new object();
		private static bool tlsDone;

		private readonly HttpClient client;
		private readonly object gate = new object();
		private volatile bool closed;   // no new request may start (written under gate)
		private int inFlight;           // requests started and not finished (under gate)
		private bool released;          // the HttpClient was disposed (under gate)

		/// <summary>Creates the transport. timeout is in seconds; 0, a negative value or NaN waits without limit.</summary>
		internal OAHttp(double timeoutSeconds)
		{
			EnsureTls();
			HttpClientHandler handler = new HttpClientHandler();
			handler.AllowAutoRedirect = false;
			handler.UseCookies = true;
			handler.CookieContainer = new CookieContainer();
			handler.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
			client = new HttpClient(handler, true);
			client.Timeout = ToTimeout(timeoutSeconds);
			client.DefaultRequestHeaders.ExpectContinue = false;
			client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "openalgo-ninjatrader/" + OpenAlgoSdk.Version);
			client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "*/*");
		}

		internal bool IsClosed { get { return closed; } }

		private static TimeSpan ToTimeout(double seconds)
		{
			if (double.IsNaN(seconds) || seconds <= 0.0 || seconds * 1000.0 >= int.MaxValue)
				return Timeout.InfiniteTimeSpan;
			double ms = Math.Round(seconds * 1000.0);
			if (ms < 1.0)
				ms = 1.0;
			return TimeSpan.FromMilliseconds(ms);
		}

		/// <summary>
		/// Turns on TLS 1.2 (and TLS 1.3 where the enum exists) for this process. A process
		/// left at SystemDefault already lets Windows pick the newest protocol, so it is not
		/// changed.
		/// </summary>
		internal static void EnsureTls()
		{
			if (tlsDone)
				return;
			lock (tlsLock)
			{
				if (tlsDone)
					return;
				tlsDone = true;
				try
				{
					SecurityProtocolType current = ServicePointManager.SecurityProtocol;
					if ((int)current == 0)
						return; // SystemDefault: the OS chooses, TLS 1.2 and 1.3 included
					SecurityProtocolType wanted = current | SecurityProtocolType.Tls12;
					if (Enum.IsDefined(typeof(SecurityProtocolType), 12288))
						wanted |= (SecurityProtocolType)12288; // Tls13
					if (wanted != current)
						ServicePointManager.SecurityProtocol = wanted;
				}
				catch (Exception)
				{
					// leave the process setting as it is
				}
			}
		}

		/// <summary>
		/// Settings for the connections to one host: more than the .NET Framework default of
		/// 2 parallel connections, no Nagle delay on small order requests, no 100-continue wait.
		/// </summary>
		internal static void TuneServicePoint(Uri uri)
		{
			try
			{
				ServicePoint sp = ServicePointManager.FindServicePoint(uri);
				if (sp.ConnectionLimit < 20)
					sp.ConnectionLimit = 20;
				sp.UseNagleAlgorithm = false;
				sp.Expect100Continue = false;
			}
			catch (Exception)
			{
				// tuning is optional
			}
		}

		/// <summary>
		/// Checks a URL the way httpx does before sending. Returns null when it can be sent,
		/// otherwise the failure.
		/// </summary>
		internal static OAHttpResult CheckUrl(string url, out Uri uri)
		{
			uri = null;
			if (url == null)
				return OAHttpResult.Failure("http_error", MsgMissingProtocol);
			int sep = url.IndexOf("://", StringComparison.Ordinal);
			if (sep <= 0)
				return OAHttpResult.Failure("http_error", MsgMissingProtocol);
			string scheme = url.Substring(0, sep).ToLowerInvariant();
			if (scheme != "http" && scheme != "https")
				return OAHttpResult.Failure("http_error", "HTTP error occurred: Request URL has an unsupported protocol '" + scheme + "://'.");
			int hostStart = sep + 3;
			if (hostStart >= url.Length || url[hostStart] == '/' || url[hostStart] == '?' || url[hostStart] == '#')
				return OAHttpResult.Failure("http_error", MsgMissingProtocol);
			if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || string.IsNullOrEmpty(uri.Host))
			{
				// httpx answers a host it cannot resolve with ConnectError
				uri = null;
				return OAHttpResult.Failure("connection_error", MsgConnect);
			}
			return null;
		}

		/// <summary>
		/// Sends one request and waits for the answer. body is null for a request without a
		/// body. Never throws: failures come back as an OAHttpResult with ErrorType set.
		/// </summary>
		internal OAHttpResult Send(string method, string url, byte[] body, string contentType)
		{
			Stopwatch watch = Stopwatch.StartNew();
			OAHttpResult result = SendCore(method, url, body, contentType);
			result.ElapsedMs = watch.ElapsedMilliseconds;
			return result;
		}

		private OAHttpResult SendCore(string method, string url, byte[] body, string contentType)
		{
			lock (gate)
			{
				if (closed)
					return OAHttpResult.Failure("unknown_error", MsgClosed);
				inFlight++;
			}
			try
			{
				return SendOpen(method, url, body, contentType);
			}
			finally
			{
				bool release;
				lock (gate)
				{
					inFlight--;
					release = closed && inFlight == 0 && !released;
					if (release)
						released = true;
				}
				if (release)
					Release();
			}
		}

		// Sends while the transport is held open by SendCore.
		private OAHttpResult SendOpen(string method, string url, byte[] body, string contentType)
		{
			Uri uri;
			OAHttpResult bad = CheckUrl(url, out uri);
			if (bad != null)
				return bad;
			TuneServicePoint(uri);

			HttpRequestMessage request = null;
			HttpResponseMessage response = null;
			SynchronizationContext previous = SynchronizationContext.Current;
			try
			{
				request = new HttpRequestMessage(new HttpMethod(method), uri);
				if (body != null)
				{
					ByteArrayContent content = new ByteArrayContent(body);
					if (!string.IsNullOrEmpty(contentType))
						content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
					request.Content = content;
				}
				// no SynchronizationContext while the task runs, so a call from a WPF
				// (add-on) thread cannot deadlock on its own dispatcher
				SynchronizationContext.SetSynchronizationContext(null);
				Task<HttpResponseMessage> send = client.SendAsync(request, HttpCompletionOption.ResponseContentRead);
				response = send.GetAwaiter().GetResult();
				byte[] bytes = response.Content != null
					? response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
					: new byte[0];
				OAHttpResult ok = new OAHttpResult();
				ok.Status = (int)response.StatusCode;
				string mediaType = null;
				string charset = null;
				if (response.Content != null && response.Content.Headers.ContentType != null)
				{
					mediaType = response.Content.Headers.ContentType.MediaType;
					charset = response.Content.Headers.ContentType.CharSet;
					ok.ContentType = response.Content.Headers.ContentType.ToString();
				}
				ok.Text = Decode(bytes, charset);
				return ok;
			}
			catch (Exception e)
			{
				return Map(e);
			}
			finally
			{
				SynchronizationContext.SetSynchronizationContext(previous);
				if (response != null)
					response.Dispose();
				if (request != null)
					request.Dispose();
			}
		}

		private static string Decode(byte[] bytes, string charset)
		{
			Encoding enc = null;
			if (!string.IsNullOrEmpty(charset))
			{
				try
				{
					enc = Encoding.GetEncoding(charset.Trim('"', ' '));
				}
				catch (Exception)
				{
					enc = null;
				}
			}
			if (enc == null)
				enc = new UTF8Encoding(false, false);
			return enc.GetString(bytes);
		}

		// Maps a .NET failure to the Python SDK error type and message. A request that was
		// already on the wire when the transport closed is mapped like any other (it is not
		// cancelled by the close), so it never claims it was not sent.
		private static OAHttpResult Map(Exception e)
		{
			if (e is ObjectDisposedException)
				return OAHttpResult.Failure("unknown_error", MsgClosed);
			AggregateException agg = e as AggregateException;
			if (agg != null && agg.InnerExceptions.Count == 1)
				e = agg.InnerExceptions[0];
			if (e is OperationCanceledException)
				return OAHttpResult.Failure("timeout_error", MsgTimeout);
			HttpRequestException hre = e as HttpRequestException;
			if (hre != null)
			{
				WebException we = FindInner<WebException>(hre);
				if (we != null)
				{
					switch (we.Status)
					{
						case WebExceptionStatus.Timeout:
							return OAHttpResult.Failure("timeout_error", MsgTimeout);
						case WebExceptionStatus.ConnectFailure:
						case WebExceptionStatus.NameResolutionFailure:
						case WebExceptionStatus.ProxyNameResolutionFailure:
						case WebExceptionStatus.SecureChannelFailure:
						case WebExceptionStatus.TrustFailure:
							return OAHttpResult.Failure("connection_error", MsgConnect);
						case WebExceptionStatus.RequestCanceled:
							return OAHttpResult.Failure("timeout_error", MsgTimeout);
					}
					return OAHttpResult.Failure("http_error", "HTTP error occurred: " + we.Message);
				}
				return OAHttpResult.Failure("http_error", "HTTP error occurred: " + Innermost(hre).Message);
			}
			WebException direct = e as WebException;
			if (direct != null)
				return OAHttpResult.Failure("http_error", "HTTP error occurred: " + direct.Message);
			return OAHttpResult.Failure("unknown_error", "An unexpected error occurred: " + e.Message);
		}

		private static T FindInner<T>(Exception e) where T : Exception
		{
			for (Exception cur = e; cur != null; cur = cur.InnerException)
			{
				T t = cur as T;
				if (t != null)
					return t;
			}
			return null;
		}

		private static Exception Innermost(Exception e)
		{
			while (e.InnerException != null)
				e = e.InnerException;
			return e;
		}

		/// <summary>
		/// Closes the transport without waiting: a request that starts later fails with the
		/// closed-client error; a request already on the wire is not aborted and returns its
		/// real answer (or times out). The HttpClient is released when the last of those ends.
		/// </summary>
		public void Dispose()
		{
			bool release;
			lock (gate)
			{
				if (closed)
					return;
				closed = true;
				release = inFlight == 0 && !released;
				if (release)
					released = true;
			}
			if (release)
				Release();
		}

		private void Release()
		{
			try
			{
				client.Dispose();
			}
			catch (Exception)
			{
			}
		}
	}
}
