using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Mehedi.Mediator.Internal;

internal static class HandlerRegistration
{
    // Single-handler contracts: one implementation per closed interface.
    private static readonly Type[] SingleHandlerInterfaces = [typeof(IRequestHandler<,>), typeof(IStreamRequestHandler<,>)];

    public static void Register(IServiceCollection services, IEnumerable<Type> candidateTypes, ServiceLifetime lifetime)
    {
        var singles = new Dictionary<Type, Type>();

        foreach (var type in candidateTypes)
        {
            // Open generic handlers (class Handler<T> : IRequestHandler<Query<T>, T>) cannot be closed by scanning.
            if (!type.IsClass || type.IsAbstract || type.ContainsGenericParameters)
            {
                continue;
            }

            foreach (var iface in type.GetInterfaces())
            {
                if (!iface.IsGenericType)
                {
                    continue;
                }

                var definition = iface.GetGenericTypeDefinition();
                if (definition == typeof(INotificationHandler<>))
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
}
