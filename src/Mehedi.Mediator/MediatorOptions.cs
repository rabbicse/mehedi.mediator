using System.Reflection;
using Microsoft.Extensions.DependencyInjection;

namespace Mehedi.Mediator;

/// <summary>Configures <see cref="ServiceCollectionExtensions.AddMediator(IServiceCollection, Action{MediatorOptions})"/>.</summary>
public sealed class MediatorOptions
{
    private readonly List<Assembly> _assemblies = [];
    private readonly List<ServiceDescriptor> _behaviors = [];
    private readonly List<ServiceDescriptor> _preProcessors = [];
    private readonly List<ServiceDescriptor> _postProcessors = [];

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

    /// <summary>
    /// The type of <see cref="INotificationPublisher"/> to resolve from the container, with <see cref="Lifetime"/>, so the
    /// publisher can take dependencies. When set it overrides <see cref="NotificationPublisher"/>.
    /// </summary>
    /// <exception cref="ArgumentException">The type is not a concrete <see cref="INotificationPublisher"/>.</exception>
    public Type? NotificationPublisherType
    {
        get => _notificationPublisherType;
        set
        {
            if (value is not null && (!typeof(INotificationPublisher).IsAssignableFrom(value) || value.IsAbstract || value.ContainsGenericParameters))
            {
                throw new ArgumentException($"'{value.FullName}' must be a concrete class implementing INotificationPublisher.", nameof(value));
            }

            _notificationPublisherType = value;
        }
    }

    private Type? _notificationPublisherType;

    /// <summary>
    /// Filter applied to every type found by assembly scanning: only types for which it returns <see langword="true"/>
    /// are registered. Defaults to <see langword="null"/>, which registers every handler found.
    /// </summary>
    public Func<Type, bool>? TypeEvaluator { get; set; }

    /// <summary>
    /// Whether assembly scanning also registers <see cref="IRequestPreProcessor{TRequest}"/> and
    /// <see cref="IRequestPostProcessor{TRequest,TResponse}"/> implementations. Defaults to <see langword="false"/>,
    /// because the order of scanned processors is the order of the types in the assembly; add them explicitly to choose it.
    /// </summary>
    public bool AutoRegisterRequestProcessors { get; set; }

    /// <summary>
    /// Whether <see cref="IRequestExceptionAction{TRequest,TException}"/>s also run for exceptions that an exception
    /// handler recovered from. Defaults to <see cref="RequestExceptionActionStrategy.ApplyForUnhandledExceptions"/>.
    /// </summary>
    public RequestExceptionActionStrategy ExceptionActionStrategy { get; set; } = RequestExceptionActionStrategy.ApplyForUnhandledExceptions;

    /// <summary>Request pre-processors added explicitly, in the order they run.</summary>
    public IReadOnlyList<ServiceDescriptor> RequestPreProcessors => _preProcessors;

    /// <summary>Request post-processors added explicitly, in the order they run.</summary>
    public IReadOnlyList<ServiceDescriptor> RequestPostProcessors => _postProcessors;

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

    /// <summary>Adds several open generic behaviors, in order. See <see cref="AddOpenBehavior"/>.</summary>
    public MediatorOptions AddOpenBehaviors(IEnumerable<Type> openBehaviorTypes, ServiceLifetime lifetime = ServiceLifetime.Transient)
    {
        ArgumentNullException.ThrowIfNull(openBehaviorTypes);
        foreach (var type in openBehaviorTypes)
        {
            AddOpenBehavior(type, lifetime);
        }

        return this;
    }

    /// <summary>Adds a behavior for one request type, registered under every behavior interface it implements.</summary>
    /// <typeparam name="TBehavior">A closed type implementing <see cref="IPipelineBehavior{TRequest,TResponse}"/> or <see cref="IStreamPipelineBehavior{TRequest,TResponse}"/>.</typeparam>
    /// <param name="lifetime">The behavior's lifetime. Defaults to <see cref="ServiceLifetime.Transient"/>.</param>
    /// <exception cref="ArgumentException"><typeparamref name="TBehavior"/> is not a behavior.</exception>
    public MediatorOptions AddBehavior<TBehavior>(ServiceLifetime lifetime = ServiceLifetime.Transient)
        where TBehavior : class
        => AddBehavior(typeof(TBehavior), lifetime);

    /// <summary>Adds a closed behavior type, registered under every behavior interface it implements.</summary>
    /// <param name="behaviorType">A closed type implementing <see cref="IPipelineBehavior{TRequest,TResponse}"/> or <see cref="IStreamPipelineBehavior{TRequest,TResponse}"/>.</param>
    /// <param name="lifetime">The behavior's lifetime. Defaults to <see cref="ServiceLifetime.Transient"/>.</param>
    /// <exception cref="ArgumentException"><paramref name="behaviorType"/> is open generic or not a behavior.</exception>
    public MediatorOptions AddBehavior(Type behaviorType, ServiceLifetime lifetime = ServiceLifetime.Transient)
    {
        ArgumentNullException.ThrowIfNull(behaviorType);
        if (behaviorType.ContainsGenericParameters)
        {
            throw new ArgumentException(
                $"'{behaviorType.FullName}' is an open generic type. Use AddOpenBehavior for it.", nameof(behaviorType));
        }

        AddClosed(_behaviors, behaviorType, lifetime, nameof(behaviorType), typeof(IPipelineBehavior<,>), typeof(IStreamPipelineBehavior<,>));
        return this;
    }

    /// <summary>Adds a request pre-processor for the request types it implements <see cref="IRequestPreProcessor{TRequest}"/> for.</summary>
    /// <typeparam name="TProcessor">A closed type implementing <see cref="IRequestPreProcessor{TRequest}"/>.</typeparam>
    /// <param name="lifetime">The processor's lifetime. Defaults to <see cref="ServiceLifetime.Transient"/>.</param>
    public MediatorOptions AddRequestPreProcessor<TProcessor>(ServiceLifetime lifetime = ServiceLifetime.Transient)
        where TProcessor : class
    {
        AddClosed(_preProcessors, typeof(TProcessor), lifetime, nameof(TProcessor), typeof(IRequestPreProcessor<>));
        return this;
    }

    /// <summary>Adds an open generic request pre-processor, such as <c>typeof(AuditPreProcessor&lt;&gt;)</c>, that applies to every request its constraints allow.</summary>
    /// <param name="openProcessorType">An open generic type with one type parameter implementing <see cref="IRequestPreProcessor{TRequest}"/>.</param>
    /// <param name="lifetime">The processor's lifetime. Defaults to <see cref="ServiceLifetime.Transient"/>.</param>
    public MediatorOptions AddOpenRequestPreProcessor(Type openProcessorType, ServiceLifetime lifetime = ServiceLifetime.Transient)
    {
        AddOpen(_preProcessors, openProcessorType, lifetime, typeof(IRequestPreProcessor<>));
        return this;
    }

    /// <summary>Adds a request post-processor for the requests it implements <see cref="IRequestPostProcessor{TRequest,TResponse}"/> for.</summary>
    /// <typeparam name="TProcessor">A closed type implementing <see cref="IRequestPostProcessor{TRequest,TResponse}"/>.</typeparam>
    /// <param name="lifetime">The processor's lifetime. Defaults to <see cref="ServiceLifetime.Transient"/>.</param>
    public MediatorOptions AddRequestPostProcessor<TProcessor>(ServiceLifetime lifetime = ServiceLifetime.Transient)
        where TProcessor : class
    {
        AddClosed(_postProcessors, typeof(TProcessor), lifetime, nameof(TProcessor), typeof(IRequestPostProcessor<,>));
        return this;
    }

    /// <summary>Adds an open generic request post-processor, such as <c>typeof(AuditPostProcessor&lt;,&gt;)</c>.</summary>
    /// <param name="openProcessorType">An open generic type with two type parameters implementing <see cref="IRequestPostProcessor{TRequest,TResponse}"/>.</param>
    /// <param name="lifetime">The processor's lifetime. Defaults to <see cref="ServiceLifetime.Transient"/>.</param>
    public MediatorOptions AddOpenRequestPostProcessor(Type openProcessorType, ServiceLifetime lifetime = ServiceLifetime.Transient)
    {
        AddOpen(_postProcessors, openProcessorType, lifetime, typeof(IRequestPostProcessor<,>));
        return this;
    }

    private static void AddClosed(List<ServiceDescriptor> target, Type implementation, ServiceLifetime lifetime, string parameterName, params Type[] openInterfaces)
    {
        var services = ClosedInterfaces(implementation, openInterfaces).ToList();
        if (implementation.IsAbstract || services.Count == 0)
        {
            throw new ArgumentException(
                $"'{implementation.FullName}' must be a concrete class implementing {Describe(openInterfaces)}.", parameterName);
        }

        foreach (var service in services)
        {
            target.Add(new ServiceDescriptor(service, implementation, lifetime));
        }
    }

    private static void AddOpen(List<ServiceDescriptor> target, Type openType, ServiceLifetime lifetime, Type openInterface)
    {
        ArgumentNullException.ThrowIfNull(openType);
        if (!openType.IsGenericTypeDefinition || openType.IsAbstract)
        {
            throw new ArgumentException(
                $"'{openType.FullName}' must be an open generic class such as typeof(MyProcessor<>). Use the generic Add method for a closed one.",
                nameof(openType));
        }

        if (!Internal.HandlerRegistration.MapsPositionally(openType, openInterface))
        {
            throw new ArgumentException(
                $"'{openType.FullName}' must implement {Describe([openInterface])} with its own type parameters, in order, "
                + "so the container can close it.",
                nameof(openType));
        }

        target.Add(new ServiceDescriptor(openInterface, openType, lifetime));
    }

    private static string Describe(Type[] openInterfaces)
        => string.Join(" or ", openInterfaces.Select(i => $"{i.Name[..i.Name.IndexOf('`', StringComparison.Ordinal)]}<{new string(',', i.GetGenericArguments().Length - 1)}>"));

    private static IEnumerable<Type> ClosedInterfaces(Type type, params Type[] openInterfaces)
        => type.GetInterfaces().Where(i => i.IsGenericType && Array.IndexOf(openInterfaces, i.GetGenericTypeDefinition()) >= 0);

    private static IEnumerable<Type> BehaviorInterfaces(Type type)
        => ClosedInterfaces(type, typeof(IPipelineBehavior<,>), typeof(IStreamPipelineBehavior<,>));
}
