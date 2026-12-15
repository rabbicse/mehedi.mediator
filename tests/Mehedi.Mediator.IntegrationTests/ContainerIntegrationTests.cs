using Mehedi.Mediator.Behaviors;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace Mehedi.Mediator.IntegrationTests;

/// <summary>The mediator wired into a real generic host and Microsoft.Extensions.DependencyInjection container.</summary>
public sealed class ContainerIntegrationTests
{
    private static IHost BuildHost(Action<MediatorOptions>? configure = null)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Testing" });
        builder.Services.AddScoped<RequestContext>();
        builder.Services.AddSingleton<NotificationSink>();
        builder.Services.AddMediator(options =>
        {
            options.RegisterServicesFromAssemblyContaining<RequestContext>();
            options.Lifetime = ServiceLifetime.Scoped;
            configure?.Invoke(options);
        });
        // Fail fast on captive dependencies and unresolvable registrations, as Development does.
        builder.ConfigureContainer(new DefaultServiceProviderFactory(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true }));
        return builder.Build();
    }

    [Fact]
    public async Task Scanned_handlers_are_resolved_and_run_through_the_real_container()
    {
        using var host = BuildHost();
        await using var scope = host.Services.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        var id = await mediator.Send(new CreateAccount("ada", 10m));
        await mediator.Send(new CloseAccount(id));

        Assert.NotEqual(Guid.Empty, id);
        var context = scope.ServiceProvider.GetRequiredService<RequestContext>();
        Assert.Equal(["handler", $"closed:{id}"], context.Steps);
    }

    [Fact]
    public async Task ISender_and_IPublisher_are_the_scoped_mediator()
    {
        using var host = BuildHost();
        await using var scope = host.Services.CreateAsyncScope();

        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        Assert.Same(mediator, scope.ServiceProvider.GetRequiredService<ISender>());
        Assert.Same(mediator, scope.ServiceProvider.GetRequiredService<IPublisher>());
    }

    [Fact]
    public async Task Notification_handlers_published_from_a_handler_all_run()
    {
        using var host = BuildHost();
        await using var scope = host.Services.CreateAsyncScope();

        await scope.ServiceProvider.GetRequiredService<ISender>().Send(new CreateAccount("grace", 0m));

        var sink = host.Services.GetRequiredService<NotificationSink>();
        Assert.Equal(["audit:grace", "email:grace"], sink.Received.Order());
    }

    [Fact]
    public async Task Parallel_notification_publisher_configured_through_options_is_used()
    {
        var publisher = new ParallelNotificationPublisher();
        using var host = BuildHost(o => o.NotificationPublisher = publisher);
        await using var scope = host.Services.CreateAsyncScope();

        await scope.ServiceProvider.GetRequiredService<IPublisher>().Publish(new AccountOpened(Guid.NewGuid(), "linus"));

        Assert.Same(publisher, host.Services.GetRequiredService<INotificationPublisher>());
        Assert.Equal(2, host.Services.GetRequiredService<NotificationSink>().Received.Count);
    }

    [Fact]
    public async Task Behaviors_share_the_scope_with_the_handler_and_constrained_behaviors_only_apply_where_they_fit()
    {
        using var host = BuildHost(o => o
            .AddOpenBehavior(typeof(TracingBehavior<,>), ServiceLifetime.Scoped)
            .AddOpenBehavior(typeof(TransactionBehavior<,>), ServiceLifetime.Scoped));
        await using var scope = host.Services.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        var context = scope.ServiceProvider.GetRequiredService<RequestContext>();

        await sender.Send(new CreateAccount("ken", 1m));
        Assert.Equal(["trace:CreateAccount", "begin", "handler", "commit"], context.Steps);

        context.Steps.Clear();
        var scopeId = await sender.Send(new GetScopeId());
        Assert.Equal(["trace:GetScopeId"], context.Steps);
        Assert.Equal(context.ScopeId, scopeId);
    }

    [Fact]
    public async Task Each_scope_gets_its_own_scoped_dependencies()
    {
        using var host = BuildHost();
        await using var first = host.Services.CreateAsyncScope();
        await using var second = host.Services.CreateAsyncScope();

        var a = await first.ServiceProvider.GetRequiredService<ISender>().Send(new GetScopeId());
        var b = await second.ServiceProvider.GetRequiredService<ISender>().Send(new GetScopeId());

        Assert.NotEqual(a, b);
    }

    [Fact]
    public async Task Concurrent_requests_in_separate_scopes_do_not_interfere()
    {
        using var host = BuildHost(o => o.AddOpenBehavior(typeof(TransactionBehavior<,>), ServiceLifetime.Scoped));

        var results = await Task.WhenAll(Enumerable.Range(0, 200).Select(async i =>
        {
            await using var scope = host.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ISender>().Send(new CreateAccount($"user{i}", i));
            return scope.ServiceProvider.GetRequiredService<RequestContext>().Steps.ToArray();
        }));

        Assert.All(results, steps => Assert.Equal(["begin", "handler", "commit"], steps));
        Assert.Equal(400, host.Services.GetRequiredService<NotificationSink>().Received.Count);
    }

    [Fact]
    public async Task Streams_are_resolved_from_the_container()
    {
        using var host = BuildHost();
        await using var scope = host.Services.CreateAsyncScope();
        var items = new List<int>();

        await foreach (var item in scope.ServiceProvider.GetRequiredService<ISender>().CreateStream(new ListNumbers(5)))
        {
            items.Add(item);
        }

        Assert.Equal([0, 1, 2, 3, 4], items);
    }

    [Fact]
    public async Task Handler_failures_and_missing_handlers_surface_to_the_caller()
    {
        using var host = BuildHost();
        await using var scope = host.Services.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        await Assert.ThrowsAsync<InvalidDataException>(() => sender.Send(new Explode()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => sender.Send(new Unhandled()));
    }

    [Fact]
    public async Task LoggingBehavior_writes_through_the_host_logging_pipeline()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders().AddFakeLogging().SetMinimumLevel(LogLevel.Debug);
        builder.Services.AddScoped<RequestContext>();
        builder.Services.AddSingleton<NotificationSink>();
        builder.Services.AddMediator(o => o
            .RegisterServicesFromAssemblyContaining<RequestContext>()
            .AddOpenBehavior(typeof(LoggingBehavior<,>)));
        using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();

        await scope.ServiceProvider.GetRequiredService<ISender>().Send(new GetScopeId());

        var logs = host.Services.GetFakeLogCollector().GetSnapshot();
        Assert.Contains(logs, r => r.Level == LogLevel.Debug && r.Message.StartsWith("Handled GetScopeId in", StringComparison.Ordinal));
    }
}
