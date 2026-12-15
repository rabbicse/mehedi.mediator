# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

`Mehedi.Mediator`, a NuGet library (`src/Mehedi.Mediator`, net8.0 + net10.0): an in-process mediator with requests,
notifications, streams and pipeline behaviors on Microsoft.Extensions.DependencyInjection. The README documents the
public behavior; keep it in step with code changes.

## Commands

```bash
dotnet build Mehedi.Mediator.slnx
dotnet test  Mehedi.Mediator.slnx --filter "Category!=E2E"     # fast: unit, integration, functional, smoke
dotnet test  tests/Mehedi.Mediator.EndToEndTests               # packs the package, spawns dotnet processes, needs nuget.org
dotnet test  tests/Mehedi.Mediator.UnitTests --filter "FullyQualifiedName~MediatorSendTests"
dotnet run -c Release --project benchmarks/Mehedi.Mediator.Benchmarks -- --filter "*"
```

The net8.0 unit and smoke test runs need the .NET 8 runtime as well as the .NET 10 SDK.

## Architecture

- `Mediator` caches one strongly typed wrapper per request or notification type (`Internal/HandlerWrappers.cs`), built
  with `MakeGenericType` on first use. Keep the hot path free of reflection, LINQ and per-call delegates where possible,
  and check changes with the benchmarks; `ReflectionBaselineMediator` there is the old design, kept only for comparison.
- The wrappers resolve `IEnumerable<T>` through `Resolve.All`, which relies on Microsoft DI returning `T[]`.
- `NotificationHandlerWrapperImpl` has a fast path for `SequentialNotificationPublisher` that bypasses the
  executor list. It must keep the same semantics as `SequentialNotificationPublisher.Publish`.
- Registration: `AddMediator` → `HandlerRegistration.Register` (scanning rules) + `MediatorOptions.Behaviors` (ordered,
  `TryAddEnumerable`). Behaviors are never scanned, because order matters.
- Public API changes are breaking for consumers; `EnablePackageValidation` is on. Record changes in CHANGELOG.md.

## Tests

- Unit tests use `TestServiceProvider` (a hand-rolled container), not Microsoft DI, and `InternalsVisibleTo` for
  `HandlerRegistration`. Do not scan the unit test assembly: it deliberately holds conflicting handlers.
- Integration tests scan their own assembly, so each request there must have exactly one handler.
- Tag process-spawning tests `[Trait("Category", "E2E")]`, and smoke tests `"Smoke"`.
- Smoke tests switch from the project to the package with `-p:SmokePackageVersion=x.y.z`. E2E tests take a prebuilt
  package from `MEDIATOR_E2E_PACKAGE_DIR`, or pack one themselves.

## Release

Releases are driven by tags (`v1.2.3`) through `.github/workflows/publish.yml`: test → pack → smoke and E2E against the
.nupkg → NuGet trusted publishing (OIDC, user `rabbicse`) → GitHub release. Never bump a version in a file;
`VersionPrefix` in Directory.Build.props only applies to local builds.
