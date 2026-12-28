using NSchema.Extensions;
using Spectre.Console;
using Wolfe.Toolbox.Spectre;

namespace NSchema.Tests.Extensions;

public sealed class ConsoleExtensionsTests : IDisposable
{
    private readonly string? _originalNoColor = Environment.GetEnvironmentVariable("NO_COLOR");
    private readonly string? _originalGitHubActions = Environment.GetEnvironmentVariable("GITHUB_ACTIONS");

    public ConsoleExtensionsTests()
    {
        Environment.SetEnvironmentVariable("NO_COLOR", null);
        // Spectre turns escape codes back on for a CI host, which is where stderr would go its own way.
        Environment.SetEnvironmentVariable("GITHUB_ACTIONS", "true");
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("NO_COLOR", _originalNoColor);
        Environment.SetEnvironmentVariable("GITHUB_ACTIONS", _originalGitHubActions);
    }

    [Fact]
    public void CreateStandardError_IsWithoutColor_WhenTheOutputConsoleIs()
    {
        // Arrange
        var output = ConsoleFactory.Create(new StringWriter(), color: false);

        // Act
        var error = output.CreateStandardError();

        // Assert
        error.Profile.Capabilities.ColorSystem.ShouldBe(ColorSystem.NoColors);
        error.Profile.Capabilities.Ansi.ShouldBeFalse();
    }
}
