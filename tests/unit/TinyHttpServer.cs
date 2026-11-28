// OpenAlgo NinjaScript SDK: a tiny HTTP/1.1 server for the unit checks.
// Records each request (method, target, headers, body) in arrival order and
// answers by path: /api/v1/slow waits before answering, /api/v1/text answers
// with plain text, everything else with {"status":"success","n":<count>}.
// Keep-alive connections are served until the client closes them.
#region Using declarations
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
#endregion

namespace OpenAlgo.Tests.Unit
{
	internal sealed class RecordedRequest
	{
		internal string Method;
		internal string Target;
		internal Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		internal string Body;
		internal int Connection;
	}

	internal sealed class TinyHttpServer : IDisposable
	{
		private readonly TcpListener listener;
		private readonly Thread acceptThread;
		private readonly object sync = new object();
		private readonly List<RecordedRequest> requests = new List<RecordedRequest>();
		private volatile bool stopping;
		private int connections;

		internal int SlowMs = 3000;

		internal TinyHttpServer()
		{
			listener = new TcpListener(IPAddress.Loopback, 0);
			listener.Start();
			acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "tiny-http-accept" };
			acceptThread.Start();
		}

		internal int Port { get { return ((IPEndPoint)listener.LocalEndpoint).Port; } }

		internal string Url { get { return "http://127.0.0.1:" + Port.ToString(CultureInfo.InvariantCulture); } }

		internal int Connections { get { return Volatile.Read(ref connections); } }

		internal List<RecordedRequest> Requests
		{
			get
			{
				lock (sync)
					return new List<RecordedRequest>(requests);
			}
		}

		internal void Clear()
		{
			lock (sync)
				requests.Clear();
		}

		private void AcceptLoop()
		{
			while (!stopping)
			{
				TcpClient c;
				try
				{
					c = listener.AcceptTcpClient();
				}
				catch (Exception)
				{
					return;
				}
				int id = Interlocked.Increment(ref connections);
				Thread t = new Thread(() => Serve(c, id)) { IsBackground = true, Name = "tiny-http-conn" };
				t.Start();
			}
		}

		private static string ReadLine(Stream s)
		{
			StringBuilder sb = new StringBuilder();
			while (true)
			{
				int b = s.ReadByte();
				if (b < 0)
					return sb.Length == 0 ? null : sb.ToString();
				if (b == '\n')
				{
					if (sb.Length > 0 && sb[sb.Length - 1] == '\r')
						sb.Length--;
					return sb.ToString();
				}
				sb.Append((char)b);
			}
		}

		private void Serve(TcpClient c, int id)
		{
			try
			{
				using (c)
				using (NetworkStream s = c.GetStream())
				{
					while (!stopping)
					{
						string requestLine = ReadLine(s);
						if (requestLine == null)
							return;
						if (requestLine.Length == 0)
							continue;
						RecordedRequest r = new RecordedRequest { Connection = id };
						string[] parts = requestLine.Split(' ');
						r.Method = parts[0];
						r.Target = parts.Length > 1 ? parts[1] : "";
						string line;
						while ((line = ReadLine(s)) != null && line.Length > 0)
						{
							int colon = line.IndexOf(':');
							if (colon > 0)
								r.Headers[line.Substring(0, colon).Trim()] = line.Substring(colon + 1).Trim();
						}
						int length = 0;
						string cl;
						if (r.Headers.TryGetValue("Content-Length", out cl))
							int.TryParse(cl, out length);
						byte[] body = new byte[length];
						int read = 0;
						while (read < length)
						{
							int n = s.Read(body, read, length - read);
							if (n <= 0)
								return;
							read += n;
						}
						r.Body = Encoding.UTF8.GetString(body);
						int count;
						lock (sync)
						{
							requests.Add(r);
							count = requests.Count;
						}
						string path = r.Target;
						int q = path.IndexOf('?');
						if (q >= 0)
							path = path.Substring(0, q);
						string contentType = "application/json";
						string reply = "{\"status\":\"success\",\"n\":" + count.ToString(CultureInfo.InvariantCulture) + "}";
						if (path.EndsWith("/slow", StringComparison.Ordinal))
							Thread.Sleep(SlowMs);
						if (path.EndsWith("/text", StringComparison.Ordinal))
						{
							contentType = "text/plain; charset=utf-8";
							reply = "date,close\n2026-11-27,1187.75\n";
						}
						byte[] data = Encoding.UTF8.GetBytes(reply);
						string head = "HTTP/1.1 200 OK\r\nContent-Type: " + contentType + "\r\nContent-Length: "
							+ data.Length.ToString(CultureInfo.InvariantCulture) + "\r\nConnection: keep-alive\r\n\r\n";
						byte[] h = Encoding.ASCII.GetBytes(head);
						s.Write(h, 0, h.Length);
						s.Write(data, 0, data.Length);
						s.Flush();
					}
				}
			}
			catch (Exception)
			{
				// client went away
			}
		}

		public void Dispose()
		{
			stopping = true;
			try
			{
				listener.Stop();
			}
			catch (Exception)
			{
			}
		}
	}
}
