using Weir.Core.Json;
using Weir.Core.Time;
using Weir.Infrastructure.Settings;
using Weir.Infrastructure.Tests.Platform;

namespace Weir.Infrastructure.Tests.Settings;

/// <summary>Restoring a backup puts the settings back and leaves what Weir remembers about each film where it is.</summary>
public sealed class ConfigurationBundleHistoryTests : IDisposable
{
    private readonly StoreFixture _store = new();
    private readonly ITimeZoneResolver _zones = new IanaTimeZoneResolver();
    private readonly SuiteSettingsStore _suite;
    private readonly ConfigurationBundleStore _bundle;

    public ConfigurationBundleHistoryTests()
    {
        _suite = new SuiteSettingsStore(_store.Users);
        _bundle = new ConfigurationBundleStore(_suite, BackupParts.Connections());
    }

    public void Dispose() => _store.Dispose();

    private Task<WireObject> BuildAsync() => _store.WithUnitOfWork(_bundle.BuildAsync, commit: false);

    private Task<bool> ApplyAsync(WireObject bundle) => _store.WithUnitOfWork(async uow =>
    {
        await _bundle.ApplyAsync(uow, bundle, _zones, _store.Options.WeirHome);
        return true;
    });

    private static List<WireObject> Rows(WireObject bundle, string section) => [.. ((WireArray)bundle[section]).Items.Cast<WireObject>()];

    private static WireObject Library(WireObject bundle, int index) => Rows(bundle, "libraries")[index];

    /// <summary>A film cleaned in each workflow, with the copy Weir wrote and a track it removed.</summary>
    private async Task SeedHistoryAsync()
    {
        await _store.Execute(
            "INSERT INTO files (library_id, relative_path, status, status_reason, size_bytes, last_seen_at) " +
            "SELECT id, 'film-' || id || '.mkv', 'processed', 'Done.', 10, CURRENT_TIMESTAMP FROM libraries");
        await _store.Execute(
            "INSERT INTO handbacks (library_id, relative_path, output_path, written_at, output_size, output_mtime_ns) " +
            "SELECT id, 'film-' || id || '.mkv', '/out', CURRENT_TIMESTAMP, 1, 1 FROM libraries");
    }

    private Task<long> CountAsync(string sql) => _store.Scalar(sql);

    [Fact]
    public async Task Every_workflow_the_backup_has_keeps_its_history_and_takes_its_settings_back()
    {
        var backup = await BuildAsync();
        var workflows = Rows(backup, "libraries").Count;
        await SeedHistoryAsync();
        await _store.Execute("UPDATE libraries SET name = 'Renamed ' || id, max_attempts = 9");

        await ApplyAsync(backup);

        Assert.Equal(workflows, await CountAsync("SELECT count(*) FROM files f JOIN libraries l ON l.id = f.library_id AND f.relative_path = 'film-' || l.id || '.mkv'"));
        Assert.Equal(workflows, await CountAsync("SELECT count(*) FROM handbacks"));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM libraries WHERE name LIKE 'Renamed%' OR name LIKE 'restoring%' OR max_attempts = 9"));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM rule_sets WHERE name LIKE 'restoring%'"));
        Assert.Equal(WireJsonWriter.Dumps(backup, WireJsonFormat.IndentedSorted), WireJsonWriter.Dumps(await BuildAsync(), WireJsonFormat.IndentedSorted));
    }

    [Fact]
    public async Task Two_workflows_that_swapped_names_since_the_backup_each_get_their_own_name_back()
    {
        var backup = await BuildAsync();
        var first = ((WireString)Library(backup, 0)["name"]).Value;
        var second = ((WireString)Library(backup, 1)["name"]).Value;
        var (a, b) = (((WireInteger)Library(backup, 0)["id"]).Value, ((WireInteger)Library(backup, 1)["id"]).Value);
        await _store.Execute($"UPDATE libraries SET name = 'x' WHERE id = {a}");
        await _store.Execute($"UPDATE libraries SET name = '{first}' WHERE id = {b}");
        await _store.Execute($"UPDATE libraries SET name = '{second}' WHERE id = {a}");

        await ApplyAsync(backup);

        Assert.Equal(1, await CountAsync($"SELECT count(*) FROM libraries WHERE id = {a} AND name = '{first}'"));
        Assert.Equal(1, await CountAsync($"SELECT count(*) FROM libraries WHERE id = {b} AND name = '{second}'"));
    }

    [Fact]
    public async Task Only_a_workflow_the_backup_does_not_have_is_removed_with_its_history()
    {
        var backup = await BuildAsync();
        await _store.Execute("INSERT INTO libraries (name, media_type) VALUES ('Made later', 'movie')");
        await SeedHistoryAsync();
        var before = await CountAsync("SELECT count(*) FROM files");

        await ApplyAsync(backup);

        Assert.Equal(before - 1, await CountAsync("SELECT count(*) FROM files"));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM libraries WHERE name = 'Made later'"));
    }

    [Fact]
    public async Task A_workflow_whose_old_number_another_one_has_now_comes_back_under_a_new_number()
    {
        var backup = await BuildAsync();
        var first = ((WireString)Library(backup, 0)["name"]).Value;
        var second = ((WireString)Library(backup, 1)["name"]).Value;
        var (a, b) = (((WireInteger)Library(backup, 0)["id"]).Value, ((WireInteger)Library(backup, 1)["id"]).Value);
        await _store.Execute($"DELETE FROM libraries WHERE id = {b}");
        await _store.Execute($"UPDATE libraries SET name = '{second}', media_type = (SELECT '{((WireString)Library(backup, 1)["media_type"]).Value}'), created_at = '2001-01-01 00:00:00' WHERE id = {a}");

        await ApplyAsync(backup);

        Assert.Equal(1, await CountAsync($"SELECT count(*) FROM libraries WHERE id = {a} AND name = '{second}'"));
        Assert.Equal(1, await CountAsync($"SELECT count(*) FROM libraries WHERE id <> {a} AND name = '{first}'"));
    }

    [Fact]
    public async Task Rules_written_into_a_backup_by_hand_without_a_number_or_a_date_are_added()
    {
        var backup = await BuildAsync();
        var rules = (WireArray)backup["rule_sets"];
        var byHand = (WireObject)WireJsonParser.Parse(WireJsonWriter.Dumps(rules.Items[0], WireJsonFormat.Compact));
        byHand.Remove("id");
        byHand.Remove("created_at");
        byHand.Set("name", "Made by hand");
        backup.Set("rule_sets", new WireArray([.. rules.Items, byHand]));

        await ApplyAsync(backup);

        Assert.Equal(1, await CountAsync("SELECT count(*) FROM rule_sets WHERE name = 'Made by hand'"));
        Assert.Equal(rules.Items.Count + 1, await CountAsync("SELECT count(*) FROM rule_sets"));
    }

    [Fact]
    public async Task A_backup_without_the_dates_its_rules_were_made_finds_them_by_name()
    {
        var backup = await BuildAsync();
        var rules = Rows(backup, "rule_sets").ToList();
        rules[0].Remove("created_at");
        var before = await CountAsync("SELECT sum(id) FROM rule_sets");

        await ApplyAsync(backup);

        Assert.Equal(rules.Count, await CountAsync("SELECT count(*) FROM rule_sets"));
        Assert.Equal(before, await CountAsync("SELECT sum(id) FROM rule_sets"));
    }

    [Fact]
    public async Task A_workflow_with_files_still_queued_is_not_taken_away_and_nothing_changes()
    {
        var backup = await BuildAsync();
        await _store.Execute("INSERT INTO libraries (id, name, media_type) VALUES (77, 'Made later', 'movie')");
        await _store.Execute("INSERT INTO jobs (dedupe_key, job_kind, status, payload_json) VALUES ('busy', 'processing.file.remux_pass.v1', 'pending', '{\"library_id\":77}')");

        var refusal = await Assert.ThrowsAsync<WireValueException>(() => ApplyAsync(backup));

        Assert.Contains("'Made later'", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("1 job queued or running. Nothing was changed.", refusal.Message, StringComparison.Ordinal);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM libraries WHERE name = 'Made later'"));

        await _store.Execute("INSERT INTO jobs (dedupe_key, job_kind, status, payload_json) VALUES ('busy too', 'processing.file.remux_pass.v1', 'pending', '{\"library_id\":77}')");
        refusal = await Assert.ThrowsAsync<WireValueException>(() => ApplyAsync(backup));
        Assert.Contains("2 jobs queued or running.", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_different_workflow_that_now_has_a_backed_up_ones_id_does_not_hand_over_its_history()
    {
        await _store.Execute("INSERT INTO libraries (id, name, media_type, created_at) VALUES (77, 'Old films', 'movie', '2026-01-01 00:00:00')");
        var backup = await BuildAsync();
        await _store.Execute("DELETE FROM libraries WHERE id = 77");
        await _store.Execute("INSERT INTO libraries (id, name, media_type, created_at) VALUES (77, 'New shows', 'tv', '2026-06-01 00:00:00')");
        await SeedHistoryAsync();

        await ApplyAsync(backup);

        Assert.Equal(1, await CountAsync("SELECT count(*) FROM libraries WHERE id = 77 AND name = 'Old films'"));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM files WHERE library_id = 77"));
    }

    [Fact]
    public async Task A_backup_from_another_computer_finds_its_workflows_and_rules_by_name()
    {
        var backup = await BuildAsync();
        await SeedHistoryAsync();
        foreach (var row in Rows(backup, "libraries").Concat(Rows(backup, "rule_sets")))
        {
            row.Set("created_at", new WireString("2020-01-01T00:00:00"));
            row.Set("id", WireValue.Of((long)((WireInteger)row["id"]).Value + 500));
            foreach (var rules in new[] { "rule_set_id", "library_rule_set_id" })
            {
                if (row.Get(rules) is WireInteger id)
                {
                    row.Set(rules, WireValue.Of((long)id.Value + 500));
                }
            }
        }

        await ApplyAsync(backup);

        Assert.Equal(Rows(backup, "libraries").Count, await CountAsync("SELECT count(*) FROM files f JOIN libraries l ON l.id = f.library_id"));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM libraries WHERE id > 500"));
        Assert.Equal(Rows(backup, "rule_sets").Count, await CountAsync("SELECT count(*) FROM rule_sets"));
    }

    [Fact]
    public async Task A_workflow_whose_rules_the_file_does_not_have_refuses_the_restore_plainly()
    {
        var backup = await BuildAsync();
        Library(backup, 0).Set("rule_set_id", WireValue.Of(4040));

        var refusal = await Assert.ThrowsAsync<WireValueException>(() => ApplyAsync(backup));

        Assert.Contains("uses rules the file does not have", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_copy_taken_before_a_restore_never_pushes_out_a_backup_somebody_kept()
    {
        var backups = new ConfigurationBackups(_store.Options, _store.Clock, _zones, _suite, _bundle, BackupParts.Passwords());
        for (var number = 0; number < ConfigurationBackups.MaxFiles; number++)
        {
            await _store.WithUnitOfWork(uow => backups.CreateAsync(uow, BackupSource.Manual));
        }

        for (var number = 0; number < 2; number++)
        {
            await _store.WithUnitOfWork(async uow => await backups.WriteAsync(uow, await backups.SnapshotAsync(uow), BackupSource.BeforeRestore));
        }

        Assert.Equal(ConfigurationBackups.MaxFiles, await CountAsync("SELECT count(*) FROM suite_configuration_backup WHERE made_by = 'manual'"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM suite_configuration_backup WHERE made_by = 'before_restore'"));
        Assert.Equal(ConfigurationBackups.MaxFiles + 1, Directory.GetFiles(backups.Directory).Length);
        Assert.Equal("before_restore", ((WireString)ConfigurationBackups.ItemOut((await _store.WithUnitOfWork(ConfigurationBackups.ListAsync))[0])["made_by"]).Value);
    }
}
