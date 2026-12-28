using NSchema.Commands;
using NSchema.Configuration;

namespace NSchema.Tests.Configuration;

public sealed class CommonOptionsTests : IDisposable
{
    private readonly string? _originalNoColor = Environment.GetEnvironmentVariable(EnvironmentVariables.NoColor);

    public CommonOptionsTests() => Environment.SetEnvironmentVariable(EnvironmentVariables.NoColor, null);

    public void Dispose() => Environment.SetEnvironmentVariable(EnvironmentVariables.NoColor, _originalNoColor);

    [Theory]
    [InlineData("1")]
    [InlineData("true")]
    // NO_COLOR disables colour whenever it is present and non-empty, whatever the value says — including "0".
    [InlineData("0")]
    public void NoColor_ResolvesTrue_WhenTheEnvironmentVariableIsPresent(string raw)
    {
        // Arrange
        Environment.SetEnvironmentVariable(EnvironmentVariables.NoColor, raw);
        var parseResult = RootCommand.Create().Parse(["plan"]);

        // Act / Assert
        CommonOptions.NoColor.GetValueOrDefault(parseResult, false).ShouldBeTrue();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void NoColor_ResolvesFalse_WhenTheEnvironmentVariableIsAbsentOrEmpty(string? raw)
    {
        // Arrange
        Environment.SetEnvironmentVariable(EnvironmentVariables.NoColor, raw);
        var parseResult = RootCommand.Create().Parse(["plan"]);

        // Act / Assert
        CommonOptions.NoColor.GetValueOrDefault(parseResult, false).ShouldBeFalse();
    }
}
