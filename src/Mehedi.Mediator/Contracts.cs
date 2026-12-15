namespace Mehedi.Mediator;

/// <summary>
/// Non-generic marker shared by every request, so a request can be sent when its type is only known at run time
/// (see <see cref="ISender.Send(object, CancellationToken)"/>). Implement <see cref="IRequest{TResponse}"/> or
/// <see cref="IRequest"/> instead of this interface.
/// </summary>
public interface IBaseRequest
{
}

/// <summary>A request (command or query) that produces a <typeparamref name="TResponse"/> when sent through <see cref="ISender"/>.</summary>
/// <typeparam name="TResponse">The type of the response.</typeparam>
public interface IRequest<out TResponse> : IBaseRequest
{
}

/// <summary>A request with no meaningful response; it is handled as <c>IRequest&lt;Unit&gt;</c>.</summary>
public interface IRequest : IRequest<Unit>
{
}

/// <summary>A request whose handler produces a stream of <typeparamref name="TResponse"/> items (see <see cref="ISender.CreateStream{TResponse}"/>).</summary>
/// <typeparam name="TResponse">The type of each streamed item.</typeparam>
public interface IStreamRequest<out TResponse>
{
}

/// <summary>Handles a request of type <typeparamref name="TRequest"/> and produces a <typeparamref name="TResponse"/>.</summary>
/// <typeparam name="TRequest">The request type.</typeparam>
/// <typeparam name="TResponse">The response type.</typeparam>
public interface IRequestHandler<in TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    /// <summary>Handles <paramref name="request"/> and produces its response.</summary>
    Task<TResponse> Handle(TRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// Handler for a request with no response. Implement a plain <see cref="Task"/>-returning <c>Handle</c>; the default
/// interface method bridges it to <c>IRequestHandler&lt;TRequest, Unit&gt;</c>, so void and typed requests share one pipeline.
/// </summary>
/// <typeparam name="TRequest">The request type.</typeparam>
public interface IRequestHandler<in TRequest> : IRequestHandler<TRequest, Unit>
    where TRequest : IRequest<Unit>
{
    /// <summary>Handles <paramref name="request"/>.</summary>
    new Task Handle(TRequest request, CancellationToken cancellationToken);

    async Task<Unit> IRequestHandler<TRequest, Unit>.Handle(TRequest request, CancellationToken cancellationToken)
    {
        await Handle(request, cancellationToken).ConfigureAwait(false);
        return Unit.Value;
    }
}

/// <summary>Handles a streaming request of type <typeparamref name="TRequest"/>.</summary>
/// <typeparam name="TRequest">The stream request type.</typeparam>
/// <typeparam name="TResponse">The type of each streamed item.</typeparam>
public interface IStreamRequestHandler<in TRequest, out TResponse>
    where TRequest : IStreamRequest<TResponse>
{
    /// <summary>Produces the items for <paramref name="request"/>.</summary>
    IAsyncEnumerable<TResponse> Handle(TRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// Handles a published notification of type <typeparamref name="TNotification"/>. Notifications need no marker
/// interface: any type can be published, so the library never imposes a base type on your domain or integration events.
/// </summary>
/// <typeparam name="TNotification">The notification type.</typeparam>
public interface INotificationHandler<in TNotification>
{
    /// <summary>Handles <paramref name="notification"/>.</summary>
    Task Handle(TNotification notification, CancellationToken cancellationToken);
}

/// <summary>Continues the request pipeline: the next behavior, or the handler when no behavior is left.</summary>
/// <typeparam name="TResponse">The response type.</typeparam>
public delegate Task<TResponse> RequestHandlerDelegate<TResponse>();

/// <summary>Continues the stream pipeline: the next stream behavior, or the stream handler when no behavior is left.</summary>
/// <typeparam name="TResponse">The type of each streamed item.</typeparam>
public delegate IAsyncEnumerable<TResponse> StreamHandlerDelegate<out TResponse>();

/// <summary>
/// Middleware around a request handler, for cross-cutting concerns such as logging, validation or transactions.
/// Behaviors run in registration order: the first one registered is the outermost.
/// </summary>
/// <typeparam name="TRequest">The request type.</typeparam>
/// <typeparam name="TResponse">The response type.</typeparam>
public interface IPipelineBehavior<in TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    /// <summary>Runs code before and after <paramref name="next"/>, or returns without calling it to short-circuit the pipeline.</summary>
    Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken);
}

/// <summary>Middleware around a stream request handler. The first behavior registered is the outermost.</summary>
/// <typeparam name="TRequest">The stream request type.</typeparam>
/// <typeparam name="TResponse">The type of each streamed item.</typeparam>
public interface IStreamPipelineBehavior<in TRequest, TResponse>
    where TRequest : IStreamRequest<TResponse>
{
    /// <summary>Wraps, filters or replaces the stream produced by <paramref name="next"/>.</summary>
    IAsyncEnumerable<TResponse> Handle(TRequest request, StreamHandlerDelegate<TResponse> next, CancellationToken cancellationToken);
}

/// <summary>Sends requests to their single handler.</summary>
public interface ISender
{
    /// <summary>Sends <paramref name="request"/> through the registered pipeline behaviors to its handler.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">No handler is registered for the request type.</exception>
    Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends a request whose type is only known at run time, such as one deserialized from a job queue.
    /// The response is boxed; for an <see cref="IRequest"/> it is <see cref="Unit.Value"/>.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="request"/> does not implement exactly one <see cref="IRequest{TResponse}"/>.</exception>
    /// <exception cref="InvalidOperationException">No handler is registered for the request type.</exception>
    Task<object?> Send(object request, CancellationToken cancellationToken = default);

    /// <summary>Creates the stream for <paramref name="request"/>, passing it through the registered stream behaviors.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">No handler is registered for the request type.</exception>
    IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates the stream for a stream request whose type is only known at run time. Each item is boxed.
    /// </summary>
    /// <remarks>
    /// <see cref="Mediator"/> implements this. The default implementation, for other <see cref="ISender"/>s such as
    /// test fakes written before this method existed, throws <see cref="NotSupportedException"/>.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="request"/> does not implement exactly one <see cref="IStreamRequest{TResponse}"/>.</exception>
    /// <exception cref="InvalidOperationException">No handler is registered for the request type.</exception>
    IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default)
        => throw new NotSupportedException($"{GetType().Name} does not support CreateStream(object).");
}

/// <summary>Publishes notifications to every handler registered for them.</summary>
public interface IPublisher
{
    /// <summary>
    /// Publishes <paramref name="notification"/> to every <see cref="INotificationHandler{TNotification}"/> registered
    /// for its run-time type, using the configured <see cref="INotificationPublisher"/>. With no handlers it does nothing.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="notification"/> is <see langword="null"/>.</exception>
    Task Publish<TNotification>(TNotification notification, CancellationToken cancellationToken = default)
        where TNotification : notnull;
}

/// <summary>Sends requests and publishes notifications. Depend on <see cref="ISender"/> or <see cref="IPublisher"/> when you only need one.</summary>
public interface IMediator : ISender, IPublisher
{
}
