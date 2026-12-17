using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Runtime.Versioning;
using System.Text.Json.Serialization;
using NSchema.Model.Serialization;

namespace NSchema.Configuration.Plugins;

/// <summary>
/// Represents a .NET target framework, of the form <c>net11.0</c>.
/// </summary>
/// <param name="Major">The major version.</param>
/// <param name="Minor">The minor version.</param>
[JsonConverter(typeof(ParsableJsonConverter<FrameworkVersion>))]
internal sealed record FrameworkVersion(int Major, int Minor) : IComparable<FrameworkVersion>, IParsable<FrameworkVersion>
{
    private const string Prefix = "net";

    /// <summary>
    /// The framework this build of the CLI targets.
    /// </summary>
    /// <remarks>
    /// Uses the compiled target rather than the running runtime because a build
    /// can roll forward onto a newer runtime, but it still needs to keep the
    /// Microsoft.Extensions.* packages on the same major dotnet version.
    /// </remarks>
    public static FrameworkVersion Host { get; } = OfAssembly(typeof(FrameworkVersion).Assembly);

    /// <summary>
    /// Parses <paramref name="value"/> as a .NET target framework, throwing on error.
    /// </summary>
    public static FrameworkVersion Parse(string value, IFormatProvider? provider = null) => TryParse(value, provider, out var framework)
        ? framework
        : throw new FormatException($"'{value}' is not a valid target framework.");

    /// <summary>
    /// Parses <paramref name="s"/> as a .NET target framework.
    /// </summary>
    public static bool TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, [MaybeNullWhen(false)] out FrameworkVersion result)
    {
        result = null;
        if (s is null || !s.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var parts = s[Prefix.Length..].Split('.');
        if (parts.Length == 2
            && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minor))
        {
            result = new FrameworkVersion(major, minor);
        }

        return result is not null;
    }

    /// <inheritdoc />
    public int CompareTo(FrameworkVersion? other)
    {
        if (other is null)
        {
            return 1;
        }

        var major = Major.CompareTo(other.Major);
        return major != 0 ? major : Minor.CompareTo(other.Minor);
    }

    /// <summary>
    /// The moniker, e.g. <c>net11.0</c>.
    /// </summary>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Prefix}{Major}.{Minor}");

    /// <summary>
    /// Gets the target framework of the given assembly.
    /// </summary>
    private static FrameworkVersion OfAssembly(Assembly assembly)
    {
        var name = assembly.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName
            ?? throw new InvalidOperationException($"'{assembly.GetName().Name}' does not record its target framework.");

        var version = new FrameworkName(name).Version;
        return new FrameworkVersion(version.Major, version.Minor);
    }
}
