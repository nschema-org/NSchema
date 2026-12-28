using System.CommandLine;
using NSchema.Commands.Apply;
using NSchema.Commands.Database;
using NSchema.Commands.Destroy;
using NSchema.Commands.Doctor;
using NSchema.Commands.Drift;
using NSchema.Commands.Format;
using NSchema.Commands.Import;
using NSchema.Commands.Init;
using NSchema.Commands.Lock;
using NSchema.Commands.New;
using NSchema.Commands.Plan;
using NSchema.Commands.Plugin;
using NSchema.Commands.Refresh;
using NSchema.Commands.Script;
using NSchema.Commands.State;
using NSchema.Commands.Validate;
using NSchema.Configuration;
using Wolfe.Toolbox.CommandLine;

namespace NSchema.Commands;

internal static class RootCommand
{
    /// <summary>
    /// The name the tool is invoked by, as the completion scripts must spell it.
    /// </summary>
    internal const string CommandName = "nschema";

    public static System.CommandLine.RootCommand Create()
    {
        var root = new System.CommandLine.RootCommand("A declarative database schema migration tool.");

        root.Options.Add(CommonOptions.NoColor.Option);
        root.Options.Add(CommonOptions.Directory.Option);
        root.Options.Add(CommonOptions.Environment.Option);
        root.Options.Add(CommonOptions.Json.Option);
        root.Options.Add(CommonOptions.Format.Option);
        root.Options.Add(CommonOptions.NoInit.Option);
        root.Options.Add(CommonOptions.Verbose.Option);
        root.Options.Add(CommonOptions.Quiet.Option);

        root.Subcommands.Add(InitCommand.Create());
        root.Subcommands.Add(NewCommand.Create());
        root.Subcommands.Add(ValidateCommand.Create());
        root.Subcommands.Add(FormatCommand.Create());
        root.Subcommands.Add(PlanCommand.Create());
        root.Subcommands.Add(ApplyCommand.Create());
        root.Subcommands.Add(RefreshCommand.Create());
        root.Subcommands.Add(ImportCommand.Create());
        root.Subcommands.Add(DestroyCommand.Create());
        root.Subcommands.Add(StateCommand.Create());
        root.Subcommands.Add(ScriptCommand.Create());
        root.Subcommands.Add(DatabaseCommand.Create());
        root.Subcommands.Add(DriftCommand.Create());
        root.Subcommands.Add(DoctorCommand.Create());
        root.Subcommands.Add(LockCommand.Create());
        root.Subcommands.Add(PluginCommand.Create());

        root.AddCompletions(CommandName);

        AddConflictingFlagValidators(root);

        return root;
    }

    // A contradictory pair of harness flags is a usage error, not a run that failed, so it is caught while parsing:
    // System.CommandLine reports it before any action runs. Detecting it later is not an option — these flags choose
    // the reporter, so there would be no agreed reporter left to report the conflict through.
    private static void AddConflictingFlagValidators(Command command)
    {
        command.Validators.Add(result =>
        {
            if (result.Specified(CommonOptions.Quiet.Option) && result.Specified(CommonOptions.Verbose.Option))
            {
                result.AddError("--quiet and --verbose cannot be used together.");
            }

            // --json is shorthand for --format json, so the two only conflict when they disagree.
            if (result.Specified(CommonOptions.Json.Option)
                && result.Specified(CommonOptions.Format.Option)
                && result.GetValue(CommonOptions.Format.Option) != OutputFormat.Json)
            {
                result.AddError("--json cannot be combined with --format; pass --format json instead.");
            }
        });

        foreach (var subcommand in command.Subcommands)
        {
            AddConflictingFlagValidators(subcommand);
        }
    }
}
