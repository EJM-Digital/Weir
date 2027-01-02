using System.Globalization;
using Weir.Core.Json;
using Weir.Infrastructure.Processing;
using Weir.Infrastructure.Sqlite;

namespace Weir.Infrastructure.Settings;

/// <summary>
/// Replacing the workflows and rules in place. Everything Weir remembers about a film hangs off its workflow's row and goes when
/// that row is deleted, so a row the backup also has is updated and keeps its id here; only a workflow the backup does not have is removed.
/// </summary>
public sealed partial class ConfigurationBundleStore
{
    private const string IdColumn = "id";
    private const string NameColumn = "name";
    private const string CreatedColumn = "created_at";

    /// <summary>A row of the backup, the id it was exported with, and the row here that is the same thing, when there is one.</summary>
    private sealed record RestoredRow(Dictionary<string, WireValue> Values, long? ExportedId, long? HereId);

    /// <summary>
    /// Pairs each backup row with the row here that is the same one: the same id made at the same moment, whatever it is called now,
    /// or failing that the same name (and, for a workflow, the same kind of media). An id alone proves nothing, because an id is used
    /// again once its row is gone, and a backup can come from another computer.
    /// </summary>
    private static async Task<(List<RestoredRow> Rows, List<long> Absent)> PairRowsAsync(
        UnitOfWork uow, string table, Dictionary<string, Column> columns, IEnumerable<WireObject> backup, string? alsoSame)
    {
        var here = new Dictionary<long, Dictionary<string, WireValue>>();
        var ids = await uow.QueryAsync($"SELECT id FROM {table} ORDER BY id", reader => reader.GetInt64(0)).ConfigureAwait(false);
        foreach (var id in ids)
        {
            here[id] = (await ReadTypedRowAsync(uow, table, columns, WireValue.Of(id)).ConfigureAwait(false))!;
        }

        var wanted = backup.Select(data => ToKwargs(columns, data)).ToList();
        var exported = wanted.Select(values => values.GetValueOrDefault(IdColumn) is WireInteger id ? Saturate(id.Value) : (long?)null).ToList();
        var pairs = new long?[wanted.Count];
        for (var index = 0; index < wanted.Count; index++)
        {
            if (exported[index] is { } id && here.TryGetValue(id, out var row) && Same(columns, row, wanted[index], CreatedColumn) && !pairs.Contains(id))
            {
                pairs[index] = id;
            }
        }

        for (var index = 0; index < wanted.Count; index++)
        {
            if (pairs[index] is not null)
            {
                continue;
            }

            foreach (var (id, row) in here)
            {
                if (!pairs.Contains(id) && Same(columns, row, wanted[index], NameColumn) && (alsoSame is null || Same(columns, row, wanted[index], alsoSame)))
                {
                    pairs[index] = id;
                    break;
                }
            }
        }

        var rows = wanted.Select((values, index) => new RestoredRow(values, exported[index], pairs[index])).ToList();
        return (rows, ids.Where(id => !pairs.Contains(id)).ToList());
    }

    private static bool Same(Dictionary<string, Column> columns, Dictionary<string, WireValue> here, Dictionary<string, WireValue> backup, string column) =>
        (here[column], backup.GetValueOrDefault(column)) switch
        {
            (_, null or WireNull) => false,
            // A backup writes a time with its zone and the database holds it without one: both are UTC.
            (WireTimestampValue a, WireTimestampValue b) => a.Value.AsUtc == b.Value.AsUtc,
            var (a, b) => ValuesEqual(columns[column].Kind, a, b),
        };

    /// <summary>Names are unique, and a backup may swap two of them or reuse one, so every row here steps aside before any takes its name from the backup.</summary>
    private static Task<int> FreeNamesAsync(UnitOfWork uow, string table) =>
        uow.ExecuteAsync($"UPDATE {table} SET name = 'restoring ' || id || ' ' || hex(randomblob(8))");

    /// <summary>
    /// Writes one backup row, over its own row here or as a new one, and returns the id it has here. A column the backup does not have
    /// takes its default, as it would in a new row; the row's id and when it was made stay.
    /// </summary>
    private static async Task<long> WriteRowAsync(UnitOfWork uow, string table, Dictionary<string, Column> columns, RestoredRow row)
    {
        if (row.HereId is not { } hereId)
        {
            var values = new Dictionary<string, WireValue>(row.Values, StringComparer.Ordinal);
            if (row.ExportedId is { } wantedId &&
                await uow.ScalarAsync($"SELECT 1 FROM {table} WHERE id = $id", ("$id", wantedId)).ConfigureAwait(false) is not (null or DBNull))
            {
                // Another row here has that id: this one gets a new id.
                values.Remove(IdColumn);
            }

            return await InsertAsync(uow, table, columns, values).ConfigureAwait(false);
        }

        var defaults = (await uow.QueryAsync(
                $"PRAGMA table_info({table})",
                reader => (Name: reader.GetString(1), Default: reader.IsDBNull(4) ? "NULL" : reader.GetString(4))).ConfigureAwait(false))
            .ToDictionary(column => column.Name, column => column.Default, StringComparer.Ordinal);
        var sets = new List<string>();
        var parameters = new List<(string, object?)> { ("$__pk", hereId) };
        foreach (var name in columns.Keys.Where(name => name != IdColumn))
        {
            if (row.Values.TryGetValue(name, out var value))
            {
                sets.Add($"\"{name}\" = ${name}");
                parameters.Add(($"${name}", Bind(columns[name], value)));
            }
            else if (name != CreatedColumn)
            {
                sets.Add($"\"{name}\" = ({defaults[name]})");
            }
        }

        await uow.ExecuteAsync($"UPDATE {table} SET {string.Join(", ", sets)} WHERE id = $__pk", [.. parameters]).ConfigureAwait(false);
        return hereId;
    }

    /// <summary>
    /// Refuses, before anything is changed, a restore that would take away a workflow with files still queued or being cleaned: they
    /// find their folders through it.
    /// </summary>
    private static async Task RefuseToRemoveBusyAsync(UnitOfWork uow, IEnumerable<long> absent)
    {
        var libraries = new LibraryStore();
        foreach (var id in absent)
        {
            var library = (await libraries.GetAsync(uow, id).ConfigureAwait(false))!;
            var active = await libraries.ActiveJobCountAsync(uow, library).ConfigureAwait(false);
            if (active > 0)
            {
                throw new WireValueException(
                    $"This backup does not have the workflow '{library.Name}', so restoring would remove it, and it still has {active.ToString(CultureInfo.InvariantCulture)} " +
                    $"job{(active == 1 ? string.Empty : "s")} queued or running. Nothing was changed. Wait for them to finish, or cancel them, then restore again.");
            }
        }
    }

    /// <summary>Points a restored workflow at its rules by the id they have here.</summary>
    private static void RemapRules(Dictionary<string, WireValue> library, string column, Dictionary<long, long> ruleIds)
    {
        if (library.GetValueOrDefault(column) is not WireInteger exported)
        {
            return;
        }

        library[column] = ruleIds.TryGetValue(Saturate(exported.Value), out var id)
            ? WireValue.Of(id)
            : throw new WireValueException("This file is not a complete Weir backup: a workflow in it uses rules the file does not have. Nothing was changed.");
    }
}
