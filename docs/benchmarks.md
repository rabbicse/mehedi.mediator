# Benchmarks: Mehedi.Mediator vs MediatR

Three measurements, from the narrowest to the widest:

1. **BenchmarkDotNet micro-benchmarks**: the cost of one `Send`, `Publish` or stream, plus a scoped request and startup.
2. **Multi-threaded load**: 24 threads hammering scope + `Send` + `Publish` for 10 seconds.
3. **k6 HTTP load test**: the same ASP.NET Core API built on each library, driven over HTTP.

Both libraries get identical handlers, identical behaviors and the same Microsoft DI container. MediatR is version
15.0.0, the current release. Both containers call `AddLogging()`, because MediatR 15 needs an `ILoggerFactory`.

**Machine:** Intel Core i7-10750H (6 cores, 12 threads), Windows 11, .NET 10.0.12, on a laptop with other programs open.
The numbers below are from that machine and that state. Rerun them on yours: the commands are at the end.

## 1. BenchmarkDotNet

Medium job (2 launches × 15 iterations). "Behaviors" is the number of pipeline behaviors registered. A ratio below
1.00 means Mehedi.Mediator is faster or allocates less than MediatR.

| Operation | Behaviors | MediatR | Mehedi.Mediator | Time ratio | MediatR alloc | Mehedi.Mediator alloc |
|---|---:|---:|---:|---:|---:|---:|
| `Send` | 0 | 134 ns | 117 ns | 0.90 | 200 B | 136 B |
| `Send` | 2 | 463 ns | 344 ns | 0.76 | 584 B | 496 B |
| `Send` (no response) | 0 | 137 ns | 108 ns | 0.81 | 128 B | 64 B |
| `Send` (no response) | 2 | 345 ns | 307 ns | 0.99 | 512 B | 424 B |
| `Send(object)` | 0 | 163 ns | 172 ns | 1.13 | 296 B | 232 B |
| `Send(object)` | 2 | 484 ns | 523 ns | 1.09 | 680 B | 592 B |
| `Publish`, 2 handlers | 0 | 892 ns | 92 ns | 0.11 | 1,008 B | 88 B |
| `Publish`, 2 handlers | 2 | 528 ns | 92 ns | 0.18 | 1,008 B | 88 B |
| `Publish`, 2 handlers, parallel | 0 | 732 ns | 287 ns | 0.41 | 1,368 B | 432 B |
| `Publish`, 2 handlers, parallel | 2 | 826 ns | 394 ns | 0.55 | 1,368 B | 432 B |
| Stream of 10 items | 0 | 1,554 ns | 1,304 ns | 0.84 | 584 B | 504 B |
| Stream of 10 items | 2 | 980 ns | 1,151 ns | 1.18 | 584 B | 504 B |
| New scope + resolve `ISender` + `Send` | 2 | 1,100 ns | 712 ns | 0.67 | 1,040 B | 912 B |
| Register + build provider + first `Send` | 2 | 1,887 µs | 36 µs | 0.03 | 206 KB | 19 KB |

Behaviors do not apply to `Publish`, so its two rows measure the same work. Their difference shows how much this
machine's timings vary.

What the table shows:

- **Allocations are lower in every case**, by 13–91%. Allocation counts do not depend on machine noise, so this is
  the most reliable column.
- **`Publish` is 2–10× faster.** MediatR builds a list of handler-executor closures on every publish. Mehedi.Mediator
  calls the cached handler array directly when the default sequential publisher is in use.
- **`Send` is 1–24% faster**, and a scoped request (the usual ASP.NET Core pattern) is about a third faster.
- **Startup is far cheaper**, over 30× by median and mean: the first `Send` after building the container costs
  microseconds, not milliseconds.
- **Not every case is a win.** On this run, `Send(object)` and the stream with 2 behaviors were up to 18% slower than
  MediatR. Their error bars overlap, so treat them as a tie.

## 2. Multi-threaded load

`dotnet run -c Release --project benchmarks/Mehedi.Mediator.Benchmarks -- load 10`

24 worker threads run for 10 seconds after a 2-second warm-up, in 2 rounds with the order alternated. One operation is
a new DI scope, resolving `ISender`, a `Send` through 2 behaviors, and a `Publish` to 2 handlers.

| Library | Round | Ops/s | p50 | p99 | Alloc/op | Gen0 | Gen1 | Gen2 |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| MediatR 15.0.0 | 1 | 1,072,267 | 1.6 µs | 31.9 µs | 1,958 B | 4510 | 4 | 3 |
| Mehedi.Mediator | 1 | 1,354,117 | 1.3 µs | 20.8 µs | 1,269 B | 4207 | 130 | 4 |
| Mehedi.Mediator | 2 | 1,092,054 | 1.3 µs | 23.3 µs | 1,269 B | 4144 | 144 | 3 |
| MediatR 15.0.0 | 2 | 893,513 | 1.8 µs | 45.9 µs | 1,958 B | 5238 | 170 | 2 |

Averaged over both rounds, Mehedi.Mediator had **1.24× the throughput, 0.57× the p99 latency and 0.65× the
allocations per operation**, with 0 errors.

## 3. k6 HTTP load test

`./loadtests/run.ps1 -Rounds 6 -Duration 20s` (needs [k6](https://grafana.com/docs/k6/latest/set-up/install-k6/))

The API in `loadtests/Mehedi.Mediator.LoadTestApi` runs on one library at a time, selected with `--library`. Each
round gets a 10-second warm-up, and the order alternates between rounds. The request mix:

- 60% `GET /orders/{id}`;
- 25% `POST /orders` (validation, then a notification to 2 handlers);
- 15% `GET /orders?take=20` (a stream).

Every request passes through 2 behaviors. k6 checks every response body, not only its status code.

| Library | Req/s (median of 6) | p50 | p95 | p99 | Failed requests | Requests |
|---|---:|---:|---:|---:|---:|---:|
| MediatR 15.0.0 | 4,853 | 7.00 ms | 29.77 ms | 70.50 ms | 0.000% | 573,052 |
| Mehedi.Mediator | 5,572 | 6.23 ms | 28.62 ms | 72.98 ms | 0.000% | 635,792 |

Req/s in each round: MediatR 5,458 / 898 / 820 / 4,248 / 5,460 / 11,586; Mehedi.Mediator 9,386 / 7,499 / 2,099 / 1,273 /
3,645 / 7,535.

**These numbers do not show which library is faster.** Results swung by more than 10× between rounds, because k6, the
API and other programs shared one laptop at full CPU load. In an HTTP request, the mediator's cost is under a
microsecond, out of several milliseconds of networking, routing and serialization. The median favors Mehedi.Mediator by
15%, but that difference is well within the noise.

What the k6 run does show: about 1.2 million requests through both libraries with no failed request and no wrong
response body. Under load, the result is decided by the rest of the application, not by the mediator. To compare
latency at equal load, run the `steady` profile on a quiet machine, preferably with k6 on a separate host:
`./loadtests/run.ps1 -Profile steady -Rate 3000`.

## Reproduce

```bash
dotnet run -c Release --project benchmarks/Mehedi.Mediator.Benchmarks -- --filter "*MediatR*" --job medium
dotnet run -c Release --project benchmarks/Mehedi.Mediator.Benchmarks -- load 10
./loadtests/run.ps1 -Rounds 6 -Duration 20s
```

Close other programs first, plug a laptop in, and use a high-performance power plan.
