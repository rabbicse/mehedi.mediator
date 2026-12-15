using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using Mehedi.Mediator;
using Mehedi.Mediator.Benchmarks;
using Microsoft.Extensions.DependencyInjection;

// dotnet run -c Release --project benchmarks/Mehedi.Mediator.Benchmarks -- --filter *            (all BenchmarkDotNet suites)
// dotnet run -c Release --project benchmarks/Mehedi.Mediator.Benchmarks -- --filter *MediatR*      (head-to-head with MediatR)
// dotnet run -c Release --project benchmarks/Mehedi.Mediator.Benchmarks -- load [seconds] [workers] (multi-threaded load test)
if (args.Length > 0 && args[0] == "load")
{
    return await Mehedi.Mediator.Benchmarks.Comparison.LoadComparison.Run(args);
}

BenchmarkSwitcher.FromAssembly(typeof(DispatchBenchmarks).Assembly).Run(args);
return 0;

namespace Mehedi.Mediator.Benchmarks
{
    public sealed record Ping(int Value) : IRequest<int>;

    public sealed class PingHandler : IRequestHandler<Ping, int>
    {
        public Task<int> Handle(Ping request, CancellationToken cancellationToken) => Task.FromResult(request.Value + 1);
    }

    public sealed record Pinged(int Value);

    public sealed class FirstPingedHandler : INotificationHandler<Pinged>
    {
        public Task Handle(Pinged notification, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    public sealed class SecondPingedHandler : INotificationHandler<Pinged>
    {
        public Task Handle(Pinged notification, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    public sealed class PassThroughBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
        where TRequest : IRequest<TResponse>
    {
        public Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken) => next();
    }

    [MemoryDiagnoser]
    public class DispatchBenchmarks
    {
        private static readonly Ping Request = new(41);
        private static readonly Pinged Notification = new(1);

        private IMediator _mediator = null!;
        private ReflectionBaselineMediator _baseline = null!;

        /// <summary>Number of pass-through pipeline behaviors around the handler.</summary>
        [Params(0, 2)]
        public int Behaviors { get; set; }

        [GlobalSetup]
        public void Setup()
        {
            var services = new ServiceCollection()
                .AddMediator(o => o.RegisterServicesFromAssemblyContaining<DispatchBenchmarks>());
            // Registered directly, not with AddOpenBehavior (which de-duplicates), so the same behavior runs N times.
            for (var i = 0; i < Behaviors; i++)
            {
                services.AddTransient(typeof(IPipelineBehavior<,>), typeof(PassThroughBehavior<,>));
            }

            var provider = services.BuildServiceProvider();
            _mediator = provider.GetRequiredService<IMediator>();
            _baseline = new ReflectionBaselineMediator(provider);
        }

        [Benchmark(Baseline = true, Description = "Send (reflection baseline)")]
        public Task<int> SendBaseline() => _baseline.Send(Request);

        [Benchmark(Description = "Send (Mehedi.Mediator)")]
        public Task<int> Send() => _mediator.Send(Request);

        [Benchmark(Description = "Publish 2 handlers (reflection baseline)")]
        public Task PublishBaseline() => _baseline.Publish(Notification);

        [Benchmark(Description = "Publish 2 handlers (Mehedi.Mediator)")]
        public Task Publish() => _mediator.Publish(Notification);
    }
}
