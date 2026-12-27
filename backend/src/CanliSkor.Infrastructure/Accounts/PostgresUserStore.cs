using CanliSkor.Core.Accounts;
using CanliSkor.Infrastructure.Storage;
using Microsoft.AspNetCore.Identity;
using Npgsql;
using NpgsqlTypes;

namespace CanliSkor.Infrastructure.Accounts;

/// <summary>
/// Where Identity keeps the accounts: the table "users". Every update names the version it is based on, so of two at
/// the same time one is told that it came too late instead of undoing the other.
/// </summary>
internal sealed class PostgresUserStore(NpgsqlDataSource dataSource, TimeProvider timeProvider)
    : IUserPasswordStore<Account>, IUserEmailStore<Account>, IUserSecurityStampStore<Account>
{
    private const string Select = "select id, email, normalized_email, password_hash, security_stamp, email_verified_at, version, created_at from users";

    public Task<IdentityResult> CreateAsync(Account user, CancellationToken cancellationToken) => StorageCall.RunAsync(async () =>
    {
        // The unique address decides between two that register it at the same moment; no look beforehand could.
        await using var command = dataSource.CreateCommand("""
            insert into users (id, email, normalized_email, password_hash, security_stamp, email_verified_at, version, created_at, updated_at)
            values ($1, $2, $3, $4, $5, $6, $7, $8, $8) on conflict (normalized_email) do nothing
            """);
        AddValues(command, user);
        command.Parameters.Add(new() { Value = user.CreatedAt });
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1
            ? IdentityResult.Success
            : IdentityResult.Failed(new IdentityErrorDescriber().DuplicateEmail(""));
    });

    public Task<IdentityResult> UpdateAsync(Account user, CancellationToken cancellationToken) => StorageCall.RunAsync(async () =>
    {
        await using var command = dataSource.CreateCommand("""
            update users set email = $2, normalized_email = $3, password_hash = $4, security_stamp = $5, email_verified_at = $6,
                version = version + 1, updated_at = $8
            where id = $1 and version = $7
            """);
        AddValues(command, user);
        command.Parameters.Add(new() { Value = timeProvider.GetUtcNow() });
        if (await command.ExecuteNonQueryAsync(cancellationToken) == 0)
        {
            return IdentityResult.Failed(new IdentityErrorDescriber().ConcurrencyFailure());
        }

        user.Version++;
        return IdentityResult.Success;
    });

    public Task<IdentityResult> DeleteAsync(Account user, CancellationToken cancellationToken) => StorageCall.RunAsync(async () =>
    {
        await using var command = dataSource.CreateCommand("delete from users where id = $1");
        command.Parameters.Add(new() { Value = user.Id });
        await command.ExecuteNonQueryAsync(cancellationToken);
        return IdentityResult.Success;
    });

    public async Task<Account?> FindByIdAsync(string userId, CancellationToken cancellationToken) =>
        Guid.TryParse(userId, out var id) ? await FindAsync($"{Select} where id = $1", id, cancellationToken) : null;

    public Task<Account?> FindByEmailAsync(string normalizedEmail, CancellationToken cancellationToken) =>
        FindAsync($"{Select} where normalized_email = $1", normalizedEmail, cancellationToken);

    // There is no user name; the address stands in for it wherever Identity wants one.
    public Task<Account?> FindByNameAsync(string normalizedUserName, CancellationToken cancellationToken) => FindByEmailAsync(normalizedUserName, cancellationToken);

    public Task<string> GetUserIdAsync(Account user, CancellationToken cancellationToken) => Task.FromResult(user.Id.ToString());

    public Task<string?> GetUserNameAsync(Account user, CancellationToken cancellationToken) => Task.FromResult<string?>(user.Email);

    public Task SetUserNameAsync(Account user, string? userName, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<string?> GetNormalizedUserNameAsync(Account user, CancellationToken cancellationToken) => Task.FromResult<string?>(user.NormalizedEmail);

    public Task SetNormalizedUserNameAsync(Account user, string? normalizedName, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task SetPasswordHashAsync(Account user, string? passwordHash, CancellationToken cancellationToken)
    {
        user.PasswordHash = passwordHash;
        return Task.CompletedTask;
    }

    public Task<string?> GetPasswordHashAsync(Account user, CancellationToken cancellationToken) => Task.FromResult(user.PasswordHash);

    public Task<bool> HasPasswordAsync(Account user, CancellationToken cancellationToken) => Task.FromResult(user.PasswordHash is not null);

    public Task SetEmailAsync(Account user, string? email, CancellationToken cancellationToken)
    {
        user.Email = email ?? throw new ArgumentNullException(nameof(email));
        return Task.CompletedTask;
    }

    public Task<string?> GetEmailAsync(Account user, CancellationToken cancellationToken) => Task.FromResult<string?>(user.Email);

    public Task<bool> GetEmailConfirmedAsync(Account user, CancellationToken cancellationToken) => Task.FromResult(user.EmailVerifiedAt is not null);

    public Task SetEmailConfirmedAsync(Account user, bool confirmed, CancellationToken cancellationToken)
    {
        user.EmailVerifiedAt = confirmed ? user.EmailVerifiedAt ?? timeProvider.GetUtcNow() : null;
        return Task.CompletedTask;
    }

    public Task<string?> GetNormalizedEmailAsync(Account user, CancellationToken cancellationToken) => Task.FromResult<string?>(user.NormalizedEmail);

    public Task SetNormalizedEmailAsync(Account user, string? normalizedEmail, CancellationToken cancellationToken)
    {
        user.NormalizedEmail = normalizedEmail ?? "";
        return Task.CompletedTask;
    }

    public Task SetSecurityStampAsync(Account user, string stamp, CancellationToken cancellationToken)
    {
        user.SecurityStamp = stamp;
        return Task.CompletedTask;
    }

    public Task<string?> GetSecurityStampAsync(Account user, CancellationToken cancellationToken) => Task.FromResult<string?>(user.SecurityStamp);

    // The connections belong to the data source, which outlives this.
    public void Dispose()
    {
    }

    private Task<Account?> FindAsync(string sql, object value, CancellationToken cancellationToken) => StorageCall.RunAsync(async () =>
    {
        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.Add(new() { Value = value });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new Account
            {
                Id = reader.GetGuid(0),
                Email = reader.GetString(1),
                NormalizedEmail = reader.GetString(2),
                PasswordHash = reader.IsDBNull(3) ? null : reader.GetString(3),
                SecurityStamp = reader.GetString(4),
                EmailVerifiedAt = reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5),
                Version = reader.GetInt32(6),
                CreatedAt = reader.GetFieldValue<DateTimeOffset>(7),
            }
            : null;
    });

    private static void AddValues(NpgsqlCommand command, Account user)
    {
        command.Parameters.Add(new() { Value = user.Id });
        command.Parameters.Add(new() { Value = user.Email });
        command.Parameters.Add(new() { Value = user.NormalizedEmail });
        command.Parameters.Add(new() { Value = (object?)user.PasswordHash ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text });
        command.Parameters.Add(new() { Value = user.SecurityStamp });
        command.Parameters.Add(new() { Value = (object?)user.EmailVerifiedAt ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.TimestampTz });
        command.Parameters.Add(new() { Value = user.Version });
    }
}
