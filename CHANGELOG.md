# Changelog

All notable changes to this project are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/).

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
