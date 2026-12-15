using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace Mehedi.Mediator.Samples.WebApi;

public sealed record TodoDto(Guid Id, string Title, bool Done);

// ---- Requests -------------------------------------------------------------------------------------------------------

public sealed record CreateTodo(string Title) : IRequest<TodoDto>;

public sealed record CompleteTodo(Guid Id) : IRequest<bool>;

public sealed record DeleteTodo(Guid Id) : IRequest;

public sealed record GetTodo(Guid Id) : IRequest<TodoDto?>;

public sealed record ListTodos(bool? Done = null) : IStreamRequest<TodoDto>;

public sealed record TodoCreated(Guid Id, string Title);

// ---- Infrastructure -------------------------------------------------------------------------------------------------

public sealed class TodoStore
{
    private readonly ConcurrentDictionary<Guid, TodoDto> _todos = new();
    private long _sequence;
    private readonly ConcurrentDictionary<Guid, long> _order = new();

    public TodoDto Add(string title)
    {
        var todo = new TodoDto(Guid.NewGuid(), title, false);
        _todos[todo.Id] = todo;
        _order[todo.Id] = Interlocked.Increment(ref _sequence);
        return todo;
    }

    public TodoDto? Find(Guid id) => _todos.GetValueOrDefault(id);

    public bool Complete(Guid id)
    {
        while (_todos.TryGetValue(id, out var todo))
        {
            if (_todos.TryUpdate(id, todo with { Done = true }, todo))
            {
                return true;
            }
        }

        return false;
    }

    public TodoDto? Rename(Guid id, string title)
    {
        while (_todos.TryGetValue(id, out var todo))
        {
            var renamed = todo with { Title = title };
            if (_todos.TryUpdate(id, renamed, todo))
            {
                return renamed;
            }
        }

        return null;
    }

    public void Remove(Guid id)
    {
        _todos.TryRemove(id, out _);
        _order.TryRemove(id, out _);
    }

    public IEnumerable<TodoDto> All() => _todos.Values.OrderBy(t => _order.GetValueOrDefault(t.Id));
}

public sealed class AuditLog
{
    private readonly ConcurrentQueue<string> _entries = new();

    public void Write(string entry) => _entries.Enqueue(entry);

    public IReadOnlyCollection<string> Entries => _entries.ToArray();
}

public sealed class TodoStatistics
{
    private int _created;

    public int Created => _created;

    public void Increment() => Interlocked.Increment(ref _created);
}

// ---- Handlers -------------------------------------------------------------------------------------------------------

public sealed class CreateTodoHandler(TodoStore store, IPublisher publisher) : IRequestHandler<CreateTodo, TodoDto>
{
    public async Task<TodoDto> Handle(CreateTodo request, CancellationToken cancellationToken)
    {
        var todo = store.Add(request.Title.Trim());
        await publisher.Publish(new TodoCreated(todo.Id, todo.Title), cancellationToken);
        return todo;
    }
}

public sealed class CompleteTodoHandler(TodoStore store) : IRequestHandler<CompleteTodo, bool>
{
    public Task<bool> Handle(CompleteTodo request, CancellationToken cancellationToken) => Task.FromResult(store.Complete(request.Id));
}

public sealed class DeleteTodoHandler(TodoStore store) : IRequestHandler<DeleteTodo>
{
    public Task Handle(DeleteTodo request, CancellationToken cancellationToken)
    {
        store.Remove(request.Id);
        return Task.CompletedTask;
    }
}

public sealed class GetTodoHandler(TodoStore store) : IRequestHandler<GetTodo, TodoDto?>
{
    public Task<TodoDto?> Handle(GetTodo request, CancellationToken cancellationToken) => Task.FromResult(store.Find(request.Id));
}

public sealed class ListTodosHandler(TodoStore store) : IStreamRequestHandler<ListTodos, TodoDto>
{
    public async IAsyncEnumerable<TodoDto> Handle(ListTodos request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (var todo in store.All().Where(t => request.Done is null || t.Done == request.Done))
        {
            await Task.Yield();
            yield return todo;
        }
    }
}

public sealed class WriteAuditEntry(AuditLog audit) : INotificationHandler<TodoCreated>
{
    public Task Handle(TodoCreated notification, CancellationToken cancellationToken)
    {
        audit.Write($"created:{notification.Id}");
        return Task.CompletedTask;
    }
}

public sealed class CountCreatedTodos(TodoStatistics statistics) : INotificationHandler<TodoCreated>
{
    public Task Handle(TodoCreated notification, CancellationToken cancellationToken)
    {
        statistics.Increment();
        return Task.CompletedTask;
    }
}
