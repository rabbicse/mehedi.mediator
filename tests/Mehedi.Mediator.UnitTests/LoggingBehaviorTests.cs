using Mehedi.Mediator.Behaviors;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace Mehedi.Mediator.UnitTests;

public sealed class LoggingBehaviorTests
{
    private static (LoggingBehavior<Ping, string> Behavior, FakeLogCollector Logs) Create(LogLevel minimum = LogLevel.Debug)
    {
        var collector = new FakeLogCollector();
        var logger = new FakeLogger<LoggingBehavior<Ping, string>>(collector);
        logger.ControlLevel(LogLevel.Trace, false);
        logger.ControlLevel(LogLevel.Debug, minimum <= LogLevel.Debug);
        return (new LoggingBehavior<Ping, string>(logger), collector);
    }

    [Fact]
    public async Task Logs_the_request_name_and_duration_at_debug()
    {
        var (behavior, logs) = Create();

        var response = await behavior.Handle(new Ping("secret"), () => Task.FromResult("ok"), CancellationToken.None);

        Assert.Equal("ok", response);
        var record = Assert.Single(logs.GetSnapshot());
        Assert.Equal(LogLevel.Debug, record.Level);
        Assert.StartsWith("Handled Ping in ", record.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", record.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Logs_and_rethrows_a_failure()
    {
        var (behavior, logs) = Create();

        await Assert.ThrowsAsync<TimeoutException>(
            () => behavior.Handle(new Ping("x"), () => throw new TimeoutException(), CancellationToken.None));

        Assert.Contains("Ping failed after", Assert.Single(logs.GetSnapshot()).Message, StringComparison.Ordinal);
        Assert.Contains(nameof(TimeoutException), logs.LatestRecord.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Logs_nothing_when_debug_is_disabled()
    {
        var (behavior, logs) = Create(LogLevel.Information);

        await behavior.Handle(new Ping("x"), () => Task.FromResult("ok"), CancellationToken.None);

        Assert.Empty(logs.GetSnapshot());
    }
}
