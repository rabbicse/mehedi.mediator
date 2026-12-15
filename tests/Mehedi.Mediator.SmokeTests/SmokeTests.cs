using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;

namespace Mehedi.Mediator.SmokeTests;

/// <summary>
/// Fast "is it alive" checks: one happy path per feature. They run against the source by default, and in the release
/// pipeline against the packed .nupkg before it is pushed, so a broken package never reaches NuGet.
/// </summary>
[Trait("Category", "Smoke")]
public sealed class SmokeTests
{
    private static readonly IServiceProvider Services = new ServiceCollection()
        .AddMediator(typeof(SmokeTests).Assembly)
        .BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

    [Fact]
    public void The_mediator_resolves()
    {
        Assert.IsType<Mediator>(Services.GetRequiredService<IMediator>());
    }

    [Fact]
    public async Task A_request_round_trips()
    {
        Assert.Equal(42, await Services.GetRequiredService<ISender>().Send(new Answer()));
    }

    [Fact]
    public async Task A_notification_is_delivered()
    {
        var notification = new Ping();

        await Services.GetRequiredService<IPublisher>().Publish(notification);

        Assert.True(notification.Received);
    }

    [Fact]
    public async Task A_stream_yields_items()
    {
        var count = 0;
        await foreach (var _ in Services.GetRequiredService<ISender>().CreateStream(new Three()))
        {
            count++;
        }

        Assert.Equal(3, count);
    }

    [Fact]
    public void The_loaded_assembly_is_the_expected_build()
    {
        var expected = typeof(SmokeTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == "SmokePackageVersion").Value;
        var actual = typeof(IMediator).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

        Assert.Equal("Mehedi.Mediator", typeof(IMediator).Assembly.GetName().Name);
        if (!string.IsNullOrEmpty(expected))
        {
            // Package build: the informational version is "<version>+<commit>".
            Assert.StartsWith(expected, actual, StringComparison.Ordinal);
        }
    }

    public sealed record Answer : IRequest<int>;

    public sealed class AnswerHandler : IRequestHandler<Answer, int>
    {
        public Task<int> Handle(Answer request, CancellationToken cancellationToken) => Task.FromResult(42);
    }

    public sealed class Ping
    {
        public bool Received { get; set; }
    }

    public sealed class PingHandler : INotificationHandler<Ping>
    {
        public Task Handle(Ping notification, CancellationToken cancellationToken)
        {
            notification.Received = true;
            return Task.CompletedTask;
        }
    }

    public sealed record Three : IStreamRequest<int>;

    public sealed class ThreeHandler : IStreamRequestHandler<Three, int>
    {
        public async IAsyncEnumerable<int> Handle(Three request, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            for (var i = 0; i < 3; i++)
            {
                await Task.Yield();
                yield return i;
            }
        }
    }
}
