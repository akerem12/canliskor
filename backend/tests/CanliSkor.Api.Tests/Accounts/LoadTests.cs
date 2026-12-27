using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using CanliSkor.Infrastructure.Tests.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit.Abstractions;

namespace CanliSkor.Api.Tests.Accounts;

/// <summary>Many at once: the server stays small and the scores go on. What it measures is in the test's output.</summary>
public class LoadTests(ITestOutputHelper output)
{
    [PostgresFact]
    public async Task Passwords_are_checked_one_by_one_and_the_queue_is_short()
    {
        await using var site = await AccountSite.StartAsync();
        await site.SignedInAsync("ada@example.org");
        var before = PrivateMegabytes();
        var most = before;
        var scores = new ConcurrentBag<double>();
        using var over = new CancellationTokenSource();
        var watching = Task.Run(async () =>
        {
            var visitor = site.Browser();
            while (!over.IsCancellationRequested)
            {
                var watch = Stopwatch.StartNew();
                Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync("/api/leagues").AnswerAsync()).Status);
                scores.Add(watch.Elapsed.TotalMilliseconds);
                most = Math.Max(most, PrivateMegabytes());
                await Task.Delay(5);
            }
        });

        var all = Stopwatch.StartNew();
        // Each from an address of its own and at another account, so only the queue can hold them back.
        var answers = await Task.WhenAll(Enumerable.Range(0, 60).Select(i =>
            Task.Run(() => site.Browser().LogInAsync(i == 0 ? "ada@example.org" : $"nobody{i}@example.org").AnswerAsync())));
        all.Stop();
        await over.CancelAsync();
        await watching;

        var busy = answers.Count(answer => answer == (HttpStatusCode.ServiceUnavailable, "busy"));
        Assert.InRange(busy, 1, 49);
        Assert.All(answers, answer => Assert.Contains(answer.Status, new[] { HttpStatusCode.OK, HttpStatusCode.Unauthorized, HttpStatusCode.ServiceUnavailable }));
        output.WriteLine($"60 sign-ins at once: {60 - busy} checked, {busy} told to come back, {all.ElapsedMilliseconds} ms; memory +{most - before} MB");
        output.WriteLine($"meanwhile /api/leagues: {scores.Count} requests, median {Percentile(scores, 0.5):0.0} ms, slowest {scores.Max():0.0} ms");
        // Checked all at once they would take 60 × 19 MB.
        Assert.True(most - before < 400, $"The memory grew by {most - before} MB.");
        Assert.Equal(HttpStatusCode.OK, (await site.Browser().LogInAsync("ada@example.org").AnswerAsync()).Status);
    }

    [PostgresFact]
    public async Task Five_connections_are_enough_for_many_requests()
    {
        await using var site = await AccountSite.StartAsync();
        var browsers = new List<Browser>();
        for (var i = 0; i < 5; i++)
        {
            browsers.Add(await site.SignedInAsync($"user{i}@example.org"));
        }

        var (times, waits) = (new ConcurrentBag<double>(), new ConcurrentBag<double>());
        var pool = site.Server.Services.GetRequiredService<NpgsqlDataSource>();
        var most = 0L;
        var all = Stopwatch.StartNew();
        await Task.WhenAll(Enumerable.Range(0, 50).Select(i => Task.Run(async () =>
        {
            for (var round = 0; round < 8; round++)
            {
                var watch = Stopwatch.StartNew();
                Assert.Equal(HttpStatusCode.OK, (await browsers[i % 5].GetAsync("/api/me/sessions").AnswerAsync()).Status);
                times.Add(watch.Elapsed.TotalMilliseconds);
            }

            // Standing in the same line as the requests.
            var line = Stopwatch.StartNew();
            await using var connection = await pool.OpenConnectionAsync();
            waits.Add(line.Elapsed.TotalMilliseconds);
            await using var count = new NpgsqlCommand("select count(*) from pg_stat_activity where datname = current_database()", connection);
            var now = (long)(await count.ExecuteScalarAsync())!;
            lock (browsers)
            {
                most = Math.Max(most, now);
            }
        })));

        output.WriteLine($"400 requests, 50 at once, in {all.ElapsedMilliseconds} ms: median {Percentile(times, 0.5):0} ms, 95% {Percentile(times, 0.95):0} ms, slowest {times.Max():0} ms");
        output.WriteLine($"waiting for a connection: median {Percentile(waits, 0.5):0.0} ms, slowest {waits.Max():0.0} ms; at most {most} open");
        // The server's five and the one this test made the tables with.
        Assert.InRange(most, 1, 6);
    }

    private static double Percentile(IEnumerable<double> values, double share)
    {
        var sorted = values.Order().ToList();
        return sorted[(int)((sorted.Count - 1) * share)];
    }

    private static long PrivateMegabytes()
    {
        using var process = Process.GetCurrentProcess();
        return process.PrivateMemorySize64 / (1024 * 1024);
    }
}
