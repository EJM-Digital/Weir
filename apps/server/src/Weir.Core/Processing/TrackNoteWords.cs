using System.Globalization;
using System.Text.RegularExpressions;
using Weir.Core.Rules;

namespace Weir.Core.Processing;

/// <summary>
/// The rules engine's notes on the tracks it chose, in the words a person reads in a file's story. The notes themselves are kept as they
/// were recorded, so a film cleaned by an older version reads the same way.
/// </summary>
public static partial class TrackNoteWords
{
    /// <summary>The note as a sentence for the story, or null for one that only says how the engine sorts.</summary>
    public static string? Plain(string note)
    {
        ArgumentNullException.ThrowIfNull(note);
        if (note.StartsWith("Track ranking:", StringComparison.Ordinal))
        {
            return null;
        }

        var text = Track().Replace(note.TrimEnd('.'), match => TrackName(match.Groups["lang"].Value, match.Groups["codec"].Value, match.Groups["channels"].Value));
        foreach (var (pattern, plain) in Rewrites)
        {
            text = pattern.Replace(text, plain);
        }

        return text + ".";
    }

    private static string TrackName(string language, string codec, string channels)
    {
        var name = language == "unknown" ? "the unlabelled" : RemuxDisplay.LangDisplay(language);
        var layout = long.TryParse(channels, CultureInfo.InvariantCulture, out var count) ? $" {RemuxDisplay.ChannelsDisplay(count)}" : string.Empty;
        return $"{name} {RemuxDisplay.CodecDisplayName(codec)}{layout} track";
    }

    /// <summary>"eng eac3 6 ch (stream 1)", as the engine names a track.</summary>
    [GeneratedRegex(@"(?<lang>[A-Za-z]+) (?<codec>\S+) (?:(?<channels>\d+) ch|unknown channels) \(stream \d+\)", RegexOptions.CultureInvariant)]
    private static partial Regex Track();

    private static readonly (Regex Pattern, string Plain)[] Rewrites =
    [
        (ByOriginal(), "Kept the $1, because it is in the original language"),
        (ByQualityAlone(), "Kept the $1, the best quality in any language"),
        (ByPrimaryOnly(), "Kept the $1, in the main language you chose"),
        (OverOthers(), "Kept the $1, the best quality in the language you prefer"),
        (OnlyOne(), "Kept the $1, the only one in the language you prefer"),
        (FellBack(), "Kept the $1, because nothing was in a language you chose"),
        (RemovedAfter(), "Removed the $1"),
        (IgnoredLower(), "The $1 came second to a language you prefer more"),
        (Commentary(), "Removed a commentary track, as this workflow's rules ask"),
    ];

    [GeneratedRegex("^Selected (?:the )?(.+) by original language$")]
    private static partial Regex ByOriginal();

    [GeneratedRegex("^Selected (?:the )?(.+) using quality across all languages \\(.+\\)$")]
    private static partial Regex ByQualityAlone();

    [GeneratedRegex("^Selected (?:the )?(.+) using primary language only \\(strict policy\\)$")]
    private static partial Regex ByPrimaryOnly();

    [GeneratedRegex("^Selected (?:the )?(.+?) over .+ within the same language tier \\(ranked by quality\\)$")]
    private static partial Regex OverOthers();

    [GeneratedRegex("^Selected (?:the )?(.+) as the only track in the first matching language tier$")]
    private static partial Regex OnlyOne();

    [GeneratedRegex("^(?:Fell back to|No configured audio language slot matched any track; kept) (?:the )?(.+?) (?:because no track matched|by quality alone).+$")]
    private static partial Regex FellBack();

    [GeneratedRegex("^Removed non-selected (?:the )?(.+?)(?: after selecting .+)?$")]
    private static partial Regex RemovedAfter();

    [GeneratedRegex("^Ignored (?:the )?(.+?) because preferred languages .+$")]
    private static partial Regex IgnoredLower();

    [GeneratedRegex("^Excluded commentary track \\(stream \\d+\\) because remove commentary is enabled$")]
    private static partial Regex Commentary();
}
