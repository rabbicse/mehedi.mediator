namespace Mehedi.Mediator.UnitTests;

public sealed class NotificationPublisherTests
{
    private static NotificationHandlerExecutor Executor(Func<Task> body)
        => new(new object(), (_, _) => body());

    [Fact]
    public async Task Sequential_publisher_waits_for_each_handler_before_starting_the_next()
    {
        var log = new CallLog();
        NotificationHandlerExecutor[] executors =
        [
            Executor(async () => { log.Add("1:start"); await Task.Delay(20); log.Add("1:end"); }),
            Executor(() => { log.Add("2"); return Task.CompletedTask; }),
        ];

        await new SequentialNotificationPublisher().Publish(executors, new object(), CancellationToken.None);

        Assert.Equal(["1:start", "1:end", "2"], log.Entries);
    }

    [Fact]
    public async Task Parallel_publisher_runs_handlers_concurrently()
    {
        // Each handler waits for the other to start: this only completes if both run at the same time.
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        NotificationHandlerExecutor[] executors =
        [
            Executor(async () => { firstStarted.SetResult(); await secondStarted.Task; }),
            Executor(async () => { secondStarted.SetResult(); await firstStarted.Task; }),
        ];

        var publish = new ParallelNotificationPublisher().Publish(executors, new object(), CancellationToken.None);

        Assert.Same(publish, await Task.WhenAny(publish, Task.Delay(TimeSpan.FromSeconds(5))));
        await publish;
    }

    [Fact]
    public async Task Parallel_publisher_rethrows_a_single_failure_as_is_even_when_thrown_synchronously()
    {
        var ran = false;
        NotificationHandlerExecutor[] executors =
        [
            Executor(() => throw new TimeoutException("sync")),
            Executor(() => { ran = true; return Task.CompletedTask; }),
        ];

        await Assert.ThrowsAsync<TimeoutException>(
            () => new ParallelNotificationPublisher().Publish(executors, new object(), CancellationToken.None));
        Assert.True(ran);
    }

    [Fact]
    public async Task Parallel_publisher_aggregates_every_failure()
    {
        NotificationHandlerExecutor[] executors =
        [
            Executor(() => Task.FromException(new TimeoutException())),
            Executor(() => Task.FromException(new FormatException())),
        ];

        var ex = await Assert.ThrowsAsync<AggregateException>(
            () => new ParallelNotificationPublisher().Publish(executors, new object(), CancellationToken.None));

        Assert.Equal(2, ex.InnerExceptions.Count);
    }

    [Fact]
    public async Task Publishers_accept_an_empty_handler_list()
    {
        await new SequentialNotificationPublisher().Publish([], new object(), CancellationToken.None);
        await new ParallelNotificationPublisher().Publish([], new object(), CancellationToken.None);
    }
}
