using System.Diagnostics;

namespace Conformance;

static partial class Tests
{
    static int Depth(int d)
    {
        if (d % 64 == 0 && !System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack()) return d;
        if (d > 5_000_000) return -1;
        return Depth(d + 1) + 0;
    }

    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "deep")
        {
            Console.WriteLine("TryEnsureSufficientExecutionStack first false at depth " + Depth(1));
            return 0;
        }
        if (args.Length > 0 && args[0] == "bcl")
        {
            Probes2.RunAll((name, body) =>
            {
                string r;
                try { r = body(); } catch (Exception e) { r = "EX:" + e.GetType().Name; }
                Console.WriteLine("PROBE " + name + " = " + r);
            });
            return 0;
        }
        if (args.Length > 0 && args[0] == "info")
        {
            try { throw new InvalidOperationException("x"); } catch (Exception e) { Console.WriteLine("STACK[" + e.StackTrace + "]"); }
            var sw = Stopwatch.StartNew(); Thread.Sleep(20); Console.WriteLine("sleep20 took ms " + sw.ElapsedMilliseconds);
            long t0 = Stopwatch.GetTimestamp(); long t1; do { t1 = Stopwatch.GetTimestamp(); } while (t1 == t0);
            Console.WriteLine("stopwatch tick ns " + (t1 - t0) * 1e9 / Stopwatch.Frequency + " freq " + Stopwatch.Frequency);
            var o = new object(); lock (o) { Console.WriteLine("Monitor.Wait(o,0) = " + Monitor.Wait(o, 0)); }
            try { var sp = new SpinWait(); sp.SpinOnce(); } catch (Exception e) { Console.WriteLine("SpinOnce: " + e.GetType().Name + ": " + e.Message); }
            try { Thread.SpinWait(10); Console.WriteLine("Thread.SpinWait ok"); } catch (Exception e) { Console.WriteLine("Thread.SpinWait: " + e.GetType().Name); }
            try { var m = new ManualResetEventSlim(true); m.Wait(); Console.WriteLine("MRES set Wait ok"); } catch (Exception e) { Console.WriteLine("MRES: " + e.GetType().Name); }
            try { var m = new ManualResetEventSlim(false); Console.WriteLine("MRES unset Wait(0)=" + m.Wait(0)); } catch (Exception e) { Console.WriteLine("MRES Wait(0): " + e.GetType().Name + ": " + e.Message); }
            try { var m = new SemaphoreSlim(0); Console.WriteLine("SemSlim Wait(0)=" + m.Wait(0)); } catch (Exception e) { Console.WriteLine("SemSlim Wait(0): " + e.GetType().Name + ": " + e.Message); }
            try { var tk = Task.Run(() => 1); Console.WriteLine("Task.Run Wait(0)=" + tk.Wait(0)); } catch (Exception e) { Console.WriteLine("Task.Wait(0): " + e.GetType().Name + ": " + e.Message); }
            try { Console.WriteLine("Task.Delay(1) Wait=" + Task.Delay(1).Wait(50)); } catch (Exception e) { Console.WriteLine("Task.Delay: " + e.GetType().Name + ": " + e.Message); }
            return 0;
        }
        int pass = 0, fail = 0;
        Console.WriteLine("@@INFO " + System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription);
        RunAll((name, body) =>
        {
            try { body(); pass++; Console.WriteLine("PASS " + name); }
            catch (Exception e) { fail++; Console.WriteLine("FAIL " + name + " :: " + e.GetType().Name + ": " + e.Message.Replace("\n", " | ")); }
        });
        Probes.RunAll((name, body) =>
        {
            string r;
            try { r = body(); } catch (Exception e) { r = "EX:" + e.GetType().Name; }
            Console.WriteLine("PROBE " + name + " = " + r);
        });
        Console.WriteLine("@@SUMMARY pass=" + pass + " fail=" + fail);
        return fail == 0 ? 0 : 1;
    }
}
