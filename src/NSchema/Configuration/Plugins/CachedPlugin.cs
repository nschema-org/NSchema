using NSchema.Configuration.Domain;

namespace NSchema.Configuration.Plugins;

/// <summary>
/// A plugin package version found in the cache, restored for one framework.
/// </summary>
internal sealed record CachedPlugin(PackageId PackageId, SemanticVersion Version, FrameworkVersion Framework, string Path, long SizeBytes);
