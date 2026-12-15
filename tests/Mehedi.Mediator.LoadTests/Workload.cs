using System.Runtime.CompilerServices;

namespace Mehedi.Mediator.LoadTests;

// Scanned by the load tests: each request has exactly one handler.

/// <summary>Counts what ran, across every scope, so the tests can check that no work was lost or duplicated.</summary>
public sealed class Ledger
{
    private long _handled;
    private long _notified;
    private long _created;
    private long _disposed;
    private long _preProcessed;
    private long _recovered;

    public long Handled => Interlocked.Read(ref _handled);
    public long Notified => Interlocked.Read(ref _notified);
    public long Created => Interlocked.Read(ref _created);
    public long Disposed => Interlocked.Read(ref _disposed);
    public long PreProcessed => Interlocked.Read(ref _preProcessed);
    public long Recovered => Interlocked.Read(ref _recovered);

    public void Handle() => Interlocked.Increment(ref _handled);
    public void Notify() => Interlocked.Increment(ref _notified);
    public void Create() => Interlocked.Increment(ref _created);
    public void Dispose() => Interlocked.Increment(ref _disposed);
    public void PreProcess() => Interlocked.Increment(ref _preProcessed);
    public void Recover() => Interlocked.Increment(ref _recovered);
}

/// <summary>Per-scope state: proves each request sees its own scope even under heavy concurrency.</summary>
public sealed class ScopeState
{
    public Guid Id { get; } = Guid.NewGuid();
}

public sealed record Transfer(int Id, decimal Amount) : IRequest<TransferReceipt>;

public sealed record TransferReceipt(int Id, Guid ScopeId);

public sealed record TransferCompleted(int Id);

public sealed record Divide(int Dividend, int Divisor) : IRequest<int>;

public sealed record CountUp(int Count) : IStreamRequest<int>;

/// <summary>Scoped and disposable: the container must dispose every instance it creates, under load too.</summary>
public sealed class TransferHandler(Ledger ledger, ScopeState scope, IPublisher publisher) : IRequestHandler<Transfer, TransferReceipt>, IDisposable
{
    private readonly bool _created = Create(ledger);

    public async Task<TransferReceipt> Handle(Transfer request, CancellationToken cancellationToken)
    {
        ledger.Handle();
        if (request.Id % 4 == 0)
        {
            await Task.Yield();
        }

        await publisher.Publish(new TransferCompleted(request.Id), cancellationToken);
        return new TransferReceipt(request.Id, scope.Id);
    }

    public void Dispose()
    {
        if (_created)
        {
            ledger.Dispose();
        }
    }

    private static bool Create(Ledger ledger)
    {
        ledger.Create();
        return true;
    }
}

public sealed class NotifyLedger(Ledger ledger) : INotificationHandler<TransferCompleted>
{
    public Task Handle(TransferCompleted notification, CancellationToken cancellationToken)
    {
        ledger.Notify();
        return Task.CompletedTask;
    }
}

public sealed class NotifyLedgerAgain(Ledger ledger) : INotificationHandler<TransferCompleted>
{
    public async Task Handle(TransferCompleted notification, CancellationToken cancellationToken)
    {
        if (notification.Id % 3 == 0)
        {
            await Task.Yield();
        }

        ledger.Notify();
    }
}

public sealed class DivideHandler : IRequestHandler<Divide, int>
{
    public Task<int> Handle(Divide request, CancellationToken cancellationToken) => Task.FromResult(request.Dividend / request.Divisor);
}

/// <summary>Recovers from division by zero with -1, so failures under load are a normal, handled path.</summary>
public sealed class RecoverFromDivideByZero(Ledger ledger) : IRequestExceptionHandler<Divide, int, DivideByZeroException>
{
    public Task Handle(Divide request, DivideByZeroException exception, RequestExceptionHandlerState<int> state, CancellationToken cancellationToken)
    {
        ledger.Recover();
        state.SetHandled(-1);
        return Task.CompletedTask;
    }
}

public sealed class CountPreProcessed<TRequest>(Ledger ledger) : IRequestPreProcessor<TRequest>
    where TRequest : notnull
{
    public Task Process(TRequest request, CancellationToken cancellationToken)
    {
        ledger.PreProcess();
        return Task.CompletedTask;
    }
}

public sealed class CountUpHandler : IStreamRequestHandler<CountUp, int>
{
    public async IAsyncEnumerable<int> Handle(CountUp request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        for (var i = 0; i < request.Count; i++)
        {
            if (i % 16 == 0)
            {
                await Task.Yield();
            }

            yield return i;
        }
    }
}

public sealed class PassThrough<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    public Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken) => next();
}

/// <summary>Many distinct request types, to race the first dispatch of each (the wrapper cache) across threads.</summary>
public sealed record Probe<TTag>(int Value) : IRequest<string>;

public sealed class ProbeHandler<TTag> : IRequestHandler<Probe<TTag>, string>
{
    public Task<string> Handle(Probe<TTag> request, CancellationToken cancellationToken) => Task.FromResult($"{typeof(TTag).Name}:{request.Value}");
}
