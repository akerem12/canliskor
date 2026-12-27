using CanliSkor.Infrastructure.Storage;
using Npgsql;

namespace CanliSkor.Infrastructure.Tests.Storage;

public class DatabaseUrlTests
{
    [Fact]
    public void A_hosts_address_becomes_the_drivers_connection_string()
    {
        var connection = Read("postgresql://owner:p%40ss%3Aword@ep-example-pooler.eu-central-1.aws.neon.tech/neondb?sslmode=require&channel_binding=require");

        Assert.Equal("ep-example-pooler.eu-central-1.aws.neon.tech", connection.Host);
        Assert.Equal(5432, connection.Port);
        Assert.Equal("owner", connection.Username);
        Assert.Equal("p@ss:word", connection.Password);
        Assert.Equal("neondb", connection.Database);
        Assert.Equal(ChannelBinding.Require, connection.ChannelBinding);
    }

    /// <summary>"require", which hosts write, encrypts but takes any certificate. The name is always checked here.</summary>
    [Theory]
    [InlineData("postgresql://u:p@db.example.org/db", true)]
    [InlineData("postgresql://u:p@db.example.org/db?sslmode=require", true)]
    [InlineData("postgresql://u:p@db.example.org/db?sslmode=verify-ca", true)]
    [InlineData("postgresql://u:p@db.example.org/db?sslmode=verify-full", true)]
    [InlineData("postgresql://u:p@localhost/db?sslmode=require", true)]
    // Another computer's database is on a network while developing, too.
    [InlineData("postgresql://u:p@db.example.org/db?sslmode=require", false)]
    public void The_servers_certificate_is_checked(string url, bool isProduction) =>
        Assert.Equal(SslMode.VerifyFull, Read(url, isProduction).SslMode);

    [Theory]
    [InlineData("disable", true)]
    [InlineData("allow", true)]
    [InlineData("prefer", true)]
    [InlineData("disable", false)]
    [InlineData("nonsense", true)]
    [InlineData("0", true)]
    [InlineData("", true)]
    public void An_address_asking_for_less_is_refused(string sslMode, bool isProduction)
    {
        var error = Assert.Throws<FormatException>(() => DatabaseUrl.ToConnectionString($"postgresql://u:secret@db.example.org/db?sslmode={sslMode}", isProduction));

        Assert.Contains("verify-full", error.Message);
        Assert.DoesNotContain("secret", error.Message);
        Assert.DoesNotContain("example.org", error.Message);
    }

    [Theory]
    [InlineData("postgres://u:p@localhost:6543/db", SslMode.Prefer)]
    [InlineData("postgres://u:p@127.0.0.1:6543/db?sslmode=disable", SslMode.Disable)]
    [InlineData("postgres://u:p@[::1]:6543/db?sslmode=verify-full", SslMode.VerifyFull)]
    public void While_developing_a_database_on_this_computer_may_do_without(string url, SslMode expected)
    {
        var connection = Read(url, isProduction: false);

        Assert.Equal(6543, connection.Port);
        Assert.Equal(expected, connection.SslMode);
    }

    [Theory]
    [InlineData("Host=localhost;Username=u;Password=secret")]
    [InlineData("https://user:secret@example.org/db")]
    [InlineData("postgresql://db.example.org/db")]
    [InlineData("postgresql://user:secret@db.example.org")]
    [InlineData("")]
    public void Anything_else_is_refused_without_repeating_it(string url)
    {
        var error = Assert.Throws<FormatException>(() => DatabaseUrl.ToConnectionString(url, isProduction: true));

        Assert.DoesNotContain("secret", error.Message);
    }

    private static NpgsqlConnectionStringBuilder Read(string url, bool isProduction = true) =>
        new(DatabaseUrl.ToConnectionString(url, isProduction));
}
