using Mehedi.Mediator;
using Mehedi.Mediator.Behaviors;
using Mehedi.Mediator.Samples.WebApi;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddProblemDetails();
builder.Services.AddSingleton<TodoStore>();
builder.Services.AddSingleton<AuditLog>();
builder.Services.AddSingleton<TodoStatistics>();
builder.Services.AddSingleton<IValidator<CreateTodo>, CreateTodoValidator>();

builder.Services.AddMediator(options =>
{
    options.RegisterServicesFromAssemblyContaining<Program>();
    options.Lifetime = ServiceLifetime.Scoped;
    // Order matters: logging is outermost, so it also times (and logs) requests that fail validation.
    options.AddOpenBehavior(typeof(LoggingBehavior<,>));
    options.AddOpenBehavior(typeof(ValidationBehavior<,>));
});

var app = builder.Build();

app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
{
    var exception = context.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>()?.Error;
    var result = exception is ValidationFailedException validation
        ? Results.ValidationProblem(validation.Errors)
        : Results.Problem(statusCode: StatusCodes.Status500InternalServerError);
    await result.ExecuteAsync(context);
}));

app.MapGet("/health", () => Results.Ok(new { status = "Healthy" }));

var todos = app.MapGroup("/todos");

todos.MapPost("/", async (CreateTodo command, ISender sender, CancellationToken ct) =>
{
    var todo = await sender.Send(command, ct);
    return Results.Created($"/todos/{todo.Id}", todo);
});

todos.MapGet("/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
    await sender.Send(new GetTodo(id), ct) is { } todo ? Results.Ok(todo) : Results.NotFound());

todos.MapGet("/", (bool? done, ISender sender, CancellationToken ct) => sender.CreateStream(new ListTodos(done), ct));

todos.MapPost("/{id:guid}/complete", async (Guid id, ISender sender, CancellationToken ct) =>
    await sender.Send(new CompleteTodo(id), ct) ? Results.NoContent() : Results.NotFound());

todos.MapDelete("/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
{
    await sender.Send(new DeleteTodo(id), ct);
    return Results.NoContent();
});

app.MapGet("/audit", (AuditLog audit, TodoStatistics statistics) =>
    Results.Ok(new { created = statistics.Created, entries = audit.Entries }));

await app.RunAsync();

/// <summary>Entry point, public so WebApplicationFactory&lt;Program&gt; can host the app in tests.</summary>
public partial class Program;
