using Mehedi.Mediator.Internal;

namespace Mehedi.Mediator.Behaviors;

/// <summary>
/// Runs every <see cref="IRequestPreProcessor{TRequest}"/> for the request, in order, before the rest of the pipeline.
/// <see cref="ServiceCollectionExtensions.AddMediator(Microsoft.Extensions.DependencyInjection.IServiceCollection, Action{MediatorOptions})"/>
/// registers it when pre-processors are configured; add it yourself with <c>AddOpenBehavior</c> only to choose its position.
/// </summary>
/// <typeparam name="TRequest">The request type.</typeparam>
/// <typeparam name="TResponse">The response type.</typeparam>
public sealed class RequestPreProcessorBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    private readonly IRequestPreProcessor<TRequest>[] _processors;

    /// <summary>Creates the behavior.</summary>
    public RequestPreProcessorBehavior(IEnumerable<IRequestPreProcessor<TRequest>> processors)
        => _processors = Resolve.ToArray(processors);

    /// <inheritdoc/>
    public Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(next);
        return _processors.Length == 0 ? next() : RunAsync(request, next, cancellationToken);
    }

    private async Task<TResponse> RunAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        foreach (var processor in _processors)
        {
            await processor.Process(request, cancellationToken).ConfigureAwait(false);
        }

        return await next().ConfigureAwait(false);
    }
}

/// <summary>
/// Runs every <see cref="IRequestPostProcessor{TRequest,TResponse}"/> for the request, in order, after the rest of the
/// pipeline has produced a response. Registered automatically when post-processors are configured.
/// </summary>
/// <typeparam name="TRequest">The request type.</typeparam>
/// <typeparam name="TResponse">The response type.</typeparam>
public sealed class RequestPostProcessorBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    private readonly IRequestPostProcessor<TRequest, TResponse>[] _processors;

    /// <summary>Creates the behavior.</summary>
    public RequestPostProcessorBehavior(IEnumerable<IRequestPostProcessor<TRequest, TResponse>> processors)
        => _processors = Resolve.ToArray(processors);

    /// <inheritdoc/>
    public Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(next);
        return _processors.Length == 0 ? next() : RunAsync(request, next, cancellationToken);
    }

    private async Task<TResponse> RunAsync(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        var response = await next().ConfigureAwait(false);
        foreach (var processor in _processors)
        {
            await processor.Process(request, response, cancellationToken).ConfigureAwait(false);
        }

        return response;
    }
}
