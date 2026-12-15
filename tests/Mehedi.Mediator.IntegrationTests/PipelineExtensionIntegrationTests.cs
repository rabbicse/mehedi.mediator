using Mehedi.Mediator.Behaviors;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Mehedi.Mediator.IntegrationTests;

/// <summary>Exception handlers, exception actions, processors, open generic notification handlers and the publisher type in a real container.</summary>
public sealed class PipelineExtensionIntegrationTests
{
    private static IHost BuildHost(Action<MediatorOptions>? configure = null, Action<IServiceCollection>? services = null)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Testing" });
        builder.Services.AddScoped<RequestContext>();
        builder.Services.AddSingleton<NotificationSink>();
        services?.Invoke(builder.Services);
        builder.Services.AddMediator(options =>
        {
            options.RegisterServicesFromAssemblyContaining<RequestContext>();
            options.Lifetime = ServiceLifetime.Scoped;
            configure?.Invoke(options);
        });
        builder.ConfigureContainer(new DefaultServiceProviderFactory(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true }));
        return builder.Build();
    }

    [Fact]
    public async Task A_scanned_exception_handler_turns_a_failure_into_a_response_and_actions_do_not_run_for_it()
    {
        using var host = BuildHost();
        await using var scope = host.Services.CreateAsyncScope();

        var result = await scope.ServiceProvider.GetRequiredService<ISender>().Send(new Withdraw(10m, 25m));

        Assert.Equal(new WithdrawResult(false, 10m), result);
        Assert.Equal(["handler", "declined:15"], scope.ServiceProvider.GetRequiredService<RequestContext>().Steps);
        Assert.DoesNotContain(host.Services.GetRequiredService<NotificationSink>().Received, e => e.StartsWith("failure:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task With_ApplyForAllExceptions_actions_also_see_handled_failures()
    {
        using var host = BuildHost(o => o.ExceptionActionStrategy = RequestExceptionActionStrategy.ApplyForAllExceptions);
        await using var scope = host.Services.CreateAsyncScope();

        await scope.ServiceProvider.GetRequiredService<ISender>().Send(new Withdraw(10m, 25m));

        Assert.Equal(
            ["failure:Withdraw:InsufficientFundsException:InsufficientFundsException"],
            host.Services.GetRequiredService<NotificationSink>().Received);
    }

    [Fact]
    public async Task An_open_generic_exception_action_runs_for_an_unhandled_failure_which_still_reaches_the_caller()
    {
        using var host = BuildHost();
        await using var scope = host.Services.CreateAsyncScope();

        await Assert.ThrowsAsync<InvalidDataException>(() => scope.ServiceProvider.GetRequiredService<ISender>().Send(new Explode()));

        // The container closes the open generic action for every exception type in the hierarchy, but it is one class:
        // it runs once, closed over the most specific type.
        Assert.Equal(
            ["failure:Explode:InvalidDataException:InvalidDataException"],
            host.Services.GetRequiredService<NotificationSink>().Received);
    }

    [Fact]
    public async Task Open_generic_processors_wrap_the_handler_inside_user_behaviors_order()
    {
        using var host = BuildHost(o => o
            .AddOpenRequestPreProcessor(typeof(StampRequest<>), ServiceLifetime.Scoped)
            .AddOpenRequestPostProcessor(typeof(RecordResponse<,>), ServiceLifetime.Scoped)
            .AddOpenBehavior(typeof(TransactionBehavior<,>), ServiceLifetime.Scoped));
        await using var scope = host.Services.CreateAsyncScope();

        await scope.ServiceProvider.GetRequiredService<ISender>().Send(new Withdraw(10m, 5m));

        Assert.Equal(["pre:Withdraw", "begin", "handler", "commit", "post:Withdraw"], scope.ServiceProvider.GetRequiredService<RequestContext>().Steps);
    }

    [Fact]
    public async Task An_open_generic_notification_handler_receives_every_notification_its_constraint_allows()
    {
        using var host = BuildHost();
        await using var scope = host.Services.CreateAsyncScope();
        var publisher = scope.ServiceProvider.GetRequiredService<IPublisher>();

        await publisher.Publish(new FundsDeposited(Guid.NewGuid(), 5m));
        await publisher.Publish(new CacheInvalidated("users"));

        Assert.Equal(["balance:5", "cache:users", "outbox:FundsDeposited"], host.Services.GetRequiredService<NotificationSink>().Received.Order());
    }

    [Fact]
    public async Task NotificationPublisherType_is_resolved_from_the_container_with_its_dependencies()
    {
        using var host = BuildHost(
            o => o.NotificationPublisherType = typeof(CountingPublisher),
            s => s.AddSingleton<PublishCounter>());
        await using var scope = host.Services.CreateAsyncScope();

        await scope.ServiceProvider.GetRequiredService<IPublisher>().Publish(new CacheInvalidated("k"));

        Assert.Equal(["CacheInvalidated"], host.Services.GetRequiredService<PublishCounter>().Published);
        Assert.Equal(["cache:k"], host.Services.GetRequiredService<NotificationSink>().Received);
    }

    [Fact]
    public async Task TypeEvaluator_excludes_scanned_handlers()
    {
        using var host = BuildHost(o => o.TypeEvaluator = t => t != typeof(DeclineOnInsufficientFunds));
        await using var scope = host.Services.CreateAsyncScope();

        await Assert.ThrowsAsync<InsufficientFundsException>(() => scope.ServiceProvider.GetRequiredService<ISender>().Send(new Withdraw(1m, 2m)));
    }

    [Fact]
    public async Task CreateStream_of_object_works_through_the_container()
    {
        using var host = BuildHost(o => o.AddOpenBehavior(typeof(TelemetryBehavior<,>)));
        await using var scope = host.Services.CreateAsyncScope();
        var items = new List<object?>();

        await foreach (var item in scope.ServiceProvider.GetRequiredService<ISender>().CreateStream((object)new ListNumbers(3)))
        {
            items.Add(item);
        }

        Assert.Equal([0, 1, 2], items);
    }
}
