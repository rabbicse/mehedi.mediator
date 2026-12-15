using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;

namespace Mehedi.Mediator.Internal;

// One wrapper instance exists per request/notification type (cached by Mediator). It is created once with
// MakeGenericType; after that every dispatch is a plain virtual call on strongly typed interfaces: no
// MethodInfo.Invoke, no object[] argument arrays, no boxing and no TargetInvocationException unwrapping.

internal abstract class RequestHandlerBase
{
    public abstract Task<object?> Handle(object request, IServiceProvider services, CancellationToken cancellationToken);
}

internal abstract class RequestHandlerWrapper<TResponse> : RequestHandlerBase
{
    public abstract Task<TResponse> Handle(IRequest<TResponse> request, IServiceProvider services, CancellationToken cancellationToken);
}

internal sealed class RequestHandlerWrapperImpl<TRequest, TResponse> : RequestHandlerWrapper<TResponse>
    where TRequest : IRequest<TResponse>
{
    public override async Task<object?> Handle(object request, IServiceProvider services, CancellationToken cancellationToken)
        => await Handle((IRequest<TResponse>)request, services, cancellationToken).ConfigureAwait(false);

    public override Task<TResponse> Handle(IRequest<TResponse> request, IServiceProvider services, CancellationToken cancellationToken)
    {
        var typedRequest = (TRequest)request;
        var handler = services.GetService<IRequestHandler<TRequest, TResponse>>()
            ?? throw MissingHandler.For(typeof(TRequest), typeof(IRequestHandler<TRequest, TResponse>));

        var behaviors = Resolve.All<IPipelineBehavior<TRequest, TResponse>>(services);
        if (behaviors.Length == 0)
        {
            return handler.Handle(typedRequest, cancellationToken);
        }

        RequestHandlerDelegate<TResponse> next = () => handler.Handle(typedRequest, cancellationToken);
        for (var i = behaviors.Length - 1; i >= 0; i--)
        {
            var behavior = behaviors[i];
            var inner = next;
            next = () => behavior.Handle(typedRequest, inner, cancellationToken);
        }

        return next();
    }
}

internal abstract class StreamRequestHandlerBase
{
    public abstract IAsyncEnumerable<object?> Handle(object request, IServiceProvider services, CancellationToken cancellationToken);
}

internal abstract class StreamRequestHandlerWrapper<TResponse> : StreamRequestHandlerBase
{
    public abstract IAsyncEnumerable<TResponse> Handle(IStreamRequest<TResponse> request, IServiceProvider services, CancellationToken cancellationToken);
}

internal sealed class StreamRequestHandlerWrapperImpl<TRequest, TResponse> : StreamRequestHandlerWrapper<TResponse>
    where TRequest : IStreamRequest<TResponse>
{
    public override async IAsyncEnumerable<object?> Handle(object request, IServiceProvider services, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var item in Handle((IStreamRequest<TResponse>)request, services, cancellationToken).ConfigureAwait(false))
        {
            yield return item;
        }
    }

    public override IAsyncEnumerable<TResponse> Handle(IStreamRequest<TResponse> request, IServiceProvider services, CancellationToken cancellationToken)
    {
        var typedRequest = (TRequest)request;
        var handler = services.GetService<IStreamRequestHandler<TRequest, TResponse>>()
            ?? throw MissingHandler.For(typeof(TRequest), typeof(IStreamRequestHandler<TRequest, TResponse>));

        var behaviors = Resolve.All<IStreamPipelineBehavior<TRequest, TResponse>>(services);
        StreamHandlerDelegate<TResponse> next = () => handler.Handle(typedRequest, cancellationToken);
        for (var i = behaviors.Length - 1; i >= 0; i--)
        {
            var behavior = behaviors[i];
            var inner = next;
            next = () => behavior.Handle(typedRequest, inner, cancellationToken);
        }

        return WithCancellation(next(), cancellationToken);
    }

    // Applies the caller's token even when a handler ignores it, and also honours a token passed later
    // through WithCancellation() on the returned stream.
    private static async IAsyncEnumerable<TResponse> WithCancellation(
        IAsyncEnumerable<TResponse> source,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var item in source.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return item;
        }
    }
}

internal abstract class NotificationHandlerWrapper
{
    public abstract Task Handle(object notification, IServiceProvider services, INotificationPublisher publisher, CancellationToken cancellationToken);
}

internal sealed class NotificationHandlerWrapperImpl<TNotification> : NotificationHandlerWrapper
{
    public override Task Handle(object notification, IServiceProvider services, INotificationPublisher publisher, CancellationToken cancellationToken)
    {
        var handlers = Resolve.All<INotificationHandler<TNotification>>(services);
        if (handlers.Length == 0)
        {
            return Task.CompletedTask;
        }

        // The default strategy calls the handlers directly: no executor array, no per-handler closure.
        if (publisher is SequentialNotificationPublisher)
        {
            return PublishSequentially(handlers, (TNotification)notification, cancellationToken);
        }

        var executors = new NotificationHandlerExecutor[handlers.Length];
        for (var i = 0; i < handlers.Length; i++)
        {
            var handler = handlers[i];
            executors[i] = new NotificationHandlerExecutor(
                handler,
                (n, ct) => handler.Handle((TNotification)n, ct));
        }

        return publisher.Publish(executors, notification, cancellationToken);
    }

    // Same semantics as SequentialNotificationPublisher.Publish.
    private static async Task PublishSequentially(INotificationHandler<TNotification>[] handlers, TNotification notification, CancellationToken cancellationToken)
    {
        List<Exception>? failures = null;
        foreach (var handler in handlers)
        {
            try
            {
                await handler.Handle(notification, cancellationToken).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // Every failure is collected and rethrown after the remaining handlers have run.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                (failures ??= []).Add(ex);
            }
        }

        NotificationFailures.ThrowIfAny(failures, notification!);
    }
}

internal static class Resolve
{
    // Microsoft.Extensions.DependencyInjection already returns T[] for IEnumerable<T>; other containers may not.
    public static T[] All<T>(IServiceProvider services)
        => services.GetService(typeof(IEnumerable<T>)) switch
        {
            T[] array => array,
            IEnumerable<T> sequence => sequence.ToArray(),
            _ => [],
        };

    // For constructor-injected IEnumerable<T>, which Microsoft DI also passes as a T[].
    public static T[] ToArray<T>(IEnumerable<T> services)
        => services switch
        {
            null => throw new ArgumentNullException(nameof(services)),
            T[] array => array,
            _ => services.ToArray(),
        };
}

internal static class MissingHandler
{
    public static InvalidOperationException For(Type requestType, Type handlerType)
        => new($"No handler is registered for request '{requestType.FullName}'. Register an implementation of "
            + $"'{Format(handlerType)}', for example by passing its assembly to AddMediator.");

    private static string Format(Type type)
        => type.IsGenericType
            ? $"{type.Name[..type.Name.IndexOf('`', StringComparison.Ordinal)]}<{string.Join(", ", type.GetGenericArguments().Select(Format))}>"
            : type.Name;
}
