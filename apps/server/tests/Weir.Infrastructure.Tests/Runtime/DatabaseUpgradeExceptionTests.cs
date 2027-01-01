using Microsoft.Data.Sqlite;
using Weir.Infrastructure.Runtime;

namespace Weir.Infrastructure.Tests.Runtime;

/// <summary>What the person is told when updating the database fails, and which failures another start can get past.</summary>
public sealed class DatabaseUpgradeExceptionTests
{
    private const int SqliteBusy = 5;
    private const int SqliteFull = 13;

    private static PreUpdateBackupFile Copy(string? from) => new("/weir/backups/pre-update/copy.db", DateTimeOffset.UnixEpoch, "1.0.0", from);

    [Fact]
    public void A_failed_update_names_the_version_to_go_back_to_and_where_the_copy_is()
    {
        var cause = new InvalidOperationException("no such column: secret_detail");

        var failure = DatabaseUpgradeException.For("1.0.0", Copy("0.9.0"), cause);

        Assert.StartsWith("Weir 1.0.0 couldn't update its database, so it stopped. Your data wasn't changed. To carry on, install Weir 0.9.0 again.", failure.Message, StringComparison.Ordinal);
        Assert.EndsWith("/weir/backups/pre-update/copy.db.", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret_detail", failure.Message, StringComparison.Ordinal);
        Assert.Same(cause, failure.InnerException);
    }

    [Fact]
    public void A_version_that_is_not_known_is_not_made_up() =>
        Assert.Contains("install the version you had before again", DatabaseUpgradeException.For("1.0.0", Copy(null), new InvalidOperationException()).Message, StringComparison.Ordinal);

    [Fact]
    public void A_full_drive_says_to_free_up_space_instead_of_going_back()
    {
        var message = DatabaseUpgradeException.For("1.0.0", Copy("0.9.0"), new SqliteException("full", SqliteFull)).Message;

        Assert.Contains("free up some space there and start Weir again", message, StringComparison.Ordinal);
        Assert.DoesNotContain("install Weir 0.9.0", message, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_a_cancelled_start_or_a_database_in_use_may_pass()
    {
        Assert.True(DatabaseUpgradeException.MayPass(new OperationCanceledException()));
        Assert.True(DatabaseUpgradeException.MayPass(new SqliteException("busy", SqliteBusy)));
        Assert.False(DatabaseUpgradeException.MayPass(new InvalidOperationException()));
    }

    [Fact]
    public void The_plain_forms_carry_the_words_they_are_given()
    {
        Assert.Equal(DatabaseUpgradeException.Headline, new DatabaseUpgradeException().Message);
        Assert.Equal("Words.", new DatabaseUpgradeException("Words.").Message);
    }
}
