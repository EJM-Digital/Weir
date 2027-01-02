namespace Weir.Infrastructure.Runtime;

/// <summary>
/// Updating the database for this version failed. Every step runs in one transaction, so the database is as the earlier version left
/// it, and that version still opens it. The message is for the operator; what went wrong is the inner exception, for the log.
/// </summary>
public sealed class DatabaseUpgradeException : Exception
{
    public const string Headline = "Couldn't update its database";

    public DatabaseUpgradeException()
        : this(Headline)
    {
    }

    public DatabaseUpgradeException(string message)
        : base(message)
    {
    }

    public DatabaseUpgradeException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Whether starting again can get past <paramref name="failure"/>: another program had the database, or the start was cancelled.</summary>
    public static bool MayPass(Exception failure) => failure is OperationCanceledException || PreUpdateBackupFailure.IsInUse(failure);

    /// <param name="version">The version that could not update the database.</param>
    /// <param name="copy">The copy of the data saved before the update began.</param>
    /// <param name="failure">What went wrong.</param>
    public static DatabaseUpgradeException For(string version, PreUpdateBackupFile copy, Exception failure)
    {
        ArgumentNullException.ThrowIfNull(copy);
        ArgumentNullException.ThrowIfNull(failure);
        var before = copy.FromVersion is { } from ? $"Weir {from}" : "the version you had before";
        var next = PreUpdateBackupFailure.IsNoRoom(failure)
            ? "The drive its database is on is full: free up some space there and start Weir again"
            : $"To carry on, install {before} again";
        return new DatabaseUpgradeException(
            $"Weir {version} couldn't update its database, so it stopped. Your data wasn't changed. {next}. " +
            "\"Go back to an earlier version\" in Weir's install guide has the steps, and what went wrong is in Weir's log files. " +
            $"A copy of your data from before the update is at {copy.DatabasePath}.",
            failure);
    }
}
