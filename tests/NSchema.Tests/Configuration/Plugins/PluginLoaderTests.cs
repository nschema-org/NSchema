using NSchema.Configuration.Domain;
using NSchema.Configuration.Plugins;
using NSchema.Plan.Plugins;
using NSchema.Plugins;

namespace NSchema.Tests.Configuration.Plugins;

/// <summary>
/// The keystone end-to-end proof of the plugin architecture: restores each real published database plugin from
/// nuget.org, loads it into an isolated <see cref="System.Runtime.Loader.AssemblyLoadContext"/>, and drives it
/// through the contract. Requires the .NET SDK and network access (it runs <c>dotnet publish</c>) — slow on first
/// run while the closure is restored, cached thereafter.
/// </summary>
public sealed class PluginLoaderTests : IDisposable
{
    private static readonly PackageId Package = new("NSchema.Postgres");
    private static SemanticVersion Version => PublishedPlugins.Postgres;

    private readonly string _cacheRoot = Path.Combine(Path.GetTempPath(), "nschema-plugin-tests", Guid.NewGuid().ToString("N"));

    // A bare project directory: no NuGet.Config anywhere up the temp chain, so the default sources apply.
    private readonly string _projectDirectory = Directory.CreateTempSubdirectory("nschema-plugin-project-").FullName;

    /// <summary>
    /// Every published database plugin, so that one whose closure differs from Postgres' cannot go unloaded.
    /// </summary>
    public static TheoryData<string, string> DatabasePlugins => new()
    {
        { "NSchema.Postgres", "Host=localhost;Database=app" },
        { "NSchema.SqlServer", "Server=localhost;Database=app" },
        { "NSchema.Sqlite", "Data Source=app.db" },
    };

    public void Dispose()
    {
        if (Directory.Exists(_cacheRoot))
        {
            Directory.Delete(_cacheRoot, recursive: true);
        }
        if (Directory.Exists(_projectDirectory))
        {
            Directory.Delete(_projectDirectory, recursive: true);
        }
    }

    [Theory]
    [MemberData(nameof(DatabasePlugins))]
    public void Load_RealDatabasePlugin_DiscoversDatabasePluginAndConfiguresHost(string package, string connectionString)
    {
        // Arrange
        var loader = new PluginLoader(_projectDirectory, _cacheRoot);

        // Act — restore + load + discover by capability (a plugin has no name of its own).
        var plugin = loader.Load(new PackageId(package), PublishedPlugins.Of(package))
            .Require()
            .OfType<INSchemaDatabasePlugin>()
            .Single();

        // Act — drive the plugin (in its own ALC) against the host's builder. Configure is where a plugin first
        // touches its own dependency closure, so a package the host cannot supply fails here and nowhere earlier.
        var builder = NSchemaApplication.CreateBuilder();
        var config = new PluginSettings(new PluginLabel("database"), new Dictionary<string, string?>
        {
            ["connection_string"] = connectionString,
        });
        var result = plugin.Configure(builder, config);

        // Assert — the plugin registered the HOST's SqlDialect: proof the contract types unify across the
        // AssemblyLoadContext boundary (Core was deferred to the default context).
        result.IsSuccess.ShouldBeTrue();
        result.Errors.ShouldBeEmpty();
        builder.Services.ShouldContain(d => d.ServiceType == typeof(SqlDialect));
    }

    [Fact]
    public void ResolveLatestVersion_ReturnsAVersionInTheHostMajor()
    {
        // Arrange
        var loader = new PluginLoader(_projectDirectory, _cacheRoot);

        // Act — floats NSchema.Postgres within this CLI's NSchema.Core major and reads back the resolved version.
        var version = loader.ResolveLatestVersion(Package);

        // Assert — a concrete 5.x version is pinned (the exact build floats as new ones publish).
        version.Require().ToString().ShouldStartWith("5.");
    }

    [Fact]
    public void Load_RacingColdCache_AllConcurrentCallersSucceed()
    {
        // Arrange — several loaders share one cold cache, mirroring parallel integration tests that each spin up their
        // own throwaway database and restore the same plugin at the same moment.
        const int concurrency = 4;
        var loaded = new bool[concurrency];

        // Act — race the restore. Before the cross-process restore lock this collided inside `dotnet publish`
        // ("the process cannot access the file ... because it is being used by another process").
        Parallel.For(0, concurrency, i => loaded[i] = new PluginLoader(_projectDirectory, _cacheRoot)
            .Load(Package, Version)
            .Require()
            .OfType<INSchemaDatabasePlugin>()
            .Any());

        // Assert — every racer ended up with the working plugin, and exactly one publish closure landed in the cache.
        loaded.ShouldAllBe(found => found);
        new PluginCache(_cacheRoot).List().ShouldHaveSingleItem();
    }

    [Fact]
    public void Load_ProjectInsideARepoWithCentralPackageManagement_StillRestores()
    {
        // Arrange — the project sits inside a repo whose root manages package versions centrally. The synth
        // restore project must not inherit that context, or its inline version is rejected (NU1008).
        var repoRoot = Directory.CreateTempSubdirectory("nschema-cpm-repo-");
        File.WriteAllText(Path.Combine(repoRoot.FullName, "Directory.Packages.props"),
            """
            <Project>
              <PropertyGroup>
                <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
              </PropertyGroup>
            </Project>
            """);
        var project = Directory.CreateDirectory(Path.Combine(repoRoot.FullName, "db"));

        try
        {
            // Act
            var plugins = new PluginLoader(project.FullName, _cacheRoot)
                .Load(new PackageId("NSchema.Sqlite"), PublishedPlugins.Sqlite)
                .Require();

            // Assert
            plugins.OfType<INSchemaDatabasePlugin>().ShouldHaveSingleItem();
        }
        finally
        {
            repoRoot.Delete(recursive: true);
        }
    }

    [Fact]
    public void Load_ProjectInsideARepoPinningAnUnavailableSdk_StillRestores()
    {
        // Arrange — the project sits inside a repo whose global.json selects an SDK that cannot build for this
        // host. The restore must choose its own SDK, or it fails before it starts.
        var repoRoot = Directory.CreateTempSubdirectory("nschema-sdk-pin-repo-");
        File.WriteAllText(Path.Combine(repoRoot.FullName, "global.json"),
            """
            { "sdk": { "version": "1.0.0", "rollForward": "disable" } }
            """);
        var project = Directory.CreateDirectory(Path.Combine(repoRoot.FullName, "db"));

        try
        {
            // Act
            var plugins = new PluginLoader(project.FullName, _cacheRoot)
                .Load(new PackageId("NSchema.Sqlite"), PublishedPlugins.Sqlite)
                .Require();

            // Assert
            plugins.OfType<INSchemaDatabasePlugin>().ShouldHaveSingleItem();
        }
        finally
        {
            repoRoot.Delete(recursive: true);
        }
    }

    [Fact]
    public void Load_RestoresForTheHostFramework()
    {
        // Arrange
        var loader = new PluginLoader(_projectDirectory, _cacheRoot);

        // Act
        loader.Load(Package, Version).Require();

        // Assert
        new PluginCache(_cacheRoot).List().ShouldHaveSingleItem().Framework.ShouldBe(FrameworkVersion.Host);
    }

    [Fact]
    public void Load_WithoutRestore_WhenNotCached_FailsWithDiagnostic()
    {
        // Arrange — a fresh cache, so the plugin is not present.
        var loader = new PluginLoader(_projectDirectory, _cacheRoot);

        // Act — allowRestore: false (the --no-init path) must not reach the network; it fails fast as a diagnostic,
        // not an exception. No restore happens here, so this case needs neither the SDK nor network.
        var result = loader.Load(Package, Version, allowRestore: false);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Errors.Select(e => e.Message).ShouldContain(m => m.Contains("--no-init"));
    }

    [Fact]
    public void Load_WithoutRestore_AfterCaching_Succeeds()
    {
        // Arrange — warm the cache with a normal (restoring) load.
        var loader = new PluginLoader(_projectDirectory, _cacheRoot);
        loader.Load(Package, Version).Require();

        // Act — a subsequent cache-only load (the --no-init path) succeeds without restoring.
        var plugins = loader.Load(Package, Version, allowRestore: false).Require();

        // Assert
        plugins.OfType<INSchemaDatabasePlugin>().ShouldHaveSingleItem();
    }
}
