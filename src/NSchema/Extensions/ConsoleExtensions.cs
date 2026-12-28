using Spectre.Console;
using Wolfe.Toolbox.Spectre;

namespace NSchema.Extensions;

internal static class ConsoleExtensions
{
    extension(IAnsiConsole output)
    {
        /// <summary>
        /// Creates the stderr console paired with this one, which is without color when this one is.
        /// </summary>
        public IAnsiConsole CreateStandardError() =>
            ConsoleFactory.Create(Console.Error, color: output.Profile.Capabilities.ColorSystem != ColorSystem.NoColors);
    }
}
