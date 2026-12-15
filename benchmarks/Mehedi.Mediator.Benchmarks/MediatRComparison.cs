using System.Runtime.CompilerServices;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using Microsoft.Extensions.DependencyInjection;
using M = MediatR;

namespace Mehedi.Mediator.Benchmarks.Comparison;

// Identical scenarios for Mehedi.Mediator and MediatR: the same handler bodies, the same Microsoft DI container,
// transient lifetimes and a root provider for both. MediatR is the baseline in every category, so Ratio < 1 means
// Mehedi.Mediator is faster. MediatR needs ILoggerFactory (for its license check), so both sides get AddLogging().

// ---- Mehedi.Mediator side -------------------------------------------------------------------------------------------

public sealed record Query(int Value) : IRequest<int>;

public sealed class QueryHandler : IRequestHandler<Query, int>
{
    public Task<int> Handle(Query request, CancellationToken cancellationToken) => Task.FromResult(request.Value + 1);
}

public sealed record Command(int Value) : IRequest;

public sealed class CommandHandler : IRequestHandler<Command>
{
    public Task Handle(Command request, CancellationToken cancellationToken) => Task.CompletedTask;
}

public sealed record Happened(int Value);

public sealed class FirstHappenedHandler : INotificationHandler<Happened>
{
    public Task Handle(Happened notification, CancellationToken cancellationToken) => Task.CompletedTask;
}

public sealed class SecondHappenedHandler : INotificationHandler<Happened>
{
    public Task Handle(Happened notification, CancellationToken cancellationToken) => Task.CompletedTask;
}

public sealed record Numbers(int Count) : IStreamRequest<int>;

public sealed class NumbersHandler : IStreamRequestHandler<Numbers, int>
{
    public async IAsyncEnumerable<int> Handle(Numbers request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        for (var i = 0; i < request.Count; i++)
        {
            yield return i;
        }

        await Task.CompletedTask;
    }
}

// ---- MediatR side ---------------------------------------------------------------------------------------------------

public sealed record MQuery(int Value) : M.IRequest<int>;

public sealed class MQueryHandler : M.IRequestHandler<MQuery, int>
{
    public Task<int> Handle(MQuery request, CancellationToken cancellationToken) => Task.FromResult(request.Value + 1);
}

public sealed record MCommand(int Value) : M.IRequest;

public sealed class MCommandHandler : M.IRequestHandler<MCommand>
{
    public Task Handle(MCommand request, CancellationToken cancellationToken) => Task.CompletedTask;
}

public sealed record MHappened(int Value) : M.INotification;

public sealed class MFirstHappenedHandler : M.INotificationHandler<MHappened>
{
    public Task Handle(MHappened notification, CancellationToken cancellationToken) => Task.CompletedTask;
}

public sealed class MSecondHappenedHandler : M.INotificationHandler<MHappened>
{
    public Task Handle(MHappened notification, CancellationToken cancellationToken) => Task.CompletedTask;
}

public sealed record MNumbers(int Count) : M.IStreamRequest<int>;

public sealed class MNumbersHandler : M.IStreamRequestHandler<MNumbers, int>
{
    public async IAsyncEnumerable<int> Handle(MNumbers request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        for (var i = 0; i < request.Count; i++)
        {
            yield return i;
        }

        await Task.CompletedTask;
    }
}

public sealed class MPassThroughBehavior<TRequest, TResponse> : M.IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    public Task<TResponse> Handle(TRequest request, M.RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
        => next(cancellationToken);
}

/// <summary>Builds both mediators over one container each, so neither sees the other's registrations.</summary>
internal static class Containers
{
    public static IServiceProvider Ours(int behaviors, ServiceLifetime lifetime = ServiceLifetime.Transient)
    {
        var services = new ServiceCollection().AddLogging().AddMediator(o =>
        {
            o.RegisterServicesFromAssemblyContaining<Query>();
            o.Lifetime = lifetime;
        });
        for (var i = 0; i < behaviors; i++)
        {
            services.AddTransient(typeof(IPipelineBehavior<,>), typeof(PassThroughBehavior<,>));
        }

        return services.BuildServiceProvider();
    }

    public static IServiceProvider MediatR(int behaviors, ServiceLifetime lifetime = ServiceLifetime.Transient)
    {
        var services = new ServiceCollection().AddLogging().AddMediatR(c =>
        {
            c.RegisterServicesFromAssemblyContaining<MQuery>();
            c.Lifetime = lifetime;
        });
        for (var i = 0; i < behaviors; i++)
        {
            services.AddTransient(typeof(M.IPipelineBehavior<,>), typeof(MPassThroughBehavior<,>));
        }

        return services.BuildServiceProvider();
    }
}

/// <summary>Steady-state dispatch cost: the mediator is resolved once, then reused.</summary>
[MemoryDiagnoser]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
public class MediatRComparisonBenchmarks
{
    private static readonly Query Query = new(41);
    private static readonly MQuery MQuery = new(41);
    private static readonly Command Command = new(1);
    private static readonly MCommand MCommand = new(1);
    private static readonly Happened Happened = new(1);
    private static readonly MHappened MHappened = new(1);
    private static readonly Numbers Numbers = new(10);
    private static readonly MNumbers MNumbers = new(10);

    private IMediator _ours = null!;
    private IMediator _oursParallel = null!;
    private M.IMediator _theirs = null!;
    private M.IMediator _theirsParallel = null!;

    /// <summary>Pass-through pipeline behaviors around every request handler (not notifications or streams).</summary>
    [Params(0, 2)]
    public int Behaviors { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var ours = Containers.Ours(Behaviors);
        var theirs = Containers.MediatR(Behaviors);
        _ours = ours.GetRequiredService<IMediator>();
        _theirs = theirs.GetRequiredService<M.IMediator>();
        _oursParallel = new Mediator(ours, new ParallelNotificationPublisher());
        _theirsParallel = new M.Mediator(theirs, new M.NotificationPublishers.TaskWhenAllPublisher());
    }

    [BenchmarkCategory("Send"), Benchmark(Baseline = true, Description = "MediatR")]
    public Task<int> SendMediatR() => _theirs.Send(MQuery);

    [BenchmarkCategory("Send"), Benchmark(Description = "Mehedi.Mediator")]
    public Task<int> Send() => _ours.Send(Query);

    [BenchmarkCategory("Send void"), Benchmark(Baseline = true, Description = "MediatR")]
    public Task SendVoidMediatR() => _theirs.Send(MCommand);

    [BenchmarkCategory("Send void"), Benchmark(Description = "Mehedi.Mediator")]
    public Task SendVoid() => _ours.Send(Command);

    [BenchmarkCategory("Send(object)"), Benchmark(Baseline = true, Description = "MediatR")]
    public Task<object?> SendObjectMediatR() => _theirs.Send((object)MQuery);

    [BenchmarkCategory("Send(object)"), Benchmark(Description = "Mehedi.Mediator")]
    public Task<object?> SendObject() => _ours.Send((object)Query);

    [BenchmarkCategory("Publish"), Benchmark(Baseline = true, Description = "MediatR")]
    public Task PublishMediatR() => _theirs.Publish(MHappened);

    [BenchmarkCategory("Publish"), Benchmark(Description = "Mehedi.Mediator")]
    public Task Publish() => _ours.Publish(Happened);

    [BenchmarkCategory("Publish parallel"), Benchmark(Baseline = true, Description = "MediatR")]
    public Task PublishParallelMediatR() => _theirsParallel.Publish(MHappened);

    [BenchmarkCategory("Publish parallel"), Benchmark(Description = "Mehedi.Mediator")]
    public Task PublishParallel() => _oursParallel.Publish(Happened);

    [BenchmarkCategory("Stream 10 items"), Benchmark(Baseline = true, Description = "MediatR")]
    public async Task<int> StreamMediatR()
    {
        var sum = 0;
        await foreach (var item in _theirs.CreateStream(MNumbers))
        {
            sum += item;
        }

        return sum;
    }

    [BenchmarkCategory("Stream 10 items"), Benchmark(Description = "Mehedi.Mediator")]
    public async Task<int> Stream()
    {
        var sum = 0;
        await foreach (var item in _ours.CreateStream(Numbers))
        {
            sum += item;
        }

        return sum;
    }
}

/// <summary>
/// What an ASP.NET Core request pays: create a scope, resolve the scoped mediator, send. Includes the container's own
/// scope and resolution cost, which is the same for both libraries.
/// </summary>
[MemoryDiagnoser]
public class MediatRScopedRequestBenchmarks
{
    private static readonly Query Query = new(41);
    private static readonly MQuery MQuery = new(41);

    private IServiceProvider _ours = null!;
    private IServiceProvider _theirs = null!;

    [GlobalSetup]
    public void Setup()
    {
        _ours = Containers.Ours(behaviors: 2, ServiceLifetime.Scoped);
        _theirs = Containers.MediatR(behaviors: 2, ServiceLifetime.Scoped);
    }

    [Benchmark(Baseline = true, Description = "MediatR: scope + resolve + Send, 2 behaviors")]
    public async Task<int> MediatR()
    {
        await using var scope = _theirs.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<M.ISender>().Send(MQuery);
    }

    [Benchmark(Description = "Mehedi.Mediator: scope + resolve + Send, 2 behaviors")]
    public async Task<int> Ours()
    {
        await using var scope = _ours.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>().Send(Query);
    }
}

/// <summary>Start-up cost: AddX (assembly scanning) + BuildServiceProvider + resolving the mediator + the first Send.</summary>
[MemoryDiagnoser]
public class MediatRStartupBenchmarks
{
    [Benchmark(Baseline = true, Description = "MediatR: register + build + first Send")]
    public Task<int> MediatR() => Containers.MediatR(behaviors: 0).GetRequiredService<M.ISender>().Send(new MQuery(1));

    [Benchmark(Description = "Mehedi.Mediator: register + build + first Send")]
    public Task<int> Ours() => Containers.Ours(behaviors: 0).GetRequiredService<ISender>().Send(new Query(1));
}
