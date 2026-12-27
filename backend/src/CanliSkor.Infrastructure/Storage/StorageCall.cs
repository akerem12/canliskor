using System.Net.Sockets;
using CanliSkor.Core.Accounts;
using Npgsql;

namespace CanliSkor.Infrastructure.Storage;

/// <summary>
/// Turns whatever goes wrong with the database into one exception whose message is safe to log. Without it the
/// driver's would travel up, and that can name the server, the user or a row's values.
/// </summary>
internal static class StorageCall
{
    public static async Task<T> RunAsync<T>(Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException or SocketException or IOException)
        {
            throw new AccountStorageException(ex is PostgresException { SqlState: PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.UndefinedColumn }
                ? "The database's tables are not up to date: run \"migrate up\"."
                : $"The database call failed: {PostgresPushSubscriberStore.Describe(ex)}.");
        }
    }

    public static Task RunAsync(Func<Task> call) => RunAsync(async () =>
    {
        await call();
        return true;
    });
}
