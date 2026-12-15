using System.Diagnostics;
using System.Diagnostics.Metrics;
using Mehedi.Mediator.Behaviors;

namespace Mehedi.Mediator.UnitTests;

/// <summary>Pre/post-processors, exception handlers and actions, telemetry and CreateStream(object).</summary>
public sealed class PipelineExtensionTests
{
    private static TestServiceProvider WithBehaviors<TRequest, TResponse>(TestServiceProvider services, params Func<IServiceProvider, IPipelineBehavior<TRequest, TResponse>>[] behaviors)
        where TRequest : IRequest<TResponse>
    {
        foreach (var create in behaviors)
        {
            services.Add(create(services));
        }

        return services;
    }

    // ---- Pre/post-processors -------------------------------------------------------------------------------------------

    [Fact]
    public async Task Pre_and_post_processors_run_in_order_around_the_handler()
    {
        var log = new CallLog();
        var services = new TestServiceProvider()
            .Add<IRequestHandler<Ping, string>>(new PingHandler(log))
            .Add<IRequestPreProcessor<Ping>>(new RecordingPreProcessor("pre1", log))
            .Add<IRequestPreProcessor<Ping>>(new RecordingPreProcessor("pre2", log))
            .Add<IRequestPostProcessor<Ping, string>>(new RecordingPostProcessor("post1", log))
            .Add<IRequestPostProcessor<Ping, string>>(new RecordingPostProcessor("post2", log));
        WithBehaviors<Ping, string>(services,
            sp => new RequestPreProcessorBehavior<Ping, string>(Internal.Resolve.All<IRequestPreProcessor<Ping>>(sp)),
            sp => new RequestPostProcessorBehavior<Ping, string>(Internal.Resolve.All<IRequestPostProcessor<Ping, string>>(sp)));

        var response = await new Mediator(services).Send(new Ping("a"));

        Assert.Equal("Pong: a", response);
        Assert.Equal(["pre1", "pre2", "handler", "post1:Pong: a", "post2:Pong: a"], log.Entries);
    }

    [Fact]
    public async Task A_failing_pre_processor_stops_the_request_and_post_processors_do_not_see_failures()
    {
        var log = new CallLog();
        var services = new TestServiceProvider()
            .Add<IRequestHandler<Ping, string>>(new PingHandler(log))
            .Add<IRequestPreProcessor<Ping>>(new RecordingPreProcessor("pre", log, new InvalidOperationException("no")))
            .Add<IRequestPostProcessor<Ping, string>>(new RecordingPostProcessor("post", log));
        WithBehaviors<Ping, string>(services,
            sp => new RequestPreProcessorBehavior<Ping, string>(Internal.Resolve.All<IRequestPreProcessor<Ping>>(sp)),
            sp => new RequestPostProcessorBehavior<Ping, string>(Internal.Resolve.All<IRequestPostProcessor<Ping, string>>(sp)));

        await Assert.ThrowsAsync<InvalidOperationException>(() => new Mediator(services).Send(new Ping("a")));

        Assert.Equal(["pre"], log.Entries);
    }

    [Fact]
    public async Task Processor_behaviors_with_no_processors_pass_straight_through()
    {
        var pre = new RequestPreProcessorBehavior<Ping, string>([]);
        var post = new RequestPostProcessorBehavior<Ping, string>([]);
        var expected = Task.FromResult("x");

        Assert.Same(expected, pre.Handle(new Ping("a"), () => expected, default));
        Assert.Same(expected, post.Handle(new Ping("a"), () => expected, default));
        await expected;
    }

    // ---- Exception handlers -----------------------------------------------------------------------------------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_exception_handler_can_replace_a_failure_with_a_response(bool synchronously)
    {
        var services = new TestServiceProvider()
            .Add<IRequestHandler<Fail, int>>(new FailHandler())
            .Add<IRequestExceptionHandler<Fail, int, FormatException>>(new RecoveringHandler<FormatException>(-1));
        WithBehaviors<Fail, int>(services, sp => new RequestExceptionProcessorBehavior<Fail, int>(sp));

        Assert.Equal(-1, await new Mediator(services).Send(new Fail(synchronously)));
    }

    [Fact]
    public async Task Exception_handlers_run_most_specific_first_and_the_first_that_handles_wins()
    {
        var log = new CallLog();
        var services = new TestServiceProvider()
            .Add<IRequestHandler<Fail, int>>(new FailHandler())
            .Add<IRequestExceptionHandler<Fail, int, Exception>>(new RecoveringHandler<Exception>(2, log))
            .Add<IRequestExceptionHandler<Fail, int, SystemException>>(new ObserveSystemFailures(log))
            .Add<IRequestExceptionHandler<Fail, int, FormatException>>(new ObservingHandler<FormatException>(log))
            .Add<IRequestExceptionHandler<Fail, int, Exception>>(new RecoveringHandler<Exception>(3, log, "never"));
        WithBehaviors<Fail, int>(services, sp => new RequestExceptionProcessorBehavior<Fail, int>(sp));

        var response = await new Mediator(services).Send(new Fail(false));

        Assert.Equal(2, response);
        Assert.Equal(["observe:FormatException", "observe:SystemException", "recover:Exception"], log.Entries);
    }

    [Fact]
    public async Task An_unhandled_exception_is_rethrown_unchanged()
    {
        var log = new CallLog();
        var services = new TestServiceProvider()
            .Add<IRequestHandler<Fail, int>>(new FailHandler())
            .Add<IRequestExceptionHandler<Fail, int, FormatException>>(new ObservingHandler<FormatException>(log));
        WithBehaviors<Fail, int>(services, sp => new RequestExceptionProcessorBehavior<Fail, int>(sp));

        var ex = await Assert.ThrowsAsync<FormatException>(() => new Mediator(services).Send(new Fail(false)));

        Assert.Equal("async failure", ex.Message);
        Assert.Contains(nameof(FailHandler), ex.StackTrace, StringComparison.Ordinal);
        Assert.Equal(["observe:FormatException"], log.Entries);
    }

    [Fact]
    public async Task A_handler_class_registered_for_several_exception_types_runs_once()
    {
        var log = new CallLog();
        var handler = new MultiLevelHandler(log);
        var services = new TestServiceProvider()
            .Add<IRequestHandler<Fail, int>>(new FailHandler())
            .Add<IRequestExceptionHandler<Fail, int, FormatException>>(handler)
            .Add<IRequestExceptionHandler<Fail, int, Exception>>(handler);
        WithBehaviors<Fail, int>(services, sp => new RequestExceptionProcessorBehavior<Fail, int>(sp));

        await Assert.ThrowsAsync<FormatException>(() => new Mediator(services).Send(new Fail(false)));

        Assert.Equal(["multi"], log.Entries);
    }

    // ---- Exception actions ------------------------------------------------------------------------------------------

    [Fact]
    public async Task Exception_actions_all_run_most_specific_first_and_the_exception_is_rethrown()
    {
        var log = new CallLog();
        var services = new TestServiceProvider()
            .Add<IRequestHandler<Fail, int>>(new FailHandler())
            .Add<IRequestExceptionAction<Fail, Exception>>(new LogAnyFailure(log))
            .Add<IRequestExceptionAction<Fail, FormatException>>(new RecordingAction<FormatException>(log))
            .Add<IRequestExceptionAction<Fail, InvalidCastException>>(new RecordingAction<InvalidCastException>(log));
        WithBehaviors<Fail, int>(services, sp => new RequestExceptionActionProcessorBehavior<Fail, int>(sp));

        await Assert.ThrowsAsync<FormatException>(() => new Mediator(services).Send(new Fail(true)));

        Assert.Equal(["action:FormatException", "action:any"], log.Entries);
    }

    [Fact]
    public async Task A_generic_action_class_closed_for_several_exception_types_runs_once_for_the_most_specific()
    {
        // What the container produces for an open generic action: one closed type per exception type in the hierarchy.
        var log = new CallLog();
        var services = new TestServiceProvider()
            .Add<IRequestHandler<Fail, int>>(new FailHandler())
            .Add<IRequestExceptionAction<Fail, Exception>>(new RecordingAction<Exception>(log))
            .Add<IRequestExceptionAction<Fail, SystemException>>(new RecordingAction<SystemException>(log))
            .Add<IRequestExceptionAction<Fail, FormatException>>(new RecordingAction<FormatException>(log));
        WithBehaviors<Fail, int>(services, sp => new RequestExceptionActionProcessorBehavior<Fail, int>(sp));

        await Assert.ThrowsAsync<FormatException>(() => new Mediator(services).Send(new Fail(false)));

        Assert.Equal(["action:FormatException"], log.Entries);
    }

    [Fact]
    public async Task Exception_actions_do_not_run_when_the_request_succeeds()
    {
        var log = new CallLog();
        var services = new TestServiceProvider()
            .Add<IRequestHandler<Ping, string>>(new PingHandler())
            .Add<IRequestExceptionAction<Ping, Exception>>(new PingAction(log));
        WithBehaviors<Ping, string>(services, sp => new RequestExceptionActionProcessorBehavior<Ping, string>(sp));

        Assert.Equal("Pong: ok", await new Mediator(services).Send(new Ping("ok")));
        Assert.Empty(log.Entries);
    }

    // ---- Telemetry --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TelemetryBehavior_records_an_activity_and_a_duration_per_request()
    {
        var activities = new List<Activity>();
        var measurements = new List<(double Value, Dictionary<string, object?> Tags)>();
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == MediatorTelemetry.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a => { lock (activities) { activities.Add(a); } },
        };
        ActivitySource.AddActivityListener(activityListener);
        using var meterListener = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == MediatorTelemetry.MeterName)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            },
        };
        meterListener.SetMeasurementEventCallback<double>((_, value, tags, _) =>
        {
            lock (measurements)
            {
                measurements.Add((value, tags.ToArray().ToDictionary(t => t.Key, t => t.Value)));
            }
        });
        meterListener.Start();

        var services = new TestServiceProvider()
            .Add<IRequestHandler<Fail, int>>(new FailHandler())
            .Add<IPipelineBehavior<Fail, int>>(new TelemetryBehavior<Fail, int>());
        await Assert.ThrowsAsync<FormatException>(() => new Mediator(services).Send(new Fail(false)));

        Activity activity;
        lock (activities)
        {
            activity = Assert.Single(activities, a => a.OperationName == nameof(Fail));
        }

        Assert.Equal(ActivityStatusCode.Error, activity.Status);
        Assert.Equal(typeof(FormatException).FullName, activity.GetTagItem(MediatorTelemetry.ErrorTypeTag));
        lock (measurements)
        {
            var measurement = Assert.Single(measurements, m => Equals(m.Tags[MediatorTelemetry.RequestTypeTag], nameof(Fail)));
            Assert.Equal(typeof(FormatException).FullName, measurement.Tags[MediatorTelemetry.ErrorTypeTag]);
            Assert.True(measurement.Value >= 0);
        }
    }

    [Fact]
    public void TelemetryBehavior_with_no_listener_returns_the_inner_task_untouched()
    {
        var behavior = new TelemetryBehavior<DoWork, Unit>();
        var expected = Unit.Task;

        // No listener is subscribed to DoWork in this assembly's tests, and none is enabled for the meter here.
        if (!new ActivitySource(MediatorTelemetry.ActivitySourceName).HasListeners())
        {
            Assert.Same(expected, behavior.Handle(new DoWork("x"), () => expected, default));
        }
    }

    // ---- CreateStream(object) ---------------------------------------------------------------------------------------

    [Fact]
    public async Task CreateStream_of_object_streams_boxed_items()
    {
        var mediator = new Mediator(new TestServiceProvider().Add<IStreamRequestHandler<CountTo, int>>(new CountToHandler()));
        var items = new List<object?>();

        await foreach (var item in mediator.CreateStream((object)new CountTo(3)))
        {
            items.Add(item);
        }

        Assert.Equal([1, 2, 3], items);
        Assert.Throws<ArgumentException>(() => mediator.CreateStream(new NotARequest()));
        Assert.Throws<ArgumentNullException>(() => mediator.CreateStream((object)null!));
    }

    [Fact]
    public void CreateStream_of_object_defaults_to_NotSupported_for_other_senders()
    {
        ISender sender = new LegacySender();

        Assert.Throws<NotSupportedException>(() => sender.CreateStream(new object()));
    }

    // ---- Test doubles -----------------------------------------------------------------------------------------------

    private sealed class RecordingPreProcessor(string name, CallLog log, Exception? toThrow = null) : IRequestPreProcessor<Ping>
    {
        public Task Process(Ping request, CancellationToken cancellationToken)
        {
            log.Add(name);
            return toThrow is null ? Task.CompletedTask : Task.FromException(toThrow);
        }
    }

    private sealed class RecordingPostProcessor(string name, CallLog log) : IRequestPostProcessor<Ping, string>
    {
        public Task Process(Ping request, string response, CancellationToken cancellationToken)
        {
            log.Add($"{name}:{response}");
            return Task.CompletedTask;
        }
    }

    private sealed class RecoveringHandler<TException>(int response, CallLog? log = null, string name = "recover")
        : IRequestExceptionHandler<Fail, int, TException>
        where TException : Exception
    {
        public Task Handle(Fail request, TException exception, RequestExceptionHandlerState<int> state, CancellationToken cancellationToken)
        {
            log?.Add($"{name}:{typeof(TException).Name}");
            state.SetHandled(response);
            return Task.CompletedTask;
        }
    }

    private sealed class ObservingHandler<TException>(CallLog log) : IRequestExceptionHandler<Fail, int, TException>
        where TException : Exception
    {
        public Task Handle(Fail request, TException exception, RequestExceptionHandlerState<int> state, CancellationToken cancellationToken)
        {
            log.Add($"observe:{typeof(TException).Name}");
            return Task.CompletedTask;
        }
    }

    private sealed class ObserveSystemFailures(CallLog log) : IRequestExceptionHandler<Fail, int, SystemException>
    {
        public Task Handle(Fail request, SystemException exception, RequestExceptionHandlerState<int> state, CancellationToken cancellationToken)
        {
            log.Add("observe:SystemException");
            return Task.CompletedTask;
        }
    }

    private sealed class LogAnyFailure(CallLog log) : IRequestExceptionAction<Fail, Exception>
    {
        public Task Execute(Fail request, Exception exception, CancellationToken cancellationToken)
        {
            log.Add("action:any");
            return Task.CompletedTask;
        }
    }

    private sealed class MultiLevelHandler(CallLog log)
        : IRequestExceptionHandler<Fail, int, FormatException>, IRequestExceptionHandler<Fail, int, Exception>
    {
        public Task Handle(Fail request, FormatException exception, RequestExceptionHandlerState<int> state, CancellationToken cancellationToken)
        {
            log.Add("multi");
            return Task.CompletedTask;
        }

        public Task Handle(Fail request, Exception exception, RequestExceptionHandlerState<int> state, CancellationToken cancellationToken)
        {
            log.Add("multi:base");
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingAction<TException>(CallLog log) : IRequestExceptionAction<Fail, TException>
        where TException : Exception
    {
        public Task Execute(Fail request, TException exception, CancellationToken cancellationToken)
        {
            log.Add($"action:{typeof(TException).Name}");
            return Task.CompletedTask;
        }
    }

    private sealed class PingAction(CallLog log) : IRequestExceptionAction<Ping, Exception>
    {
        public Task Execute(Ping request, Exception exception, CancellationToken cancellationToken)
        {
            log.Add("action");
            return Task.CompletedTask;
        }
    }

    /// <summary>An ISender written against 1.0, before CreateStream(object) existed.</summary>
    private sealed class LegacySender : ISender
    {
        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotImplementedException();

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();
    }
}
