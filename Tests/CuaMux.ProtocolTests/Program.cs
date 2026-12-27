using System.Diagnostics;

namespace CuaMux.ProtocolTests;

internal static partial class Suite
{
    private static readonly List<(string Name, Func<Task> Run)> Cases = [];

    private static void Test(string name, Func<Task> run) => Cases.Add((name, run));
    private static void Check(bool condition, string detail = "Assertion failed")
    {
        if (!condition) throw new InvalidOperationException(detail);
    }

    private static void Throws<T>(Action action, string? code = null) where T : Exception
    {
        try { action(); }
        catch (T e) when (code == null || e.Message == code) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name} {code}");
    }

    private static async Task Reject<T>(Func<Task> action, string? code = null) where T : Exception
    {
        try { await action(); }
        catch (T e) when (code == null || e.Message == code) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name} {code}");
    }

    public static async Task<int> Main(string[] args)
    {
        if (args is ["--panel-schema"])
        {
            Console.WriteLine(DescribePanel());
            return 0;
        }
        if (args.Length != 0) return await PanelExchange(args);
        PanelExamples();
        Test("panel wire corpus and rejection boundaries", async () => { await CheckedSamples(); });
        ContractCases();
        FrameCases();
        GateCases();
        ProcessCases();
        int failures = 0;
        foreach (var test in Cases)
        {
            var clock = Stopwatch.StartNew();
            try
            {
                await test.Run().WaitAsync(TimeSpan.FromSeconds(20));
                Console.WriteLine($"PASS {test.Name} ({clock.ElapsedMilliseconds} ms)");
            }
            catch (Exception ex)
            {
                failures++;
                Console.WriteLine($"FAIL {test.Name} {ex.GetType().Name} {ex.Message}");
                Console.WriteLine(ex.StackTrace);
            }
        }
        Console.WriteLine($"total={Cases.Count} passed={Cases.Count - failures} failed={failures}");
        return failures == 0 ? 0 : 1;
    }
}
