using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Mehedi.Mediator.Behaviors;

/// <summary>
/// Names of the <see cref="ActivitySource"/> and <see cref="Meter"/> that <see cref="TelemetryBehavior{TRequest,TResponse}"/>
/// reports to. With OpenTelemetry: <c>tracing.AddSource(MediatorTelemetry.ActivitySourceName)</c> and
/// <c>metrics.AddMeter(MediatorTelemetry.MeterName)</c>.
/// </summary>
public static class MediatorTelemetry
{
    /// <summary>Name of the activity source: <c>Mehedi.Mediator</c>.</summary>
    public const string ActivitySourceName = "Mehedi.Mediator";

    /// <summary>Name of the meter: <c>Mehedi.Mediator</c>.</summary>
    public const string MeterName = "Mehedi.Mediator";

    /// <summary>Name of the request duration histogram, in seconds: <c>mediator.request.duration</c>.</summary>
    public const string RequestDurationInstrumentName = "mediator.request.duration";

    /// <summary>Tag holding the request type name.</summary>
    public const string RequestTypeTag = "mediator.request.type";

    /// <summary>Tag holding the exception type of a failed request (the OpenTelemetry <c>error.type</c> attribute).</summary>
    public const string ErrorTypeTag = "error.type";

    internal static readonly ActivitySource Source = new(ActivitySourceName, typeof(MediatorTelemetry).Assembly.GetName().Version?.ToString());

    internal static readonly Meter Meter = new(MeterName, typeof(MediatorTelemetry).Assembly.GetName().Version?.ToString());

    internal static readonly Histogram<double> RequestDuration = Meter.CreateHistogram<double>(
        RequestDurationInstrumentName, unit: "s", description: "Duration of requests sent through the mediator.");
}

/// <summary>
/// Optional behavior that traces each request as an <see cref="Activity"/> and records its duration in the
/// <c>mediator.request.duration</c> histogram, tagged with the request type and, on failure, the exception type. It
/// never records the request itself, which may hold personal data. When nothing listens it costs one check.
/// Opt in with <c>options.AddOpenBehavior(typeof(TelemetryBehavior&lt;,&gt;))</c>; see <see cref="MediatorTelemetry"/>.
/// </summary>
/// <typeparam name="TRequest">The request type.</typeparam>
/// <typeparam name="TResponse">The response type.</typeparam>
public sealed class TelemetryBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    private static readonly string RequestName = typeof(TRequest).Name;

    /// <inheritdoc/>
    public Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(next);
        return MediatorTelemetry.Source.HasListeners() || MediatorTelemetry.RequestDuration.Enabled
            ? HandleObserved(next)
            : next();
    }

    private static async Task<TResponse> HandleObserved(RequestHandlerDelegate<TResponse> next)
    {
        using var activity = MediatorTelemetry.Source.StartActivity(RequestName, ActivityKind.Internal);
        activity?.SetTag(MediatorTelemetry.RequestTypeTag, RequestName);
        var started = Stopwatch.GetTimestamp();
        try
        {
            var response = await next().ConfigureAwait(false);
            Record(started, errorType: null);
            return response;
        }
        catch (Exception ex)
        {
            var errorType = ex.GetType().FullName;
            activity?.SetStatus(ActivityStatusCode.Error, ex.GetType().Name);
            activity?.SetTag(MediatorTelemetry.ErrorTypeTag, errorType);
            Record(started, errorType);
            throw;
        }
    }

    private static void Record(long started, string? errorType)
    {
        if (!MediatorTelemetry.RequestDuration.Enabled)
        {
            return;
        }

        var seconds = Stopwatch.GetElapsedTime(started).TotalSeconds;
        if (errorType is null)
        {
            MediatorTelemetry.RequestDuration.Record(seconds, new KeyValuePair<string, object?>(MediatorTelemetry.RequestTypeTag, RequestName));
        }
        else
        {
            MediatorTelemetry.RequestDuration.Record(
                seconds,
                new KeyValuePair<string, object?>(MediatorTelemetry.RequestTypeTag, RequestName),
                new KeyValuePair<string, object?>(MediatorTelemetry.ErrorTypeTag, errorType));
        }
    }
}
