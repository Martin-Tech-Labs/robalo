using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using Robalo.Common.Extensions;
using Robalo.Common.Models;
using Robalo.Common.Services;
using Robalo.Domain.Configuration;
using Robalo.Domain.Repositories;
using Robalo.Domain.Repositories.Sqlite;
using Robalo.Domain.Repositories.Sqlite.Configuration;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Robalo.Controller.Api.Cli.Commands;

public class ConfigCommand : AsyncCommand<ConfigCommand.Settings>
{
    public class Settings : CommandSettings
    {
        public const string DefaultFilePath = "data/robalo.db";

        [CommandOption("-f|--file")]
        [Description("Database file name")]
        [DefaultValue(DefaultFilePath)]
        public required string File { get; init; }
    }

    readonly ILogger _logger;
    readonly IDateTimeOffsetProvider _dateTimeOffsetProvider;

    public ConfigCommand(ILogger logger, IDateTimeOffsetProvider dateTimeOffsetProvider)
    {
        _logger = logger.ForContext(GetType());
        _dateTimeOffsetProvider = dateTimeOffsetProvider;
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        var databaseFullPath = Path.ChangeExtension(Path.GetFullPath(settings.File, AppContext.BaseDirectory), ".db");

        if (!File.Exists(databaseFullPath))
        {
            throw new CliException(Exitcodes.CommandNotSupported, "Application not initialized. Use init command instead or provide correct database file");
        }

        var password = await new TextPrompt<string>("Specify a master password to proceed:")
                         .Secret()
                         .ShowAsync(AnsiConsole.Console, cancellationToken);

        if (password.Length < 8)
        {
            throw new CliException(Exitcodes.InputError, "Invalid password");
        }

        var databaseSettings = new DatabaseSettings(databaseFullPath, password);
        Extensions.AddDapperTypeHandlers();
        var configurationRepository = new SqliteConfigurationRepository(Log.Logger, new SqliteConnectionFactory(Log.Logger, databaseSettings));

        var currentConfig = await GetCurrentConfiguration();

        try
        {
            currentConfig.Value.Verify();
        }
        catch (InvalidOperationException exc)
        {
            AnsiConsole.MarkupLineInterpolated(CultureInfo.InvariantCulture, $"[bold yellow] ⚠️ Current configuration contains at least one error: [/] [italic] {exc.Message}[/]");
            AnsiConsole.MarkupLineInterpolated(CultureInfo.InvariantCulture, $"[bold] You will be prompted to fix the configuration in the process.[/]");
            AnsiConsole.MarkupLineInterpolated(CultureInfo.InvariantCulture, $"[bold italic] Press any key to continue...[/]");
            await AnsiConsole.Console.Input.ReadKeyAsync(
                intercept: true,
                cancellationToken: cancellationToken);
        }

        var llmOptionsOrNone = await Helper.GetLlmOptionsInteractive(cancellationToken, currentConfig.Value.LlmOptions);

        if (llmOptionsOrNone is not Some<LlmOptions> llmOptions)
        {
            throw new CliException(Exitcodes.InputError, "Wrong values provided");
        }

        var robaloOptions = new RobaloOptions(llmOptions);
        robaloOptions.Verify();

        if (robaloOptions.Equals(currentConfig.Value))
        {
            AnsiConsole.MarkupLineInterpolated(CultureInfo.InvariantCulture, $"[bold blue]New configuration is the same as the existing configuration, hence no changes were made.[/]");
            return Exitcodes.Success;
        }

        await configurationRepository.SaveConfiguration(robaloOptions, _dateTimeOffsetProvider.UtcNow, cancellationToken);

        AnsiConsole.MarkupLineInterpolated(CultureInfo.InvariantCulture, $"[bold green]Success! Configuration has been updated and will shortly take effect. No restart is necessary.[/]");

        return Exitcodes.Success;

        async Task<RobaloConfiguration> GetCurrentConfiguration()
        {
            try
            {
                return (await configurationRepository.LoadConfiguration(cancellationToken)).ValueOrFailure;
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 26)
            {
                throw new CliException(Exitcodes.InputError, "Invalid password");
            }
        }
    }
}