using System.Reflection;
using Mehedi.Mediator.Internal;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Mehedi.Mediator;

/// <summary>Registers the mediator and its handlers in an <see cref="IServiceCollection"/>.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IMediator"/>, <see cref="ISender"/> and <see cref="IPublisher"/>, and scans
    /// <paramref name="assemblies"/> for handlers. Behaviors are not discovered by scanning, because their order matters:
    /// add them with the <see cref="AddMediator(IServiceCollection, Action{MediatorOptions})"/> overload.
    /// </summary>
    public static IServiceCollection AddMediator(this IServiceCollection services, params Assembly[] assemblies)
        => services.AddMediator(options => options.RegisterServicesFromAssemblies(assemblies));

    /// <summary>
    /// Registers <see cref="IMediator"/>, <see cref="ISender"/> and <see cref="IPublisher"/>, the handlers found in
    /// <see cref="MediatorOptions.Assemblies"/>, and the behaviors in <see cref="MediatorOptions.Behaviors"/>, in order.
    /// </summary>
    /// <remarks>
    /// Safe to call more than once: the mediator is registered once, a handler type already registered is not added
    /// again, and a request handler you registered yourself beforehand wins over a scanned one.
    /// </remarks>
    /// <exception cref="InvalidOperationException">A scanned assembly contains two handlers for the same request.</exception>
    public static IServiceCollection AddMediator(this IServiceCollection services, Action<MediatorOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        var options = new MediatorOptions();
        configure(options);

        services.TryAddSingleton(options.NotificationPublisher);
        services.TryAdd(new ServiceDescriptor(typeof(IMediator), typeof(Mediator), options.Lifetime));
        services.TryAdd(new ServiceDescriptor(typeof(ISender), sp => sp.GetRequiredService<IMediator>(), options.Lifetime));
        services.TryAdd(new ServiceDescriptor(typeof(IPublisher), sp => sp.GetRequiredService<IMediator>(), options.Lifetime));

        HandlerRegistration.Register(services, options.Assemblies.SelectMany(LoadableTypes), options.Lifetime);

        foreach (var behavior in options.Behaviors)
        {
            services.TryAddEnumerable(behavior);
        }

        return services;
    }

    // An assembly with an unloadable dependency still yields the types that did load.
    private static IEnumerable<Type> LoadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.Where(t => t is not null)!;
        }
    }
}
