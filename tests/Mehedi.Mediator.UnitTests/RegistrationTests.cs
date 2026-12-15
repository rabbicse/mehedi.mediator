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
    public void Scanning_skips_abstract_and_open_generic_types()
    {
        var services = new ServiceCollection();

        HandlerRegistration.Register(services, [typeof(AbstractPingHandler), typeof(GenericNotificationHandler<>)], ServiceLifetime.Transient);

        Assert.Empty(services);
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
