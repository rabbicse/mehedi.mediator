using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace Mehedi.Mediator.IntegrationTests;

// Everything in this assembly is found by AddMediator(typeof(Handlers).Assembly), so each request has exactly one handler.

/// <summary>Scoped per-request state, used to prove behaviors and handlers share one instance per scope.</summary>
public sealed class RequestContext
{
    public Guid ScopeId { get; } = Guid.NewGuid();

    public ConcurrentQueue<string> Steps { get; } = new();
}

/// <summary>Singleton sink for notifications, so tests can see which handlers ran.</summary>
public sealed class NotificationSink
{
    public ConcurrentQueue<string> Received { get; } = new();
}

/// <summary>Marker for state-changing requests; only these get the transaction behavior.</summary>
public interface ICommand;

public sealed record CreateAccount(string Owner, decimal OpeningBalance) : IRequest<Guid>, ICommand;

public sealed record GetScopeId : IRequest<Guid>;

public sealed record CloseAccount(Guid Id) : IRequest, ICommand;

public sealed record AccountOpened(Guid Id, string Owner);

public sealed record ListNumbers(int Count) : IStreamRequest<int>;

public sealed record Explode : IRequest<int>;

public sealed record Unhandled : IRequest<int>;

internal sealed class CreateAccountHandler(RequestContext context, IPublisher publisher) : IRequestHandler<CreateAccount, Guid>
{
    public async Task<Guid> Handle(CreateAccount request, CancellationToken cancellationToken)
    {
        context.Steps.Enqueue("handler");
        var id = Guid.NewGuid();
        await publisher.Publish(new AccountOpened(id, request.Owner), cancellationToken);
        return id;
    }
}

internal sealed class GetScopeIdHandler(RequestContext context) : IRequestHandler<GetScopeId, Guid>
{
    public Task<Guid> Handle(GetScopeId request, CancellationToken cancellationToken) => Task.FromResult(context.ScopeId);
}

internal sealed class CloseAccountHandler(RequestContext context) : IRequestHandler<CloseAccount>
{
    public Task Handle(CloseAccount request, CancellationToken cancellationToken)
    {
        context.Steps.Enqueue($"closed:{request.Id}");
        return Task.CompletedTask;
    }
}

internal sealed class ExplodeHandler : IRequestHandler<Explode, int>
{
    public Task<int> Handle(Explode request, CancellationToken cancellationToken) => throw new InvalidDataException("kaboom");
}

internal sealed class SendWelcomeEmail(NotificationSink sink) : INotificationHandler<AccountOpened>
{
    public async Task Handle(AccountOpened notification, CancellationToken cancellationToken)
    {
        await Task.Delay(10, cancellationToken);
        sink.Received.Enqueue($"email:{notification.Owner}");
    }
}

internal sealed class WriteAuditTrail(NotificationSink sink) : INotificationHandler<AccountOpened>
{
    public Task Handle(AccountOpened notification, CancellationToken cancellationToken)
    {
        sink.Received.Enqueue($"audit:{notification.Owner}");
        return Task.CompletedTask;
    }
}

internal sealed class ListNumbersHandler : IStreamRequestHandler<ListNumbers, int>
{
    public async IAsyncEnumerable<int> Handle(ListNumbers request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        for (var i = 0; i < request.Count; i++)
        {
            await Task.Yield();
            yield return i;
        }
    }
}

/// <summary>Open behavior constrained to commands: the container must skip it for queries.</summary>
public sealed class TransactionBehavior<TRequest, TResponse>(RequestContext context) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>, ICommand
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        context.Steps.Enqueue("begin");
        var response = await next();
        context.Steps.Enqueue("commit");
        return response;
    }
}

/// <summary>Open behavior that applies to every request.</summary>
public sealed class TracingBehavior<TRequest, TResponse>(RequestContext context) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        context.Steps.Enqueue($"trace:{typeof(TRequest).Name}");
        return await next();
    }
}
