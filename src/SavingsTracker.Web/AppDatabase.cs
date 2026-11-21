using SavingsTracker.Persistence;

namespace SavingsTracker.Web;

/// <summary>
/// The single app-wide database handle. SQLite serialises writes and the app is single-user, so
/// one handle serves every request.
/// </summary>
/// <remarks>Wraps the open database and the handle work begins its transaction from.</remarks>
public sealed class AppDatabase(Connection connection)
{

    /// <summary>The database every read and write goes through.</summary>
    public Connection Connection { get; } = connection;
}
