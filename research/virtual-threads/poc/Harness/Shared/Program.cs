using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Scenarios;

namespace Harness;

public static class Program
{
    const int Samples = 7;
    const double MinSampleMs = 100;

    public static async Task<int> Main(string[] args)
    {
        string? filter = null, outPath = null;
        var skip = new HashSet<string>();
        bool list = false;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--filter": filter = args[++i]; break;
                case "--out": outPath = args[++i]; break;
                case "--skip": foreach (var n in args[++i].Split(',')) skip.Add(n); break;
                case "--list": list = true; break;
                default: Console.Error.WriteLine("unknown argument " + args[i]); return 2;
            }
        }

        var platform = Platform.Name;
        var runtime = RuntimeInformation.FrameworkDescription + " " + RuntimeInformation.RuntimeIdentifier + " " + RuntimeInformation.OSArchitecture;

        IScenario[] scenarios;
        try
        {
            scenarios = ScenarioCatalog.All.Where(s => (filter is null || s.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)) && !skip.Contains(s.Name)).ToArray();
        }
        catch (Exception e)
        {
            Console.WriteLine("catalog failed: " + Describe(e));
            return 1;
        }

        if (list)
        {
            foreach (var s in scenarios) Console.WriteLine(s.Name);
            return 0;
        }

        Console.WriteLine($"platform: {platform}  runtime: {runtime}  scenarios: {scenarios.Length}");
        Console.WriteLine("@@INFO " + runtime);
        var results = new List<Result>();
        foreach (var s in scenarios)
        {
            // Markers let the run scripts record a crash (e.g. a stack overflow that kills the process) against
            // the scenario that was running, and collect results without file access (Wasm hosts mount no folders).
            Console.WriteLine("@@BEGIN " + s.Name);
            var r = await Measure(s);
            results.Add(r);
            Console.WriteLine("@@RESULT " + ResultJson(r));
            Console.WriteLine(r.Error is null
                ? $"{r.Name,-44} {r.MedianNs,14:N1} ns/op  (min {r.MinNs:N1}, max {r.MaxNs:N1})"
                : $"{r.Name,-44} ERROR {r.Error}");
        }

        if (outPath is not null)
        {
            var json = ToJson(platform, runtime, results);
            if (!Platform.TryWriteFile(outPath, json))
                Console.WriteLine("RESULT-JSON " + json.Replace("\n", " "));
        }
        return 0;
    }

    static async Task<Result> Measure(IScenario s)
    {
        var r = new Result { Name = s.Name, Group = s.Group };
        try
        {
            s.Setup();
        }
        catch (Exception e)
        {
            r.Error = Describe(e);
            return r;
        }
        try
        {
            int ops = Math.Max(1, s.OperationsPerRun);
            // Warm up: a few runs, then until ~50 ms have elapsed.
            var sw = Stopwatch.StartNew();
            await s.RunAsync();
            await s.RunAsync();
            while (sw.Elapsed.TotalMilliseconds < 50) await s.RunAsync();

            var samples = new double[Samples];
            for (int i = 0; i < Samples; i++)
            {
                long runs = 0;
                sw.Restart();
                do
                {
                    await s.RunAsync();
                    runs++;
                } while (sw.Elapsed.TotalMilliseconds < MinSampleMs);
                sw.Stop();
                samples[i] = sw.Elapsed.TotalMilliseconds * 1e6 / (runs * (double)ops);
            }
            Array.Sort(samples);
            r.MedianNs = samples[Samples / 2];
            r.MinNs = samples[0];
            r.MaxNs = samples[^1];
        }
        catch (Exception e)
        {
            r.Error = Describe(e);
        }
        return r;
    }

    static string Describe(Exception e)
    {
        if (e is AggregateException { InnerException: { } inner }) e = inner;
        return e.GetType().Name + ": " + e.Message;
    }

    static string ToJson(string platform, string runtime, List<Result> results)
    {
        var sb = new StringBuilder();
        sb.Append("{\n  \"platform\": ").Append(Q(platform)).Append(",\n  \"runtime\": ").Append(Q(runtime)).Append(",\n  \"results\": [\n");
        for (int i = 0; i < results.Count; i++)
            sb.Append("    ").Append(ResultJson(results[i])).Append(i + 1 < results.Count ? ",\n" : "\n");
        sb.Append("  ]\n}\n");
        return sb.ToString();
    }

    static string ResultJson(Result r)
    {
        var sb = new StringBuilder();
        sb.Append("{\"scenario\": ").Append(Q(r.Name)).Append(", \"group\": ").Append(Q(r.Group));
        if (r.Error is null)
            sb.Append(", \"medianNsPerOp\": ").Append(F(r.MedianNs)).Append(", \"minNsPerOp\": ").Append(F(r.MinNs)).Append(", \"maxNsPerOp\": ").Append(F(r.MaxNs)).Append(", \"error\": null");
        else
            sb.Append(", \"medianNsPerOp\": null, \"minNsPerOp\": null, \"maxNsPerOp\": null, \"error\": ").Append(Q(r.Error));
        return sb.Append('}').ToString();
    }

    static string F(double d) => d.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

    static string Q(string s)
    {
        var sb = new StringBuilder("\"");
        foreach (var c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4")); else sb.Append(c);
                    break;
            }
        }
        return sb.Append('"').ToString();
    }

    sealed class Result
    {
        public string Name = "", Group = "";
        public double MedianNs, MinNs, MaxNs;
        public string? Error;
    }
}

static class Platform
{
    public static string Name =>
#if HARNESS_NETWASM
        "netwasm";
#else
        "desktop";
#endif

    public static bool TryWriteFile(string path, string content)
    {
        try { File.WriteAllText(path, content); return true; }
        catch (Exception e) { Console.WriteLine("could not write " + path + ": " + e.GetType().Name + ": " + e.Message); return false; }
    }
}
