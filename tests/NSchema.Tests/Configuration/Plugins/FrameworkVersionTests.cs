using NSchema.Configuration.Plugins;

namespace NSchema.Tests.Configuration.Plugins;

public sealed class FrameworkVersionTests
{
    [Fact]
    public void Parse_Moniker_ReadsMajorAndMinor() =>
        FrameworkVersion.Parse("net11.0").ShouldBe(new FrameworkVersion(11, 0));

    [Theory]
    [InlineData("net10.0")]
    [InlineData("net11.0")]
    public void ToString_RoundTripsTheMoniker(string moniker) =>
        FrameworkVersion.Parse(moniker).ToString().ShouldBe(moniker);

    [Theory]
    [InlineData("")]
    [InlineData("publish")]
    [InlineData("net")]
    [InlineData("net11")]
    [InlineData("net11.0.1")]
    [InlineData("net11.x")]
    [InlineData("net11.0-windows")]
    [InlineData("netstandard2.0")]
    [InlineData("NET11.0")]
    public void TryParse_NotAMoniker_Fails(string text) =>
        FrameworkVersion.TryParse(text, null, out _).ShouldBeFalse();

    [Fact]
    public void Parse_NotAMoniker_Throws() =>
        Should.Throw<FormatException>(() => FrameworkVersion.Parse("publish"));

    [Fact]
    public void CompareTo_OrdersByVersionNotByText()
    {
        // Arrange — as text, "net10.0" sorts before "net9.0".
        FrameworkVersion[] frameworks = [new(11, 0), new(9, 0), new(10, 0)];

        // Act + Assert
        frameworks.Order().ShouldBe([new(9, 0), new(10, 0), new(11, 0)]);
    }

    [Fact]
    public void Host_IsTheFrameworkTheCliWasBuiltFor()
    {
#if NET11_0
        FrameworkVersion.Host.ShouldBe(new FrameworkVersion(11, 0));
#elif NET10_0
        FrameworkVersion.Host.ShouldBe(new FrameworkVersion(10, 0));
#else
#error Add the expected framework for this target.
#endif
    }
}
