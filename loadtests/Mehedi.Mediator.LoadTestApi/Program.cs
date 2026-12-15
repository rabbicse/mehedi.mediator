using Mehedi.Mediator;
using Mehedi.Mediator.LoadTestApi;

// dotnet run -c Release --project loadtests/Mehedi.Mediator.LoadTestApi -- --library ours|mediatr --urls http://127.0.0.1:5080
var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders(); // Logging would dominate the profile; both libraries run without it.

var library = (builder.Configuration["library"] ?? "ours").ToLowerInvariant();
builder.Services.AddSingleton<OrderStore>();

switch (library)
{
    case "ours":
        builder.Services.AddMediator(o =>
        {
            o.RegisterServicesFromAssemblyContaining<OrderStore>();
            o.Lifetime = ServiceLifetime.Scoped;
            o.AddOpenBehavior(typeof(ValidationBehavior<,>));
            o.AddOpenBehavior(typeof(TimingBehavior<,>));
        });
        builder.Services.AddScoped<IOrderDispatch, OursDispatch>();
        break;
    case "mediatr":
        builder.Services.AddLogging(); // MediatR requires an ILoggerFactory for its license check.
        builder.Services.AddMediatR(c =>
        {
            c.RegisterServicesFromAssemblyContaining<OrderStore>();
            c.Lifetime = ServiceLifetime.Scoped;
            c.AddOpenBehavior(typeof(MValidationBehavior<,>));
            c.AddOpenBehavior(typeof(MTimingBehavior<,>));
        });
        builder.Services.AddScoped<IOrderDispatch, MediatRDispatch>();
        break;
    default:
        throw new ArgumentException($"Unknown --library '{library}'. Use 'ours' or 'mediatr'.");
}

var app = builder.Build();

app.MapGet("/health", (OrderStore store) => Results.Ok(new { status = "Healthy", library, events = store.Events }));

app.MapGet("/orders/{id:int}", async (int id, IOrderDispatch orders, CancellationToken ct) =>
    await orders.Get(id, ct) is { } order ? Results.Ok(order) : Results.NotFound());

app.MapPost("/orders", async (PlaceOrderBody body, IOrderDispatch orders, CancellationToken ct) =>
{
    try
    {
        var order = await orders.Place(body, ct);
        return Results.Created($"/orders/{order.Id}", order);
    }
    catch (ArgumentException ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});

app.MapGet("/orders", (int? take, IOrderDispatch orders, CancellationToken ct) => orders.List(Math.Clamp(take ?? 20, 1, 100), ct));

await app.RunAsync();
