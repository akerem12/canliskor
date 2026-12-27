using System.Net;
using Npgsql;

namespace CanliSkor.Infrastructure.Storage;

/// <summary>
/// Hosts hand out a database as one address (<c>postgresql://user:password@host/database?sslmode=require</c>);
/// the driver wants its own "Host=...;Username=..." form. This turns the one into the other.
/// <para>
/// The connection is always encrypted and the server's certificate checked, name included (VerifyFull). What hosts
/// write in their addresses, <c>sslmode=require</c>, encrypts but takes any certificate, so whoever sits in between
/// could read the password. Only a database on this very computer may do without, and only outside production.
/// </para>
/// </summary>
internal static class DatabaseUrl
{
    /// <summary>The name hosts use for it, as an environment variable.</summary>
    public const string SettingName = "DATABASE_URL";

    /// <summary>
    /// The address for migrations, if they have a role of their own that may change tables. The server's role then
    /// needn't be allowed to. Best without a pooler in between.
    /// </summary>
    public const string MigrationSettingName = "MIGRATION_DATABASE_URL";

    /// <exception cref="FormatException">Not a usable address. The message never repeats it: it holds the password.</exception>
    public static string ToConnectionString(string url, bool isProduction)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            || uri.Scheme is not ("postgresql" or "postgres")
            || uri.Host.Length == 0
            || uri.UserInfo.Split(':')[0].Length == 0
            || uri.AbsolutePath.Trim('/').Length == 0)
        {
            throw new FormatException($"{SettingName} (and {MigrationSettingName}, if set) must look like postgresql://user:password@host/database.");
        }

        var credentials = uri.UserInfo.Split(':', 2);
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Username = Uri.UnescapeDataString(credentials[0]),
            Password = credentials.Length > 1 ? Uri.UnescapeDataString(credentials[1]) : null,
            Database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')),
            // A handful is plenty, and the free database plan counts connections.
            MaxPoolSize = 5,
            // Idle connections are closed soon, so a quiet site lets the database go to sleep.
            ConnectionIdleLifetime = 30,
            ConnectionPruningInterval = 10,
            Timeout = 15,
            CommandTimeout = 15,
        };
        if (uri.Port > 0)
        {
            builder.Port = uri.Port;
        }

        SslMode? asked = null;
        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            var value = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]).Replace("-", "", StringComparison.Ordinal) : "";

            // "verify-full" is VerifyFull to the driver. Other options (there are dozens) aren't ours to guess at.
            if (parts[0] == "sslmode")
            {
                asked = Enum.TryParse<SslMode>(value, ignoreCase: true, out var sslMode) && Enum.IsDefined(sslMode) && !char.IsAsciiDigit(value[0])
                    ? sslMode
                    : throw new FormatException($"{SettingName} has an sslmode that doesn't exist; use verify-full.");
            }
            else if (parts[0] == "channel_binding" && Enum.TryParse<ChannelBinding>(value, ignoreCase: true, out var channelBinding))
            {
                builder.ChannelBinding = channelBinding;
            }
        }

        if (!isProduction && IsThisComputer(uri))
        {
            builder.SslMode = asked ?? SslMode.Prefer;
        }
        else if (asked is SslMode.Disable or SslMode.Allow or SslMode.Prefer)
        {
            throw new FormatException($"{SettingName} asks for a connection that may be unencrypted; use sslmode=verify-full.");
        }
        else
        {
            builder.SslMode = SslMode.VerifyFull;
        }

        return builder.ConnectionString;
    }

    private static bool IsThisComputer(Uri uri) =>
        uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || (IPAddress.TryParse(uri.Host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address));
}
