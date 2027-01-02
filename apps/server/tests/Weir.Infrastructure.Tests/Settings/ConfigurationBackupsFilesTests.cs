using Weir.Core.Json;
using Weir.Core.Time;
using Weir.Infrastructure.Settings;
using Weir.Infrastructure.Tests.Platform;

namespace Weir.Infrastructure.Tests.Settings;

/// <summary>Finding a stored snapshot's file, and tidying the backup folder, against real files.</summary>
public sealed class ConfigurationBackupsFilesTests : IDisposable
{
    private readonly StoreFixture _store = new();
    private readonly ConfigurationBackups _backups;

    public ConfigurationBackupsFilesTests()
    {
        var suite = new SuiteSettingsStore(_store.Users);
        _backups = new ConfigurationBackups(
            _store.Options, _store.Clock, new IanaTimeZoneResolver(), suite,
            new ConfigurationBundleStore(suite, BackupParts.Connections()), BackupParts.Passwords());
    }

    public void Dispose() => _store.Dispose();

    private async Task<long> RecordAsync(string fileName, string createdAt)
    {
        await _store.Execute(
            $"INSERT INTO suite_configuration_backup (created_at, file_name, size_bytes) VALUES ('{createdAt}', '{fileName}', 2)");
        return await _store.Scalar("SELECT max(id) FROM suite_configuration_backup");
    }

    private Task<(string Path, ConfigurationBackupRecord Row)> FileOfAsync(long id) =>
        _store.WithUnitOfWork(uow => _backups.GetFileAsync(uow, id), commit: false);

    [Fact]
    public async Task A_snapshot_that_is_not_recorded_is_not_found()
    {
        var failure = await Assert.ThrowsAsync<WireValueException>(() => FileOfAsync(12345));

        Assert.Equal("Configuration snapshot not found.", failure.Message);
    }

    [Theory]
    [InlineData("other.json")]
    [InlineData("sub/suite-configuration-1.json")]
    [InlineData("../suite-configuration-1.json")]
    [InlineData("C:suite-configuration-1.json")]
    [InlineData("C:")]
    [InlineData(".")]
    public async Task A_recorded_name_that_is_not_a_plain_snapshot_name_is_refused(string name)
    {
        var id = await RecordAsync(name, "2026-01-01 00:00:00.000000");

        var failure = await Assert.ThrowsAsync<WireValueException>(() => FileOfAsync(id));

        Assert.Equal("Configuration snapshot file name is invalid.", failure.Message);
    }

    [Fact]
    public async Task A_recorded_snapshot_whose_file_is_gone_says_so()
    {
        var id = await RecordAsync("suite-configuration-gone.json", "2026-01-01 00:00:00.000000");

        var failure = await Assert.ThrowsAsync<WireValueException>(() => FileOfAsync(id));

        Assert.Equal("Configuration snapshot file is missing on disk.", failure.Message);
    }

    [Fact]
    public async Task A_recorded_snapshot_with_its_file_is_found_inside_the_backup_folder()
    {
        Directory.CreateDirectory(_backups.Directory);
        var file = Path.Join(_backups.Directory, "suite-configuration-here.json");
        await File.WriteAllTextAsync(file, "{}");
        var id = await RecordAsync("suite-configuration-here.json", "2026-01-01 00:00:00.000000");

        var (path, row) = await FileOfAsync(id);

        Assert.Equal(file, path);
        Assert.Equal(id, row.Id);
    }

    [Fact]
    public async Task Pruning_removes_snapshot_files_nothing_records_and_survives_one_it_cannot_delete()
    {
        Directory.CreateDirectory(_backups.Directory);
        var stray = Path.Join(_backups.Directory, "suite-configuration-stray.json");
        await File.WriteAllTextAsync(stray, "{}");
        var other = Path.Join(_backups.Directory, "notes.txt");
        await File.WriteAllTextAsync(other, "mine");
        // The oldest record's "file" is a folder, which cannot be deleted as a file.
        var stuck = Path.Join(_backups.Directory, "suite-configuration-0.json");
        Directory.CreateDirectory(stuck);
        for (var number = 0; number < ConfigurationBackups.MaxFiles; number++)
        {
            await RecordAsync($"suite-configuration-{number}.json", $"2026-01-0{number + 1} 00:00:00.000000");
        }

        await _store.WithUnitOfWork(uow => _backups.CreateAsync(uow, BackupSource.Schedule));

        Assert.False(File.Exists(stray));
        Assert.True(File.Exists(other));
        Assert.True(Directory.Exists(stuck));
        Assert.Equal(ConfigurationBackups.MaxFiles, await _store.Scalar("SELECT count(*) FROM suite_configuration_backup"));
    }

    private async Task<int> CountAsync(string madeBy) =>
        (int)await _store.Scalar($"SELECT count(*) FROM suite_configuration_backup WHERE made_by = '{madeBy}'");

    [Fact]
    public async Task The_schedule_never_pushes_out_a_backup_made_by_hand_nor_the_other_way_round()
    {
        var mine = await _store.WithUnitOfWork(uow => _backups.CreateAsync(uow, BackupSource.Manual));
        for (var number = 0; number < ConfigurationBackups.MaxFiles + 2; number++)
        {
            await _store.WithUnitOfWork(uow => _backups.CreateAsync(uow, BackupSource.Schedule));
        }

        Assert.True(File.Exists(Path.Join(_backups.Directory, mine.FileName)));
        Assert.Equal((1, ConfigurationBackups.MaxFiles), (await CountAsync("manual"), await CountAsync("schedule")));

        _store.Clock.Set(_store.Clock.GetUtcNow().AddDays(1));
        for (var number = 0; number < ConfigurationBackups.MaxFiles + 2; number++)
        {
            await _store.WithUnitOfWork(uow => _backups.CreateAsync(uow, BackupSource.Manual));
        }

        Assert.False(File.Exists(Path.Join(_backups.Directory, mine.FileName)));
        Assert.Equal((ConfigurationBackups.MaxFiles, ConfigurationBackups.MaxFiles), (await CountAsync("manual"), await CountAsync("schedule")));
        Assert.Equal(ConfigurationBackups.MaxFiles * 2, Directory.GetFiles(_backups.Directory).Length);
    }

    [Fact]
    public async Task A_backup_that_is_never_committed_leaves_every_older_one_on_disk()
    {
        for (var number = 0; number < ConfigurationBackups.MaxFiles; number++)
        {
            await _store.WithUnitOfWork(uow => _backups.CreateAsync(uow, BackupSource.Manual));
        }

        var before = Directory.GetFiles(_backups.Directory);
        await _store.WithUnitOfWork(uow => _backups.CreateAsync(uow, BackupSource.Manual), commit: false);

        Assert.All(before, file => Assert.True(File.Exists(file)));
        Assert.Equal(ConfigurationBackups.MaxFiles, await CountAsync("manual"));

        // The file it left behind is on no record, so the next backup clears it.
        await _store.WithUnitOfWork(uow => _backups.CreateAsync(uow, BackupSource.Manual));
        Assert.Equal(ConfigurationBackups.MaxFiles, Directory.GetFiles(_backups.Directory).Length);
    }

    [Fact]
    public async Task A_half_written_file_from_a_stop_is_cleared_by_the_next_backup()
    {
        Directory.CreateDirectory(_backups.Directory);
        var half = Path.Join(_backups.Directory, "suite-configuration-20260101-000000.json.tmp");
        await File.WriteAllTextAsync(half, "{");

        await _store.WithUnitOfWork(uow => _backups.CreateAsync(uow, BackupSource.Manual));

        Assert.False(File.Exists(half));
        Assert.EndsWith(".json", Assert.Single(Directory.GetFiles(_backups.Directory)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_backup_that_cannot_be_saved_fails_and_leaves_no_file_under_its_name()
    {
        // A folder holds the name the half-written file would take.
        Directory.CreateDirectory(_backups.Directory);
        var stamp = _store.Clock.GetUtcNow().UtcDateTime.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        Directory.CreateDirectory(Path.Join(_backups.Directory, $"suite-configuration-{stamp}.json.tmp"));

        await Assert.ThrowsAnyAsync<Exception>(() => _store.WithUnitOfWork(uow => _backups.CreateAsync(uow, BackupSource.Manual)));

        Assert.Empty(Directory.GetFiles(_backups.Directory));
        Assert.Equal(0, await CountAsync("manual"));
    }
}
