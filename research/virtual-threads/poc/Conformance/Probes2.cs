using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace Conformance;

// A second batch of differential probes over the wider BCL. Each prints one deterministic line. Non-ASCII text is
// written with \u escapes so the file stays ASCII.
static class Probes2
{
    enum Color { Red = 1, Green = 2, Blue = 4 }
    [Flags] enum Perm { None = 0, R = 1, W = 2, X = 4 }
    record Person(string Name, int Age);
    struct Pt { public int X, Y; }

    public static void RunAll(Action<string, Func<string>> probe)
    {
        probe("fmt.int", () => string.Join("|", 255.ToString("X4"), (-5).ToString("D3"), 1234567.ToString("N0"), 0.5.ToString("P1"), 1e-5.ToString(), 123456789012345678L.ToString("E3")));
        probe("fmt.double-edge", () => string.Join("|", double.NaN, double.PositiveInfinity, -0.0, double.Epsilon, double.MaxValue, 1.0E15, 1.0E16, 123456789.123456789, (float)1.1));
        probe("fmt.decimal", () => string.Join("|", 1.10m, 1.1000m * 3, decimal.MaxValue, 0.1m + 0.2m, decimal.Round(2.5m), decimal.Round(3.5m), 10m / 3m));
        probe("parse.double", () => string.Join("|", double.Parse("1e308"), double.Parse("0.1"), double.Parse("-1.5E-3", CultureInfo.InvariantCulture), double.TryParse("abc", out _), int.Parse("-0042"), long.Parse("9223372036854775807")));
        probe("math.funcs", () => string.Join("|", Math.Sin(1).ToString("R"), Math.Cos(1).ToString("R"), Math.Tan(1).ToString("R"), Math.Exp(1).ToString("R"), Math.Log(10).ToString("R"), Math.Pow(2, 0.5).ToString("R"), Math.Atan2(1, 2).ToString("R"), Math.Sqrt(2).ToString("R"), Math.Cbrt(10).ToString("R"), Math.Sinh(1).ToString("R")));
        probe("math.rounding", () => string.Join("|", Math.Round(2.5), Math.Round(3.5), Math.Round(-2.5), Math.Round(2.45, 1), Math.Floor(-1.5), Math.Ceiling(-1.5), Math.Truncate(-1.9), (int)(-1.9), unchecked((long)D(1e19)), unchecked((int)D(double.NaN)), unchecked((uint)D(-1.0))));
        probe("math.round-digits", () => string.Join(",", new[] { 2.45, 1.005, 0.285, 2.675, 1.45, 8.345, 0.125, 2.5, -2.45, 1234.5678 }.Select(v => Math.Round(v, 1).ToString("R") + "/" + Math.Round(v, 2).ToString("R") + "/" + Math.Round(v, 2, MidpointRounding.AwayFromZero).ToString("R") + "/" + Math.Round(v, 1, MidpointRounding.ToZero).ToString("R"))));
        probe("math.round-decimal", () => string.Join(",", new[] { 2.45m, 1.005m, 0.285m, 2.675m, -2.45m }.Select(v => decimal.Round(v, 1) + "/" + decimal.Round(v, 2) + "/" + Math.Round(v, 1, MidpointRounding.AwayFromZero))));
        probe("math.int-ops", () => string.Join("|", Catch(() => { int m = int.MinValue; int n = I(-1); _ = m / n; }), Math.DivRem(-7, 2).ToString(), -7 % 3, 7 % -3, 1 << I(33), 1L << I(65), -8 >> 1, -8 >>> 1, unchecked(U(uint.MaxValue) + 1u), ulong.MaxValue / 3, BitOperations.PopCount(255u), BitOperations.LeadingZeroCount(1u), BitOperations.TrailingZeroCount(8u)));
        probe("console-unicode-text", () => "café ü ñ 日本 \U0001F600 ∞ €");
        probe("console-encoding", () => Catch(() => Console.OutputEncoding.WebName) + "|" + Console.OutputEncoding.WebName);
        probe("env-version", () => Environment.Version + " " + typeof(object).Assembly.GetName().Version + " " + Environment.OSVersion.VersionString);
        probe("random.seeded", () => { var r = new Random(42); return r.Next() + "," + r.Next(100) + "," + r.NextDouble().ToString("R") + "," + new Random(7).NextInt64(); });
        probe("bigint", () => { var b = BigInteger.Pow(3, 200); return (b % 1000003) + " " + b.ToString().Length + " " + BigInteger.Parse("123456789012345678901234567890") * 3; });
        probe("datetime", () => { var d = new DateTime(2024, 2, 29, 13, 5, 9, DateTimeKind.Utc); return d.AddYears(1).ToString("o") + " " + d.DayOfWeek + " " + d.AddMonths(12).ToString("yyyy-MM-dd") + " " + (d - new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalDays + " " + DateTime.DaysInMonth(2100, 2); });
        probe("datetime.now", () => (DateTime.UtcNow.Year >= 2026).ToString() + " " + (DateTimeOffset.UtcNow.Offset == TimeSpan.Zero));
        probe("timespan", () => TimeSpan.FromMilliseconds(123456789).ToString() + " " + TimeSpan.Parse("1.02:03:04.5").TotalSeconds);
        probe("timezone", () => { try { return TimeZoneInfo.Local.BaseUtcOffset.TotalHours.ToString() is { } s ? "ok" : ""; } catch (Exception e) { return e.GetType().Name; } });
        probe("guid", () => { var g = Guid.Parse("d3b07384-d9a0-4c9b-8e5a-6f1b2c3d4e5f"); return g.ToString("N") + " " + g.ToByteArray()[0] + " " + (Guid.NewGuid() != Guid.NewGuid()); });
        probe("base64-hex", () => Convert.ToBase64String(new byte[] { 1, 2, 3, 250, 251 }) + " " + Convert.ToHexString(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }) + " " + BitConverter.ToString(BitConverter.GetBytes(1.5)) + " " + BitConverter.DoubleToInt64Bits(-0.0));
        probe("encoding", () =>
        {
            var s = "héllo \U0001F600 日本";
            var b = Encoding.UTF8.GetBytes(s);
            return b.Length + " " + (Encoding.UTF8.GetString(b) == s) + " " + Encoding.Unicode.GetBytes(s).Length + " " + s.Length + " " + new StringInfo(s).LengthInTextElements;
        });
        probe("string.compare", () => string.Join("|", string.Compare("a", "B", StringComparison.Ordinal), string.Compare("a", "B", StringComparison.OrdinalIgnoreCase), string.Compare("a", "B", StringComparison.InvariantCulture), ToHex("Straße".ToUpperInvariant()), "İ".ToLowerInvariant().Length, ToHex("ǅ".ToUpper()), string.Equals("ß", "SS", StringComparison.InvariantCultureIgnoreCase)));
        probe("string.ops", () => string.Join("|", "a,b,,c".Split(','), "  x ".Trim(), "abc".PadLeft(5, '*'), "abcabc".Replace("b", "XX"), "hello".IndexOf('l'), "Hello".Contains("ell"), string.Concat("a", 1, 2.5), "x".Insert(1, "yz"), "abc"[^1], "abcdef"[1..4], string.Join(",", "a b  c".Split(' ', StringSplitOptions.RemoveEmptyEntries))));
        probe("string.hash-stable", () => "abc".GetHashCode() == "abc".GetHashCode() ? "stable" : "unstable");
        probe("culture-current", () => "[" + CultureInfo.CurrentCulture.Name + "]|[" + CultureInfo.InvariantCulture.Name + "]|" + CultureInfo.CurrentCulture.NumberFormat.PercentPositivePattern + "|" + CultureInfo.CurrentCulture.NumberFormat.PositiveInfinitySymbol);
        probe("culture-de", () => 1234.5.ToString("N1", new CultureInfo("de-DE")) + "|" + new CultureInfo("fr-FR").NumberFormat.NumberDecimalSeparator);
        probe("regex", () => Regex.Replace("a1b22c333", @"\d+", m => "<" + m.Value.Length + ">") + " " + Regex.IsMatch("abc@x.org", @"^[\w.]+@\w+\.\w+$") + " " + Regex.Match("key=val", @"(?<k>\w+)=(?<v>\w+)").Groups["v"].Value);
        probe("linq", () => string.Join(",", Enumerable.Range(1, 10).Where(x => x % 2 == 0).Select(x => x * x).OrderByDescending(x => x)) + " " + new[] { "bb", "a", "cc", "d" }.OrderBy(s => s.Length).ThenBy(s => s).First() + " " + Enumerable.Range(0, 5).Sum() + " " + new[] { 3, 1, 2 }.GroupBy(x => x % 2).Count());
        probe("collections", () =>
        {
            var d = new Dictionary<string, int> { ["b"] = 2, ["a"] = 1 };
            var sd = new SortedDictionary<string, int>(d);
            var pq = new PriorityQueue<string, int>(); pq.Enqueue("x", 3); pq.Enqueue("y", 1); pq.Enqueue("z", 2);
            var ll = new LinkedList<int>(new[] { 1, 2, 3 }); ll.AddFirst(0);
            var hs = new HashSet<int>(new[] { 1, 2, 3 }); hs.IntersectWith(new[] { 2, 3, 4 });
            return string.Join(",", sd.Keys) + " " + pq.Dequeue() + pq.Dequeue() + " " + ll.Count + ll.First!.Value + " " + string.Join("", hs.OrderBy(x => x)) + " " + new SortedSet<int>(new[] { 5, 3, 9 }).Max;
        });
        probe("concurrent-collections", () => { var c = new ConcurrentDictionary<int, int>(); c.AddOrUpdate(1, 1, (_, v) => v + 1); c.AddOrUpdate(1, 1, (_, v) => v + 1); var q = new ConcurrentQueue<int>(); q.Enqueue(5); q.TryDequeue(out var x); var b = new ConcurrentBag<int>(); b.Add(1); return c[1] + " " + x + " " + b.Count; });
        probe("sort", () => { var a = Enumerable.Range(0, 1000).Select(i => (i * 7919) % 1009).ToArray(); Array.Sort(a); var l = new List<(int, int)>(); for (int i = 0; i < 50; i++) l.Add((i % 5, i)); l.Sort((x, y) => x.Item1.CompareTo(y.Item1)); return a[0] + "," + a[999] + "," + (a.SequenceEqual(a.OrderBy(x => x))) + "," + l[0].Item2; });
        probe("span", () => { Span<int> s = new[] { 1, 2, 3, 4, 5 }; s.Reverse(); return string.Join("", s.ToArray()) + s.IndexOf(3) + s[1..3].Length + "abcabc".AsSpan().LastIndexOf('b') + MemoryExtensions.SequenceEqual("ab".AsSpan(), "ab") + new string('x', 3).AsSpan().Count('x'); });
        probe("simd", () => { var v = Vector128.Create(1, 2, 3, 4); var w = Vector128.Create(10, 20, 30, 40); var s = v + w; return s.ToString() + " " + Vector128.Dot(v, w) + " " + Vector.IsHardwareAccelerated + " " + Vector128.IsHardwareAccelerated; });
        probe("vector-t", () => { var a = new int[100]; for (int i = 0; i < a.Length; i++) a[i] = i; int sum = 0; var span = a.AsSpan(); int i2 = 0; for (; i2 <= span.Length - Vector<int>.Count; i2 += Vector<int>.Count) sum += Vector.Sum(new Vector<int>(span.Slice(i2))); for (; i2 < span.Length; i2++) sum += span[i2]; return sum.ToString(); });
        probe("unsafe-sizes", () => Unsafe.SizeOf<Pt>() + " " + Marshal.SizeOf<Pt>());
        probe("record", () => { var a = new Person("A", 3); var b = a with { Age = 4 }; return a + " " + (a == new Person("A", 3)) + " " + b + " " + a.GetHashCode().Equals(new Person("A", 3).GetHashCode()); });
        probe("enum", () => string.Join("|", Color.Green, (Color)3, Perm.R | Perm.X, (Perm)8, Enum.Parse<Color>("Blue"), Enum.GetValues<Color>().Length, Enum.IsDefined(typeof(Color), 2), Enum.GetName(typeof(Perm), 2)));
        probe("tuple-pattern", () => { object o = (1, "x"); return o switch { (int a, string b) when a > 0 => "t" + a + b, _ => "no" } + " " + ((1, 2) == (1, 2)) + " " + (1, "a").GetHashCode().Equals((1, "a").GetHashCode()); });
        probe("nullable-box", () => { int? n = null; object? o = n; int? m = 5; object bm = m; return (o == null) + " " + bm.GetType().Name + " " + (bm is int) + " " + n.GetValueOrDefault(7); });
        probe("delegate-multicast", () => { var log = new StringBuilder(); Action a = () => log.Append('a'); a += () => log.Append('b'); a += a; a(); return log.ToString() + " " + a.GetInvocationList().Length; });
        probe("iterator", () => { IEnumerable<int> Gen() { try { yield return 1; yield return 2; } finally { gl.Append('F'); } } gl.Clear(); var e = Gen().GetEnumerator(); e.MoveNext(); e.Dispose(); return gl.ToString() + string.Join("", Gen()); });
        probe("async-iterator", () => { async IAsyncEnumerable<int> G() { yield return 1; await Task.Yield(); yield return 2; } var sum = 0; var t = Task.Run(async () => { await foreach (var x in G()) sum += x; }); return t.IsCompleted ? "done " + sum : "pending"; });
        probe("tcs-order", () => { var log = new StringBuilder(); var tcs = new TaskCompletionSource<int>(); tcs.Task.ContinueWith(_ => log.Append('1'), TaskContinuationOptions.ExecuteSynchronously); tcs.Task.ContinueWith(_ => log.Append('2'), TaskContinuationOptions.ExecuteSynchronously); log.Append('s'); tcs.SetResult(1); log.Append('e'); return log.ToString(); });
        probe("task-whenall-completed", () => { var t = Task.WhenAll(Task.FromResult(1), Task.FromResult(2)); return t.IsCompleted ? string.Join(",", t.Result) : "pending"; });
        probe("task-exception-fromexception", () => { var t = Task.FromException<int>(new InvalidOperationException("x")); try { _ = t.Result; return "no"; } catch (AggregateException e) { return e.InnerException!.Message + t.IsFaulted; } });
        probe("cts", () => { var cts = new CancellationTokenSource(); var log = new StringBuilder(); cts.Token.Register(() => log.Append('c')); cts.Cancel(); return log.ToString() + cts.IsCancellationRequested + " " + Catch(() => cts.Token.ThrowIfCancellationRequested()); });
        probe("cts-timeout", () => Catch(() => { using var c = new CancellationTokenSource(50); c.Token.WaitHandle.WaitOne(0); }));
        probe("timer", () => Catch(() => { using var t = new Timer(_ => { }, null, 1000, Timeout.Infinite); }));
        probe("channels", () => { var ch = Channel.CreateUnbounded<int>(); ch.Writer.TryWrite(1); ch.Writer.TryWrite(2); ch.Writer.Complete(); int s = 0; while (ch.Reader.TryRead(out var x)) s += x; return s + " " + ch.Reader.Completion.IsCompleted; });
        probe("threadlocal", () => { var t = new ThreadLocal<int>(() => 5); t.Value++; return t.Value.ToString(); });
        probe("lazy-modes", () => { int n = 0; var l = new Lazy<int>(() => ++n, LazyThreadSafetyMode.ExecutionAndPublication); _ = l.Value; _ = l.Value; return n.ToString(); });
        probe("finalizer", () => { Fin.Count = 0; MakeFin(); GC.Collect(); GC.WaitForPendingFinalizers(); return Fin.Count.ToString(); });
        probe("gchandle", () => { var o = new object(); var h = GCHandle.Alloc(o, GCHandleType.Weak); bool ok = h.Target == o; h.Free(); return ok.ToString(); });
        probe("env", () => (Environment.ProcessorCount >= 1) + " " + Environment.NewLine.Length + " " + (Environment.GetEnvironmentVariable("PATH_NOT_SET_XYZ") is null));
        probe("file-io", () => Catch(() => { var p = Path.Combine(Path.GetTempPath(), "vt-probe.txt"); File.WriteAllText(p, "x"); _ = File.ReadAllText(p); File.Delete(p); }));
        probe("path", () => Path.GetExtension("x/y.tar.gz") + " " + Path.GetFileNameWithoutExtension("/q/r.s"));
        probe("stringbuilder", () => { var sb = new StringBuilder(); for (int i = 0; i < 100; i++) sb.Append(i); sb.Insert(0, "[").Append(']').Replace("99", "!!"); return sb.Length + " " + sb.ToString(0, 12); });
        probe("string.format", () => string.Format("{0,8:F2}|{1,-6}|{2:00.0}|{3:#,0}", 3.14159, "ab", 5.55, 1234567) + " " + $"{(object?)null}|{1.5f}|{12345678901234L:N0}");
        probe("interlocked-long", () => { long x = 5; Interlocked.Add(ref x, 10); Interlocked.Exchange(ref x, x * 2); return x + " " + Interlocked.Read(ref x); });
        probe("generic-virtual", () => new Impl().Gen<int>(3) + new Impl().Gen<string>("s") + " " + ((IBase)new Impl()).Name);
        probe("static-abstract", () => Sum<MyNum>(3));
        probe("struct-eq", () => { var a = new Pt { X = 1, Y = 2 }; var b = new Pt { X = 1, Y = 2 }; return a.Equals(b) + " " + (a.GetHashCode() == b.GetHashCode()); });
        probe("array-covariance", () => Catch(() => { object[] a = new string[1]; a[0] = 1; }));
        probe("checked-cast", () => Catch(() => { long l = long.MaxValue; _ = checked((int)l); }));
        probe("deep-recursion-2000", () => Depth(2000).ToString());
        probe("exception-types", () => string.Join(",", Catch(() => int.Parse("x")), Catch(() => { _ = new int[0].First(); }), Catch(() => { _ = new Dictionary<int, int>()[1]; }), Catch(() => { throw new NotImplementedException(); }), Catch(() => Convert.FromBase64String("!")), Catch(() => new string('a', -1))));
        probe("activator-abstract", () => Catch(() => Activator.CreateInstance(typeof(Abs))));
        probe("reflection-properties", () => Catch(() => { var t = typeof(Person); _ = t.GetProperties().Length.ToString() + t.Name; }));
        probe("reflection-names", () => typeof(Person).Name + "|" + typeof(int[]).Name + "|" + new Person("a", 1).GetType().Name + "|" + typeof(List<int>).Name);
        probe("typename-full", () => typeof(List<int>).FullName!.Substring(0, 36));
        probe("gc-settings", () => Catch(() => { _ = GC.GetTotalMemory(false); _ = GC.MaxGeneration; GC.AddMemoryPressure(1000); GC.RemoveMemoryPressure(1000); }));
        probe("gc-generation", () => { var o = new object(); GC.Collect(); return GC.GetGeneration(o).ToString(); });
    }

    static readonly StringBuilder gl = new();

    sealed class Fin { public static int Count; ~Fin() { Count++; } }
    [MethodImpl(MethodImplOptions.NoInlining)] static void MakeFin() { _ = new Fin(); }

    interface IBase { string Name => "base"; }
    sealed class Impl : IBase { public string Gen<T>(T t) => typeof(T).Name + t; }
    interface INum<T> { static abstract T Zero { get; } static abstract T Add(T a, T b); }
    readonly struct MyNum : INum<MyNum> { public readonly int V; public MyNum(int v) { V = v; } public static MyNum Zero => new(0); public static MyNum Add(MyNum a, MyNum b) => new(a.V + b.V); }
    static string Sum<T>(int n) where T : INum<T> { T acc = T.Zero; for (int i = 0; i < n; i++) acc = T.Add(acc, T.Zero); return acc!.GetType().Name; }
    abstract class Abs { }

    static double D(double x) => x;
    static int I(int x) => x;
    static uint U(uint x) => x;
    static int Depth(int d) => d == 0 ? 0 : 1 + Depth(d - 1);

    static string ToHex(string s) { var sb = new StringBuilder(); foreach (char c in s) sb.Append(((int)c).ToString("X4")).Append(' '); return sb.ToString().Trim(); }

    static string Catch(Action a)
    {
        try { a(); return "ok"; }
        catch (Exception e) { return e.GetType().Name; }
    }

    static string Catch(Func<object?> f)
    {
        try { f(); return "ok"; }
        catch (Exception e) { return e.GetType().Name; }
    }
}
