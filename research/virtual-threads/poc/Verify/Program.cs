// Independent checks of the NetWasm differences listed in ../netwasm-findings.md (bugs 4-8), plus the
// thread-lifetime questions: can finished threads be collected, and what do struct-based designs cost.
// Each line is "KEY = value", so desktop and NetWasm output can be compared line by line.
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

static class Program
{
    static void P(string key, Func<object?> f)
    {
        string v;
        try { v = Fmt(f()); } catch (Exception e) { v = "THROWS " + e.GetType().Name; }
        Console.WriteLine($"{key} = {Escape(v)}");
    }
    static string Fmt(object? o) => o switch
    {
        null => "null",
        double d => d.ToString("R", CultureInfo.InvariantCulture) + " bits=" + BitConverter.DoubleToInt64Bits(d).ToString("X16"),
        _ => Convert.ToString(o, CultureInfo.InvariantCulture) ?? "null",
    };
    // Escape non-ASCII so the console path cannot change the comparison.
    static string Escape(string s)
    {
        var sb = new StringBuilder();
        foreach (char c in s) sb.Append(c < 128 ? c.ToString() : $"\\u{(int)c:X4}");
        return sb.ToString();
    }

    static int Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0] : "all";
        if (mode is "all" or "bugs") Bugs();
        if (mode is "all" or "console") ConsoleCheck();
        if (mode is "all" or "gc") Lifetime.Run();
        if (mode is "leak") TaskRunLeak.Run();
        return 0;
    }

    static void Bugs()
    {
        // 4. Math.Round(double, digits). 2.45 is stored as 2.4500000000000001776..., 2.675 as 2.67499999999999982236...
        P("round.2.45,1", () => Math.Round(2.45, 1));
        P("round.-2.45,1", () => Math.Round(-2.45, 1));
        P("round.2.675,2", () => Math.Round(2.675, 2));
        P("round.0.125,2", () => Math.Round(0.125, 2));
        P("round.1.005,2", () => Math.Round(1.005, 2));
        P("round.2.5", () => Math.Round(2.5));
        P("round.2.45,1,away", () => Math.Round(2.45, 1, MidpointRounding.AwayFromZero));
        P("round.2.675,2,away", () => Math.Round(2.675, 2, MidpointRounding.AwayFromZero));
        P("round.decimal.2.45,1", () => Math.Round(2.45m, 1));
        P("round.float.2.45f,1", () => MathF.Round(2.45f, 1));
        P("exact.2.45", () => (2.45).ToString("F20", CultureInfo.InvariantCulture));
        P("exact.2.675", () => (2.675).ToString("F20", CultureInfo.InvariantCulture));

        // 5. Globalization.
        P("culture.current", () => CultureInfo.CurrentCulture.Name);
        P("culture.de-DE", () => new CultureInfo("de-DE").Name);
        P("culture.invariant.percent", () => 0.5.ToString("P1", CultureInfo.InvariantCulture));
        P("culture.invariant.infinity", () => double.PositiveInfinity.ToString(CultureInfo.InvariantCulture));
        P("culture.current.percent", () => 0.5.ToString("P1"));
        P("compare.invariantculture", () => string.Compare("a", "B", StringComparison.InvariantCulture));
        P("compare.currentculture", () => string.Compare("a", "B", StringComparison.CurrentCulture));
        P("compare.ordinal", () => string.Compare("a", "B", StringComparison.Ordinal));
        P("compare.default", () => string.Compare("a", "B"));
        P("invariant-mode", () => AppContext.TryGetSwitch("System.Globalization.Invariant", out bool b) ? b : "unset");

        // 7. Reflection and Activator.
        P("reflect.GetProperties", () => typeof(Sample).GetProperties().Length);
        P("reflect.GetMethods", () => typeof(Sample).GetMethods().Length);
        P("activator.abstract", () => Activator.CreateInstance(typeof(AbstractSample)));
        P("activator.concrete", () => Activator.CreateInstance(typeof(Sample))?.GetType().Name);
        P("typename.generic", () => typeof(List<int>).FullName);
        P("typename.plain", () => typeof(Sample).FullName);

        // 8. GC generations.
        P("gc.maxgeneration", () => GC.MaxGeneration);
        P("gc.gen.fresh", () => GC.GetGeneration(new object()));
        P("gc.gen.aftercollect", () => { var o = new object(); GC.Collect(); return GC.GetGeneration(o); });
    }

    static void ConsoleCheck()
    {
        // 6. Raw console output: the caller captures stdout as bytes and checks the UTF-8 encoding.
        string s = "caf\u00E9 \u65E5\u672C \U0001F600";
        P("console.string.length", () => s.Length);
        P("console.utf8.bytes", () => Convert.ToHexString(Encoding.UTF8.GetBytes(s)));
        P("console.outputencoding", () => Console.OutputEncoding.WebName);
        Console.WriteLine("RAW=" + s);
        Console.Out.Flush();
    }
}

public class Sample { public int A { get; set; } public string B { get; set; } = ""; public void M() { } }
public abstract class AbstractSample { }
