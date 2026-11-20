using MyVision.Models;

internal static class Program
{
    private static int passed;

    private static void Main()
    {
        Run("parallel regions write individual values before completion", ParallelResults);
        Run("failed result blocks completion and successful results are not rewritten", FailedResult);
        Run("completion write can be retried independently", FailedCompletion);
        Run("missing reports become NG and late reports are ignored", MissingResults);
        Run("cancel suppresses every future write", CancelledCycle);
        Run("cancel waits for in-flight write", CancelDuringWrite);
        Run("duplicates and unknown regions do not write", DuplicateReports);
        Run("writer exceptions remain retryable", WriterExceptions);
        Run("retry before finish cannot signal completion", RetryBeforeFinish);
        Run("empty cycle only completes after finish", EmptyCycle);
        Run("duplicate region keys fail before execution", DuplicateConfiguration);
        Console.WriteLine($"PASS {passed} BN Modbus checks.");
    }

    private static void Run(string name, Action check)
    {
        check();
        passed++;
        Console.WriteLine("PASS " + name);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static BnRegionOutput[] Outputs() => new[]
    {
        new BnRegionOutput("a", "区域 A", "510", 11, 12),
        new BnRegionOutput("b", "区域 B", "511", 21, 22),
        new BnRegionOutput("c", "区域 C", "512", 31, 32),
        new BnRegionOutput("d", "区域 D", "513", -41, -42),
    };

    private static void ParallelResults()
    {
        var writes = new List<(string, short)>();
        var cycle = new BnModbusCycle(Outputs(), "501", 9, (a, v) => { writes.Add((a, v)); return true; });
        Parallel.Invoke(
            () => cycle.ReportResult("a", true), () => cycle.ReportResult("b", false),
            () => cycle.ReportResult("c", true), () => cycle.ReportResult("d", false));
        Require(writes.Count == 4 && !cycle.IsComplete, "Each region must write immediately, without completing the cycle.");
        Require(writes.ToHashSet().SetEquals(new[] { ("510", (short)11), ("511", (short)22), ("512", (short)31), ("513", (short)-42) }), "Per-region addresses and OK/NG values must be preserved.");
        cycle.Finish();
        Require(cycle.IsComplete && writes.Count == 5 && writes[^1] == ("501", (short)9), "Finish must write completion last.");
        cycle.Retry();
        cycle.Finish();
        Require(writes.Count == 5, "Completed cycles must never write again.");
    }

    private static void FailedResult()
    {
        var attempts = new List<(string, short)>();
        bool allowB = false;
        var cycle = new BnModbusCycle(Outputs(), "501", 1, (a, v) => { attempts.Add((a, v)); return a != "511" || allowB; });
        foreach (var output in Outputs()) cycle.ReportResult(output.Key, true);
        Require(attempts.Count == 4 && attempts.Any(x => x.Item1 == "513"), "One failed region must not prevent later writes.");
        cycle.Finish();
        Require(!cycle.IsComplete && attempts.Count == 5 && attempts[^1] == ("511", (short)21), "Finish retries a pending output only once, without completion.");
        cycle.ReportResult("b", false);
        Require(attempts.Count == 5, "Repeated reports must not change or retry the first result.");
        allowB = true;
        cycle.Retry();
        Require(cycle.IsComplete && attempts.Count == 7 && attempts[^2] == ("511", (short)21) && attempts[^1] == ("501", (short)1), "Retry must preserve first result and send completion after success.");
    }

    private static void FailedCompletion()
    {
        var addresses = new List<string>();
        bool allowCompletion = false;
        var cycle = new BnModbusCycle(Outputs().Take(1), "501", 7, (a, _) => { addresses.Add(a); return a != "501" || allowCompletion; });
        cycle.ReportResult("a", true);
        cycle.Finish();
        Require(!cycle.IsComplete && addresses.SequenceEqual(new[] { "510", "501" }), "Completion failure keeps cycle pending.");
        allowCompletion = true;
        cycle.Retry();
        Require(cycle.IsComplete && addresses.SequenceEqual(new[] { "510", "501", "501" }), "Only failed completion is retried.");
    }

    private static void MissingResults()
    {
        var writes = new List<(string, short)>();
        var cycle = new BnModbusCycle(Outputs(), "501", 1, (a, v) => { writes.Add((a, v)); return true; });
        cycle.ReportResult("a", true);
        cycle.Finish();
        Require(writes.SequenceEqual(new[] { ("510", (short)11), ("511", (short)22), ("512", (short)32), ("513", (short)-42), ("501", (short)1) }), "Unreported regions must write configured NG before completion.");
        cycle.ReportResult("b", true);
        Require(writes.Count == 5 && cycle.IsComplete, "Late result cannot replace fallback NG.");
    }

    private static void CancelledCycle()
    {
        int writes = 0;
        var cycle = new BnModbusCycle(Outputs(), "501", 1, (_, _) => { writes++; return false; });
        cycle.ReportResult("a", true);
        cycle.Cancel();
        cycle.ReportResult("b", true);
        cycle.Finish();
        cycle.Retry();
        cycle.Cancel();
        Require(writes == 1 && !cycle.IsComplete, "Cancelled cycle must not retry, finish or write new results.");
    }

    private static void CancelDuringWrite()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        int writes = 0;
        var cycle = new BnModbusCycle(Outputs(), "501", 1, (_, _) =>
        {
            Interlocked.Increment(ref writes);
            entered.Set();
            Require(release.Wait(TimeSpan.FromSeconds(5)), "Timed out releasing writer.");
            return true;
        });
        Task report = Task.Run(() => cycle.ReportResult("a", true));
        Require(entered.Wait(TimeSpan.FromSeconds(5)), "Writer did not start.");
        Task cancel = Task.Run(cycle.Cancel);
        release.Set();
        Require(Task.WaitAll(new[] { report, cancel }, TimeSpan.FromSeconds(5)), "Concurrent report and cancel must return.");
        Parallel.Invoke(cycle.Finish, cycle.Retry, () => cycle.ReportResult("b", true));
        Require(writes == 1 && !cycle.IsComplete, "No writes may begin after cancellation returns.");
    }

    private static void DuplicateReports()
    {
        var writes = new List<(string, short)>();
        var cycle = new BnModbusCycle(Outputs().Take(1), "501", 1, (a, v) => { writes.Add((a, v)); return true; });
        Require(cycle.ContainsRegion("a") && !cycle.ContainsRegion("unknown") && !cycle.ContainsRegion(null), "ContainsRegion must identify only configured keys.");
        cycle.ReportResult("unknown", true);
        cycle.ReportResult(null, true);
        cycle.ReportResult("a", false);
        Parallel.For(0, 20, _ => cycle.ReportResult("a", true));
        Require(writes.Count == 1 && writes[0] == ("510", (short)12), "First result wins even under duplicate concurrent reports.");
        cycle.Finish();
        Require(writes.Count == 2 && cycle.IsComplete, "Duplicates must not prevent completion.");
    }

    private static void WriterExceptions()
    {
        var writes = new List<string>();
        bool throwResult = true, throwDone = true;
        var cycle = new BnModbusCycle(Outputs().Take(2), "501", 1, (a, _) =>
        {
            writes.Add(a);
            if ((a == "510" && throwResult) || (a == "501" && throwDone)) throw new IOException("PLC disconnected");
            return true;
        });
        cycle.ReportResult("a", true);
        cycle.ReportResult("b", false);
        cycle.Finish();
        Require(!cycle.IsComplete && writes.SequenceEqual(new[] { "510", "511", "510" }), "Writer exceptions must behave like false results.");
        throwResult = false;
        cycle.Retry();
        Require(!cycle.IsComplete && writes.TakeLast(2).SequenceEqual(new[] { "510", "501" }), "Successful retry may expose a retryable completion exception.");
        throwDone = false;
        cycle.Retry();
        Require(cycle.IsComplete && writes.Count(x => x == "511") == 1 && writes[^1] == "501", "Successful region must not be written again after writer exception.");
    }

    private static void RetryBeforeFinish()
    {
        int attempts = 0;
        var writes = new List<string>();
        var cycle = new BnModbusCycle(Outputs().Take(1), "501", 1, (a, _) => { writes.Add(a); return ++attempts > 1; });
        cycle.ReportResult("a", true);
        cycle.Retry();
        cycle.Retry();
        Require(writes.SequenceEqual(new[] { "510", "510" }) && !cycle.IsComplete, "Retry must only retry failed reports and cannot complete before Finish.");
        cycle.Finish();
        Require(cycle.IsComplete && writes[^1] == "501", "Finish must release completion after prior retry succeeded.");
    }

    private static void EmptyCycle()
    {
        int writes = 0;
        var cycle = new BnModbusCycle(Array.Empty<BnRegionOutput>(), "501", 1, (a, v) => { Require(a == "501" && v == 1, "Empty cycle completion payload."); writes++; return true; });
        cycle.Retry();
        Require(writes == 0 && !cycle.IsComplete, "An empty cycle must still wait for Finish.");
        cycle.Finish();
        Require(writes == 1 && cycle.IsComplete, "Empty cycle can finish safely.");
    }

    private static void DuplicateConfiguration()
    {
        bool rejected = false;
        try { _ = new BnModbusCycle(new[] { Outputs()[0], Outputs()[0] }, "501", 1, (_, _) => true); }
        catch (ArgumentException) { rejected = true; }
        Require(rejected, "Duplicate region identifiers must not silently lose an output.");
    }
}
