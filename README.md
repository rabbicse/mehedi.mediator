<p align="center">
  <img src="https://raw.githubusercontent.com/rabbicse/mehedi.mediator/master/assets/logo/banner.png" alt="Mehedi.Mediator" width="760">
</p>

<p align="center">
  <a href="https://github.com/rabbicse/mehedi.mediator/actions/workflows/build.yml"><img src="https://github.com/rabbicse/mehedi.mediator/actions/workflows/build.yml/badge.svg" alt="Build"></a>
  <a href="https://www.nuget.org/packages/Mehedi.Mediator/"><img src="https://img.shields.io/nuget/v/Mehedi.Mediator" alt="NuGet"></a>
  <a href="https://www.nuget.org/packages/Mehedi.Mediator/"><img src="https://img.shields.io/nuget/dt/Mehedi.Mediator" alt="Downloads"></a>
</p>

# Mehedi.Mediator

A fast in-process mediator for .NET 8 and .NET 10 with a MediatR-style API and no license key. It sends commands and
queries to a single handler, publishes notifications to many handlers, streams results with `IAsyncEnumerable<T>`, and
runs ordered pipeline behaviors, pre/post-processors and exception handlers around each request. Handlers are resolved
through `Microsoft.Extensions.DependencyInjection`.

It has two dependencies, both abstractions packages: `Microsoft.Extensions.DependencyInjection.Abstractions` and
`Microsoft.Extensions.Logging.Abstractions`.

## Why Mehedi.Mediator

- **Familiar.** The same names as MediatR: `IRequest<T>`, `IRequestHandler<,>`, `INotificationHandler<>`,
  `IPipelineBehavior<,>`, pre/post-processors, exception handlers and actions, `ISender`, `IPublisher`. Most code moves
  over by changing `using` directives. See [Migrating from MediatR](docs/migrating-from-mediatr.md).
- **No license key.** From version 13, MediatR in production needs a paid license key, or acceptance of the reciprocal
  RPL-1.5 terms, for organizations with over $5M annual revenue or over $10M outside funding, for government agencies,
  and for universities' institutional software ([their FAQ](https://luckypennysoftware.com/faq)). This package has no
  license check and logs nothing at run time.
- **Fast.** Against MediatR 15 on the same container: `Send` is up to 24% faster, `Publish` 2–10× faster, startup
  over 30× faster, and allocations are lower in every case measured. See [Performance](#performance).
- **Safe by default.** Every notification handler runs even when one fails, and you get all the failures. Two handlers
  for one request fail at startup instead of one silently winning.
- **Observable.** An opt-in OpenTelemetry behavior traces every request and records its duration.

## Install

```bash
dotnet add package Mehedi.Mediator
```

## Quick start

```csharp
using Mehedi.Mediator;

builder.Services.AddMediator(typeof(Program).Assembly);

public sealed record GetUser(int Id) : IRequest<UserDto>;

public sealed class GetUserHandler(AppDb db) : IRequestHandler<GetUser, UserDto>
{
    public async Task<UserDto> Handle(GetUser request, CancellationToken cancellationToken)
        => await db.Users.FindAsync([request.Id], cancellationToken) ?? throw new NotFoundException();
}

app.MapGet("/users/{id}", (int id, ISender sender, CancellationToken ct) => sender.Send(new GetUser(id), ct));
```

Inject `ISender` to send requests, `IPublisher` to publish notifications, or `IMediator` for both.

## Features

### Requests: commands and queries

A request has exactly one handler. A request with no result implements `IRequest`, and its handler implements
`IRequestHandler<TRequest>` with a plain `Task` method. Internally it is an `IRequest<Unit>`, so it runs through the same
pipeline as typed requests.

```csharp
public sealed record DeleteUser(int Id) : IRequest;

public sealed class DeleteUserHandler(AppDb db) : IRequestHandler<DeleteUser>
{
    public async Task Handle(DeleteUser request, CancellationToken cancellationToken) { /* ... */ }
}

await sender.Send(new DeleteUser(42));
```

When the request type is only known at run time, for example a command read back from a job queue, use
`Send(object)`. It returns the response boxed, or `Unit.Value` for a request with no result:

```csharp
object command = JsonSerializer.Deserialize(payload, Type.GetType(typeName)!)!;
object? result = await sender.Send(command, ct);
```

`CreateStream(object)` does the same for stream requests, and yields each item boxed.

### Notifications

Any type can be a notification: no marker interface is required, so your domain events don't need to depend on this
library. Every `INotificationHandler<T>` registered for the notification's **run-time type** is called.

```csharp
public sealed record UserRegistered(int Id, string Email);

public sealed class SendWelcomeEmail : INotificationHandler<UserRegistered> { /* ... */ }
public sealed class AddToCrm : INotificationHandler<UserRegistered> { /* ... */ }

await publisher.Publish(new UserRegistered(42, "ada@example.com"));
```

The notification publisher decides how the handlers run:

| Publisher | Behavior |
|---|---|
| `SequentialNotificationPublisher` (default) | One after another, in registration order. Every handler runs even if an earlier one throws. |
| `ParallelNotificationPublisher` | All at once, completing when every handler has finished. Use it only if your handlers are safe to run concurrently (a shared scoped `DbContext` is not). |
| Your own `INotificationPublisher` | For example fire-and-forget, or publishing to a background queue. |

With either built-in publisher, a single failure is rethrown with its original type and stack trace. When several
handlers fail, you get one `AggregateException` that holds all of their exceptions.

```csharp
services.AddMediator(o =>
{
    o.RegisterServicesFromAssemblyContaining<Program>();
    o.NotificationPublisher = new ParallelNotificationPublisher();
});
```

### Streaming requests

```csharp
public sealed record ExportOrders(DateOnly From) : IStreamRequest<OrderRow>;

public sealed class ExportOrdersHandler(AppDb db) : IStreamRequestHandler<ExportOrders, OrderRow>
{
    public IAsyncEnumerable<OrderRow> Handle(ExportOrders request, CancellationToken cancellationToken)
        => db.Orders.Where(o => o.Date >= request.From).Select(o => new OrderRow(o.Id, o.Total)).AsAsyncEnumerable();
}

await foreach (var row in sender.CreateStream(new ExportOrders(from), ct)) { /* ... */ }
```

ASP.NET Core serializes an `IAsyncEnumerable<T>` returned from an endpoint as a JSON array while the items are produced.
Stream behaviors (`IStreamPipelineBehavior<TRequest, TResponse>`) can wrap, filter or transform the stream.

### Pipeline behaviors

Behaviors run around the handler, for cross-cutting concerns such as validation, logging, transactions and caching.
They are **not** found by assembly scanning, because their order matters. Register them in the order you want: the first
one is the outermost.

```csharp
services.AddMediator(o =>
{
    o.RegisterServicesFromAssemblyContaining<Program>();
    o.AddOpenBehavior(typeof(LoggingBehavior<,>));      // 1st: outermost
    o.AddOpenBehavior(typeof(ValidationBehavior<,>));   // 2nd
    o.AddOpenBehavior(typeof(TransactionBehavior<,>));  // 3rd: closest to the handler
    o.AddBehavior<CacheUserBehavior>();                 // closed: only for one request type
});
```

A generic constraint limits an open behavior to some requests. For example,
`where TRequest : IRequest<TResponse>, ICommand` makes the container skip the behavior for queries.

The library ships one behavior, `Mehedi.Mediator.Behaviors.LoggingBehavior<,>`, which you have to opt into. It logs each
request's name and duration at `Debug`, and failures with their exception type. It never logs the request itself, which
may contain personal data.

### Pre-processors and post-processors

Pre-processors run before the handler and post-processors after it, in the order you add them. Use them when a full
behavior is more than you need.

```csharp
public sealed class StampTenant<TRequest>(ITenant tenant) : IRequestPreProcessor<TRequest> where TRequest : ITenantScoped
{
    public Task Process(TRequest request, CancellationToken cancellationToken) { request.TenantId = tenant.Id; return Task.CompletedTask; }
}

services.AddMediator(o =>
{
    o.RegisterServicesFromAssemblyContaining<Program>();
    o.AddOpenRequestPreProcessor(typeof(StampTenant<>));
    o.AddRequestPostProcessor<AuditCompletion>();   // IRequestPostProcessor<CompleteTodo, bool>
});
```

Set `AutoRegisterRequestProcessors = true` to find processors by scanning instead. They don't run for stream requests.

### Exception handlers and actions

An exception handler can recover from a failure by supplying the response to return. An exception action runs a side
effect such as alerting, and the exception is rethrown afterwards. Both are found by scanning.

```csharp
public sealed class NotFoundAsNull : IRequestExceptionHandler<GetOrder, OrderDto?, OrderNotFoundException>
{
    public Task Handle(GetOrder request, OrderNotFoundException exception, RequestExceptionHandlerState<OrderDto?> state, CancellationToken ct)
    {
        state.SetHandled(null);
        return Task.CompletedTask;
    }
}

public sealed class AlertOnFailure<TRequest, TException>(IAlerts alerts) : IRequestExceptionAction<TRequest, TException>
    where TRequest : notnull where TException : Exception
{
    public Task Execute(TRequest request, TException exception, CancellationToken ct) => alerts.Raise(typeof(TRequest).Name, exception);
}
```

Handlers for the exception's own type run first, then those for each base type. The first handler that calls `SetHandled`
wins. By default, actions run only for failures that no handler recovered from; set
`ExceptionActionStrategy = RequestExceptionActionStrategy.ApplyForAllExceptions` to run them for every failure. Each
class runs at most once per failure, even an open generic one like `AlertOnFailure<,>`.

The pipeline is built in this order, outermost first: exception actions, exception handlers, pre-processors,
post-processors, then your behaviors. Each built-in step exists only when something uses it, so a plain `Send` pays
nothing for them. To put one elsewhere, add it yourself with `AddOpenBehavior(typeof(RequestPreProcessorBehavior<,>))`,
and it keeps that position.

### One handler for many notifications

An open generic notification handler is registered by scanning, and the container calls it for every notification its
constraints allow. This is useful for an outbox, auditing or metrics across all domain events:

```csharp
public sealed class Outbox<TEvent>(OutboxStore store) : INotificationHandler<TEvent> where TEvent : IDomainEvent
{
    public Task Handle(TEvent notification, CancellationToken ct) => store.Add(notification, ct);
}
```

### OpenTelemetry

`TelemetryBehavior<,>` starts an `Activity` for each request and records the `mediator.request.duration` histogram, in
seconds, tagged with `mediator.request.type` and, on failure, `error.type`. It never records the request itself. When
nothing listens, it costs one check.

```csharp
services.AddMediator(o => o.RegisterServicesFromAssemblyContaining<Program>().AddOpenBehavior(typeof(TelemetryBehavior<,>)));

services.AddOpenTelemetry()
    .WithTracing(t => t.AddSource(MediatorTelemetry.ActivitySourceName))
    .WithMetrics(m => m.AddMeter(MediatorTelemetry.MeterName));
```

### Registration options

| Option | Default | |
|---|---|---|
| `RegisterServicesFromAssembly(...)` and its variants | none | Assemblies scanned for request, stream and notification handlers. |
| `Lifetime` | `Transient` | Lifetime of the handlers and the mediator. Use `Scoped` when handlers use scoped services such as a `DbContext`. |
| `NotificationPublisher` | `SequentialNotificationPublisher` | See [Notifications](#notifications). |
| `NotificationPublisherType` | none | A publisher type resolved from the container, so it can have dependencies. Overrides `NotificationPublisher`. |
| `AddOpenBehavior(type, lifetime)` / `AddOpenBehaviors` / `AddBehavior<T>` / `AddBehavior(type)` | none | Pipeline and stream behaviors, in order. |
| `AddRequestPreProcessor<T>` / `AddOpenRequestPreProcessor(type)` and the post-processor equivalents | none | Processors, in order. |
| `AutoRegisterRequestProcessors` | `false` | Also find processors by scanning. |
| `ExceptionActionStrategy` | `ApplyForUnhandledExceptions` | Whether exception actions also run for failures a handler recovered from. |
| `TypeEvaluator` | none | A filter for scanned types: return `false` to skip a type. |

Registration rules:

- If a scanned assembly contains two handlers for the same request, `AddMediator` throws at startup rather than picking one.
- A request handler you register yourself **before** `AddMediator` overrides the scanned one, which is useful in tests.
- `AddMediator` is safe to call more than once. Nothing is registered twice.
- Abstract classes are skipped. Open generic notification handlers, exception handlers and exception actions are
  registered as open generics when their type parameters map one-to-one onto the interface. Open generic request
  handlers are skipped: register each closed type yourself.

## Performance

Measured with BenchmarkDotNet against MediatR 15.0.0, using identical handlers and the same Microsoft DI container
(Intel i7-10750H, .NET 10). Lower is better.

| Operation | MediatR | Mehedi.Mediator | Allocated (MediatR → ours) |
|---|---:|---:|---:|
| `Send`, no behaviors | 134 ns | 117 ns | 200 B → 136 B |
| `Send`, 2 behaviors | 463 ns | 344 ns | 584 B → 496 B |
| `Publish`, 2 handlers | 892 ns | 92 ns | 1,008 B → 88 B |
| `Publish`, 2 handlers, parallel | 732 ns | 287 ns | 1,368 B → 432 B |
| Stream of 10 items | 1,554 ns | 1,304 ns | 584 B → 504 B |
| New scope + `Send`, 2 behaviors | 1,100 ns | 712 ns | 1,040 B → 912 B |
| Register + build + first `Send` | 1,887 µs | 36 µs | 206 KB → 19 KB |

Under load, with 24 threads each running scope + `Send` + `Publish`, Mehedi.Mediator had 1.24× the throughput, 0.57×
the p99 latency and 0.65× the allocations. `Send(object)` and streams with behaviors are within noise of MediatR. In an
HTTP API the mediator is a tiny share of each request; the k6 load test there served about 1.2 million requests with
no failure on either library.

[docs/benchmarks.md](docs/benchmarks.md) has every case, the method and the commands to reproduce the numbers.

## Things to know

- **Handlers are resolved for the exact run-time type.** `Microsoft.Extensions.DependencyInjection` does not resolve
  handlers by variance, so an `INotificationHandler<BaseEvent>` is not called for a `DerivedEvent`.
- **Resolve the mediator from the scope your handlers need.** It resolves handlers from the `IServiceProvider` it was
  created with. In ASP.NET Core this happens automatically, because endpoints resolve services from the request scope.
- **Not Native AOT or trimming safe.** The first dispatch of each type uses `MakeGenericType`.
- **Exceptions are not wrapped.** A handler exception reaches the caller with its original type. A missing handler is
  an `InvalidOperationException` that names the handler interface to implement.

## Coming from MediatR

The concepts and names are the same, including pre/post-processors and exception handlers. The differences that need a
code change:

- Open behaviors need `where TRequest : IRequest<TResponse>`, and `next` takes no arguments, so call it as `next()`.
- Notifications don't implement `INotification`. Any type can be published.
- There is no `RegisterGenericHandlers`, no custom mediator type and no license key.

[Migrating from MediatR](docs/migrating-from-mediatr.md) has the step-by-step guide and a full feature comparison.

## Repository layout

```
src/Mehedi.Mediator                    the package
tests/Mehedi.Mediator.UnitTests        mediator, publishers, registration, logging; no DI container (net8.0 + net10.0)
tests/Mehedi.Mediator.IntegrationTests real generic host and DI container: scanning, scopes, behaviors, concurrency
tests/Mehedi.Mediator.FunctionalTests  the sample Web API over HTTP through WebApplicationFactory
tests/Mehedi.Mediator.EndToEndTests    packs the .nupkg into fresh net8/net10 apps; runs the sample as a real process
tests/Mehedi.Mediator.SmokeTests       one happy path per feature; runs against the source or a packed .nupkg
tests/Mehedi.Mediator.LoadTests        correctness under sustained concurrency: scopes, disposal, allocations, memory
samples/Mehedi.Mediator.Samples.WebApi minimal API: commands, queries, streams, notifications, validation, telemetry
benchmarks/Mehedi.Mediator.Benchmarks  BenchmarkDotNet against MediatR and the earlier design; threaded load comparison
loadtests/                             k6 HTTP load test: the same Web API on Mehedi.Mediator and on MediatR
docs/                                  migration guide and benchmark results
```

## Building and testing

You need the .NET 10 SDK. The .NET 8 runtime is also needed for the net8.0 test runs.

```bash
dotnet build Mehedi.Mediator.slnx
dotnet test  Mehedi.Mediator.slnx --filter "Category!=E2E"         # unit, integration, functional, smoke, load
dotnet test  tests/Mehedi.Mediator.EndToEndTests                   # packs the package, runs real processes (needs nuget.org)
dotnet test  tests/Mehedi.Mediator.UnitTests --filter "FullyQualifiedName~MediatorSendTests"

dotnet run -c Release --project benchmarks/Mehedi.Mediator.Benchmarks -- --filter "*MediatR*"   # vs MediatR
dotnet run -c Release --project benchmarks/Mehedi.Mediator.Benchmarks -- load 10                # threaded load vs MediatR
./loadtests/run.ps1                                                                              # k6 HTTP load test (needs k6)
```

Smoke-test a packed package rather than the source:

```bash
dotnet pack src/Mehedi.Mediator -c Release -o artifacts -p:Version=1.2.3
dotnet restore tests/Mehedi.Mediator.SmokeTests -p:SmokePackageVersion=1.2.3 -p:RestoreAdditionalProjectSources=$PWD/artifacts
dotnet test tests/Mehedi.Mediator.SmokeTests --no-restore -p:SmokePackageVersion=1.2.3
```

## Releasing

Releases are driven by tags. Push a tag such as `v1.2.0`, and `.github/workflows/publish.yml` will:

1. build and test the code,
2. pack the version from the tag,
3. smoke-test the packed `.nupkg` and run the end-to-end tests against it,
4. push it to NuGet with trusted publishing (no API key secret),
5. create a GitHub release.

```bash
git tag v1.2.0 && git push origin v1.2.0
```

See [CHANGELOG.md](CHANGELOG.md) for the release history.

## License

[GPL-3.0](LICENSE)
