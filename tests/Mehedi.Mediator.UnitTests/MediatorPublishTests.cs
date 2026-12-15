namespace Mehedi.Mediator.UnitTests;

public sealed class MediatorPublishTests
{
    [Fact]
    public async Task Publish_invokes_every_handler_in_registration_order()
    {
        var log = new CallLog();
        var services = new TestServiceProvider()
            .Add<INotificationHandler<OrderPlaced>>(new RecordingNotificationHandler<OrderPlaced>("email", log))
            .Add<INotificationHandler<OrderPlaced>>(new RecordingNotificationHandler<OrderPlaced>("audit", log));

        await new Mediator(services).Publish(new OrderPlaced(1));

        Assert.Equal(["email", "audit"], log.Entries);
    }

    [Fact]
    public async Task Publish_with_no_handlers_does_nothing()
    {
        await new Mediator(new TestServiceProvider()).Publish(new OrderPlaced(1));
    }

    [Fact]
    public async Task Publish_dispatches_by_run_time_type_when_called_as_object()
    {
        var log = new CallLog();
        var services = new TestServiceProvider()
            .Add<INotificationHandler<OrderPlaced>>(new RecordingNotificationHandler<OrderPlaced>("handled", log));
        object notification = new OrderPlaced(7);

        await new Mediator(services).Publish(notification);

        Assert.Equal(["handled"], log.Entries);
    }

    [Fact]
    public async Task One_failing_handler_does_not_stop_the_others_and_its_exception_is_rethrown_as_is()
    {
        var log = new CallLog();
        var services = new TestServiceProvider()
            .Add<INotificationHandler<OrderPlaced>>(new RecordingNotificationHandler<OrderPlaced>("first", log, new TimeoutException("boom")))
            .Add<INotificationHandler<OrderPlaced>>(new RecordingNotificationHandler<OrderPlaced>("second", log));

        var ex = await Assert.ThrowsAsync<TimeoutException>(() => new Mediator(services).Publish(new OrderPlaced(1)));

        Assert.Equal("boom", ex.Message);
        Assert.Equal(["first", "second"], log.Entries);
    }

    [Fact]
    public async Task Several_failing_handlers_are_reported_together_in_an_AggregateException()
    {
        var log = new CallLog();
        var services = new TestServiceProvider()
            .Add<INotificationHandler<OrderPlaced>>(new RecordingNotificationHandler<OrderPlaced>("a", log, new TimeoutException()))
            .Add<INotificationHandler<OrderPlaced>>(new RecordingNotificationHandler<OrderPlaced>("b", log, new FormatException()));

        var ex = await Assert.ThrowsAsync<AggregateException>(() => new Mediator(services).Publish(new OrderPlaced(1)));

        Assert.Collection(ex.InnerExceptions,
            e => Assert.IsType<TimeoutException>(e),
            e => Assert.IsType<FormatException>(e));
    }

    [Fact]
    public async Task Publish_uses_the_injected_notification_publisher()
    {
        var publisher = new CountingPublisher();
        var services = new TestServiceProvider()
            .Add<INotificationHandler<OrderPlaced>>(new RecordingNotificationHandler<OrderPlaced>("x", new CallLog()));

        await new Mediator(services, publisher).Publish(new OrderPlaced(1));

        Assert.Equal(1, publisher.HandlerCount);
    }

    [Fact]
    public async Task Publish_of_null_throws_ArgumentNullException()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => new Mediator(new TestServiceProvider()).Publish<object>(null!));
    }

    private sealed class CountingPublisher : INotificationPublisher
    {
        public int HandlerCount { get; private set; }

        public Task Publish(IReadOnlyList<NotificationHandlerExecutor> handlerExecutors, object notification, CancellationToken cancellationToken)
        {
            HandlerCount = handlerExecutors.Count;
            return Task.CompletedTask;
        }
    }
}
