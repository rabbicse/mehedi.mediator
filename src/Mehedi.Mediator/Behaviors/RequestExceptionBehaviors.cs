using Mehedi.Mediator.Internal;

namespace Mehedi.Mediator.Behaviors;

/// <summary>
/// Gives the registered <see cref="IRequestExceptionHandler{TRequest,TResponse,TException}"/>s a chance to recover from a
/// failure. Registered automatically when exception handlers are found; add it yourself only to choose its position.
/// </summary>
/// <typeparam name="TRequest">The request type.</typeparam>
/// <typeparam name="TResponse">The response type.</typeparam>
public sealed class RequestExceptionProcessorBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    private readonly IServiceProvider _services;

    /// <summary>Creates the behavior. Exception handlers are resolved from <paramref name="services"/> only when a request fails.</summary>
    public RequestExceptionProcessorBehavior(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
    }

    /// <inheritdoc/>
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(next);
        try
        {
            return await next().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            var state = new RequestExceptionHandlerState<TResponse>();
            HashSet<Type>? invoked = null;

            // Most specific exception type first, then its base types up to Exception.
            for (var type = exception.GetType(); type != typeof(object); type = type.BaseType!)
            {
                var invoker = ExceptionHandlerInvoker<TRequest, TResponse>.For(type);
                foreach (var handler in invoker.Resolve(_services))
                {
                    // A class handling several exception types in the hierarchy runs once, for the most specific one.
                    if (!(invoked ??= []).Add(ExceptionInvokers.Identity(handler)))
                    {
                        continue;
                    }

                    await invoker.Invoke(handler, request, exception, state, cancellationToken).ConfigureAwait(false);
                    if (state.Handled)
                    {
                        return state.Response;
                    }
                }
            }

            throw;
        }
    }
}

/// <summary>
/// Runs the registered <see cref="IRequestExceptionAction{TRequest,TException}"/>s for a failure, then rethrows it.
/// Registered automatically when exception actions are found; add it yourself only to choose its position.
/// </summary>
/// <typeparam name="TRequest">The request type.</typeparam>
/// <typeparam name="TResponse">The response type.</typeparam>
public sealed class RequestExceptionActionProcessorBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    private readonly IServiceProvider _services;

    /// <summary>Creates the behavior. Exception actions are resolved from <paramref name="services"/> only when a request fails.</summary>
    public RequestExceptionActionProcessorBehavior(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
    }

    /// <inheritdoc/>
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(next);
        try
        {
            return await next().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            HashSet<Type>? invoked = null;
            for (var type = exception.GetType(); type != typeof(object); type = type.BaseType!)
            {
                var invoker = ExceptionActionInvoker<TRequest>.For(type);
                foreach (var action in invoker.Resolve(_services))
                {
                    if ((invoked ??= []).Add(ExceptionInvokers.Identity(action)))
                    {
                        await invoker.Invoke(action, request, exception, cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            throw;
        }
    }
}
