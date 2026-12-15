# Migrating from MediatR

Mehedi.Mediator uses MediatR's concepts and names, so most code moves over by changing `using` directives and one
registration call. This page lists what maps one-to-one, what differs, and what has no counterpart yet.

## Why teams move

From version 13, MediatR is dual licensed: [RPL-1.5](https://opensource.org/license/rpl-1-5/) (reciprocal, which
requires releasing the source of software built with it) or a commercial license. The facts below come from
[mediatr.io](https://mediatr.io/) and the [Lucky Penny FAQ](https://luckypennysoftware.com/faq), as read on 2026-12-15:

- A production license key is required unless the organization qualifies for the free Community edition: under
  $5,000,000 USD annual gross revenue, never more than $10,000,000 USD of outside capital, and not a government,
  quasi-government agency or university using it for institutional software. Keys are issued for 12 months.
- Paid tiers start at $499 a year for up to 10 developers and go to $3,999 to $6,399 a year for Enterprise.
- Development, CI and staging need no key. Without a valid key in production, MediatR logs warnings or errors under the
  `LuckyPennySoftware.MediatR.License` category; it does not change behavior.
- MediatR versions before 13.0.0 remain under Apache-2.0, but receive no further updates or security fixes from the vendor.

Mehedi.Mediator needs no license key, makes no license check at run time, and logs nothing unless you opt into
`LoggingBehavior`. Check that its own license (see [LICENSE](../LICENSE)) fits how you distribute your software.

## Step by step

1. Replace the package: `dotnet remove package MediatR` and `dotnet add package Mehedi.Mediator`.
2. Replace `using MediatR;` and `using MediatR.Pipeline;` with `using Mehedi.Mediator;`. Built-in behaviors live in
   `Mehedi.Mediator.Behaviors`.
3. Replace the registration:

   ```csharp
   // MediatR
   services.AddMediatR(cfg =>
   {
       cfg.RegisterServicesFromAssemblyContaining<Program>();
       cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
       cfg.AddOpenRequestPreProcessor(typeof(AuditPreProcessor<>));
   });

   // Mehedi.Mediator
   services.AddMediator(o =>
   {
       o.RegisterServicesFromAssemblyContaining<Program>();
       o.AddOpenBehavior(typeof(ValidationBehavior<,>));
       o.AddOpenRequestPreProcessor(typeof(AuditPreProcessor<>));
   });
   ```

4. Fix the compile errors from the differences below. Most code bases only hit the first two.

## Differences that need a code change

| MediatR | Mehedi.Mediator | Why |
|---|---|---|
| `IPipelineBehavior<TRequest, TResponse> where TRequest : notnull` | `where TRequest : IRequest<TResponse>` | Add the constraint to your open behaviors. |
| `next(cancellationToken)` | `next()` | The delegate takes no token; the handler receives the token passed to `Send`. A behavior can't substitute a different token for the rest of the pipeline. |
| Notifications implement `INotification` | Any type can be published | Remove `: INotification`, or keep it on your own marker interface. Nothing requires it. |
| `IRequestHandler<TRequest>` for `IRequest` | Same | No change. Internally a void request is an `IRequest<Unit>`. |
| `ForeachAwaitPublisher` | `SequentialNotificationPublisher` (default) | See the next section: ours runs every handler even when one fails. |
| `TaskWhenAllPublisher` | `ParallelNotificationPublisher` | Ours reports every failure, not just the first. |
| `MediatRServiceConfiguration.MediatorImplementationType` | No counterpart | `Mediator` is sealed; wrap `IMediator` instead. |
| `RegisterGenericHandlers` (closes open generic request handlers over scanned types) | No counterpart | Register each closed generic handler yourself. |
| `Mediator.LicenseKey`, `LicenseKeyFactory` | Not needed | Delete. |

## Behavior differences that need no code change

- **A failing notification handler doesn't stop the others.** MediatR's default publisher stops at the first exception.
  Mehedi.Mediator runs every handler, then rethrows the single failure unchanged, or an `AggregateException` if several failed.
- **Duplicate request handlers fail at startup.** MediatR registers the first one it finds. Mehedi.Mediator throws from
  `AddMediator` and names both classes.
- **The dispatch path allocates less.** Both libraries add their built-in behaviors only when something uses them. The
  difference is in each call: MediatR builds the pipeline with `GetServices().Reverse().Aggregate()` and closures, and
  calls exception handlers through `MethodInfo.Invoke`. Mehedi.Mediator works on arrays, skips the pipeline entirely when
  there are no behaviors, and calls exception handlers through cached typed invokers.
- **Open generic exception handlers and actions run once per failure.** For example, `LogFailure<TRequest, TException> :
  IRequestExceptionAction<TRequest, TException>` runs once, for the most specific exception type. In MediatR it runs once
  for each exception type in the hierarchy.
- **Open generic notification handlers with constraints get polymorphic dispatch.** For example,
  `Outbox<T> : INotificationHandler<T> where T : IDomainEvent` is called for every domain event.

## Feature map

| Feature | MediatR 15 | Mehedi.Mediator |
|---|:-:|:-:|
| Requests, void requests, `Send(object)` | ✓ | ✓ |
| Notifications, `Publish(object)` | ✓ (needs `INotification`) | ✓ (any type) |
| Streams, `CreateStream(object)`, stream behaviors | ✓ | ✓ |
| Ordered open and closed pipeline behaviors | ✓ | ✓ |
| Pre/post-processors | ✓ | ✓ |
| Exception handlers and actions, both strategies | ✓ | ✓ (no reflection in dispatch) |
| Sequential and parallel notification publishers, custom publisher | ✓ | ✓ (fault-tolerant, reports all failures) |
| Publisher type resolved from the container | ✓ | ✓ |
| Scan filter (`TypeEvaluator`) | ✓ | ✓ |
| OpenTelemetry tracing and metrics | ✗ | ✓ (`TelemetryBehavior`) |
| Duplicate handler detection at startup | ✗ | ✓ |
| Closing open generic request handlers during scanning | ✓ | ✗ |
| Contracts-only package | ✓ (`MediatR.Contracts`) | ✗ (notifications need no contract) |
| .NET Framework / netstandard2.0 | ✓ | ✗ (.NET 8 and 10) |
| Strong-named assembly | ✓ | ✗ |
| License key, run-time license check | Required in production | None |

## Performance

See [benchmarks.md](benchmarks.md) for the head-to-head numbers, the multi-threaded load comparison and the k6 HTTP load test.
