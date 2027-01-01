using System.Text.RegularExpressions;

namespace Weir.Core.Processing;

/// <summary>
/// Tells a release's sample clip from a film or an episode, so a folder scan never cleans the clip as one. A title may hold the word
/// "sample" itself, so the word in a name only counts beside a video several times the size.
/// </summary>
public static partial class SampleClips
{
    /// <summary>A sample clip is smaller than this; anything larger is a film or an episode whatever it is called.</summary>
    public const long MaxBytes = 300L * 1024 * 1024;

    /// <summary>How many times larger than the clip the video it was cut from is, at the least.</summary>
    public const int FilmIsLargerBy = 4;

    public const string Reason =
        "Skipped because this is a sample clip, not the film or episode itself. There is nothing to do.";

    [GeneratedRegex("(^|[^a-z0-9])sample([^a-z0-9]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SampleWord();

    /// <summary>The relative paths (with <c>/</c> between parts) among <paramref name="videos"/> that are sample clips.</summary>
    public static IReadOnlySet<string> Among(IReadOnlyCollection<(string RelativePath, long SizeBytes)> videos)
    {
        ArgumentNullException.ThrowIfNull(videos);
        var largestIn = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var (path, size) in videos)
        {
            var folder = FolderOf(path);
            largestIn[folder] = Math.Max(size, largestIn.GetValueOrDefault(folder));
        }

        return videos.Where(video => IsClip(video.RelativePath, video.SizeBytes, largestIn)).Select(video => video.RelativePath).ToHashSet(StringComparer.Ordinal);
    }

    private static bool IsClip(string path, long size, Dictionary<string, long> largestIn)
    {
        if (size >= MaxBytes)
        {
            return false;
        }

        var folder = FolderOf(path);
        if (IsSampleFolder(folder[(folder.LastIndexOf('/') + 1)..]))
        {
            return true;
        }

        // Files loose in the watched folder belong to no release, so nothing beside them says what a name means.
        return folder.Length > 0 &&
               SampleWord().IsMatch(Path.GetFileNameWithoutExtension(path[(folder.Length + 1)..])) &&
               largestIn[folder] >= size * FilmIsLargerBy;
    }

    private static string FolderOf(string path) => path[..Math.Max(0, path.LastIndexOf('/'))];

    private static bool IsSampleFolder(string name) =>
        name.Equals("sample", StringComparison.OrdinalIgnoreCase) || name.Equals("samples", StringComparison.OrdinalIgnoreCase);
}
