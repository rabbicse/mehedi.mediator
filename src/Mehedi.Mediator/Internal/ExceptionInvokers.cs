using System.Collections.Concurrent;

namespace Mehedi.Mediator.Internal;

// Exception handlers and actions are generic in the exception type, which is only known when something throws. One
// small typed invoker is built per (request, response, exception type) with MakeGenericType and cached, so handlers
// are called through their interface: no MethodInfo.Invoke, no TargetInvocationException to unwrap.

internal static class ExceptionInvokers
{
    // An open generic handler or action, closed by the container once per exception type in the hierarchy, is still
    // one class: it runs once per failure, for the most specific exception type.
    public static Type Identity(object instance)
    {
        var type = instance.GetType();
        return type.IsGenericType ? type.GetGenericTypeDefinition() : type;
    }
}

internal abstract class ExceptionHandlerInvoker<TRequest, TResponse>
    where TRequest : notnull
{
    private static readonly ConcurrentDictionary<Type, ExceptionHandlerInvoker<TRequest, TResponse>> Cache = new();

    public static ExceptionHandlerInvoker<TRequest, TResponse> For(Type exceptionType)
        => Cache.GetOrAdd(exceptionType, static type => (ExceptionHandlerInvoker<TRequest, TResponse>)Activator.CreateInstance(
            typeof(ExceptionHandlerInvokerImpl<,,>).MakeGenericType(typeof(TRequest), typeof(TResponse), type))!);

    public abstract object[] Resolve(IServiceProvider services);

    public abstract Task Invoke(object handler, TRequest request, Exception exception, RequestExceptionHandlerState<TResponse> state, CancellationToken cancellationToken);
}

internal sealed class ExceptionHandlerInvokerImpl<TRequest, TResponse, TException> : ExceptionHandlerInvoker<TRequest, TResponse>
    where TRequest : notnull
    where TException : Exception
{
    public override object[] Resolve(IServiceProvider services)
        => Internal.Resolve.All<IRequestExceptionHandler<TRequest, TResponse, TException>>(services);

    public override Task Invoke(object handler, TRequest request, Exception exception, RequestExceptionHandlerState<TResponse> state, CancellationToken cancellationToken)
        => ((IRequestExceptionHandler<TRequest, TResponse, TException>)handler).Handle(request, (TException)exception, state, cancellationToken);
}

internal abstract class ExceptionActionInvoker<TRequest>
    where TRequest : notnull
{
    private static readonly ConcurrentDictionary<Type, ExceptionActionInvoker<TRequest>> Cache = new();

    public static ExceptionActionInvoker<TRequest> For(Type exceptionType)
        => Cache.GetOrAdd(exceptionType, static type => (ExceptionActionInvoker<TRequest>)Activator.CreateInstance(
            typeof(ExceptionActionInvokerImpl<,>).MakeGenericType(typeof(TRequest), type))!);

    public abstract object[] Resolve(IServiceProvider services);

    public abstract Task Invoke(object action, TRequest request, Exception exception, CancellationToken cancellationToken);
}

internal sealed class ExceptionActionInvokerImpl<TRequest, TException> : ExceptionActionInvoker<TRequest>
    where TRequest : notnull
    where TException : Exception
{
    public override object[] Resolve(IServiceProvider services)
        => Internal.Resolve.All<IRequestExceptionAction<TRequest, TException>>(services);

    public override Task Invoke(object action, TRequest request, Exception exception, CancellationToken cancellationToken)
        => ((IRequestExceptionAction<TRequest, TException>)action).Execute(request, (TException)exception, cancellationToken);
}
