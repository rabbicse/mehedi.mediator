[![Build](https://github.com/rabbicse/mehedi.mediator/actions/workflows/build.yml/badge.svg)](https://github.com/rabbicse/mehedi.mediator/actions/workflows/build.yml)
[![NuGet](https://img.shields.io/nuget/v/Mehedi.Mediator)](https://www.nuget.org/packages/Mehedi.Mediator/)
[![Downloads](https://img.shields.io/nuget/dt/Mehedi.Mediator)](https://www.nuget.org/packages/Mehedi.Mediator/)

# Mehedi.Mediator

A small, fast in-process mediator for .NET 8 and .NET 10. It sends commands and queries to a single handler,
publishes notifications to many handlers, streams results with `IAsyncEnumerable<T>`, and runs ordered pipeline behaviors
around each request. Handlers are resolved through `Microsoft.Extensions.DependencyInjection`.

It has two dependencies, both abstractions packages: `Microsoft.Extensions.DependencyInjection.Abstractions` and
`Microsoft.Extensions.Logging.Abstractions`.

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

### Registration options

| Option | Default | |
|---|---|---|
| `RegisterServicesFromAssembly(...)` and its variants | none | Assemblies scanned for request, stream and notification handlers. |
| `Lifetime` | `Transient` | Lifetime of the handlers and the mediator. Use `Scoped` when handlers use scoped services such as a `DbContext`. |
| `NotificationPublisher` | `SequentialNotificationPublisher` | See [Notifications](#notifications). |
| `AddOpenBehavior(type, lifetime)` / `AddBehavior<T>(lifetime)` | none | Pipeline and stream behaviors, in order. |

Registration rules:

- If a scanned assembly contains two handlers for the same request, `AddMediator` throws at startup rather than picking one.
- A request handler you register yourself **before** `AddMediator` overrides the scanned one, which is useful in tests.
- `AddMediator` is safe to call more than once. Nothing is registered twice.
- Abstract and open generic handler classes are skipped. Register an open generic handler yourself.

## Performance

The first time a request or notification type is dispatched, the mediator builds a small strongly typed wrapper for it
and caches it. After that, each call is a plain interface call: no `MethodInfo.Invoke`, no argument arrays, no boxing.
The default notification publisher calls the handlers directly, without allocating a delegate per handler.

Measured against the reflection-based design this library replaced (`benchmarks/`, BenchmarkDotNet ShortRun, .NET 10,
Intel i7-10750H):

| Scenario | Reflection baseline | Mehedi.Mediator | Allocated (baseline → now) |
|---|---:|---:|---:|
| Send, no behaviors | 324 ns | 62 ns (5.2× faster) | 416 B → 136 B |
| Send, 2 behaviors | 1,138 ns | 129 ns (8.8× faster) | 944 B → 496 B |
| Publish, 2 handlers | 332 ns | 60 ns (5.5× faster) | 312 B → 88 B |

```bash
dotnet run -c Release --project benchmarks/Mehedi.Mediator.Benchmarks -- --filter "*"
```

## Things to know

- **Handlers are resolved for the exact run-time type.** `Microsoft.Extensions.DependencyInjection` does not resolve
  handlers by variance, so an `INotificationHandler<BaseEvent>` is not called for a `DerivedEvent`.
- **Resolve the mediator from the scope your handlers need.** It resolves handlers from the `IServiceProvider` it was
  created with. In ASP.NET Core this happens automatically, because endpoints resolve services from the request scope.
- **Not Native AOT or trimming safe.** The first dispatch of each type uses `MakeGenericType`.
- **Exceptions are not wrapped.** A handler exception reaches the caller with its original type. A missing handler is
  an `InvalidOperationException` that names the handler interface to implement.

## Coming from MediatR

The concepts and names are the same: `IRequest<T>`, `IRequestHandler<,>`, `INotificationHandler<>`,
`IPipelineBehavior<,>`, `ISender`, `IPublisher`, `Unit`, `CreateStream`. The differences:

- Notifications don't implement `INotification`. Any type can be published.
- `RequestHandlerDelegate<TResponse>` takes no arguments, so call it as `next()`.
- There are no request pre-processors or post-processors, and no exception handlers or actions. A behavior covers each of these.
- The package is GPL-3.0 licensed.

## Repository layout

```
src/Mehedi.Mediator                    the package
tests/Mehedi.Mediator.UnitTests        mediator, publishers, registration, logging; no DI container (net8.0 + net10.0)
tests/Mehedi.Mediator.IntegrationTests real generic host and DI container: scanning, scopes, behaviors, concurrency
tests/Mehedi.Mediator.FunctionalTests  the sample Web API over HTTP through WebApplicationFactory
tests/Mehedi.Mediator.EndToEndTests    packs the .nupkg into fresh net8/net10 apps; runs the sample as a real process
tests/Mehedi.Mediator.SmokeTests       one happy path per feature; runs against the source or a packed .nupkg
samples/Mehedi.Mediator.Samples.WebApi minimal API: commands, queries, streams, notifications, validation behavior
benchmarks/Mehedi.Mediator.Benchmarks  BenchmarkDotNet, compared with the earlier reflection design
```

## Building and testing

You need the .NET 10 SDK. The .NET 8 runtime is also needed for the net8.0 test runs.

```bash
dotnet build Mehedi.Mediator.slnx
dotnet test  Mehedi.Mediator.slnx --filter "Category!=E2E"         # unit, integration, functional, smoke
dotnet test  tests/Mehedi.Mediator.EndToEndTests                   # packs the package, runs real processes (needs nuget.org)
dotnet test  tests/Mehedi.Mediator.UnitTests --filter "FullyQualifiedName~MediatorSendTests"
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
