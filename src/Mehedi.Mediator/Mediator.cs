using System.Collections.Concurrent;
using Mehedi.Mediator.Internal;

namespace Mehedi.Mediator;

/// <summary>
/// Default <see cref="IMediator"/>. Handlers and behaviors are resolved from the <see cref="IServiceProvider"/> it was
/// created with, so resolve the mediator from the same scope as the handlers' scoped dependencies.
/// </summary>
/// <remarks>
/// The first dispatch of each request or notification type builds a small strongly typed wrapper with reflection and
/// caches it for the lifetime of the process. Every later dispatch of that type uses no reflection.
/// </remarks>
public sealed class Mediator : IMediator
{
    private static readonly ConcurrentDictionary<Type, RequestHandlerBase> RequestHandlers = new();
    private static readonly ConcurrentDictionary<Type, StreamRequestHandlerBase> StreamHandlers = new();
    private static readonly ConcurrentDictionary<Type, NotificationHandlerWrapper> NotificationHandlers = new();

    private readonly IServiceProvider _services;
    private readonly INotificationPublisher _publisher;

    /// <summary>Creates a mediator that publishes notifications with <see cref="SequentialNotificationPublisher"/>.</summary>
    public Mediator(IServiceProvider services)
        : this(services, new SequentialNotificationPublisher())
    {
    }

    /// <summary>Creates a mediator that publishes notifications with <paramref name="publisher"/>.</summary>
    public Mediator(IServiceProvider services, INotificationPublisher publisher)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(publisher);
        _services = services;
        _publisher = publisher;
    }

    /// <inheritdoc/>
    public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var wrapper = RequestHandlers.GetOrAdd(request.GetType(), CreateRequestWrapper);
        return wrapper is RequestHandlerWrapper<TResponse> typed
            ? typed.Handle(request, _services, cancellationToken)
            // Reached only through covariance, e.g. an IRequest<string> sent as IRequest<object>.
            : SendCovariant<TResponse>(wrapper, request, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<object?> Send(object request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return RequestHandlers.GetOrAdd(request.GetType(), CreateRequestWrapper).Handle(request, _services, cancellationToken);
    }

    /// <inheritdoc/>
    public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var wrapper = StreamHandlers.GetOrAdd(request.GetType(), CreateStreamWrapper);
        return wrapper is StreamRequestHandlerWrapper<TResponse> typed
            ? typed.Handle(request, _services, cancellationToken)
            : CastStream<TResponse>(wrapper.Handle(request, _services, cancellationToken), cancellationToken);
    }

    /// <inheritdoc/>
    public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return StreamHandlers.GetOrAdd(request.GetType(), CreateStreamWrapper).Handle(request, _services, cancellationToken);
    }

    /// <inheritdoc/>
    public Task Publish<TNotification>(TNotification notification, CancellationToken cancellationToken = default)
        where TNotification : notnull
    {
        ArgumentNullException.ThrowIfNull(notification);

        var wrapper = NotificationHandlers.GetOrAdd(
            notification.GetType(),
            static type => (NotificationHandlerWrapper)Activator.CreateInstance(
                typeof(NotificationHandlerWrapperImpl<>).MakeGenericType(type))!);

        return wrapper.Handle(notification, _services, _publisher, cancellationToken);
    }

    private async Task<TResponse> SendCovariant<TResponse>(RequestHandlerBase wrapper, object request, CancellationToken cancellationToken)
        => (TResponse)(await wrapper.Handle(request, _services, cancellationToken).ConfigureAwait(false))!;

    private static async IAsyncEnumerable<TResponse> CastStream<TResponse>(
        IAsyncEnumerable<object?> source,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var item in source.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            yield return (TResponse)item!;
        }
    }

    private static RequestHandlerBase CreateRequestWrapper(Type requestType)
    {
        var responseType = SingleResponseType(requestType, typeof(IRequest<>));
        return (RequestHandlerBase)Activator.CreateInstance(
            typeof(RequestHandlerWrapperImpl<,>).MakeGenericType(requestType, responseType))!;
    }

    private static StreamRequestHandlerBase CreateStreamWrapper(Type requestType)
    {
        var responseType = SingleResponseType(requestType, typeof(IStreamRequest<>));
        return (StreamRequestHandlerBase)Activator.CreateInstance(
            typeof(StreamRequestHandlerWrapperImpl<,>).MakeGenericType(requestType, responseType))!;
    }

    private static Type SingleResponseType(Type requestType, Type openRequestInterface)
    {
        Type? responseType = null;
        foreach (var iface in requestType.GetInterfaces())
        {
            if (!iface.IsGenericType || iface.GetGenericTypeDefinition() != openRequestInterface)
            {
                continue;
            }

            if (responseType is not null)
            {
                throw new ArgumentException(
                    $"'{requestType.FullName}' implements {openRequestInterface.Name[..^2]}<T> more than once, so its response type is ambiguous.");
            }

            responseType = iface.GetGenericArguments()[0];
        }

        return responseType ?? throw new ArgumentException(
            $"'{requestType.FullName}' does not implement {openRequestInterface.Name[..^2]}<T>.");
    }
}
