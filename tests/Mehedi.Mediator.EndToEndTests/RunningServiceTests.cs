using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;

namespace Mehedi.Mediator.EndToEndTests;

/// <summary>
/// Starts the sample Web API as a real process on a real TCP port (Kestrel, production environment, no test server)
/// and walks a user journey over HTTP. Set MEDIATOR_E2E_BASE_URL to run the same journey against an already deployed
/// instance instead.
/// </summary>
public sealed class SampleServiceFixture : IAsyncLifetime
{
    private Process? _process;
    private StringBuilder? _output;

    public HttpClient Client { get; private set; } = null!;

    public string Output => _output?.ToString() ?? "";

    public async Task InitializeAsync()
    {
        var external = Environment.GetEnvironmentVariable("MEDIATOR_E2E_BASE_URL");
        if (!string.IsNullOrWhiteSpace(external))
        {
            Client = new HttpClient { BaseAddress = new Uri(external) };
            return;
        }

#if DEBUG
        const string configuration = "Debug";
#else
        const string configuration = "Release";
#endif
        var projectDir = Path.Combine(Repo.Root, "samples", "Mehedi.Mediator.Samples.WebApi");
        var appDir = Path.Combine(projectDir, "bin", configuration, "net10.0");
        var dll = Path.Combine(appDir, "Mehedi.Mediator.Samples.WebApi.dll");
        if (!File.Exists(dll))
        {
            var build = await Cli.RunAsync("dotnet", $"build \"{projectDir}\" -c {configuration}", Repo.Root, TimeSpan.FromMinutes(5));
            Assert.True(build.ExitCode == 0, $"Building the sample failed:\n{build.Output}");
        }

        var baseUrl = $"http://127.0.0.1:{Cli.FreeTcpPort()}";
        _process = Cli.Start("dotnet", $"\"{dll}\" --urls {baseUrl}", appDir,
            new Dictionary<string, string> { ["ASPNETCORE_ENVIRONMENT"] = "Production" }, out var output);
        _output = output;
        Client = new HttpClient { BaseAddress = new Uri(baseUrl) };

        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromSeconds(60))
        {
            if (_process.HasExited)
            {
                throw new InvalidOperationException($"The sample exited with code {_process.ExitCode}:\n{Output}");
            }

            try
            {
                if ((await Client.GetAsync("/health")).IsSuccessStatusCode)
                {
                    return;
                }
            }
            catch (HttpRequestException)
            {
                // Not listening yet.
            }

            await Task.Delay(250);
        }

        throw new TimeoutException($"The sample did not become healthy within 60 s:\n{Output}");
    }

    public Task DisposeAsync()
    {
        Client?.Dispose();
        if (_process is { HasExited: false })
        {
            _process.Kill(entireProcessTree: true);
            _process.WaitForExit(10_000);
        }

        _process?.Dispose();
        return Task.CompletedTask;
    }
}

[Trait("Category", "E2E")]
public sealed class RunningServiceTests(SampleServiceFixture service) : IClassFixture<SampleServiceFixture>
{
    private HttpClient Client => service.Client;

    [Fact]
    public async Task A_user_can_create_complete_list_and_delete_a_todo()
    {
        var title = $"e2e {Guid.NewGuid():N}";

        var created = await Client.PostAsJsonAsync("/todos", new { title });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var todo = (await created.Content.ReadFromJsonAsync<Todo>())!;

        Assert.Equal(title, (await Client.GetFromJsonAsync<Todo>(created.Headers.Location!.OriginalString))!.Title);
        Assert.Equal(HttpStatusCode.NoContent, (await Client.PostAsync($"/todos/{todo.Id}/complete", null)).StatusCode);

        var done = await Client.GetFromJsonAsync<Todo[]>("/todos?done=true");
        Assert.Contains(done!, t => t.Id == todo.Id && t.Done);

        var audit = await Client.GetFromJsonAsync<Audit>("/audit");
        Assert.Contains($"created:{todo.Id}", audit!.Entries);

        Assert.Equal(HttpStatusCode.NoContent, (await Client.DeleteAsync($"/todos/{todo.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Client.GetAsync($"/todos/{todo.Id}")).StatusCode);
    }

    [Fact]
    public async Task Invalid_input_gets_a_problem_details_400()
    {
        var response = await Client.PostAsJsonAsync("/todos", new { title = "" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    private sealed record Todo(Guid Id, string Title, bool Done);

    private sealed record Audit(int Created, string[] Entries);
}
