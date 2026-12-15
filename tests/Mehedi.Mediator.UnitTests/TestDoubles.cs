using System.Runtime.CompilerServices;

namespace Mehedi.Mediator.UnitTests;

/// <summary>
/// Minimal IServiceProvider so the mediator is tested without any DI container. Like Microsoft's container,
/// GetService returns the last registration and IEnumerable&lt;T&gt; returns all of them as a T[].
/// </summary>
internal sealed class TestServiceProvider : IServiceProvider
{
    private readonly Dictionary<Type, List<object>> _services = [];

    public TestServiceProvider Add<TService>(TService instance)
        where TService : notnull
    {
        if (!_services.TryGetValue(typeof(TService), out var list))
        {
            _services[typeof(TService)] = list = [];
        }

        list.Add(instance);
        return this;
    }

    public object? GetService(Type serviceType)
    {
        if (serviceType.IsGenericType && serviceType.GetGenericTypeDefinition() == typeof(IEnumerable<>))
        {
            var elementType = serviceType.GetGenericArguments()[0];
            var items = _services.TryGetValue(elementType, out var registered) ? registered : [];
            var array = Array.CreateInstance(elementType, items.Count);
            for (var i = 0; i < items.Count; i++)
            {
                array.SetValue(items[i], i);
            }

            return array;
        }

        return _services.TryGetValue(serviceType, out var list) ? list[^1] : null;
    }
}

/// <summary>Records the order in which pipeline steps run.</summary>
internal sealed class CallLog
{
    public List<string> Entries { get; } = [];

    public void Add(string entry)
    {
        lock (Entries)
        {
            Entries.Add(entry);
        }
    }
}

public sealed record Ping(string Message) : IRequest<string>;

internal sealed class PingHandler(CallLog? log = null) : IRequestHandler<Ping, string>
{
    public CancellationToken ReceivedToken { get; private set; }

    public Task<string> Handle(Ping request, CancellationToken cancellationToken)
    {
        ReceivedToken = cancellationToken;
        log?.Add("handler");
        return Task.FromResult($"Pong: {request.Message}");
    }
}

public sealed record DoWork(string Name) : IRequest;

internal sealed class DoWorkHandler : IRequestHandler<DoWork>
{
    public List<string> Done { get; } = [];

    public Task Handle(DoWork request, CancellationToken cancellationToken)
    {
        Done.Add(request.Name);
        return Task.CompletedTask;
    }
}

public sealed record Fail(bool Synchronously) : IRequest<int>;

internal sealed class FailHandler : IRequestHandler<Fail, int>
{
    public Task<int> Handle(Fail request, CancellationToken cancellationToken)
        => request.Synchronously ? throw new FormatException("sync failure") : FailAsync();

    private static async Task<int> FailAsync()
    {
        await Task.Yield();
        throw new FormatException("async failure");
    }
}

internal sealed class RecordingBehavior<TRequest, TResponse>(string name, CallLog log) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        log.Add($"{name}:before");
        var response = await next();
        log.Add($"{name}:after");
        return response;
    }
}

internal sealed class ShortCircuitBehavior(string response) : IPipelineBehavior<Ping, string>
{
    public Task<string> Handle(Ping request, RequestHandlerDelegate<string> next, CancellationToken cancellationToken)
        => Task.FromResult(response);
}

public sealed record OrderPlaced(int OrderId);

internal sealed class RecordingNotificationHandler<TNotification>(string name, CallLog log, Exception? toThrow = null)
    : INotificationHandler<TNotification>
{
    public Task Handle(TNotification notification, CancellationToken cancellationToken)
    {
        log.Add(name);
        return toThrow is null ? Task.CompletedTask : Task.FromException(toThrow);
    }
}

public sealed record CountTo(int Max) : IStreamRequest<int>;

internal sealed class CountToHandler : IStreamRequestHandler<CountTo, int>
{
    public async IAsyncEnumerable<int> Handle(CountTo request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        for (var i = 1; i <= request.Max; i++)
        {
            await Task.Yield();
            yield return i;
        }
    }
}

internal sealed class DoublingStreamBehavior : IStreamPipelineBehavior<CountTo, int>
{
    public async IAsyncEnumerable<int> Handle(CountTo request, StreamHandlerDelegate<int> next, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var item in next().WithCancellation(cancellationToken))
        {
            yield return item * 2;
        }
    }
}

/// <summary>Implements IRequest&lt;T&gt; twice, so Send(object) cannot tell which response type is meant.</summary>
public sealed class AmbiguousRequest : IRequest<int>, IRequest<string>;

public sealed record NotARequest;
