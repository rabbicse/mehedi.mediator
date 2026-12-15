using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Mehedi.Mediator.Internal;

internal static class HandlerRegistration
{
    // Single-handler contracts: one implementation per closed interface.
    private static readonly Type[] SingleHandlerInterfaces = [typeof(IRequestHandler<,>), typeof(IStreamRequestHandler<,>)];

    // Multi-handler contracts: every implementation runs.
    private static readonly Type[] MultiHandlerInterfaces =
        [typeof(INotificationHandler<>), typeof(IRequestExceptionHandler<,,>), typeof(IRequestExceptionAction<,>)];

    private static readonly Type[] ProcessorInterfaces = [typeof(IRequestPreProcessor<>), typeof(IRequestPostProcessor<,>)];

    public static void Register(
        IServiceCollection services,
        IEnumerable<Type> candidateTypes,
        ServiceLifetime lifetime,
        Func<Type, bool>? typeEvaluator = null,
        bool includeProcessors = false)
    {
        var singles = new Dictionary<Type, Type>();

        foreach (var type in candidateTypes)
        {
            if (!type.IsClass || type.IsAbstract || (typeEvaluator is not null && !typeEvaluator(type)))
            {
                continue;
            }

            if (type.ContainsGenericParameters)
            {
                RegisterOpenGeneric(services, type, lifetime, includeProcessors);
                continue;
            }

            foreach (var iface in type.GetInterfaces())
            {
                if (!iface.IsGenericType)
                {
                    continue;
                }

                var definition = iface.GetGenericTypeDefinition();
                if (IsMulti(definition, includeProcessors))
                {
                    services.TryAddEnumerable(new ServiceDescriptor(iface, type, lifetime));
                }
                else if (Array.IndexOf(SingleHandlerInterfaces, definition) >= 0)
                {
                    if (singles.TryGetValue(iface, out var existing) && existing != type)
                    {
                        throw new InvalidOperationException(
                            $"Both '{existing.FullName}' and '{type.FullName}' handle request '{iface.GetGenericArguments()[0].FullName}'. "
                            + "A request must have exactly one handler.");
                    }

                    singles[iface] = type;
                }
            }
        }

        foreach (var (service, implementation) in singles)
        {
            services.TryAdd(new ServiceDescriptor(service, implementation, lifetime));
        }
    }

    /// <summary>
    /// Whether the open generic <paramref name="type"/> implements <paramref name="openInterface"/> with its own type
    /// parameters in the same order, e.g. <c>Audit&lt;T&gt; : INotificationHandler&lt;T&gt;</c>. Only then can the container close it.
    /// </summary>
    public static bool MapsPositionally(Type type, Type openInterface)
    {
        var parameters = type.GetGenericArguments();
        return type.GetInterfaces().Any(i =>
            i.IsGenericType
            && i.GetGenericTypeDefinition() == openInterface
            && i.GetGenericArguments().SequenceEqual(parameters));
    }

    // Open generic request handlers (Handler<T> : IRequestHandler<Query<T>, T>) cannot be closed by the container, and
    // stay skipped. Open generic multi-handlers that map one-to-one, such as Audit<T> : INotificationHandler<T>, are
    // registered open: the container closes them per notification and skips them where their constraints don't fit.
    private static void RegisterOpenGeneric(IServiceCollection services, Type type, ServiceLifetime lifetime, bool includeProcessors)
    {
        if (!type.IsGenericTypeDefinition)
        {
            return;
        }

        foreach (var definition in MultiHandlerInterfaces.Concat(includeProcessors ? ProcessorInterfaces : []))
        {
            if (MapsPositionally(type, definition))
            {
                services.TryAddEnumerable(new ServiceDescriptor(definition, type, lifetime));
            }
        }
    }

    private static bool IsMulti(Type definition, bool includeProcessors)
        => Array.IndexOf(MultiHandlerInterfaces, definition) >= 0
            || (includeProcessors && Array.IndexOf(ProcessorInterfaces, definition) >= 0);

    /// <summary>Whether <paramref name="services"/> holds any registration of a closed or open <paramref name="openInterface"/>.</summary>
    public static bool HasAny(IServiceCollection services, Type openInterface)
    {
        foreach (var descriptor in services)
        {
            var service = descriptor.ServiceType;
            if (service == openInterface || (service.IsGenericType && service.GetGenericTypeDefinition() == openInterface))
            {
                return true;
            }
        }

        return false;
    }
}
