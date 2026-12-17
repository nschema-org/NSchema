using NSchema.Configuration.Domain;

namespace NSchema.Configuration.Plugins;

/// <summary>
/// Owns the on-disk layout of the plugin cache (<c>~/.nschema/plugins</c>).
/// </summary>
internal sealed class PluginCache(string? root = null, FrameworkVersion? framework = null)
{
    // A leftover scratch dir some earlier resolutions floated into; it is not a real pinned version, so listings skip it.
    internal const string ResolveDirectoryName = "_resolve";

    private const string PublishDirectoryName = "publish";
    private const string ProjectDirectoryName = "proj";

    // The restore publishes here first, then atomically renames it onto the publish dir.
    private const string StagingDirectoryName = ".staging";

    // Per-version lock file guarding the restore (see FileLock). Lives beside publish inside the framework dir.
    private const string LockFileName = ".lock";

    /// <summary>
    /// The cache root, e.g. <c>~/.nschema/plugins</c>.
    /// </summary>
    public string Root { get; } = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nschema", "plugins");

    /// <summary>
    /// The framework version this cache targets.
    /// </summary>
    public FrameworkVersion Framework { get; } = framework ?? FrameworkVersion.Host;

    public string VersionDirectory(PackageId packageId, SemanticVersion version) => Path.Combine(Root, packageId.Value, version.ToString());

    public string FrameworkDirectory(PackageId packageId, SemanticVersion version) =>
        Path.Combine(VersionDirectory(packageId, version), Framework.ToString());

    public string PublishDirectory(PackageId packageId, SemanticVersion version) =>
        Path.Combine(FrameworkDirectory(packageId, version), PublishDirectoryName);

    public string ProjectDirectory(PackageId packageId, SemanticVersion version) =>
        Path.Combine(VersionDirectory(packageId, version), ProjectDirectoryName);

    public string StagingDirectory(PackageId packageId, SemanticVersion version) =>
        Path.Combine(FrameworkDirectory(packageId, version), StagingDirectoryName);

    /// <summary>
    /// The lock file serializing a given version's restore. Its parent (the framework directory) must exist first.
    /// </summary>
    public string LockFile(PackageId packageId, SemanticVersion version) =>
        Path.Combine(FrameworkDirectory(packageId, version), LockFileName);

    // A plugin counts as restored once its own assembly sits in the publish closure — the same probe the loader makes.
    public string PluginAssembly(PackageId packageId, SemanticVersion version) =>
        Path.Combine(PublishDirectory(packageId, version), packageId.Value + ".dll");

    /// <summary>
    /// Whether the given package version has been restored into the cache for this cache's framework.
    /// </summary>
    public bool Contains(PackageId packageId, SemanticVersion version) => File.Exists(PluginAssembly(packageId, version));

    /// <summary>
    /// Enumerates the restored plugins in the cache, for every framework, ordered by package, version, then framework.
    /// </summary>
    public IReadOnlyList<CachedPlugin> List()
    {
        if (!Directory.Exists(Root))
        {
            return [];
        }

        var cached = new List<CachedPlugin>();
        foreach (var packageDir in Directory.EnumerateDirectories(Root))
        {
            var packageName = Path.GetFileName(packageDir);
            if (!PackageId.IsValid(packageName))
            {
                continue;
            }

            var packageId = new PackageId(packageName);
            foreach (var versionDir in Directory.EnumerateDirectories(packageDir))
            {
                var versionName = Path.GetFileName(versionDir);

                // Skip the _resolve scratch dir and any dir that isn't a version.
                if (versionName == ResolveDirectoryName || !SemanticVersion.TryParse(versionName, out var version))
                {
                    continue;
                }

                foreach (var frameworkDir in Directory.EnumerateDirectories(versionDir))
                {
                    // Skip any dir that isn't a framework, and any half-finished restore that never produced the
                    // plugin assembly.
                    if (!FrameworkVersion.TryParse(Path.GetFileName(frameworkDir), null, out var framework)
                        || !File.Exists(Path.Combine(frameworkDir, PublishDirectoryName, packageName + ".dll")))
                    {
                        continue;
                    }

                    cached.Add(new CachedPlugin(packageId, version, framework, frameworkDir, DirectorySize(frameworkDir)));
                }
            }
        }

        return cached
            .OrderBy(p => p.PackageId.Value, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Version)
            .ThenBy(p => p.Framework)
            .ToList();
    }

    /// <summary>
    /// Removes a package from the cache, for every framework: a single <paramref name="version"/>, or every restored
    /// version when it is <see langword="null"/>. Returns the entries removed (empty when nothing matched).
    /// </summary>
    public IReadOnlyList<CachedPlugin> Remove(PackageId packageId, SemanticVersion? version)
    {
        var removed = List()
            .Where(p => p.PackageId == packageId && (version is null || p.Version == version))
            .ToList();

        // The version dir goes whole, so nothing a restore left beside the closures outlives them.
        foreach (var versionDir in removed.Select(p => VersionDirectory(p.PackageId, p.Version)).Distinct())
        {
            Directory.Delete(versionDir, recursive: true);
        }

        // Once no restored versions remain, drop the whole package folder so leftovers (the _resolve scratch dir, a
        // half-finished restore) don't linger and the cache listing stays clean.
        var packageDir = Path.Combine(Root, packageId.Value);
        if (Directory.Exists(packageDir) && List().All(p => p.PackageId != packageId))
        {
            Directory.Delete(packageDir, recursive: true);
        }

        return removed;
    }

    /// <summary>
    /// Removes every entry from the cache, returning the restored plugins that were present.
    /// </summary>
    public IReadOnlyList<CachedPlugin> Clear()
    {
        var cleared = List();
        if (Directory.Exists(Root))
        {
            Directory.Delete(Root, recursive: true);
        }

        return cleared;
    }

    private static long DirectorySize(string path) =>
        new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length);
}
