using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using M = MediatR;

namespace Mehedi.Mediator.Benchmarks.Comparison;

/// <summary>
/// Sustained multi-threaded load, Mehedi.Mediator against MediatR. Each operation is what one web request does: create a
/// scope, resolve the scoped sender, send a request through 2 behaviors, publish a notification to 2 handlers.
/// Run: <c>dotnet run -c Release --project benchmarks/Mehedi.Mediator.Benchmarks -- load [seconds] [workers]</c>.
/// </summary>
internal static class LoadComparison
{
    private const int LatencySampleEvery = 8;

    public static async Task<int> Run(string[] args)
    {
        var seconds = args.Length > 1 ? int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture) : 10;
        var workers = args.Length > 2 ? int.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture) : Environment.ProcessorCount * 2;

        Console.WriteLine($"Load comparison: {workers} workers, {seconds} s per run after a 2 s warm-up, {Environment.ProcessorCount} logical CPUs, .NET {Environment.Version}");
        Console.WriteLine("Operation = new scope + resolve scoped ISender + Send (2 behaviors) + Publish (2 handlers)");
        Console.WriteLine();

        var ours = Containers.Ours(behaviors: 2, ServiceLifetime.Scoped);
        var theirs = Containers.MediatR(behaviors: 2, ServiceLifetime.Scoped);
        Func<IServiceProvider, Task> oursOp = async root =>
        {
            await using var scope = root.CreateAsyncScope();
            var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
            await mediator.Send(new Query(1)).ConfigureAwait(false);
            await mediator.Publish(new Happened(1)).ConfigureAwait(false);
        };
        Func<IServiceProvider, Task> theirsOp = async root =>
        {
            await using var scope = root.CreateAsyncScope();
            var mediator = scope.ServiceProvider.GetRequiredService<M.IMediator>();
            await mediator.Send(new MQuery(1)).ConfigureAwait(false);
            await mediator.Publish(new MHappened(1)).ConfigureAwait(false);
        };

        // Alternate the order across two rounds, so neither library always runs on a hotter or cooler machine.
        var results = new List<Result>();
        for (var round = 0; round < 2; round++)
        {
            var first = round == 0;
            results.Add(await Measure(first ? "MediatR 15.0.0" : "Mehedi.Mediator", first ? theirs : ours, first ? theirsOp : oursOp, seconds, workers));
            results.Add(await Measure(first ? "Mehedi.Mediator" : "MediatR 15.0.0", first ? ours : theirs, first ? oursOp : theirsOp, seconds, workers));
        }

        Console.WriteLine("| Library | Round | Ops/s | p50 µs | p99 µs | Alloc/op | Gen0 | Gen1 | Gen2 |");
        Console.WriteLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|");
        for (var i = 0; i < results.Count; i++)
        {
            var r = results[i];
            Console.WriteLine($"| {r.Name} | {(i / 2) + 1} | {r.OpsPerSecond:N0} | {r.P50:N1} | {r.P99:N1} | {r.BytesPerOp:N0} B | {r.Gen0} | {r.Gen1} | {r.Gen2} |");
        }

        static double Mean(IEnumerable<Result> rs, Func<Result, double> f) => rs.Average(f);
        var o = results.Where(r => r.Name == "Mehedi.Mediator").ToList();
        var t = results.Where(r => r.Name != "Mehedi.Mediator").ToList();
        Console.WriteLine();
        Console.WriteLine($"Mehedi.Mediator vs MediatR (mean of rounds): throughput x{Mean(o, r => r.OpsPerSecond) / Mean(t, r => r.OpsPerSecond):0.00}, "
            + $"p99 x{Mean(o, r => r.P99) / Mean(t, r => r.P99):0.00}, allocations x{Mean(o, r => r.BytesPerOp) / Mean(t, r => r.BytesPerOp):0.00}");
        Console.WriteLine($"Errors: {results.Sum(r => r.Errors)}");
        return results.Sum(r => r.Errors) == 0 ? 0 : 1;
    }

    private static async Task<Result> Measure(string name, IServiceProvider root, Func<IServiceProvider, Task> operation, int seconds, int workers)
    {
        await RunFor(TimeSpan.FromSeconds(2), root, operation, workers, sample: false);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        var gen0 = GC.CollectionCount(0);
        var gen1 = GC.CollectionCount(1);
        var gen2 = GC.CollectionCount(2);
        var allocated = GC.GetTotalAllocatedBytes(precise: true);
        var started = Stopwatch.GetTimestamp();

        var (ops, errors, latencies) = await RunFor(TimeSpan.FromSeconds(seconds), root, operation, workers, sample: true);

        var elapsed = Stopwatch.GetElapsedTime(started).TotalSeconds;
        var bytes = GC.GetTotalAllocatedBytes(precise: true) - allocated;
        latencies.Sort();
        var result = new Result(
            name,
            ops / elapsed,
            Percentile(latencies, 0.50),
            Percentile(latencies, 0.99),
            bytes / (double)Math.Max(1, ops),
            GC.CollectionCount(0) - gen0,
            GC.CollectionCount(1) - gen1,
            GC.CollectionCount(2) - gen2,
            errors);
        Console.WriteLine($"  {name}: {result.OpsPerSecond:N0} ops/s");
        return result;
    }

    private static async Task<(long Ops, long Errors, List<double> Latencies)> RunFor(
        TimeSpan duration, IServiceProvider root, Func<IServiceProvider, Task> operation, int workers, bool sample)
    {
        using var stop = new CancellationTokenSource(duration);
        var tasks = new Task<(long, long, List<double>)>[workers];
        for (var w = 0; w < workers; w++)
        {
            tasks[w] = Task.Run(async () =>
            {
                long ops = 0, errors = 0;
                var latencies = new List<double>(sample ? 1 << 16 : 0);
                while (!stop.IsCancellationRequested)
                {
                    var begin = Stopwatch.GetTimestamp();
                    try
                    {
                        await operation(root).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        errors++;
                    }

                    if (sample && ops % LatencySampleEvery == 0)
                    {
                        latencies.Add(Stopwatch.GetElapsedTime(begin).TotalMicroseconds);
                    }

                    ops++;
                }

                return (ops, errors, latencies);
            });
        }

        var done = await Task.WhenAll(tasks);
        return (done.Sum(d => d.Item1), done.Sum(d => d.Item2), done.SelectMany(d => d.Item3).ToList());
    }

    private static double Percentile(List<double> sorted, double p)
        => sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)(p * sorted.Count))];

    private sealed record Result(string Name, double OpsPerSecond, double P50, double P99, double BytesPerOp, int Gen0, int Gen1, int Gen2, long Errors);
}
