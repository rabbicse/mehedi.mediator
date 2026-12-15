using System.Diagnostics.CodeAnalysis;

namespace Mehedi.Mediator;

/// <summary>
/// Handles a <typeparamref name="TException"/> thrown while processing <typeparamref name="TRequest"/>, and can recover
/// from it by calling <see cref="RequestExceptionHandlerState{TResponse}.SetHandled"/> with the response to return instead.
/// </summary>
/// <remarks>
/// Exception handlers are found by assembly scanning. For a failure, the handlers for the exception's own type run first,
/// then those for each of its base types up to <see cref="Exception"/>. The first one that marks the exception handled wins
/// and no further handler runs. When none does, the original exception is rethrown unchanged. Each handler class (a generic
/// class counts as one) runs at most once per failure, for the most specific exception type it handles.
/// </remarks>
/// <typeparam name="TRequest">The request type.</typeparam>
/// <typeparam name="TResponse">The response type.</typeparam>
/// <typeparam name="TException">The exception type, or a base type of it.</typeparam>
public interface IRequestExceptionHandler<in TRequest, TResponse, in TException>
    where TRequest : notnull
    where TException : Exception
{
    /// <summary>Inspects <paramref name="exception"/> and optionally marks it handled through <paramref name="state"/>.</summary>
    Task Handle(TRequest request, TException exception, RequestExceptionHandlerState<TResponse> state, CancellationToken cancellationToken);
}

/// <summary>Lets an <see cref="IRequestExceptionHandler{TRequest,TResponse,TException}"/> replace a failure with a response.</summary>
/// <typeparam name="TResponse">The response type.</typeparam>
public sealed class RequestExceptionHandlerState<TResponse>
{
    /// <summary>Whether a handler has recovered from the exception.</summary>
    [MemberNotNullWhen(true, nameof(Response))]
    public bool Handled { get; private set; }

    /// <summary>The response returned to the caller instead of the exception, once <see cref="Handled"/> is <see langword="true"/>.</summary>
    public TResponse? Response { get; private set; }

    /// <summary>Marks the exception handled: the request completes with <paramref name="response"/> instead of throwing.</summary>
    public void SetHandled(TResponse response)
    {
        Handled = true;
        Response = response;
    }
}

/// <summary>
/// Runs a side effect, such as logging or alerting, when a <typeparamref name="TException"/> is thrown while processing
/// <typeparamref name="TRequest"/>. The exception is always rethrown afterwards. Found by assembly scanning.
/// </summary>
/// <remarks>
/// Actions for the exception's own type run first, then those for each base type up to <see cref="Exception"/>. Each
/// action class runs at most once per failure. See <see cref="MediatorOptions.ExceptionActionStrategy"/> for whether
/// actions also run for exceptions an exception handler recovered from. A generic action class counts as one class, so an
/// open generic action such as <c>LogFailure&lt;TRequest, TException&gt;</c> runs once, for the most specific exception type.
/// </remarks>
/// <typeparam name="TRequest">The request type.</typeparam>
/// <typeparam name="TException">The exception type, or a base type of it.</typeparam>
public interface IRequestExceptionAction<in TRequest, in TException>
    where TRequest : notnull
    where TException : Exception
{
    /// <summary>Reacts to <paramref name="exception"/>. Throwing from here replaces the original exception.</summary>
    Task Execute(TRequest request, TException exception, CancellationToken cancellationToken);
}

/// <summary>When <see cref="IRequestExceptionAction{TRequest,TException}"/>s run, relative to exception handlers.</summary>
public enum RequestExceptionActionStrategy
{
    /// <summary>Default: actions run only for exceptions that no exception handler recovered from, so they see real failures only.</summary>
    ApplyForUnhandledExceptions = 0,

    /// <summary>Actions run for every exception, including those an exception handler then recovers from.</summary>
    ApplyForAllExceptions = 1,
}
