using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using M = MediatR;

namespace Mehedi.Mediator.LoadTestApi;

// The same order API twice: once on Mehedi.Mediator, once on MediatR. Handler bodies, behaviors and notification
// handlers are identical, so a k6 run measures the mediators and nothing else. Endpoints talk to IOrderDispatch,
// which has one implementation per library.

public sealed record OrderDto(int Id, string Customer, decimal Total);

public sealed record PlaceOrderBody(string Customer, decimal Total);

/// <summary>Shared in-memory store, pre-seeded so reads always hit.</summary>
public sealed class OrderStore
{
    public const int Seeded = 1_000;

    private readonly ConcurrentDictionary<int, OrderDto> _orders = new();
    private int _nextId;
    private long _events;

    public OrderStore()
    {
        for (var i = 0; i < Seeded; i++)
        {
            Add($"customer-{i}", i);
        }
    }

    public long Events => Interlocked.Read(ref _events);

    public OrderDto Add(string customer, decimal total)
    {
        var order = new OrderDto(Interlocked.Increment(ref _nextId), customer, total);
        _orders[order.Id] = order;
        return order;
    }

    public OrderDto? Find(int id) => _orders.GetValueOrDefault(id);

    public IEnumerable<OrderDto> Take(int count)
    {
        for (var id = 1; id <= count; id++)
        {
            if (_orders.TryGetValue(id, out var order))
            {
                yield return order;
            }
        }
    }

    public void RecordEvent() => Interlocked.Increment(ref _events);
}

/// <summary>What the endpoints need; one implementation per mediator library.</summary>
public interface IOrderDispatch
{
    Task<OrderDto?> Get(int id, CancellationToken cancellationToken);

    Task<OrderDto> Place(PlaceOrderBody body, CancellationToken cancellationToken);

    IAsyncEnumerable<OrderDto> List(int take, CancellationToken cancellationToken);
}

/// <summary>Validation stand-in, shared by both libraries' behaviors.</summary>
internal static class Rules
{
    public static void Check(object request)
    {
        if (request is PlaceOrder { Total: < 0 } or MPlaceOrder { Total: < 0 })
        {
            throw new ArgumentException("Total must not be negative.");
        }
    }
}

// ---- Mehedi.Mediator --------------------------------------------------------------------------------------------------

public sealed record GetOrder(int Id) : IRequest<OrderDto?>;

public sealed record PlaceOrder(string Customer, decimal Total) : IRequest<OrderDto>;

public sealed record ListOrders(int Take) : IStreamRequest<OrderDto>;

public sealed record OrderPlaced(int Id);

public sealed class GetOrderHandler(OrderStore store) : IRequestHandler<GetOrder, OrderDto?>
{
    public Task<OrderDto?> Handle(GetOrder request, CancellationToken cancellationToken) => Task.FromResult(store.Find(request.Id));
}

public sealed class PlaceOrderHandler(OrderStore store, IPublisher publisher) : IRequestHandler<PlaceOrder, OrderDto>
{
    public async Task<OrderDto> Handle(PlaceOrder request, CancellationToken cancellationToken)
    {
        var order = store.Add(request.Customer, request.Total);
        await publisher.Publish(new OrderPlaced(order.Id), cancellationToken);
        return order;
    }
}

public sealed class ListOrdersHandler(OrderStore store) : IStreamRequestHandler<ListOrders, OrderDto>
{
    public async IAsyncEnumerable<OrderDto> Handle(ListOrders request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (var order in store.Take(request.Take))
        {
            yield return order;
        }

        await Task.CompletedTask;
    }
}

public sealed class AuditOrder(OrderStore store) : INotificationHandler<OrderPlaced>
{
    public Task Handle(OrderPlaced notification, CancellationToken cancellationToken)
    {
        store.RecordEvent();
        return Task.CompletedTask;
    }
}

public sealed class NotifyWarehouse(OrderStore store) : INotificationHandler<OrderPlaced>
{
    public Task Handle(OrderPlaced notification, CancellationToken cancellationToken)
    {
        store.RecordEvent();
        return Task.CompletedTask;
    }
}

public sealed class ValidationBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    public Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        Rules.Check(request);
        return next();
    }
}

public sealed class TimingBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var response = await next();
        _ = System.Diagnostics.Stopwatch.GetElapsedTime(started);
        return response;
    }
}

public sealed class OursDispatch(ISender sender) : IOrderDispatch
{
    public Task<OrderDto?> Get(int id, CancellationToken cancellationToken) => sender.Send(new GetOrder(id), cancellationToken);

    public Task<OrderDto> Place(PlaceOrderBody body, CancellationToken cancellationToken)
        => sender.Send(new PlaceOrder(body.Customer, body.Total), cancellationToken);

    public IAsyncEnumerable<OrderDto> List(int take, CancellationToken cancellationToken) => sender.CreateStream(new ListOrders(take), cancellationToken);
}

// ---- MediatR ----------------------------------------------------------------------------------------------------------

public sealed record MGetOrder(int Id) : M.IRequest<OrderDto?>;

public sealed record MPlaceOrder(string Customer, decimal Total) : M.IRequest<OrderDto>;

public sealed record MListOrders(int Take) : M.IStreamRequest<OrderDto>;

public sealed record MOrderPlaced(int Id) : M.INotification;

public sealed class MGetOrderHandler(OrderStore store) : M.IRequestHandler<MGetOrder, OrderDto?>
{
    public Task<OrderDto?> Handle(MGetOrder request, CancellationToken cancellationToken) => Task.FromResult(store.Find(request.Id));
}

public sealed class MPlaceOrderHandler(OrderStore store, M.IPublisher publisher) : M.IRequestHandler<MPlaceOrder, OrderDto>
{
    public async Task<OrderDto> Handle(MPlaceOrder request, CancellationToken cancellationToken)
    {
        var order = store.Add(request.Customer, request.Total);
        await publisher.Publish(new MOrderPlaced(order.Id), cancellationToken);
        return order;
    }
}

public sealed class MListOrdersHandler(OrderStore store) : M.IStreamRequestHandler<MListOrders, OrderDto>
{
    public async IAsyncEnumerable<OrderDto> Handle(MListOrders request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (var order in store.Take(request.Take))
        {
            yield return order;
        }

        await Task.CompletedTask;
    }
}

public sealed class MAuditOrder(OrderStore store) : M.INotificationHandler<MOrderPlaced>
{
    public Task Handle(MOrderPlaced notification, CancellationToken cancellationToken)
    {
        store.RecordEvent();
        return Task.CompletedTask;
    }
}

public sealed class MNotifyWarehouse(OrderStore store) : M.INotificationHandler<MOrderPlaced>
{
    public Task Handle(MOrderPlaced notification, CancellationToken cancellationToken)
    {
        store.RecordEvent();
        return Task.CompletedTask;
    }
}

public sealed class MValidationBehavior<TRequest, TResponse> : M.IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    public Task<TResponse> Handle(TRequest request, M.RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        Rules.Check(request);
        return next(cancellationToken);
    }
}

public sealed class MTimingBehavior<TRequest, TResponse> : M.IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    public async Task<TResponse> Handle(TRequest request, M.RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var response = await next(cancellationToken);
        _ = System.Diagnostics.Stopwatch.GetElapsedTime(started);
        return response;
    }
}

public sealed class MediatRDispatch(M.ISender sender) : IOrderDispatch
{
    public Task<OrderDto?> Get(int id, CancellationToken cancellationToken) => sender.Send(new MGetOrder(id), cancellationToken);

    public Task<OrderDto> Place(PlaceOrderBody body, CancellationToken cancellationToken)
        => sender.Send(new MPlaceOrder(body.Customer, body.Total), cancellationToken);

    public IAsyncEnumerable<OrderDto> List(int take, CancellationToken cancellationToken) => sender.CreateStream(new MListOrders(take), cancellationToken);
}
