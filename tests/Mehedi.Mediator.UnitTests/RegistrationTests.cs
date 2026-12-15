using Mehedi.Mediator.Behaviors;
using Mehedi.Mediator.Internal;
using Microsoft.Extensions.DependencyInjection;

namespace Mehedi.Mediator.UnitTests;

/// <summary>Checks what gets registered (service descriptors), without building a container.</summary>
public sealed class RegistrationTests
{
    private static ServiceDescriptor[] Find(IServiceCollection services, Type serviceType)
        => services.Where(d => d.ServiceType == serviceType).ToArray();

    [Fact]
    public void AddMediator_registers_the_mediator_sender_publisher_and_default_notification_publisher()
    {
        var services = new ServiceCollection().AddMediator();

        Assert.Equal(typeof(Mediator), Assert.Single(Find(services, typeof(IMediator))).ImplementationType);
        Assert.Single(Find(services, typeof(ISender)));
        Assert.Single(Find(services, typeof(IPublisher)));
        Assert.IsType<SequentialNotificationPublisher>(
            Assert.Single(Find(services, typeof(INotificationPublisher))).ImplementationInstance);
    }

    [Fact]
    public void Lifetime_applies_to_the_mediator()
    {
        var services = new ServiceCollection().AddMediator(o => o.Lifetime = ServiceLifetime.Scoped);

        Assert.Equal(ServiceLifetime.Scoped, Assert.Single(Find(services, typeof(IMediator))).Lifetime);
    }

    [Fact]
    public void NotificationPublisher_option_replaces_the_default()
    {
        var publisher = new ParallelNotificationPublisher();
        var services = new ServiceCollection().AddMediator(o => o.NotificationPublisher = publisher);

        Assert.Same(publisher, Assert.Single(Find(services, typeof(INotificationPublisher))).ImplementationInstance);
    }

    [Fact]
    public void Calling_AddMediator_twice_registers_everything_once()
    {
        var services = new ServiceCollection();
        services.AddMediator(o => o.AddOpenBehavior(typeof(LoggingBehavior<,>)));
        services.AddMediator(o => o.AddOpenBehavior(typeof(LoggingBehavior<,>)));

        Assert.Single(Find(services, typeof(IMediator)));
        Assert.Single(Find(services, typeof(IPipelineBehavior<,>)));
    }

    [Fact]
    public void Scanning_registers_request_stream_and_notification_handlers_with_the_given_lifetime()
    {
        var services = new ServiceCollection();

        HandlerRegistration.Register(
            services,
            [typeof(PingHandler), typeof(DoWorkHandler), typeof(CountToHandler), typeof(EmailOnOrderPlaced), typeof(AuditOnOrderPlaced)],
            ServiceLifetime.Scoped);

        Assert.Equal(typeof(PingHandler), Assert.Single(Find(services, typeof(IRequestHandler<Ping, string>))).ImplementationType);
        Assert.Equal(typeof(DoWorkHandler), Assert.Single(Find(services, typeof(IRequestHandler<DoWork, Unit>))).ImplementationType);
        Assert.Single(Find(services, typeof(IStreamRequestHandler<CountTo, int>)));
        Assert.Equal(2, Find(services, typeof(INotificationHandler<OrderPlaced>)).Length);
        Assert.All(services, d => Assert.Equal(ServiceLifetime.Scoped, d.Lifetime));
    }

    [Fact]
    public void Scanning_skips_abstract_types_and_open_generic_request_handlers()
    {
        var services = new ServiceCollection();

        HandlerRegistration.Register(services, [typeof(AbstractPingHandler), typeof(GenericRequestHandler<>)], ServiceLifetime.Transient);

        Assert.Empty(services);
    }

    [Fact]
    public void Scanning_registers_open_generic_multi_handlers_that_map_one_to_one_as_open_generics()
    {
        var services = new ServiceCollection();

        HandlerRegistration.Register(
            services,
            [typeof(GenericNotificationHandler<>), typeof(GenericExceptionAction<,>), typeof(GenericPreProcessor<>)],
            ServiceLifetime.Transient);

        Assert.Equal(typeof(GenericNotificationHandler<>), Assert.Single(Find(services, typeof(INotificationHandler<>))).ImplementationType);
        Assert.Equal(typeof(GenericExceptionAction<,>), Assert.Single(Find(services, typeof(IRequestExceptionAction<,>))).ImplementationType);
        Assert.Empty(Find(services, typeof(IRequestPreProcessor<>)));
    }

    [Fact]
    public void Scanning_registers_exception_handlers_and_actions_and_processors_only_when_asked()
    {
        Type[] types = [typeof(PingExceptionHandler), typeof(PingExceptionAction), typeof(PingPreProcessor), typeof(PingPostProcessor)];
        var withoutProcessors = new ServiceCollection();
        var withProcessors = new ServiceCollection();

        HandlerRegistration.Register(withoutProcessors, types, ServiceLifetime.Transient);
        HandlerRegistration.Register(withProcessors, types, ServiceLifetime.Transient, includeProcessors: true);

        Assert.Single(Find(withoutProcessors, typeof(IRequestExceptionHandler<Ping, string, FormatException>)));
        Assert.Single(Find(withoutProcessors, typeof(IRequestExceptionAction<Ping, Exception>)));
        Assert.Empty(Find(withoutProcessors, typeof(IRequestPreProcessor<Ping>)));
        Assert.Single(Find(withProcessors, typeof(IRequestPreProcessor<Ping>)));
        Assert.Single(Find(withProcessors, typeof(IRequestPostProcessor<Ping, string>)));
    }

    [Fact]
    public void TypeEvaluator_filters_scanned_types()
    {
        var services = new ServiceCollection();

        HandlerRegistration.Register(
            services, [typeof(EmailOnOrderPlaced), typeof(AuditOnOrderPlaced)], ServiceLifetime.Transient, t => t != typeof(AuditOnOrderPlaced));

        Assert.Equal(typeof(EmailOnOrderPlaced), Assert.Single(Find(services, typeof(INotificationHandler<OrderPlaced>))).ImplementationType);
    }

    [Fact]
    public void Scanning_two_handlers_for_one_request_throws()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => HandlerRegistration.Register(
            new ServiceCollection(), [typeof(PingHandler), typeof(OtherPingHandler)], ServiceLifetime.Transient));

        Assert.Contains(nameof(OtherPingHandler), ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_handler_registered_before_scanning_wins()
    {
        var services = new ServiceCollection();
        services.AddTransient<IRequestHandler<Ping, string>, OtherPingHandler>();

        HandlerRegistration.Register(services, [typeof(PingHandler)], ServiceLifetime.Transient);

        Assert.Equal(typeof(OtherPingHandler), Assert.Single(Find(services, typeof(IRequestHandler<Ping, string>))).ImplementationType);
    }

    [Fact]
    public void Scanning_the_same_notification_handler_twice_registers_it_once()
    {
        var services = new ServiceCollection();

        HandlerRegistration.Register(services, [typeof(EmailOnOrderPlaced)], ServiceLifetime.Transient);
        HandlerRegistration.Register(services, [typeof(EmailOnOrderPlaced)], ServiceLifetime.Transient);

        Assert.Single(Find(services, typeof(INotificationHandler<OrderPlaced>)));
    }

    [Fact]
    public void Options_ignore_duplicate_assemblies()
    {
        var options = new MediatorOptions()
            .RegisterServicesFromAssemblyContaining<RegistrationTests>()
            .RegisterServicesFromAssemblies(typeof(RegistrationTests).Assembly);

        Assert.Single(options.Assemblies);
    }

    [Fact]
    public void AddOpenBehavior_keeps_registration_order_and_detects_both_behavior_kinds()
    {
        var options = new MediatorOptions()
            .AddOpenBehavior(typeof(LoggingBehavior<,>))
            .AddOpenBehavior(typeof(RequestAndStreamBehavior<,>), ServiceLifetime.Scoped);

        Assert.Collection(options.Behaviors,
            d => Assert.Equal((typeof(IPipelineBehavior<,>), typeof(LoggingBehavior<,>)), (d.ServiceType, d.ImplementationType)),
            d => Assert.Equal(typeof(IPipelineBehavior<,>), d.ServiceType),
            d => Assert.Equal((typeof(IStreamPipelineBehavior<,>), ServiceLifetime.Scoped), (d.ServiceType, d.Lifetime)));
    }

    [Fact]
    public void AddOpenBehavior_rejects_closed_and_non_behavior_types()
    {
        var options = new MediatorOptions();

        Assert.Throws<ArgumentException>(() => options.AddOpenBehavior(typeof(LoggingBehavior<Ping, string>)));
        Assert.Throws<ArgumentException>(() => options.AddOpenBehavior(typeof(List<>)));
        Assert.Throws<ArgumentNullException>(() => options.AddOpenBehavior(null!));
    }

    [Fact]
    public void AddBehavior_registers_a_closed_behavior_under_its_interface()
    {
        var options = new MediatorOptions().AddBehavior<ShortCircuitBehavior>();

        var descriptor = Assert.Single(options.Behaviors);
        Assert.Equal(typeof(IPipelineBehavior<Ping, string>), descriptor.ServiceType);
        Assert.Throws<ArgumentException>(() => options.AddBehavior<PingHandler>());
    }

    [Fact]
    public void AddMediator_rejects_null_arguments()
    {
        Assert.Throws<ArgumentNullException>(() => ((IServiceCollection)null!).AddMediator(_ => { }));
        Assert.Throws<ArgumentNullException>(() => new ServiceCollection().AddMediator((Action<MediatorOptions>)null!));
    }

    [Fact]
    public void Built_in_behaviors_are_registered_only_when_something_uses_them()
    {
        var plain = new ServiceCollection().AddMediator(o => o.AddOpenBehavior(typeof(LoggingBehavior<,>)));

        Assert.Equal(typeof(LoggingBehavior<,>), Assert.Single(Find(plain, typeof(IPipelineBehavior<,>))).ImplementationType);
    }

    [Fact]
    public void Built_in_behaviors_run_outermost_in_MediatR_order_before_user_behaviors()
    {
        var services = new ServiceCollection();
        services.AddTransient<IRequestExceptionHandler<Ping, string, FormatException>, PingExceptionHandler>();
        services.AddTransient<IRequestExceptionAction<Ping, Exception>, PingExceptionAction>();
        services.AddMediator(o => o
            .AddRequestPreProcessor<PingPreProcessor>()
            .AddRequestPostProcessor<PingPostProcessor>()
            .AddOpenBehavior(typeof(LoggingBehavior<,>)));

        Assert.Equal(
            [typeof(RequestExceptionActionProcessorBehavior<,>), typeof(RequestExceptionProcessorBehavior<,>),
             typeof(RequestPreProcessorBehavior<,>), typeof(RequestPostProcessorBehavior<,>), typeof(LoggingBehavior<,>)],
            Find(services, typeof(IPipelineBehavior<,>)).Select(d => d.ImplementationType));
    }

    [Fact]
    public void ApplyForAllExceptions_puts_the_exception_handler_behavior_outside_the_action_behavior()
    {
        var services = new ServiceCollection();
        services.AddTransient<IRequestExceptionHandler<Ping, string, FormatException>, PingExceptionHandler>();
        services.AddTransient<IRequestExceptionAction<Ping, Exception>, PingExceptionAction>();
        services.AddMediator(o => o.ExceptionActionStrategy = RequestExceptionActionStrategy.ApplyForAllExceptions);

        Assert.Equal(
            [typeof(RequestExceptionProcessorBehavior<,>), typeof(RequestExceptionActionProcessorBehavior<,>)],
            Find(services, typeof(IPipelineBehavior<,>)).Select(d => d.ImplementationType));
    }

    [Fact]
    public void A_built_in_behavior_added_explicitly_keeps_its_position()
    {
        var services = new ServiceCollection().AddMediator(o => o
            .AddOpenBehavior(typeof(LoggingBehavior<,>))
            .AddOpenBehavior(typeof(RequestPreProcessorBehavior<,>))
            .AddRequestPreProcessor<PingPreProcessor>());

        Assert.Equal(
            [typeof(LoggingBehavior<,>), typeof(RequestPreProcessorBehavior<,>)],
            Find(services, typeof(IPipelineBehavior<,>)).Select(d => d.ImplementationType));
    }

    [Fact]
    public void NotificationPublisherType_is_registered_with_the_mediator_lifetime()
    {
        var services = new ServiceCollection().AddMediator(o =>
        {
            o.Lifetime = ServiceLifetime.Scoped;
            o.NotificationPublisherType = typeof(ParallelNotificationPublisher);
        });

        var descriptor = Assert.Single(Find(services, typeof(INotificationPublisher)));
        Assert.Equal((typeof(ParallelNotificationPublisher), ServiceLifetime.Scoped), (descriptor.ImplementationType, descriptor.Lifetime));
        Assert.Throws<ArgumentException>(() => new MediatorOptions().NotificationPublisherType = typeof(string));
    }

    [Fact]
    public void Processor_and_behavior_options_validate_their_types()
    {
        var options = new MediatorOptions()
            .AddOpenRequestPreProcessor(typeof(GenericPreProcessor<>))
            .AddRequestPostProcessor<PingPostProcessor>(ServiceLifetime.Scoped)
            .AddOpenBehaviors([typeof(LoggingBehavior<,>), typeof(TelemetryBehavior<,>)])
            .AddBehavior(typeof(ShortCircuitBehavior));

        Assert.Equal((typeof(IRequestPreProcessor<>), typeof(GenericPreProcessor<>)),
            (options.RequestPreProcessors[0].ServiceType, options.RequestPreProcessors[0].ImplementationType));
        Assert.Equal(typeof(IRequestPostProcessor<Ping, string>), Assert.Single(options.RequestPostProcessors).ServiceType);
        Assert.Equal(3, options.Behaviors.Count);
        Assert.Throws<ArgumentException>(() => options.AddRequestPreProcessor<PingPostProcessor>());
        Assert.Throws<ArgumentException>(() => options.AddOpenRequestPreProcessor(typeof(PingPreProcessor)));
        Assert.Throws<ArgumentException>(() => options.AddOpenRequestPostProcessor(typeof(SwappedPostProcessor<,>)));
        Assert.Throws<ArgumentException>(() => options.AddBehavior(typeof(LoggingBehavior<,>)));
    }

    internal sealed class OtherPingHandler : IRequestHandler<Ping, string>
    {
        public Task<string> Handle(Ping request, CancellationToken cancellationToken) => Task.FromResult("other");
    }

    internal abstract class AbstractPingHandler : IRequestHandler<Ping, string>
    {
        public abstract Task<string> Handle(Ping request, CancellationToken cancellationToken);
    }

    internal sealed class GenericNotificationHandler<T> : INotificationHandler<T>
    {
        public Task Handle(T notification, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    public sealed record Wrapped<T>(T Value) : IRequest<T>;

    internal sealed class GenericRequestHandler<T> : IRequestHandler<Wrapped<T>, T>
    {
        public Task<T> Handle(Wrapped<T> request, CancellationToken cancellationToken) => Task.FromResult(request.Value);
    }

    internal sealed class GenericExceptionAction<TRequest, TException> : IRequestExceptionAction<TRequest, TException>
        where TRequest : notnull
        where TException : Exception
    {
        public Task Execute(TRequest request, TException exception, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    internal sealed class GenericPreProcessor<TRequest> : IRequestPreProcessor<TRequest>
        where TRequest : notnull
    {
        public Task Process(TRequest request, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    internal sealed class SwappedPostProcessor<TResponse, TRequest> : IRequestPostProcessor<TRequest, TResponse>
        where TRequest : notnull
    {
        public Task Process(TRequest request, TResponse response, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    internal sealed class PingExceptionHandler : IRequestExceptionHandler<Ping, string, FormatException>
    {
        public Task Handle(Ping request, FormatException exception, RequestExceptionHandlerState<string> state, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    internal sealed class PingExceptionAction : IRequestExceptionAction<Ping, Exception>
    {
        public Task Execute(Ping request, Exception exception, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    internal sealed class PingPreProcessor : IRequestPreProcessor<Ping>
    {
        public Task Process(Ping request, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    internal sealed class PingPostProcessor : IRequestPostProcessor<Ping, string>
    {
        public Task Process(Ping request, string response, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    internal sealed class EmailOnOrderPlaced : INotificationHandler<OrderPlaced>
    {
        public Task Handle(OrderPlaced notification, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    internal sealed class AuditOnOrderPlaced : INotificationHandler<OrderPlaced>
    {
        public Task Handle(OrderPlaced notification, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    internal sealed class RequestAndStreamBehavior<TRequest, TResponse>
        : IPipelineBehavior<TRequest, TResponse>, IStreamPipelineBehavior<TRequest, TResponse>
        where TRequest : IRequest<TResponse>, IStreamRequest<TResponse>
    {
        public Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken) => next();

        public IAsyncEnumerable<TResponse> Handle(TRequest request, StreamHandlerDelegate<TResponse> next, CancellationToken cancellationToken) => next();
    }
}
