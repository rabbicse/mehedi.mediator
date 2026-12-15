using System.Reflection;
using Microsoft.Extensions.DependencyInjection;

namespace Mehedi.Mediator;

/// <summary>Configures <see cref="ServiceCollectionExtensions.AddMediator(IServiceCollection, Action{MediatorOptions})"/>.</summary>
public sealed class MediatorOptions
{
    private readonly List<Assembly> _assemblies = [];
    private readonly List<ServiceDescriptor> _behaviors = [];

    /// <summary>Assemblies scanned for request, stream request and notification handlers.</summary>
    public IReadOnlyList<Assembly> Assemblies => _assemblies;

    /// <summary>Pipeline and stream behaviors, in the order they run (the first is the outermost).</summary>
    public IReadOnlyList<ServiceDescriptor> Behaviors => _behaviors;

    /// <summary>
    /// Lifetime of the scanned handlers and of the mediator itself. Defaults to <see cref="ServiceLifetime.Transient"/>.
    /// Use <see cref="ServiceLifetime.Scoped"/> when handlers depend on scoped services and you want one instance per scope.
    /// </summary>
    public ServiceLifetime Lifetime { get; set; } = ServiceLifetime.Transient;

    /// <summary>
    /// How notification handlers run. Defaults to <see cref="SequentialNotificationPublisher"/>; set
    /// <see cref="ParallelNotificationPublisher"/> or your own <see cref="INotificationPublisher"/> to change it.
    /// </summary>
    public INotificationPublisher NotificationPublisher { get; set; } = new SequentialNotificationPublisher();

    /// <summary>Scans <paramref name="assembly"/> for handlers.</summary>
    public MediatorOptions RegisterServicesFromAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        if (!_assemblies.Contains(assembly))
        {
            _assemblies.Add(assembly);
        }

        return this;
    }

    /// <summary>Scans each of <paramref name="assemblies"/> for handlers.</summary>
    public MediatorOptions RegisterServicesFromAssemblies(params Assembly[] assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        foreach (var assembly in assemblies)
        {
            RegisterServicesFromAssembly(assembly);
        }

        return this;
    }

    /// <summary>Scans the assembly that defines <typeparamref name="T"/> for handlers.</summary>
    public MediatorOptions RegisterServicesFromAssemblyContaining<T>()
        => RegisterServicesFromAssembly(typeof(T).Assembly);

    /// <summary>
    /// Adds an open generic behavior that applies to every request, such as <c>typeof(LoggingBehavior&lt;,&gt;)</c>.
    /// It may implement <see cref="IPipelineBehavior{TRequest,TResponse}"/>, <see cref="IStreamPipelineBehavior{TRequest,TResponse}"/> or both.
    /// </summary>
    /// <param name="openBehaviorType">An open generic type definition with two type parameters.</param>
    /// <param name="lifetime">The behavior's lifetime. Defaults to <see cref="ServiceLifetime.Transient"/>.</param>
    /// <exception cref="ArgumentException"><paramref name="openBehaviorType"/> is not an open generic behavior.</exception>
    public MediatorOptions AddOpenBehavior(Type openBehaviorType, ServiceLifetime lifetime = ServiceLifetime.Transient)
    {
        ArgumentNullException.ThrowIfNull(openBehaviorType);
        if (!openBehaviorType.IsGenericTypeDefinition)
        {
            throw new ArgumentException(
                $"'{openBehaviorType.FullName}' must be an open generic type such as typeof(MyBehavior<,>). Use AddBehavior for a closed behavior.",
                nameof(openBehaviorType));
        }

        var services = BehaviorInterfaces(openBehaviorType)
            .Select(i => i.GetGenericTypeDefinition())
            .Distinct()
            .ToList();
        if (services.Count == 0)
        {
            throw new ArgumentException(
                $"'{openBehaviorType.FullName}' implements neither IPipelineBehavior<,> nor IStreamPipelineBehavior<,>.",
                nameof(openBehaviorType));
        }

        foreach (var service in services)
        {
            _behaviors.Add(new ServiceDescriptor(service, openBehaviorType, lifetime));
        }

        return this;
    }

    /// <summary>Adds a behavior for one request type, registered under every behavior interface it implements.</summary>
    /// <typeparam name="TBehavior">A closed type implementing <see cref="IPipelineBehavior{TRequest,TResponse}"/> or <see cref="IStreamPipelineBehavior{TRequest,TResponse}"/>.</typeparam>
    /// <param name="lifetime">The behavior's lifetime. Defaults to <see cref="ServiceLifetime.Transient"/>.</param>
    /// <exception cref="ArgumentException"><typeparamref name="TBehavior"/> is not a behavior.</exception>
    public MediatorOptions AddBehavior<TBehavior>(ServiceLifetime lifetime = ServiceLifetime.Transient)
        where TBehavior : class
    {
        var services = BehaviorInterfaces(typeof(TBehavior)).ToList();
        if (services.Count == 0)
        {
            throw new ArgumentException(
                $"'{typeof(TBehavior).FullName}' implements neither IPipelineBehavior<,> nor IStreamPipelineBehavior<,>.",
                nameof(TBehavior));
        }

        foreach (var service in services)
        {
            _behaviors.Add(new ServiceDescriptor(service, typeof(TBehavior), lifetime));
        }

        return this;
    }

    private static IEnumerable<Type> BehaviorInterfaces(Type type)
        => type.GetInterfaces().Where(i => i.IsGenericType
            && (i.GetGenericTypeDefinition() == typeof(IPipelineBehavior<,>)
                || i.GetGenericTypeDefinition() == typeof(IStreamPipelineBehavior<,>)));
}
