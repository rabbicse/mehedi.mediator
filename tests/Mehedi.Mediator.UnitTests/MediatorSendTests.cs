namespace Mehedi.Mediator.UnitTests;

public sealed class MediatorSendTests
{
    [Fact]
    public async Task Send_returns_the_handler_response()
    {
        var mediator = new Mediator(new TestServiceProvider().Add<IRequestHandler<Ping, string>>(new PingHandler()));

        var response = await mediator.Send(new Ping("hello"));

        Assert.Equal("Pong: hello", response);
    }

    [Fact]
    public async Task Send_passes_the_cancellation_token_to_the_handler()
    {
        var handler = new PingHandler();
        var mediator = new Mediator(new TestServiceProvider().Add<IRequestHandler<Ping, string>>(handler));
        using var cts = new CancellationTokenSource();

        await mediator.Send(new Ping("x"), cts.Token);

        Assert.Equal(cts.Token, handler.ReceivedToken);
    }

    [Fact]
    public async Task Send_of_a_void_request_runs_the_handler_and_returns_Unit()
    {
        var handler = new DoWorkHandler();
        var mediator = new Mediator(new TestServiceProvider().Add<IRequestHandler<DoWork, Unit>>(handler));

        var result = await mediator.Send(new DoWork("job-1"));

        Assert.Equal(Unit.Value, result);
        Assert.Equal(["job-1"], handler.Done);
    }

    [Fact]
    public async Task Send_with_no_handler_throws_InvalidOperationException_naming_the_request()
    {
        var mediator = new Mediator(new TestServiceProvider());

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => mediator.Send(new Ping("x")));

        Assert.Contains(typeof(Ping).FullName!, ex.Message, StringComparison.Ordinal);
        Assert.Contains("IRequestHandler<Ping, String>", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Send_of_null_throws_ArgumentNullException()
    {
        var mediator = new Mediator(new TestServiceProvider());

        await Assert.ThrowsAsync<ArgumentNullException>(() => mediator.Send<string>(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => mediator.Send((object)null!));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Handler_exceptions_reach_the_caller_with_their_original_type(bool synchronously)
    {
        var mediator = new Mediator(new TestServiceProvider().Add<IRequestHandler<Fail, int>>(new FailHandler()));

        var ex = await Assert.ThrowsAsync<FormatException>(() => mediator.Send(new Fail(synchronously)));

        Assert.Equal(synchronously ? "sync failure" : "async failure", ex.Message);
    }

    [Fact]
    public async Task Behaviors_wrap_the_handler_in_registration_order()
    {
        var log = new CallLog();
        var services = new TestServiceProvider()
            .Add<IRequestHandler<Ping, string>>(new PingHandler(log))
            .Add<IPipelineBehavior<Ping, string>>(new RecordingBehavior<Ping, string>("outer", log))
            .Add<IPipelineBehavior<Ping, string>>(new RecordingBehavior<Ping, string>("inner", log));

        await new Mediator(services).Send(new Ping("x"));

        Assert.Equal(["outer:before", "inner:before", "handler", "inner:after", "outer:after"], log.Entries);
    }

    [Fact]
    public async Task A_behavior_can_short_circuit_the_handler()
    {
        var log = new CallLog();
        var services = new TestServiceProvider()
            .Add<IRequestHandler<Ping, string>>(new PingHandler(log))
            .Add<IPipelineBehavior<Ping, string>>(new ShortCircuitBehavior("cached"));

        var response = await new Mediator(services).Send(new Ping("x"));

        Assert.Equal("cached", response);
        Assert.Empty(log.Entries);
    }

    [Fact]
    public async Task Send_object_dispatches_by_run_time_type_and_boxes_the_response()
    {
        var mediator = new Mediator(new TestServiceProvider()
            .Add<IRequestHandler<Ping, string>>(new PingHandler())
            .Add<IRequestHandler<DoWork, Unit>>(new DoWorkHandler()));

        Assert.Equal("Pong: boxed", await mediator.Send((object)new Ping("boxed")));
        Assert.Equal(Unit.Value, await mediator.Send((object)new DoWork("w")));
    }

    [Fact]
    public async Task Send_object_rejects_types_that_are_not_requests()
    {
        var mediator = new Mediator(new TestServiceProvider());

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => mediator.Send(new NotARequest()));

        Assert.Contains("does not implement IRequest<T>", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Send_object_rejects_requests_with_an_ambiguous_response_type()
    {
        var mediator = new Mediator(new TestServiceProvider());

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => mediator.Send(new AmbiguousRequest()));

        Assert.Contains("more than once", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Send_through_a_covariant_request_type_still_reaches_the_handler()
    {
        var mediator = new Mediator(new TestServiceProvider().Add<IRequestHandler<Ping, string>>(new PingHandler()));
        IRequest<object> request = new Ping("covariant");

        var response = await mediator.Send(request);

        Assert.Equal("Pong: covariant", response);
    }

    [Fact]
    public async Task Repeated_sends_from_many_threads_are_safe()
    {
        var mediator = new Mediator(new TestServiceProvider().Add<IRequestHandler<Ping, string>>(new PingHandler()));

        var responses = await Task.WhenAll(Enumerable.Range(0, 500)
            .Select(i => Task.Run(() => mediator.Send(new Ping(i.ToString(System.Globalization.CultureInfo.InvariantCulture))))));

        Assert.Equal(Enumerable.Range(0, 500).Select(i => $"Pong: {i}"), responses);
    }

    [Fact]
    public void Constructor_rejects_null_arguments()
    {
        Assert.Throws<ArgumentNullException>(() => new Mediator(null!));
        Assert.Throws<ArgumentNullException>(() => new Mediator(new TestServiceProvider(), null!));
    }
}
