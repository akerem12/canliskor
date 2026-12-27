namespace CanliSkor.Infrastructure.Storage;

public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    /// <summary>
    /// Brings the database's tables up to date when the server starts. Off unless somebody turns it on
    /// (<c>Database__MigrateOnStart=true</c>), so a deploy never changes the database by itself. The other way is
    /// the command <c>dotnet CanliSkor.Api.dll migrate up</c>.
    /// </summary>
    public bool MigrateOnStart { get; set; }
}
