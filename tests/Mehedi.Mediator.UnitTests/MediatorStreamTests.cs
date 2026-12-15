namespace Mehedi.Mediator.UnitTests;

public sealed class MediatorStreamTests
{
    private static async Task<List<T>> ToListAsync<T>(IAsyncEnumerable<T> source)
    {
        var items = new List<T>();
        await foreach (var item in source)
        {
            items.Add(item);
        }

        return items;
    }

    [Fact]
    public async Task CreateStream_yields_the_handler_items()
    {
        var mediator = new Mediator(new TestServiceProvider().Add<IStreamRequestHandler<CountTo, int>>(new CountToHandler()));

        Assert.Equal([1, 2, 3], await ToListAsync(mediator.CreateStream(new CountTo(3))));
    }

    [Fact]
    public async Task Stream_behaviors_wrap_the_stream()
    {
        var mediator = new Mediator(new TestServiceProvider()
            .Add<IStreamRequestHandler<CountTo, int>>(new CountToHandler())
            .Add<IStreamPipelineBehavior<CountTo, int>>(new DoublingStreamBehavior()));

        Assert.Equal([2, 4, 6], await ToListAsync(mediator.CreateStream(new CountTo(3))));
    }

    [Fact]
    public async Task Cancelling_stops_the_stream()
    {
        var mediator = new Mediator(new TestServiceProvider().Add<IStreamRequestHandler<CountTo, int>>(new CountToHandler()));
        using var cts = new CancellationTokenSource();
        var seen = new List<int>();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var item in mediator.CreateStream(new CountTo(1_000), cts.Token))
            {
                seen.Add(item);
                if (item == 2)
                {
                    await cts.CancelAsync();
                }
            }
        });

        Assert.Equal([1, 2], seen);
    }

    [Fact]
    public void CreateStream_with_no_handler_throws_InvalidOperationException()
    {
        var mediator = new Mediator(new TestServiceProvider());

        Assert.Throws<InvalidOperationException>(() => mediator.CreateStream(new CountTo(1)));
    }

    [Fact]
    public void CreateStream_of_null_throws_ArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => new Mediator(new TestServiceProvider()).CreateStream<int>(null!));
    }

    [Fact]
    public async Task CreateStream_through_a_covariant_request_type_casts_each_item()
    {
        var mediator = new Mediator(new TestServiceProvider().Add<IStreamRequestHandler<Letters, string>>(new LettersHandler()));
        IStreamRequest<object> request = new Letters();

        Assert.Equal(["a", "b"], await ToListAsync(mediator.CreateStream(request)));
    }

    public sealed record Letters : IStreamRequest<string>;

    private sealed class LettersHandler : IStreamRequestHandler<Letters, string>
    {
        public IAsyncEnumerable<string> Handle(Letters request, CancellationToken cancellationToken)
            => new[] { "a", "b" }.AsAsyncStream();
    }
}

internal static class AsyncEnumerableTestExtensions
{
    public static async IAsyncEnumerable<T> AsAsyncStream<T>(this IEnumerable<T> source)
    {
        foreach (var item in source)
        {
            await Task.Yield();
            yield return item;
        }
    }
}
