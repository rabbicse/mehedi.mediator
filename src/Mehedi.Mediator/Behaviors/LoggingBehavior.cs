using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Mehedi.Mediator.Behaviors;

/// <summary>
/// Optional behavior that logs how long each request took, at <see cref="LogLevel.Debug"/>, and logs failures with
/// their exception type. It never logs the request itself, which may hold personal data. Opt in with
/// <c>options.AddOpenBehavior(typeof(LoggingBehavior&lt;,&gt;))</c>.
/// </summary>
/// <typeparam name="TRequest">The request type.</typeparam>
/// <typeparam name="TResponse">The response type.</typeparam>
public sealed partial class LoggingBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    private readonly ILogger<LoggingBehavior<TRequest, TResponse>> _logger;

    /// <summary>Creates the behavior.</summary>
    public LoggingBehavior(ILogger<LoggingBehavior<TRequest, TResponse>> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    /// <inheritdoc/>
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(next);

        if (!_logger.IsEnabled(LogLevel.Debug))
        {
            return await next().ConfigureAwait(false);
        }

        // CA1873 cannot see the IsEnabled guard above; the arguments below are only evaluated when Debug is on.
#pragma warning disable CA1873
        var started = Stopwatch.GetTimestamp();
        try
        {
            var response = await next().ConfigureAwait(false);
            LogHandled(typeof(TRequest).Name, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return response;
        }
        catch (Exception ex)
        {
            LogFailed(typeof(TRequest).Name, Stopwatch.GetElapsedTime(started).TotalMilliseconds, ex.GetType().Name);
            throw;
        }
#pragma warning restore CA1873
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "Handled {RequestName} in {ElapsedMilliseconds:0.###} ms")]
    private partial void LogHandled(string requestName, double elapsedMilliseconds);

    [LoggerMessage(EventId = 2, Level = LogLevel.Debug, Message = "{RequestName} failed after {ElapsedMilliseconds:0.###} ms with {ExceptionType}")]
    private partial void LogFailed(string requestName, double elapsedMilliseconds, string exceptionType);
}
