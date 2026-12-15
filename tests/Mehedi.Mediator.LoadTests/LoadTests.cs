using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Mehedi.Mediator.LoadTests;

/// <summary>
/// Sustained concurrent load through a real container. These tests assert correctness under load (no lost, duplicated
/// or cross-scope work, no leaks, bounded allocations), not timings, so they are stable on shared CI machines.
/// Throughput is written to the test output for information. For a timed comparison with MediatR, run
/// <c>benchmarks/Mehedi.Mediator.Benchmarks -- load</c>.
/// </summary>
[Trait("Category", "Load")]
public sealed class LoadTests(ITestOutputHelper output)
{
    private const int Operations = 50_000;
    private static readonly int Workers = Math.Max(8, Environment.ProcessorCount * 2);

    private static ServiceProvider Build(Ledger ledger, Action<MediatorOptions>? configure = null, Action<IServiceCollection>? services = null)
    {
        var collection = new ServiceCollection()
            .AddSingleton(ledger)
            .AddScoped<ScopeState>()
            .AddMediator(o =>
            {
                o.RegisterServicesFromAssemblyContaining<Ledger>();
                o.Lifetime = ServiceLifetime.Scoped;
                o.AddOpenBehavior(typeof(PassThrough<,>));
                o.AddOpenRequestPreProcessor(typeof(CountPreProcessed<>));
                configure?.Invoke(o);
            });
        services?.Invoke(collection);
        return collection.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    /// <summary>Runs <paramref name="operation"/> <paramref name="count"/> times, spread over <see cref="Workers"/> concurrent workers.</summary>
    private async Task RunConcurrently(string name, int count, Func<int, Task> operation)
    {
        var next = -1;
        var started = Stopwatch.GetTimestamp();
        await Task.WhenAll(Enumerable.Range(0, Workers).Select(_ => Task.Run(async () =>
        {
            int i;
            while ((i = Interlocked.Increment(ref next)) < count)
            {
                await operation(i);
            }
        })));
        var elapsed = Stopwatch.GetElapsedTime(started);
        output.WriteLine($"{name}: {count:N0} operations, {Workers} workers, {elapsed.TotalMilliseconds:N0} ms, {count / elapsed.TotalSeconds:N0} ops/s");
    }

    [Fact]
    public async Task Concurrent_scoped_requests_each_see_their_own_scope_and_every_handler_is_disposed()
    {
        var ledger = new Ledger();
        await using var root = Build(ledger);
        var receipts = new TransferReceipt[Operations];
        var scopeIds = new Guid[Operations];

        await RunConcurrently("scope + Send + Publish", Operations, async i =>
        {
            await using var scope = root.CreateAsyncScope();
            receipts[i] = await scope.ServiceProvider.GetRequiredService<ISender>().Send(new Transfer(i, i));
            scopeIds[i] = scope.ServiceProvider.GetRequiredService<ScopeState>().Id;
        });

        Assert.All(Enumerable.Range(0, Operations), i => Assert.Equal(new TransferReceipt(i, scopeIds[i]), receipts[i]));
        Assert.Equal(Operations, scopeIds.Distinct().Count());
        Assert.Equal(Operations, ledger.Handled);
        Assert.Equal(Operations * 2L, ledger.Notified);
        Assert.Equal(Operations, ledger.PreProcessed);
        Assert.Equal(ledger.Created, ledger.Disposed);
    }

    [Fact]
    public async Task Exception_handlers_recover_reliably_when_a_third_of_requests_fail()
    {
        var ledger = new Ledger();
        await using var root = Build(ledger);
        var results = new int[Operations];

        await RunConcurrently("Send with handled failures", Operations, async i =>
        {
            await using var scope = root.CreateAsyncScope();
            results[i] = await scope.ServiceProvider.GetRequiredService<ISender>().Send(new Divide(i, i % 3));
        });

        Assert.All(Enumerable.Range(0, Operations), i => Assert.Equal(i % 3 == 0 ? -1 : i / (i % 3), results[i]));
        Assert.Equal(Enumerable.Range(0, Operations).Count(i => i % 3 == 0), ledger.Recovered);
    }

    [Fact]
    public async Task The_parallel_publisher_delivers_every_notification_exactly_once_per_handler()
    {
        var ledger = new Ledger();
        await using var root = Build(ledger, o => o.NotificationPublisher = new ParallelNotificationPublisher());
        await using var scope = root.CreateAsyncScope(); // One scope shared by all workers: these handlers are stateless.
        var publisher = scope.ServiceProvider.GetRequiredService<IPublisher>();

        await RunConcurrently("Publish (parallel publisher)", Operations, i => publisher.Publish(new TransferCompleted(i)));

        Assert.Equal(Operations * 2L, ledger.Notified);
    }

    [Fact]
    public async Task Concurrent_streams_yield_complete_sequences_and_cancelled_ones_stop()
    {
        var ledger = new Ledger();
        await using var root = Build(ledger);
        await using var scope = root.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        const int Streams = 2_000;
        var cancelledEarly = 0;

        await RunConcurrently("CreateStream", Streams, async i =>
        {
            var length = 1 + (i % 64);
            using var cts = new CancellationTokenSource();
            var received = 0;
            try
            {
                await foreach (var item in sender.CreateStream(new CountUp(length), cts.Token))
                {
                    Assert.Equal(received, item);
                    received++;
                    if (i % 5 == 0 && received == length / 2 + 1)
                    {
                        await cts.CancelAsync();
                    }
                }

                Assert.Equal(length, received);
            }
            catch (OperationCanceledException)
            {
                Assert.Equal(0, i % 5);
                Interlocked.Increment(ref cancelledEarly);
            }
        });

        Assert.True(cancelledEarly > 0);
    }

    [Fact]
    public async Task First_dispatch_of_many_request_types_can_race_across_threads()
    {
        Type[] tags = [typeof(byte), typeof(sbyte), typeof(short), typeof(ushort), typeof(int), typeof(uint), typeof(long), typeof(ulong),
            typeof(float), typeof(double), typeof(decimal), typeof(char), typeof(bool), typeof(string), typeof(Guid), typeof(DateTime),
            typeof(TimeSpan), typeof(Uri), typeof(Version), typeof(object)];
        var ledger = new Ledger();
        await using var root = Build(ledger, services: s =>
        {
            foreach (var tag in tags)
            {
                s.AddTransient(
                    typeof(IRequestHandler<,>).MakeGenericType(typeof(Probe<>).MakeGenericType(tag), typeof(string)),
                    typeof(ProbeHandler<>).MakeGenericType(tag));
            }
        });
        await using var scope = root.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        var probes = tags.Select(t => (Tag: t, Request: Activator.CreateInstance(typeof(Probe<>).MakeGenericType(t), 7)!)).ToArray();
        using var go = new ManualResetEventSlim();

        // Every worker sends every request type, starting together, so the first dispatches overlap.
        var workers = Enumerable.Range(0, Workers).Select(_ => Task.Run(async () =>
        {
            go.Wait();
            foreach (var (tag, request) in probes)
            {
                Assert.Equal($"{tag.Name}:7", await sender.Send(request));
            }
        })).ToArray();
        go.Set();

        await Task.WhenAll(workers);
    }

    [Fact]
    public async Task Steady_state_send_allocations_are_bounded_and_memory_does_not_grow()
    {
        var ledger = new Ledger();
        await using var root = Build(ledger);
        await using var scope = root.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        var request = new Divide(10, 2);
        for (var i = 0; i < 1_000; i++)
        {
            await sender.Send(request);
        }

        // Per call on one thread: the mediator, one pass-through behavior and the pre-processor behavior, with a
        // synchronous handler. Measured at about 0.5 KB; the bound only catches regressions such as per-call reflection.
        const int Calls = 10_000;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < Calls; i++)
        {
            await sender.Send(request);
        }

        var perCall = (GC.GetAllocatedBytesForCurrentThread() - before) / (double)Calls;
        output.WriteLine($"Send with 2 behaviors and a pre-processor: {perCall:N0} B/call");
        Assert.InRange(perCall, 1, 1_024);

        // Memory after a long concurrent run returns to about where it started: nothing is cached per call.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var baseline = GC.GetTotalMemory(forceFullCollection: true);
        await RunConcurrently("Send (memory)", 200_000, _ => sender.Send(request));
        var after = GC.GetTotalMemory(forceFullCollection: true);
        output.WriteLine($"Retained memory: {baseline / 1024.0:N0} KB before, {after / 1024.0:N0} KB after");
        Assert.True(after - baseline < 4 * 1024 * 1024, $"Retained memory grew by {(after - baseline) / 1024.0:N0} KB");
    }
}
