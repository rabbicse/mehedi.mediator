using System.Globalization;

namespace Mehedi.Mediator.EndToEndTests;

/// <summary>
/// Packs the library (or takes the .nupkg CI already built, from MEDIATOR_E2E_PACKAGE_DIR) once for the whole class.
/// </summary>
public sealed class PackageFixture : IAsyncLifetime, IDisposable
{
    private readonly TempDirectory _work = new();

    public string FeedDirectory { get; private set; } = "";

    public string Version { get; private set; } = "";

    /// <summary>Isolated NuGet cache, so test package versions never land in the user's global cache.</summary>
    public string PackagesDirectory => Path.Combine(_work.Path, "packages");

    public async Task InitializeAsync()
    {
        var prebuilt = Environment.GetEnvironmentVariable("MEDIATOR_E2E_PACKAGE_DIR");
        if (!string.IsNullOrWhiteSpace(prebuilt))
        {
            FeedDirectory = Path.GetFullPath(prebuilt);
            var package = Directory.GetFiles(FeedDirectory, "Mehedi.Mediator.*.nupkg").Single(p => !p.EndsWith(".symbols.nupkg", StringComparison.Ordinal));
            Version = Path.GetFileNameWithoutExtension(package)["Mehedi.Mediator.".Length..];
            return;
        }

        FeedDirectory = Path.Combine(_work.Path, "feed");
        Version = "0.0.0-e2e." + DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        var project = Path.Combine(Repo.Root, "src", "Mehedi.Mediator", "Mehedi.Mediator.csproj");
        var result = await Cli.RunAsync("dotnet", $"pack \"{project}\" -c Release -o \"{FeedDirectory}\" -p:Version={Version}",
            Repo.Root, TimeSpan.FromMinutes(5));
        Assert.True(result.ExitCode == 0, $"dotnet pack failed:\n{result.Output}");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    public void Dispose() => _work.Dispose();
}

/// <summary>
/// End to end for a library: a brand-new app, outside this repository, installs the packed .nupkg from a local feed,
/// builds and runs. This catches what project-reference tests cannot: missing dependencies in the .nuspec, a wrong
/// target framework in the package, or public API that only works inside the solution.
/// </summary>
[Trait("Category", "E2E")]
public sealed class PackageConsumptionTests(PackageFixture package) : IClassFixture<PackageFixture>
{
    [Theory]
    [InlineData("net8.0")]
    [InlineData("net10.0")]
    public async Task A_new_app_can_install_and_use_the_package(string targetFramework)
    {
        using var app = new TempDirectory();
        var template = Path.Combine(AppContext.BaseDirectory, "Consumer");
        await File.WriteAllTextAsync(Path.Combine(app.Path, "Consumer.csproj"),
            (await File.ReadAllTextAsync(Path.Combine(template, "Consumer.csproj.template")))
                .Replace("$TFM$", targetFramework, StringComparison.Ordinal)
                .Replace("$VERSION$", package.Version, StringComparison.Ordinal));
        File.Copy(Path.Combine(template, "Program.cs.template"), Path.Combine(app.Path, "Program.cs"));
        await File.WriteAllTextAsync(Path.Combine(app.Path, "nuget.config"), $"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <clear />
                <add key="local" value="{package.FeedDirectory}" />
                <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
              </packageSources>
            </configuration>
            """);

        var result = await Cli.RunAsync("dotnet", "run -c Release", app.Path, TimeSpan.FromMinutes(5),
            new Dictionary<string, string> { ["NUGET_PACKAGES"] = package.PackagesDirectory });

        Assert.True(result.ExitCode == 0, $"The consumer app failed:\n{result.Output}");
        var lines = result.Output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains("send:hello e2e", lines);
        Assert.Contains("boxed:hello boxed", lines);
        Assert.Contains("stream:1,2,3", lines);
        Assert.Contains("log:tag:Greet,tag:Remember,void,tag:Greet,first:event,second:event", lines);
        Assert.Contains("missing:ok", lines);
    }
}
