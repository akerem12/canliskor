using CanliSkor.Core.Accounts;
using Microsoft.AspNetCore.Identity;

namespace CanliSkor.Core.Tests.Accounts;

public class PasswordWorkTests
{
    [Fact]
    public async Task One_at_a_time_and_beyond_the_queue_nobody_waits()
    {
        var hasher = new SlowHasher();
        using var work = new PasswordWork(hasher, Microsoft.Extensions.Options.Options.Create(new AccountOptions { PasswordConcurrency = 1, PasswordQueue = 2 }));

        var tasks = Enumerable.Range(0, 5).Select(_ => Task.Run(() => work.HashAsync("x"))).ToList();
        // The one inside and the two behind it wait until the other two have been sent away.
        while (tasks.Count(task => task.IsFaulted) < 2)
        {
            await Task.Delay(5);
        }

        hasher.Go.Set();
        var results = await Task.WhenAll(tasks.Select(async task =>
        {
            try
            {
                return await task;
            }
            catch (AccountsBusyException)
            {
                return "busy";
            }
        }));

        Assert.Equal(2, results.Count(result => result == "busy"));
        Assert.Equal(1, hasher.MostAtOnce);
        // Afterwards there is room again.
        Assert.Equal("hash", await work.HashAsync("x"));
    }

    [Fact]
    public async Task For_somebody_who_does_not_exist_it_works_just_as_hard()
    {
        var hasher = new SlowHasher();
        hasher.Go.Set();
        using var work = new PasswordWork(hasher, Microsoft.Extensions.Options.Options.Create(new AccountOptions()));

        Assert.Equal(PasswordVerificationResult.Failed, await work.VerifyAsync(null, "x"));
        Assert.Equal(1, hasher.Verified);
        Assert.Equal(PasswordVerificationResult.Success, await work.VerifyAsync("hash", "x"));
        Assert.Equal(2, hasher.Verified);
    }

    private sealed class SlowHasher : IPasswordHasher<Account>
    {
        private int _now;

        public ManualResetEventSlim Go { get; } = new();

        public int MostAtOnce { get; private set; }

        public int Verified { get; private set; }

        public string HashPassword(Account user, string password)
        {
            MostAtOnce = Math.Max(MostAtOnce, Interlocked.Increment(ref _now));
            Go.Wait();
            Interlocked.Decrement(ref _now);
            return "hash";
        }

        public PasswordVerificationResult VerifyHashedPassword(Account user, string hashedPassword, string providedPassword)
        {
            Verified++;
            return PasswordVerificationResult.Success;
        }
    }
}
