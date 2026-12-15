# Changelog

All notable changes to this project are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/).

## [Unreleased]

Features for teams moving from MediatR, which became commercial from version 13. Everything is additive: code built
against 1.0 keeps compiling and running unchanged.

### Added

- Request pre-processors and post-processors: `IRequestPreProcessor<TRequest>`, `IRequestPostProcessor<TRequest, TResponse>`,
  `AddRequestPreProcessor<T>()`, `AddOpenRequestPreProcessor(Type)`, the post-processor equivalents, and
  `MediatorOptions.AutoRegisterRequestProcessors` to find them by scanning.
- Exception handlers that can recover with a response (`IRequestExceptionHandler<TRequest, TResponse, TException>`,
  `RequestExceptionHandlerState<TResponse>`) and exception actions for side effects (`IRequestExceptionAction<TRequest, TException>`),
  found by scanning. `MediatorOptions.ExceptionActionStrategy` decides whether actions also see recovered failures. They are
  called through cached typed invokers, without reflection.
- `TelemetryBehavior<,>`: opt-in OpenTelemetry tracing (an `Activity` per request) and a `mediator.request.duration`
  histogram, with the names in `MediatorTelemetry`. It costs one check when nothing listens.
- `ISender.CreateStream(object)` for stream requests whose type is only known at run time. It is a default interface
  method, so other `ISender` implementations still compile.
- `MediatorOptions.TypeEvaluator` to filter scanned types, `MediatorOptions.NotificationPublisherType` to resolve the
  publisher from the container, `AddOpenBehaviors(IEnumerable<Type>)` and the non-generic `AddBehavior(Type)`.
- The built-in behaviors (exception action, exception handler, pre-processor, post-processor) are registered only when
  something uses them, outermost and in that order. A plain `Send` costs the same as in 1.0.

### Changed

- Scanning now registers open generic notification handlers, exception handlers and exception actions whose type
  parameters map one-to-one onto the interface, such as `class Outbox<T> : INotificationHandler<T> where T : IDomainEvent`.
  The container closes them for each notification type that satisfies the constraints, which gives polymorphic
  notification handling. Open generic request handlers are still skipped.

### Development

- A benchmark against MediatR 15.0.0 (`--filter *MediatR*`) and a multi-threaded load comparison (`-- load`).
- A k6 HTTP load test (`loadtests/`): the same Web API on both libraries, compared side by side.
- Load tests (`tests/Mehedi.Mediator.LoadTests`, category `Load`) that check correctness under concurrency.

## [1.0.0] - 2026-12-15

First public release. It grew out of an in-house mediator (Asai.LiteMediator) and was rewritten for speed and published as a package.

### Added

- `ISender` and `IPublisher` are split out of `IMediator`, so a class can depend on just the half it uses.
- Streaming requests: `IStreamRequest<T>`, `IStreamRequestHandler<,>`, `IStreamPipelineBehavior<,>` and `ISender.CreateStream`.
- `ISender.Send(object)` sends a request whose type is only known at run time.
- Pluggable notification strategies through `INotificationPublisher`: `SequentialNotificationPublisher` (the default) and `ParallelNotificationPublisher`.
- `AddMediator(Action<MediatorOptions>)` with handler lifetime, ordered `AddOpenBehavior` and `AddBehavior<T>`, the notification publisher, and assembly selection.
- `Unit.Task`, plus comparison operators and `ToString()` on `Unit`.
- Targets net8.0 and net10.0, with SourceLink, a symbol package and package validation.

### Changed

- Dispatch no longer uses `MethodInfo.Invoke`. Strongly typed wrappers are cached per type: Send is 5 to 9 times faster and Publish about 5 times faster, with a third to a half of the allocations (see the README).
- `LoggingBehavior` now also logs failures, and does no work when Debug logging is off.
- Handler parameters are named `cancellationToken`.

### Fixed

- Assembly scanning no longer tries to register open generic handler classes.
- Scanning reports two handlers for the same request as an error, instead of letting the last one silently win.
- Calling `AddMediator` twice no longer registers notification handlers twice, so they no longer run twice.
- An assembly that fails to load some of its types is still scanned, for the types that did load.
