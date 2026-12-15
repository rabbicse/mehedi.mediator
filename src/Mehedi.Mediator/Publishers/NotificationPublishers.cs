using System.Runtime.ExceptionServices;

namespace Mehedi.Mediator;

/// <summary>One resolved notification handler, plus a callback that invokes it for the notification being published.</summary>
/// <param name="HandlerInstance">The handler instance resolved from the container.</param>
/// <param name="HandlerCallback">Invokes the handler with the notification and cancellation token.</param>
public readonly record struct NotificationHandlerExecutor(
    object HandlerInstance,
    Func<object, CancellationToken, Task> HandlerCallback);

/// <summary>
/// Strategy that decides how a notification's handlers run (one after another, concurrently, fire-and-forget...).
/// Register your own through <see cref="MediatorOptions.NotificationPublisher"/>.
/// </summary>
public interface INotificationPublisher
{
    /// <summary>Invokes <paramref name="handlerExecutors"/> for <paramref name="notification"/>.</summary>
    Task Publish(IReadOnlyList<NotificationHandlerExecutor> handlerExecutors, object notification, CancellationToken cancellationToken);
}

/// <summary>
/// Default strategy: runs handlers one at a time in registration order. Every handler runs even when an earlier one
/// throws, so independent subscribers cannot starve each other. After the last handler, a single failure is rethrown
/// as-is (original type and stack trace) and several failures are thrown as one <see cref="AggregateException"/>.
/// </summary>
public sealed class SequentialNotificationPublisher : INotificationPublisher
{
    /// <inheritdoc/>
    public async Task Publish(IReadOnlyList<NotificationHandlerExecutor> handlerExecutors, object notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handlerExecutors);

        List<Exception>? failures = null;
        for (var i = 0; i < handlerExecutors.Count; i++)
        {
            try
            {
                await handlerExecutors[i].HandlerCallback(notification, cancellationToken).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // Every failure is collected and rethrown after the remaining handlers have run.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                (failures ??= []).Add(ex);
            }
        }

        NotificationFailures.ThrowIfAny(failures, notification);
    }
}

/// <summary>
/// Runs all handlers concurrently and completes when every handler has finished. Failures are reported like
/// <see cref="SequentialNotificationPublisher"/>: one failure is rethrown as-is, several as an <see cref="AggregateException"/>.
/// Handlers must be safe to run in parallel; scoped dependencies such as a DbContext usually are not.
/// </summary>
public sealed class ParallelNotificationPublisher : INotificationPublisher
{
    /// <inheritdoc/>
    public async Task Publish(IReadOnlyList<NotificationHandlerExecutor> handlerExecutors, object notification, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handlerExecutors);

        if (handlerExecutors.Count == 0)
        {
            return;
        }

        var tasks = new Task[handlerExecutors.Count];
        for (var i = 0; i < tasks.Length; i++)
        {
            tasks[i] = Invoke(handlerExecutors[i], notification, cancellationToken);
        }

        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Inspected below: the faulted tasks carry every failure, not just the first one await surfaces.
        catch
#pragma warning restore CA1031
        {
            List<Exception>? failures = null;
            foreach (var task in tasks)
            {
                if (task.IsFaulted)
                {
                    (failures ??= []).AddRange(task.Exception!.InnerExceptions);
                }
                else if (task.IsCanceled)
                {
                    (failures ??= []).Add(new TaskCanceledException(task));
                }
            }

            NotificationFailures.ThrowIfAny(failures, notification);
        }
    }

    // Runs the handler through an async method so a synchronous throw becomes a faulted task
    // instead of escaping before the other handlers have started.
    private static async Task Invoke(NotificationHandlerExecutor executor, object notification, CancellationToken cancellationToken)
        => await executor.HandlerCallback(notification, cancellationToken).ConfigureAwait(false);
}

internal static class NotificationFailures
{
    public static void ThrowIfAny(List<Exception>? failures, object notification)
    {
        if (failures is null)
        {
            return;
        }

        if (failures.Count == 1)
        {
            ExceptionDispatchInfo.Capture(failures[0]).Throw();
        }

        throw new AggregateException(
            $"{failures.Count} handlers of {notification.GetType().Name} failed. See the inner exceptions.",
            failures);
    }
}
