using System.Collections.Concurrent;

namespace Mehedi.Mediator.IntegrationTests;

// Found by scanning this assembly, like everything in Handlers.cs.

public sealed class InsufficientFundsException(decimal shortBy) : InvalidOperationException($"Short by {shortBy}.")
{
    public decimal ShortBy { get; } = shortBy;
}

/// <summary>Withdraws money; fails with <see cref="InsufficientFundsException"/> past the balance.</summary>
public sealed record Withdraw(decimal Balance, decimal Amount) : IRequest<WithdrawResult>, ICommand;

public sealed record WithdrawResult(bool Approved, decimal Balance);

internal sealed class WithdrawHandler(RequestContext context) : IRequestHandler<Withdraw, WithdrawResult>
{
    public Task<WithdrawResult> Handle(Withdraw request, CancellationToken cancellationToken)
    {
        context.Steps.Enqueue("handler");
        return request.Amount > request.Balance
            ? throw new InsufficientFundsException(request.Amount - request.Balance)
            : Task.FromResult(new WithdrawResult(true, request.Balance - request.Amount));
    }
}

/// <summary>Turns insufficient funds into a declined result instead of an exception.</summary>
internal sealed class DeclineOnInsufficientFunds(RequestContext context) : IRequestExceptionHandler<Withdraw, WithdrawResult, InsufficientFundsException>
{
    public Task Handle(Withdraw request, InsufficientFundsException exception, RequestExceptionHandlerState<WithdrawResult> state, CancellationToken cancellationToken)
    {
        context.Steps.Enqueue($"declined:{exception.ShortBy}");
        state.SetHandled(new WithdrawResult(false, request.Balance));
        return Task.CompletedTask;
    }
}

/// <summary>Open generic exception action for every request: counts failures that reached the caller.</summary>
public sealed class CountFailures<TRequest, TException>(NotificationSink sink) : IRequestExceptionAction<TRequest, TException>
    where TRequest : notnull
    where TException : Exception
{
    public Task Execute(TRequest request, TException exception, CancellationToken cancellationToken)
    {
        sink.Received.Enqueue($"failure:{typeof(TRequest).Name}:{exception.GetType().Name}:{typeof(TException).Name}");
        return Task.CompletedTask;
    }
}

/// <summary>Domain events implement this; one open generic handler then sees all of them.</summary>
public interface IDomainEvent;

public sealed record FundsDeposited(Guid AccountId, decimal Amount) : IDomainEvent;

public sealed record CacheInvalidated(string Key);

/// <summary>Polymorphic dispatch: the container closes this for each published type that satisfies the constraint.</summary>
public sealed class DomainEventOutbox<TEvent>(NotificationSink sink) : INotificationHandler<TEvent>
    where TEvent : IDomainEvent
{
    public Task Handle(TEvent notification, CancellationToken cancellationToken)
    {
        sink.Received.Enqueue($"outbox:{typeof(TEvent).Name}");
        return Task.CompletedTask;
    }
}

internal sealed class UpdateBalance(NotificationSink sink) : INotificationHandler<FundsDeposited>
{
    public Task Handle(FundsDeposited notification, CancellationToken cancellationToken)
    {
        sink.Received.Enqueue($"balance:{notification.Amount}");
        return Task.CompletedTask;
    }
}

internal sealed class DropCacheEntry(NotificationSink sink) : INotificationHandler<CacheInvalidated>
{
    public Task Handle(CacheInvalidated notification, CancellationToken cancellationToken)
    {
        sink.Received.Enqueue($"cache:{notification.Key}");
        return Task.CompletedTask;
    }
}

/// <summary>Processors, added explicitly in the tests (scanning doesn't add them by default).</summary>
public sealed class StampRequest<TRequest>(RequestContext context) : IRequestPreProcessor<TRequest>
    where TRequest : notnull
{
    public Task Process(TRequest request, CancellationToken cancellationToken)
    {
        context.Steps.Enqueue($"pre:{typeof(TRequest).Name}");
        return Task.CompletedTask;
    }
}

public sealed class RecordResponse<TRequest, TResponse>(RequestContext context) : IRequestPostProcessor<TRequest, TResponse>
    where TRequest : notnull
{
    public Task Process(TRequest request, TResponse response, CancellationToken cancellationToken)
    {
        context.Steps.Enqueue($"post:{typeof(TRequest).Name}");
        return Task.CompletedTask;
    }
}

/// <summary>A notification publisher with a dependency, registered through NotificationPublisherType.</summary>
public sealed class CountingPublisher(PublishCounter counter) : INotificationPublisher
{
    private readonly SequentialNotificationPublisher _inner = new();

    public Task Publish(IReadOnlyList<NotificationHandlerExecutor> handlerExecutors, object notification, CancellationToken cancellationToken)
    {
        counter.Add(notification.GetType().Name);
        return _inner.Publish(handlerExecutors, notification, cancellationToken);
    }
}

public sealed class PublishCounter
{
    public ConcurrentQueue<string> Published { get; } = new();

    public void Add(string name) => Published.Enqueue(name);
}
