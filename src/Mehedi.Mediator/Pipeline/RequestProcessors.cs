namespace Mehedi.Mediator;

/// <summary>
/// Runs before the handler of <typeparamref name="TRequest"/>, for example to enrich or check the request. Every
/// registered pre-processor runs, in registration order. Throw to stop the request.
/// </summary>
/// <remarks>
/// Add with <see cref="MediatorOptions.AddRequestPreProcessor{TProcessor}"/>, <see cref="MediatorOptions.AddOpenRequestPreProcessor"/>
/// or, with <see cref="MediatorOptions.AutoRegisterRequestProcessors"/>, by assembly scanning. Pre-processors do not run for stream requests.
/// </remarks>
/// <typeparam name="TRequest">The request type.</typeparam>
public interface IRequestPreProcessor<in TRequest>
    where TRequest : notnull
{
    /// <summary>Processes <paramref name="request"/> before its handler runs.</summary>
    Task Process(TRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// Runs after the handler of <typeparamref name="TRequest"/> has returned successfully, with its response. Every
/// registered post-processor runs, in registration order.
/// </summary>
/// <remarks>
/// Add with <see cref="MediatorOptions.AddRequestPostProcessor{TProcessor}"/>, <see cref="MediatorOptions.AddOpenRequestPostProcessor"/>
/// or, with <see cref="MediatorOptions.AutoRegisterRequestProcessors"/>, by assembly scanning. Post-processors do not run for stream requests.
/// </remarks>
/// <typeparam name="TRequest">The request type.</typeparam>
/// <typeparam name="TResponse">The response type.</typeparam>
public interface IRequestPostProcessor<in TRequest, in TResponse>
    where TRequest : notnull
{
    /// <summary>Processes <paramref name="request"/> and the <paramref name="response"/> its handler produced.</summary>
    Task Process(TRequest request, TResponse response, CancellationToken cancellationToken);
}
