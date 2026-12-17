using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using NSchema.Configuration.Domain;
using NSchema.Plugins;

namespace NSchema.Configuration.Plugins;

/// <summary>
/// Resolves NSchema plugins (providers and backends) from NuGet packages at runtime.
/// </summary>
/// <remarks>
/// Resolution and restore run under the project directory, so NuGet's own configuration discovery — a
/// NuGet.Config beside the project, a user-level feed, a credential provider — applies exactly as it would
/// to any project the user builds. The published closure is shared per user; the resolution is the project's.
/// </remarks>
internal sealed class PluginLoader(string projectDirectory, string? cacheRoot = null)
{
    private const string SynthAssemblyName = "nschema-plugin-host";

    // A cold restore (dotnet publish of the full dependency closure) can take tens of seconds;
    // under contention every waiter but the first only blocks for that one restore.
    private static readonly TimeSpan RestoreLockTimeout = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Exposes the plugin cache to check for available plugins.
    /// </summary>
    public PluginCache Cache { get; } = new(cacheRoot);

    /// <summary>
    /// Loads the plugin(s) the given package contains at the given version, restoring the package on first use.
    /// </summary>
    /// <param name="packageId">The plugin's NuGet package id.</param>
    /// <param name="version">The pinned version, keying the cache layout alongside the host's framework.</param>
    /// <param name="allowRestore">Whether a missing plugin may be restored, or must already be cached.</param>
    public Result<IReadOnlyList<INSchemaPlugin>> Load(PackageId packageId, SemanticVersion version, bool allowRestore = true)
    {
        // Restore the exact pin ("[x.y.z]") so NuGet treats it as exact, not a minimum.
        var published = EnsurePublished(packageId, version, $"[{version}]", allowRestore);
        if (published.IsFailure)
        {
            return Result.Failure<IReadOnlyList<INSchemaPlugin>>(published.Diagnostics);
        }

        return Load(packageId, Path.Combine(published.Value, SynthAssemblyName + ".dll"), version);
    }

    /// <summary>
    /// Loads the plugin(s) in an assembly already on disk, with no package, feed or cache involved.
    /// </summary>
    /// <param name="packageId">The assembly's simple name, which is what the load context is asked for.</param>
    /// <param name="assemblyPath">The absolute path to the plugin assembly.</param>
    /// <remarks>
    /// A plugin built with <c>EnableDynamicLoading</c> already carries the <c>.deps.json</c> and the closure the
    /// resolver needs, so there is nothing to restore and no version to key a cache by. The synthesised host that a
    /// package goes through exists only because a package has no build output to point a resolver at.
    /// </remarks>
    public Result<IReadOnlyList<INSchemaPlugin>> LoadFromPath(PackageId packageId, string assemblyPath) =>
        Load(packageId, assemblyPath, version: null);

    private Result<IReadOnlyList<INSchemaPlugin>> Load(PackageId packageId, string entryAssembly, SemanticVersion? version)
    {

        // Loading a third-party assembly through the isolated context is a genuine external-code boundary: a malformed
        // package, a type that won't instantiate, or a resolver failure surface as reflection/ALC exceptions. This is
        // the right place to catch — convert the failure to a diagnostic rather than let it escape unframed.
        try
        {
            var context = new PluginLoadContext(entryAssembly);
            var assembly = context.LoadFromAssemblyName(new AssemblyName(packageId.Value));

            // The engine handshake rejects a plugin built against an incompatible NSchema.Core before any of its
            // types are instantiated.
            var handshake = PluginHandshake.Validate(assembly);
            if (handshake.IsFailure)
            {
                return Result.Failure<IReadOnlyList<INSchemaPlugin>>(handshake.Diagnostics);
            }

            var plugins = assembly.GetExportedTypes()
                .Where(t => t is { IsAbstract: false, IsInterface: false } && typeof(INSchemaPlugin).IsAssignableFrom(t))
                .Select(t => (INSchemaPlugin)Activator.CreateInstance(t)!)
                .ToList();

            if (plugins.Count == 0)
            {
                return PluginDiagnostics.NoPluginInPackage(packageId);
            }

            return Result.Success<IReadOnlyList<INSchemaPlugin>>(plugins);
        }
        catch (Exception ex) when (ex is TypeLoadException or MissingMemberException)
        {
            // A missing type or member across the plugin boundary means the package was built against a different NSchema.Core.
            return PluginDiagnostics.IncompatiblePlugin(packageId, version, ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return PluginDiagnostics.LoadFailed(packageId, version, ex.Message);
        }
    }

    /// <summary>
    /// Restores each reference into the cache, narrating whether it was freshly fetched or already present.
    /// </summary>
    /// <returns>Success, or the first reference's failure — an unloadable plugin is the operator's to fix.</returns>
    public Result Restore(IEnumerable<PluginReference> references, IConsoleReporter reporter)
    {
        foreach (var reference in references)
        {
            // A path is neither fetched nor cached, so the fetch narration would be a lie; say where it came from
            // instead, which is also the every-run reminder that this project is not reproducible from its lockfile.
            if (reference.Origin is ResolvedPath fromPath)
            {
                var loadedFromPath = LoadFromPath(reference.PackageId, fromPath.AssemblyPath);
                if (loadedFromPath.IsFailure)
                {
                    return Result.From(loadedFromPath.Diagnostics);
                }

                reporter.Success($"{reference.PackageId} (from {fromPath.AssemblyPath})");
                continue;
            }

            // Probe before loading so the narration distinguishes a real fetch from an instant cache hit; either way
            // the plugin is loaded (and so revalidated).
            var alreadyInstalled = Cache.Contains(reference.PackageId, reference.Version!);
            if (!alreadyInstalled)
            {
                reporter.Announce($"Restoring {reference.PackageId} {reference.Version}...");
            }

            var loaded = Load(reference.PackageId, reference.Version!);
            if (loaded.IsFailure)
            {
                return Result.From(loaded.Diagnostics);
            }

            if (alreadyInstalled)
            {
                reporter.Success($"{reference.PackageId} {reference.Version} (already installed)");
            }
            else
            {
                reporter.Success($"{reference.PackageId} {reference.Version} (installed)");
            }
        }

        return Result.Success();
    }

    /// <summary>
    /// The newest version of <paramref name="packageId"/> the configured feeds offer that this host can load (its
    /// NSchema.Core major), prereleases included. Used when scaffolding, where no version is pinned yet.
    /// </summary>
    public Result<SemanticVersion> ResolveLatestVersion(PackageId packageId) =>
        AvailableVersions(packageId.Value).Max()
        ?? Result.Failure<SemanticVersion>(PluginDiagnostics.NoCompatibleVersion(packageId, HostMajor));

    /// <summary>
    /// The highest available version of <paramref name="package"/> that <paramref name="range"/> admits, within this
    /// host's NSchema.Core major. Resolution is ours: the feed enumerates the candidates, the range makes the pick.
    /// </summary>
    public Result<SemanticVersion> ResolveHighest(PackageId package, VersionRange range) =>
        range.Highest(AvailableVersions(package.Value))
        ?? Result.Failure<SemanticVersion>(PluginDiagnostics.NoMatchingVersion(package, range, HostMajor));

    // Every version of the package the configured feeds offer, within this host's Core major — the candidate set our
    // own resolution picks from. 'dotnet package search' honours the user's NuGet sources; prereleases are enumerated
    // so the range decides whether they count, not the feed query.
    private IReadOnlyList<SemanticVersion> AvailableVersions(PackageId packageId)
    {
        var json = RunDotnet(projectDirectory, "package", "search", packageId.Value, "--exact-match", "--prerelease", "--format", "json").Require();

        using var document = JsonDocument.Parse(json);
        var versions = new List<SemanticVersion>();
        foreach (var source in document.RootElement.GetProperty("searchResult").EnumerateArray())
        {
            foreach (var package in source.GetProperty("packages").EnumerateArray())
            {
                if (SemanticVersion.TryParse(package.GetProperty("version").GetString() ?? string.Empty, out var version)
                    && version.Major == HostMajor)
                {
                    versions.Add(version);
                }
            }
        }

        return versions;
    }

    private static int HostMajor =>
        typeof(INSchemaPlugin).Assembly.GetName().Version?.Major
        ?? throw new InvalidOperationException("Could not determine the host NSchema.Core major version.");

    private Result<string> EnsurePublished(PackageId packageId, SemanticVersion version, string restoreVersion, bool allowRestore)
    {
        var publishDir = Cache.PublishDirectory(packageId, version);
        var pluginAssembly = Cache.PluginAssembly(packageId, version);

        // Fast path: a completed publish closure is reused across runs.
        if (File.Exists(pluginAssembly))
        {
            return publishDir;
        }

        // --no-init: stay offline and require the plugin to be cached already.
        if (!allowRestore)
        {
            return PluginDiagnostics.NotRestored(packageId, version);
        }

        // Concurrent runs share this cache, so serialize the restore of a given version across processes.
        Directory.CreateDirectory(Cache.FrameworkDirectory(packageId, version));
        using var restoreLock = FileLock.Acquire(Cache.LockFile(packageId, version), RestoreLockTimeout);
        if (restoreLock is null)
        {
            return PluginDiagnostics.RestoreTimeout(packageId, version);
        }

        // Re-check under the lock: another process may have completed the restore while we were waiting for it.
        if (File.Exists(pluginAssembly))
        {
            return publishDir;
        }

        // The synth project lives under the project being restored: NuGet roots configuration discovery at
        // the project file, so this is what lets the user's own sources apply.
        var projectDir = ScratchDirectory(packageId, version);
        Directory.CreateDirectory(projectDir);
        File.WriteAllText(Path.Combine(projectDir, SynthAssemblyName + ".csproj"), SynthProject(packageId.Value, restoreVersion, Cache.Framework));

        // NuGet configuration is the only thing the synth build should inherit from its surroundings. MSBuild
        // walks the same tree for its directory files — a repo using central package management would reject
        // the inline version (NU1008) — so empty stoppers end that search here.
        foreach (var stopper in (string[])["Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props"])
        {
            File.WriteAllText(Path.Combine(projectDir, stopper), "<Project />");
        }

        // The SDK is chosen from the working directory, and a global.json further up may pin one too old to target
        // this host's framework. That pin governs the user's own builds, not this one.
        File.WriteAllText(Path.Combine(projectDir, "global.json"), "{}");

        // Publish into a staging dir and atomically rename it onto the publish dir, so the lock-free fast path above
        // never sees a partially-populated closure.
        var staging = Cache.StagingDirectory(packageId, version);
        if (Directory.Exists(staging))
        {
            Directory.Delete(staging, recursive: true);
        }

        var publish = RunDotnet(projectDir, "publish", Path.Combine(projectDir, SynthAssemblyName + ".csproj"), "-c", "Release", "-o", staging);
        if (publish.IsFailure)
        {
            // NETSDK1045: no installed SDK can target the framework this host was built for.
            return publish.Errors.Any(e => e.Message.Contains("NETSDK1045", StringComparison.Ordinal))
                ? PluginDiagnostics.SdkCannotTargetHost(Cache.Framework)
                : Result.Failure<string>(publish.Diagnostics);
        }

        if (!File.Exists(Path.Combine(staging, packageId.Value + ".dll")))
        {
            return PluginDiagnostics.AssemblyMissing(packageId, version);
        }

        // A leftover from an interrupted earlier restore would block the rename; we hold the lock, so clearing it is safe.
        if (Directory.Exists(publishDir))
        {
            Directory.Delete(publishDir, recursive: true);
        }

        Directory.Move(staging, publishDir);
        TryDeleteScratch(packageId);

        return publishDir;
    }

    // EnableDynamicLoading emits the .deps.json and copies the full dependency closure that the load context needs.
    private static string SynthProject(string packageId, string version, FrameworkVersion framework) =>
        $"""
         <Project Sdk="Microsoft.NET.Sdk">
           <PropertyGroup>
             <TargetFramework>{framework}</TargetFramework>
             <EnableDynamicLoading>true</EnableDynamicLoading>
             <IsPackable>false</IsPackable>
           </PropertyGroup>
           <ItemGroup>
             <PackageReference Include="{packageId}" Version="{version}" />
           </ItemGroup>
         </Project>
         """;

    private string ScratchDirectory(PackageId packageId, SemanticVersion version) =>
        Path.Combine(projectDirectory, ".nschema", "restore", packageId.Value, version.ToString());

    // The scratch is transient: once the closure is published to the shared cache, nothing reads it again.
    private void TryDeleteScratch(PackageId packageId)
    {
        try
        {
            Directory.Delete(Path.Combine(projectDirectory, ".nschema", "restore", packageId.Value), recursive: true);
        }
        catch (IOException)
        {
            // A locked file on Windows is harmless; the next restore overwrites it.
        }
    }

    // Runs 'dotnet' and returns its standard output on success. Launching the external process is a genuine
    // external-code boundary, so catching a missing SDK is correct here.
    private static Result<string> RunDotnet(string workingDirectory, params string[] args)
    {
        var startInfo = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = workingDirectory,
        };

        foreach (var arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        Process process;
        try
        {
            process = Process.Start(startInfo)!;
        }
        catch (Win32Exception)
        {
            return PluginDiagnostics.DotnetNotFound();
        }

        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        var stdout = output.GetAwaiter().GetResult();

        if (process.ExitCode != 0)
        {
            return Result.From(stdout, [PluginDiagnostics.DotnetFailed(process.ExitCode, stdout + error.GetAwaiter().GetResult())]);
        }

        return Result.Success(stdout);
    }

    private sealed class PluginLoadContext(string entryAssemblyPath) : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver _resolver = new(entryAssemblyPath);

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            // Defer the shared contract and framework assemblies to the host's (default) context,
            // so that types such as IDatabaseIntrospector are the SAME Type on both sides of the boundary;
            // isolate everything else (Npgsql, the AWS SDK, ...) within this context.
            if (IsSharedWithHost(assemblyName.Name) && FromHost(assemblyName) is { } shared)
            {
                return shared;
            }

            var path = _resolver.ResolveAssemblyToPath(assemblyName);
            return path is null ? null : LoadFromAssemblyPath(path);
        }

        private static Assembly? FromHost(AssemblyName assemblyName)
        {
            try
            {
                return Default.LoadFromAssemblyName(assemblyName);
            }
            catch (Exception exception) when (exception is FileNotFoundException or FileLoadException)
            {
                // The host does not carry it, so the plugin's own closure has to.
                return null;
            }
        }

        // A plugin's dependency closure can carry native libraries (e.g. SQLite's e_sqlite3); resolve them from the
        // same publish closure the managed assemblies load from.
        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
        {
            var path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
            return path is null ? IntPtr.Zero : LoadUnmanagedDllFromPath(path);
        }

        private static bool IsSharedWithHost(string? name) =>
            name is "NSchema.Core"
            || (name?.StartsWith("System.", StringComparison.Ordinal) ?? false)
            || (name?.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal) ?? false);
    }
}
