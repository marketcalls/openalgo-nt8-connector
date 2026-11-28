// OpenAlgo NinjaScript SDK: parity harness.
// Runs the parity cases (tests/parity/cases/*.json) through the C# SDK by
// reflection: the method by name, the arguments by parameter name, missing
// optional parameters take their defaults. The output has the same shape as
// tests/parity/run_python.py writes; tests/parity/compare.py compares them.
//
// A case whose method takes an object parameter (a list or dict in Python)
// runs twice: once with the case values as OAJson, once as plain .NET
// values (List<object>, Dictionary<string, object>, long, double, string,
// bool), recorded as "<id>#native".
//
// A case may name another SDK class with "cs_class" (OAStrategy); it is then
// built from the case init only (no api_key or host is added).
//
// Usage: harness.exe --mock http://127.0.0.1:PORT --key KEY --out OUT.json CASES.json [...]
#region Using declarations
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text;
using NinjaTrader.NinjaScript.AddOns.OpenAlgo;
#endregion

namespace OpenAlgo.Tests.Parity
{
	internal sealed class HarnessException : Exception
	{
		internal HarnessException(string message) : base(message) { }
	}

	internal static class Harness
	{
		private static readonly HttpClient control = new HttpClient(new HttpClientHandler { UseProxy = false });
		private static string mock;
		private static string key;

		private static int Main(string[] args)
		{
			string outPath = null;
			List<string> caseFiles = new List<string>();
			for (int i = 0; i < args.Length; i++)
			{
				if (args[i] == "--mock" && i + 1 < args.Length) mock = args[++i].TrimEnd('/');
				else if (args[i] == "--key" && i + 1 < args.Length) key = args[++i];
				else if (args[i] == "--out" && i + 1 < args.Length) outPath = args[++i];
				else caseFiles.Add(args[i]);
			}
			if (mock == null || key == null || outPath == null || caseFiles.Count == 0)
			{
				Console.WriteLine("usage: harness.exe --mock URL --key KEY --out OUT.json CASES.json [...]");
				return 2;
			}
			OAJson results = OAJson.NewObject();
			int count = 0;
			foreach (string path in caseFiles)
			{
				OAJson doc = OAJson.Parse(File.ReadAllText(path, Encoding.UTF8));
				foreach (OAJson c in doc["cases"])
				{
					string id = c.Str("id");
					if (results.Has(id))
					{
						Console.WriteLine("duplicate case id " + id + " in " + path);
						return 2;
					}
					foreach (KeyValuePair<string, OAJson> r in RunCase(c))
					{
						results.Set(r.Key, r.Value);
						count++;
					}
				}
			}
			OAJson output = OAJson.NewObject().Set("runner", "csharp").Set("sdk", OpenAlgoSdk.Version).Set("cases", results);
			File.WriteAllText(outPath, output.Pretty(1), new UTF8Encoding(false));
			Console.WriteLine("C#: " + count.ToString(CultureInfo.InvariantCulture) + " case runs with the OpenAlgo NinjaScript SDK " + OpenAlgoSdk.Version);
			return 0;
		}

		// ------------------------------------------------------------------
		// One case
		// ------------------------------------------------------------------

		private static IEnumerable<KeyValuePair<string, OAJson>> RunCase(OAJson c)
		{
			string id = c.Str("id");
			string method = c.Has("cs_method") ? c.Str("cs_method") : c.Str("method");
			OAJson kwargs = Substitute(c.Has("cs_kwargs") ? c["cs_kwargs"] : c["kwargs"]);
			bool native = false;
			Type type = TargetType(c);
			if (method != "" && type != null)
			{
				MethodInfo m;
				object[] unused;
				string err = Bind(type, method, kwargs, false, out m, out unused);
				if (err == null)
				{
					foreach (ParameterInfo p in m.GetParameters())
						if (p.ParameterType == typeof(object) && kwargs.Has(p.Name) && (kwargs[p.Name].IsArray || kwargs[p.Name].IsObject))
							native = true;
				}
			}
			yield return new KeyValuePair<string, OAJson>(id, RunOnce(c, method, kwargs, false));
			if (native)
				yield return new KeyValuePair<string, OAJson>(id + "#native", RunOnce(c, method, kwargs, true));
		}

		private static OAJson RunOnce(OAJson c, string method, OAJson kwargs, bool native)
		{
			OAJson output = OAJson.NewObject();
			if (native)
				output.Set("variant", "native");
			object client = null;
			Type type = TargetType(c);
			try
			{
				if (type == null)
					throw new HarnessException("unknown cs_class " + c.Str("cs_class"));
				Control("/__mock/reset", "{}");
				if (c.Has("reply"))
					Control("/__mock/reply", c["reply"].ToString());
				OAJson init = OAJson.NewObject();
				foreach (KeyValuePair<string, OAJson> m in Substitute(c["init"]).Members)
					init.Set(m.Key, m.Value);
				foreach (KeyValuePair<string, OAJson> m in Substitute(c["cs_init"]).Members)
					init.Set(m.Key, m.Value);
				try
				{
					client = Construct(type, init);
				}
				catch (TargetInvocationException tie)
				{
					Exception inner = tie.InnerException ?? tie;
					output.Set("exception", inner.GetType().Name + ": " + inner.Message);
					output.Set("requests", OAJson.Parse(Control("/__mock/log", null))["requests"]);
					return output;
				}
				if (c.Has("attrs"))
				{
					OAJson attrs = OAJson.NewObject();
					foreach (OAJson name in c["attrs"])
						attrs.Set(name.Str(), ReadAttr(type, client, name.Str()));
					output.Set("attrs", attrs);
				}
				if (method != "")
				{
					MethodInfo m;
					object[] args;
					string err = Bind(type, method, kwargs, native, out m, out args);
					if (err != null)
						throw new HarnessException(err);
					try
					{
						object r = m.Invoke(client, args);
						OAJson result = r as OAJson;
						if (result == null)
							output.Set("result", r == null ? null : OAJson.From(r));
						else
							output.Set("result", result);
					}
					catch (TargetInvocationException tie)
					{
						Exception inner = tie.InnerException ?? tie;
						output.Set("exception", inner.GetType().Name + ": " + inner.Message);
					}
				}
				output.Set("requests", OAJson.Parse(Control("/__mock/log", null))["requests"]);
			}
			catch (HarnessException he)
			{
				output.Set("harness_error", he.Message);
			}
			catch (Exception e)
			{
				output.Set("harness_error", e.GetType().Name + ": " + e.Message);
			}
			finally
			{
				if (client != null)
					Close(client);
			}
			return output;
		}

		private static string Control(string path, string body)
		{
			HttpResponseMessage resp = body == null
				? control.GetAsync(mock + path).Result
				: control.PostAsync(mock + path, new StringContent(body, Encoding.UTF8, "application/json")).Result;
			return resp.Content.ReadAsStringAsync().Result;
		}

		private static OAJson Substitute(OAJson v)
		{
			if (v.IsString)
				return OAJson.From(v.Str().Replace("$APIKEY", key).Replace("$HOST", mock));
			if (v.IsArray)
			{
				OAJson a = OAJson.NewArray();
				foreach (OAJson item in v)
					a.Add(Substitute(item));
				return a;
			}
			if (v.IsObject)
			{
				OAJson o = OAJson.NewObject();
				foreach (KeyValuePair<string, OAJson> m in v.Members)
					o.Set(m.Key, Substitute(m.Value));
				return o;
			}
			return v.IsMissing ? OAJson.NewObject() : v.Clone();
		}

		// ------------------------------------------------------------------
		// Construction and attributes
		// ------------------------------------------------------------------

		// api unless the case names another SDK class with "cs_class" (e.g. OAStrategy)
		private static Type TargetType(OAJson c)
		{
			if (!c.Has("cs_class"))
				return typeof(api);
			return typeof(api).Assembly.GetType("NinjaTrader.NinjaScript.AddOns.OpenAlgo." + c.Str("cs_class"));
		}

		// api gets api_key and host (the mock) by default; another class only the init kwargs
		private static object Construct(Type type, OAJson init)
		{
			OAJson kw = OAJson.NewObject();
			if (type == typeof(api))
				kw.Set("api_key", key).Set("host", mock);
			foreach (KeyValuePair<string, OAJson> m in init.Members)
				kw.Set(m.Key, m.Value);
			List<string> reasons = new List<string>();
			foreach (ConstructorInfo ctor in type.GetConstructors().OrderByDescending(x => x.GetParameters().Length))
			{
				object[] args;
				string err = BindParameters(ctor.GetParameters(), kw, false, out args);
				if (err == null)
					return ctor.Invoke(args);
				reasons.Add(err);
			}
			throw new HarnessException("no constructor of " + type.Name + " accepts the case init: " + string.Join("; ", reasons.ToArray()));
		}

		private static void Close(object client)
		{
			MethodInfo close = client.GetType().GetMethod("close", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
			if (close != null)
				close.Invoke(client, null);
			else
			{
				IDisposable d = client as IDisposable;
				if (d != null)
					d.Dispose();
			}
		}

		private static OAJson ReadAttr(Type type, object client, string name)
		{
			PropertyInfo p = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
			if (p != null)
				return OAJson.From(p.GetValue(client, null));
			MethodInfo m = type.GetMethod(name, BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
			if (m != null)
				return OAJson.From(m.Invoke(client, null));
			throw new HarnessException(type.Name + " has no public property or method " + name);
		}

		// ------------------------------------------------------------------
		// Binding keyword arguments to a method
		// ------------------------------------------------------------------

		private static string Bind(Type type, string name, OAJson kwargs, bool native, out MethodInfo method, out object[] args)
		{
			method = null;
			args = null;
			MethodInfo[] candidates = type.GetMethods(BindingFlags.Public | BindingFlags.Instance)
				.Where(x => x.Name == name).ToArray();
			if (candidates.Length == 0)
				return type.Name + " has no public method " + name;
			List<string> reasons = new List<string>();
			int bestScore = -1;
			int bestCount = 0;
			foreach (MethodInfo m in candidates)
			{
				object[] a;
				string err = BindParameters(m.GetParameters(), kwargs, native, out a);
				if (err != null)
				{
					reasons.Add(Signature(m) + ": " + err);
					continue;
				}
				int score = Score(m.GetParameters(), kwargs);
				if (score > bestScore)
				{
					bestScore = score;
					bestCount = 1;
					method = m;
					args = a;
				}
				else if (score == bestScore)
				{
					bestCount++;
				}
			}
			if (method == null)
				return "no overload of " + name + " accepts the case arguments: " + string.Join("; ", reasons.ToArray());
			if (bestCount > 1)
				return "the case arguments match several overloads of " + name + " equally well";
			return null;
		}

		private static string Signature(MethodInfo m)
		{
			return m.Name + "(" + string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name).ToArray()) + ")";
		}

		// prefers the overload whose parameter types fit the JSON kinds most closely
		private static int Score(ParameterInfo[] ps, OAJson kwargs)
		{
			int score = 0;
			foreach (ParameterInfo p in ps)
			{
				if (!kwargs.Has(p.Name))
					continue;
				OAJson v = kwargs[p.Name];
				Type t = Nullable.GetUnderlyingType(p.ParameterType) ?? p.ParameterType;
				if (t == typeof(object)) score += 1;
				else if (v.IsNull) score += 1;
				else score += 2;
			}
			return score;
		}

		private static string BindParameters(ParameterInfo[] ps, OAJson kwargs, bool native, out object[] args)
		{
			args = new object[ps.Length];
			HashSet<string> names = new HashSet<string>(ps.Select(p => p.Name));
			foreach (string k in kwargs.Keys)
				if (!names.Contains(k))
					return "unknown parameter " + k;
			for (int i = 0; i < ps.Length; i++)
			{
				ParameterInfo p = ps[i];
				if (kwargs.Has(p.Name))
				{
					object value;
					string err = ConvertArg(kwargs[p.Name], p.ParameterType, native, out value);
					if (err != null)
						return "parameter " + p.Name + ": " + err;
					args[i] = value;
				}
				else if (p.HasDefaultValue)
				{
					args[i] = p.DefaultValue;
				}
				else if (p.IsOptional)
				{
					args[i] = Type.Missing;
				}
				else
				{
					return "missing required parameter " + p.Name;
				}
			}
			return null;
		}

		private static string ConvertArg(OAJson v, Type type, bool native, out object value)
		{
			value = null;
			Type under = Nullable.GetUnderlyingType(type);
			bool nullable = under != null || !type.IsValueType;
			Type t = under ?? type;
			if (v.IsNull)
			{
				if (!nullable)
					return "null for a non-nullable " + type.Name;
				return null;
			}
			if (t == typeof(object))
			{
				value = native ? ToNative(v) : (object)v;
				return null;
			}
			if (t == typeof(OAJson))
			{
				value = v;
				return null;
			}
			if (t == typeof(string))
			{
				if (!v.IsString)
					return "a JSON " + v.Type + " for a string parameter (Python would send it unchanged; the C# type differs)";
				value = v.Str();
				return null;
			}
			if (t == typeof(bool))
			{
				if (!v.IsBool)
					return "a JSON " + v.Type + " for a bool parameter";
				value = v.Bool();
				return null;
			}
			if (t == typeof(double) || t == typeof(float) || t == typeof(decimal))
			{
				if (!v.IsNumber)
					return "a JSON " + v.Type + " for a " + t.Name + " parameter";
				if (t == typeof(double)) value = v.Num();
				else if (t == typeof(float)) value = (float)v.Num();
				else value = decimal.Parse(v.Str(), NumberStyles.Float, CultureInfo.InvariantCulture);
				return null;
			}
			if (t == typeof(int) || t == typeof(long) || t == typeof(short))
			{
				if (!v.IsNumber || v.Str().IndexOfAny(new[] { '.', 'e', 'E' }) >= 0)
					return "a JSON " + v.Type + " " + v.ToString() + " for an integer parameter";
				long l = v.Int();
				if (t == typeof(int)) value = checked((int)l);
				else if (t == typeof(short)) value = checked((short)l);
				else value = l;
				return null;
			}
			if (t.IsEnum)
			{
				if (!v.IsString)
					return "a JSON " + v.Type + " for an enum parameter";
				value = Enum.Parse(t, v.Str(), true);
				return null;
			}
			if (t.IsArray)
			{
				if (!v.IsArray)
					return "a JSON " + v.Type + " for an array parameter";
				Type et = t.GetElementType();
				Array arr = Array.CreateInstance(et, v.Count);
				for (int i = 0; i < v.Count; i++)
				{
					object e;
					string err = ConvertArg(v[i], et, native, out e);
					if (err != null)
						return "element " + i.ToString(CultureInfo.InvariantCulture) + ": " + err;
					arr.SetValue(e, i);
				}
				value = arr;
				return null;
			}
			return "the harness cannot build a " + type.Name + " from JSON";
		}

		private static object ToNative(OAJson v)
		{
			switch (v.Type)
			{
				case OAJsonType.Null:
					return null;
				case OAJsonType.Bool:
					return v.Bool();
				case OAJsonType.String:
					return v.Str();
				case OAJsonType.Number:
				{
					string raw = v.Str();
					long l;
					if (raw.IndexOfAny(new[] { '.', 'e', 'E', 'N', 'I' }) < 0 && long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out l))
						return l;
					return v.Num();
				}
				case OAJsonType.Array:
				{
					List<object> list = new List<object>();
					foreach (OAJson item in v)
						list.Add(ToNative(item));
					return list;
				}
				default:
				{
					Dictionary<string, object> d = new Dictionary<string, object>();
					foreach (KeyValuePair<string, OAJson> m in v.Members)
						d[m.Key] = ToNative(m.Value);
					return d;
				}
			}
		}
	}
}
