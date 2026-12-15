namespace Mehedi.Mediator.Samples.WebApi;

// Exception handling and processors, found by assembly scanning (exception handlers and actions) or added in
// Program.cs (processors).

/// <summary>Body of PUT /todos/{id}/title.</summary>
public sealed record RenameBody(string Title);

public sealed record RenameTodo(Guid Id, string Title) : IRequest<TodoDto?>;

public sealed class TodoNotFoundException(Guid id) : Exception($"Todo {id} does not exist.")
{
    public Guid Id { get; } = id;
}

public sealed class RenameTodoHandler(TodoStore store) : IRequestHandler<RenameTodo, TodoDto?>
{
    public Task<TodoDto?> Handle(RenameTodo request, CancellationToken cancellationToken)
        => Task.FromResult<TodoDto?>(store.Rename(request.Id, request.Title.Trim()) ?? throw new TodoNotFoundException(request.Id));
}

/// <summary>Exception handler: a missing todo becomes a null response (404 at the endpoint) instead of a 500.</summary>
public sealed class TodoNotFoundAsNull : IRequestExceptionHandler<RenameTodo, TodoDto?, TodoNotFoundException>
{
    public Task Handle(RenameTodo request, TodoNotFoundException exception, RequestExceptionHandlerState<TodoDto?> state, CancellationToken cancellationToken)
    {
        state.SetHandled(null);
        return Task.CompletedTask;
    }
}

/// <summary>Exception action: records every command the validation behavior rejected. The 400 still reaches the client.</summary>
public sealed class AuditRejectedTodos(AuditLog audit) : IRequestExceptionAction<CreateTodo, ValidationFailedException>
{
    public Task Execute(CreateTodo request, ValidationFailedException exception, CancellationToken cancellationToken)
    {
        audit.Write($"rejected:{string.Join(",", exception.Errors.Keys)}");
        return Task.CompletedTask;
    }
}

/// <summary>Post-processor: audits completions that succeeded.</summary>
public sealed class AuditCompletion(AuditLog audit) : IRequestPostProcessor<CompleteTodo, bool>
{
    public Task Process(CompleteTodo request, bool response, CancellationToken cancellationToken)
    {
        if (response)
        {
            audit.Write($"completed:{request.Id}");
        }

        return Task.CompletedTask;
    }
}
