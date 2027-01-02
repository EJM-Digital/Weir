using Weir.Core.Json;
using Weir.Core.Media;
using Weir.Core.Processing;
using Weir.Infrastructure.LibraryMode;
using Weir.Infrastructure.Sqlite;

namespace Weir.Infrastructure.Settings;

/// <summary>Restoring <c>libraries</c> and <c>rule_sets</c> from a bundle, and the validation that runs before any row is written.</summary>
public sealed partial class ConfigurationBundleStore
{
    /// <summary>
    /// Replaces <c>libraries</c> and <c>rule_sets</c> with the bundle's own rows, keeping the row, and so the history, of every
    /// workflow both have. When the bundle carries its media
    /// managers, a library found through one points at that connection's id on this install.
    /// </summary>
    /// <remarks>
    /// Rows are written as they are, with no renaming (such as <c>media_scope</c> to <c>media_type</c>, #557):
    /// a version 4 bundle always carries both sections in the current shape, except that a workflow's three waits and
    /// its empty minimum size are first turned into the one wait and the minimum size a workflow holds
    /// (<see cref="ConfigurationBundleIntakeUpgrade"/>). Every library row is validated
    /// before any row is written (see <see cref="ValidateRestoredLibraries"/>), the same checks
    /// <c>POST /processing/libraries</c> runs: a bad row refuses the whole restore rather than leaving the
    /// table partly replaced.
    /// </remarks>
    private async Task RestoreProcessingLibrariesAsync(
        UnitOfWork uow, WireObject bundle, string weirHome, IReadOnlyDictionary<long, long>? restoredConnectionIds)
    {
        if (!bundle.ContainsKey(LibrariesTable))
        {
            return;
        }

        var libraryRows = Iterate(bundle[LibrariesTable])
            .Select(row => row as WireObject ?? throw new WireTypeException($"Each row in the backup's {LibrariesTable} section must be an object."))
            .ToList();
        ConfigurationBundleIntakeUpgrade.Apply(
            // ApplySingletonAsync has already refused a section that is not an object.
            (WireObject)bundle[ProcessingOperatorTable],
            libraryRows);
        ValidateRestoredLibraries(libraryRows, weirHome);
        CarryPerformanceFreeSpaceToWorkflows(bundle, libraryRows);

        var ruleRows = Iterate(bundle.Get(RuleSetsTable) ?? new WireArray())
            .Select(row => row as WireObject ?? throw new WireTypeException($"Each row in the backup's {RuleSetsTable} section must be an object."))
            .ToList();
        if (restoredConnectionIds is not null)
        {
            foreach (var data in libraryRows)
            {
                ConfigurationBundleConnections.RemapLibraryConnection(data, restoredConnectionIds);
            }
        }

        var ruleColumns = await ColumnsAsync(uow, RuleSetsTable).ConfigureAwait(false);
        var libraryColumns = await ColumnsAsync(uow, LibrariesTable).ConfigureAwait(false);
        var (rules, absentRules) = await PairRowsAsync(uow, RuleSetsTable, ruleColumns, ruleRows, alsoSame: null).ConfigureAwait(false);
        var (libraries, absentLibraries) = await PairRowsAsync(uow, LibrariesTable, libraryColumns, libraryRows, alsoSame: "media_type").ConfigureAwait(false);
        await RefuseToRemoveBusyAsync(uow, absentLibraries).ConfigureAwait(false);

        var librarySettings = new LibrarySettingsStore(_changes);
        foreach (var id in absentLibraries)
        {
            await uow.ExecuteAsync("DELETE FROM libraries WHERE id = $id", ("$id", id)).ConfigureAwait(false);
            await librarySettings.DeleteAllForLibraryAsync(uow, id).ConfigureAwait(false);
        }

        await FreeNamesAsync(uow, RuleSetsTable).ConfigureAwait(false);
        await FreeNamesAsync(uow, LibrariesTable).ConfigureAwait(false);
        var ruleIds = new Dictionary<long, long>();
        // The rows already here first, so a new row never takes an id one of them has.
        foreach (var row in rules.OrderBy(row => row.HereId is null))
        {
            var id = await WriteRowAsync(uow, RuleSetsTable, ruleColumns, row).ConfigureAwait(false);
            if (row.ExportedId is { } exported)
            {
                ruleIds[exported] = id;
            }
        }

        foreach (var row in libraries.OrderBy(row => row.HereId is null))
        {
            RemapRules(row.Values, "rule_set_id", ruleIds);
            RemapRules(row.Values, "library_rule_set_id", ruleIds);
            await WriteRowAsync(uow, LibrariesTable, libraryColumns, row).ConfigureAwait(false);
        }

        // Last: until now a workflow could still be using them.
        foreach (var id in absentRules)
        {
            await uow.ExecuteAsync("DELETE FROM rule_sets WHERE id = $id", ("$id", id)).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// A backup written when Setup › Performance › Speed held the space to keep free has no such value on its workflows. They take
    /// that value, as an upgrade gives it to them, rather than the default.
    /// </summary>
    private static void CarryPerformanceFreeSpaceToWorkflows(WireObject bundle, IEnumerable<WireObject> libraryRows)
    {
        if (bundle.Get(ProcessingOperatorTable) is not WireObject performance ||
            performance.Get(FreeSpaceColumn) is not { } kept || kept is WireNull)
        {
            return;
        }

        foreach (var row in libraryRows.Where(row => !row.ContainsKey(FreeSpaceColumn)))
        {
            row.Set(FreeSpaceColumn, kept);
        }
    }

    /// <summary>
    /// The same validation <c>POST /processing/libraries</c> runs — folder overlap and the folder-safety
    /// rules, name uniqueness, and the closed enumerations — applied to every row before any of them is
    /// written. Throws <see cref="WireValueException"/> naming the offending library and the problem.
    /// </summary>
    private static void ValidateRestoredLibraries(IReadOnlyList<WireObject> rows, string weirHome)
    {
        var inputs = rows.Select(RestoreLibraryInput).ToList();
        var allFolders = inputs
            .Select((input, index) => new OtherLibraryFolders(index, RestoreLibraryLabel(input, index), input.WatchedFolder, input.OutputFolder))
            .ToList();
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < inputs.Count; index++)
        {
            var input = inputs[index];
            var label = RestoreLibraryLabel(input, index);
            try
            {
                LibraryRules.ValidateName(input.Name, seenNames);
                LibraryRules.ValidateScope(input.MediaType);
                var others = allFolders.Where(f => f.Id != index).ToList();
                LibraryRules.ValidateFolders(input.WatchedFolder, input.WorkFolder, input.OutputFolder, others, weirHome);
                LibraryRules.ValidateEnums(input);
            }
            catch (ProcessingLibraryException exception)
            {
                throw new WireValueException($"{label}: {exception.Message}");
            }

            seenNames.Add(input.Name.Trim());
        }
    }

    /// <summary>The fields <see cref="LibraryRules"/> validates, read from a raw bundle row; everything else
    /// about the row (schedule, sorters, and so on) is restored as-is and needs no validation here.</summary>
    private static ProcessingLibraryInput RestoreLibraryInput(WireObject row) => new()
    {
        Name = RestoreLibraryString(row, "name") ?? string.Empty,
        MediaType = RestoreLibraryString(row, "media_type") ?? string.Empty,
        WatchedFolder = RestoreLibraryString(row, "watched_folder") ?? string.Empty,
        WorkFolder = RestoreLibraryString(row, "work_folder") ?? string.Empty,
        OutputFolder = RestoreLibraryString(row, "output_folder") ?? string.Empty,
        RejectedFileAction = RestoreLibraryString(row, "rejected_file_action") ?? RejectedFileActions.Leave,
        OutputCollisionPolicy = RestoreLibraryString(row, "output_collision_policy") ?? OutputCollisionPolicies.Replace,
        FfmpegStrictness = RestoreLibraryString(row, "ffmpeg_strictness") ?? FfmpegStrictnessLevels.Normal,
        RemuxWriter = RestoreLibraryString(row, "remux_writer") ?? RemuxWriterChoice.Best,
        FailurePolicy = RestoreLibraryString(row, "failure_policy") ?? ProcessingFailurePolicies.PassThrough,
    };

    private static string? RestoreLibraryString(WireObject row, string key) => row.Get(key) is WireString text ? text.Value : null;

    private static string RestoreLibraryLabel(ProcessingLibraryInput input, int index) =>
        string.IsNullOrWhiteSpace(input.Name) ? $"Workflow #{index + 1} in the backup" : $"Workflow '{input.Name.Trim()}'";
}
