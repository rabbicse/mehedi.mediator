using System.Net;
using System.Net.Http.Json;
using Mehedi.Mediator.Samples.WebApi;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Mehedi.Mediator.FunctionalTests;

/// <summary>
/// Drives the sample Web API over HTTP (in-memory test server) to check the mediator's features as a user of the
/// library sees them: commands, queries, void commands, streams, notifications and the validation pipeline.
/// </summary>
public sealed class TodoApiTests : IDisposable
{
    private readonly WebApplicationFactory<Program> _factory = new();
    private readonly HttpClient _client;

    public TodoApiTests() => _client = _factory.CreateClient();

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private async Task<TodoDto> CreateAsync(string title)
    {
        var response = await _client.PostAsJsonAsync("/todos", new { title });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<TodoDto>())!;
    }

    [Fact]
    public async Task Creating_a_todo_returns_201_with_its_location()
    {
        var response = await _client.PostAsJsonAsync("/todos", new { title = "  write tests  " });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var todo = await response.Content.ReadFromJsonAsync<TodoDto>();
        Assert.Equal("write tests", todo!.Title);
        Assert.False(todo.Done);
        Assert.Equal($"/todos/{todo.Id}", response.Headers.Location!.OriginalString);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task An_invalid_command_is_stopped_by_the_validation_behavior_with_400(string title)
    {
        var response = await _client.PostAsJsonAsync("/todos", new { title });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.Equal(["Title is required."], problem!.Errors["Title"]);

        var audit = await _client.GetFromJsonAsync<AuditResponse>("/audit");
        Assert.Equal(0, audit!.Created);
    }

    [Fact]
    public async Task A_title_over_the_limit_is_rejected()
    {
        var response = await _client.PostAsJsonAsync("/todos", new { title = new string('x', CreateTodoValidator.MaxTitleLength + 1) });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_created_todo_can_be_read_back_by_id()
    {
        var created = await CreateAsync("read me");

        var fetched = await _client.GetFromJsonAsync<TodoDto>($"/todos/{created.Id}");

        Assert.Equal(created, fetched);
    }

    [Fact]
    public async Task Reading_an_unknown_todo_returns_404()
    {
        var response = await _client.GetAsync($"/todos/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Completing_a_todo_updates_it_and_unknown_ids_return_404()
    {
        var todo = await CreateAsync("finish me");

        Assert.Equal(HttpStatusCode.NoContent, (await _client.PostAsync($"/todos/{todo.Id}/complete", null)).StatusCode);
        Assert.True((await _client.GetFromJsonAsync<TodoDto>($"/todos/{todo.Id}"))!.Done);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsync($"/todos/{Guid.NewGuid()}/complete", null)).StatusCode);
    }

    [Fact]
    public async Task Deleting_a_todo_runs_the_void_command()
    {
        var todo = await CreateAsync("delete me");

        var response = await _client.DeleteAsync($"/todos/{todo.Id}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/todos/{todo.Id}")).StatusCode);
    }

    [Fact]
    public async Task Listing_streams_todos_in_creation_order_and_filters_them()
    {
        var first = await CreateAsync("first");
        var second = await CreateAsync("second");
        await _client.PostAsync($"/todos/{second.Id}/complete", null);

        var all = await _client.GetFromJsonAsync<TodoDto[]>("/todos");
        var open = await _client.GetFromJsonAsync<TodoDto[]>("/todos?done=false");

        Assert.Equal([first.Id, second.Id], all!.Select(t => t.Id));
        Assert.Equal([first.Id], open!.Select(t => t.Id));
    }

    [Fact]
    public async Task Creating_a_todo_notifies_every_notification_handler()
    {
        var a = await CreateAsync("a");
        var b = await CreateAsync("b");

        var audit = await _client.GetFromJsonAsync<AuditResponse>("/audit");

        Assert.Equal(2, audit!.Created);
        Assert.Equal([$"created:{a.Id}", $"created:{b.Id}"], audit.Entries);
    }

    [Fact]
    public async Task Concurrent_requests_are_all_handled()
    {
        await Task.WhenAll(Enumerable.Range(0, 50).Select(i => CreateAsync($"todo {i}")));

        var audit = await _client.GetFromJsonAsync<AuditResponse>("/audit");
        var all = await _client.GetFromJsonAsync<TodoDto[]>("/todos");

        Assert.Equal(50, audit!.Created);
        Assert.Equal(50, all!.Length);
    }

    [Fact]
    public async Task A_rejected_command_is_audited_by_an_exception_action_and_still_returns_400()
    {
        var response = await _client.PostAsJsonAsync("/todos", new { title = "" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var audit = await _client.GetFromJsonAsync<AuditResponse>("/audit");
        Assert.Equal(["rejected:Title"], audit!.Entries);
    }

    [Fact]
    public async Task Renaming_uses_an_exception_handler_to_turn_a_missing_todo_into_404()
    {
        var todo = await CreateAsync("old");

        var renamed = await _client.PutAsJsonAsync($"/todos/{todo.Id}/title", new { title = "new" });
        var missing = await _client.PutAsJsonAsync($"/todos/{Guid.NewGuid()}/title", new { title = "new" });

        Assert.Equal("new", (await renamed.Content.ReadFromJsonAsync<TodoDto>())!.Title);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task A_post_processor_audits_successful_completions_only()
    {
        var todo = await CreateAsync("complete me");

        await _client.PostAsync($"/todos/{todo.Id}/complete", null);
        await _client.PostAsync($"/todos/{Guid.NewGuid()}/complete", null);

        var audit = await _client.GetFromJsonAsync<AuditResponse>("/audit");
        Assert.Equal([$"created:{todo.Id}", $"completed:{todo.Id}"], audit!.Entries);
    }

    [Fact]
    public async Task Requests_are_traced_through_the_telemetry_behavior()
    {
        var traced = new System.Collections.Concurrent.ConcurrentQueue<System.Diagnostics.Activity>();
        using var listener = new System.Diagnostics.ActivityListener
        {
            ShouldListenTo = s => s.Name == Mehedi.Mediator.Behaviors.MediatorTelemetry.ActivitySourceName,
            Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _) =>
                System.Diagnostics.ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = traced.Enqueue,
        };
        System.Diagnostics.ActivitySource.AddActivityListener(listener);

        var todo = await CreateAsync("trace me");
        await _client.PostAsJsonAsync("/todos", new { title = "" });

        Assert.Contains(traced, a => a.OperationName == nameof(CreateTodo) && a.Status == System.Diagnostics.ActivityStatusCode.Unset);
        Assert.Contains(traced, a => a.OperationName == nameof(CreateTodo) && a.Status == System.Diagnostics.ActivityStatusCode.Error
            && (string?)a.GetTagItem("error.type") == typeof(ValidationFailedException).FullName);
        Assert.NotEqual(Guid.Empty, todo.Id);
    }

    private sealed record AuditResponse(int Created, string[] Entries);
}
