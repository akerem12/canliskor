using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace CanliSkor.Infrastructure.Storage;

/// <summary>
/// The command line for the database's tables, instead of starting the site:
/// <c>migrate status</c>, <c>migrate up</c> and <c>migrate down 0002_push_ownership</c>.
/// </summary>
public static class MigrationCommand
{
    public const string Name = "migrate";

    /// <returns>The exit code: 0 if all went well.</returns>
    public static async Task<int> RunAsync(
        IReadOnlyList<string> arguments, IConfiguration configuration, bool isProduction, TextWriter output, CancellationToken cancellationToken = default)
    {
        try
        {
            var url = configuration[DatabaseUrl.MigrationSettingName] is { Length: > 0 } own ? own : configuration[DatabaseUrl.SettingName];
            if (string.IsNullOrEmpty(url))
            {
                await output.WriteLineAsync($"{DatabaseUrl.SettingName} is not set.");
                return 1;
            }

            await using var dataSource = NpgsqlDataSource.Create(DatabaseUrl.ToConnectionString(url, isProduction));
            var migrator = new DatabaseMigrator(dataSource, NullLogger<DatabaseMigrator>.Instance);
            switch (arguments)
            {
                case ["status"]:
                    var applied = await migrator.AppliedAsync(cancellationToken);
                    foreach (var name in DatabaseMigrator.All)
                    {
                        await output.WriteLineAsync($"{(applied.Contains(name) ? "applied" : "missing")}  {name}");
                    }

                    return 0;

                case ["up"]:
                    var done = await migrator.UpAsync(cancellationToken);
                    await output.WriteLineAsync(done.Count == 0 ? "Nothing to do." : $"Applied: {string.Join(", ", done)}");
                    return 0;

                case ["down", var last]:
                    await migrator.DownAsync(last, cancellationToken);
                    await output.WriteLineAsync($"Taken back: {last}");
                    return 0;

                default:
                    await output.WriteLineAsync("Usage: migrate status | migrate up | migrate down <name of the latest migration>");
                    return 1;
            }
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException)
        {
            await output.WriteLineAsync(ex.Message);
            return 1;
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
        {
            // The driver's message can name the server and the user.
            await output.WriteLineAsync($"The database refused or couldn't be reached ({PostgresPushSubscriberStore.Describe(ex)}). Nothing was changed by the failed step.");
            return 1;
        }
    }
}
