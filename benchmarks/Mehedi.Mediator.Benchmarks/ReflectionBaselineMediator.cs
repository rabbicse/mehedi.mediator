using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.DependencyInjection;

namespace Mehedi.Mediator.Benchmarks;

/// <summary>
/// The dispatch algorithm this library started from, kept only as a benchmark baseline: MethodInfo is cached, but every
/// call still goes through MethodInfo.Invoke with an object[] of arguments, and builds the pipeline with LINQ Reverse().
/// </summary>
public sealed class ReflectionBaselineMediator(IServiceProvider services)
{
    private static readonly ConcurrentDictionary<(Type Request, Type Response), (Type HandlerType, MethodInfo Method)> HandlerInfo = new();
    private static readonly ConcurrentDictionary<(Type Request, Type Response), (Type BehaviorType, MethodInfo Method)> BehaviorInfo = new();
    private static readonly ConcurrentDictionary<Type, (Type HandlerType, MethodInfo Method)> NotificationHandlerInfo = new();

    public async Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken ct = default)
    {
        var requestType = request.GetType();
        var key = (requestType, typeof(TResponse));

        var (handlerType, handleMethod) = HandlerInfo.GetOrAdd(key, static k =>
        {
            var type = typeof(IRequestHandler<,>).MakeGenericType(k.Request, k.Response);
            return (type, type.GetMethod("Handle")!);
        });

        var handler = services.GetService(handlerType)
            ?? throw new InvalidOperationException($"No handler registered for request '{requestType.Name}'.");

        RequestHandlerDelegate<TResponse> pipeline = () => InvokeAsync<TResponse>(handleMethod, handler, [request, ct]);

        var (behaviorType, behaviorMethod) = BehaviorInfo.GetOrAdd(key, static k =>
        {
            var type = typeof(IPipelineBehavior<,>).MakeGenericType(k.Request, k.Response);
            return (type, type.GetMethod("Handle")!);
        });

        foreach (var behavior in services.GetServices(behaviorType).Reverse())
        {
            var next = pipeline;
            pipeline = () => InvokeAsync<TResponse>(behaviorMethod, behavior!, [request, next, ct]);
        }

        return await pipeline();
    }

    public async Task Publish<TNotification>(TNotification notification, CancellationToken ct = default)
        where TNotification : notnull
    {
        var notificationType = notification.GetType();
        var (handlerType, handleMethod) = NotificationHandlerInfo.GetOrAdd(notificationType, static t =>
        {
            var type = typeof(INotificationHandler<>).MakeGenericType(t);
            return (type, type.GetMethod("Handle")!);
        });

        List<Exception>? faults = null;
        foreach (var handler in services.GetServices(handlerType))
        {
            try
            {
                await InvokeAsync(handleMethod, handler!, [notification, ct]);
            }
            catch (Exception ex)
            {
                (faults ??= []).Add(ex);
            }
        }

        if (faults is null)
        {
            return;
        }

        if (faults.Count == 1)
        {
            ExceptionDispatchInfo.Capture(faults[0]).Throw();
        }

        throw new AggregateException(faults);
    }

    private static Task<T> InvokeAsync<T>(MethodInfo method, object target, object?[] args)
    {
        try
        {
            return (Task<T>)method.Invoke(target, args)!;
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    private static Task InvokeAsync(MethodInfo method, object target, object?[] args)
    {
        try
        {
            return (Task)method.Invoke(target, args)!;
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }
}
