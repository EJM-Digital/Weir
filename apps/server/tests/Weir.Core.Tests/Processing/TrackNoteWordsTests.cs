using Weir.Core.Processing;

namespace Weir.Core.Tests.Processing;

/// <summary>The rules engine's notes as a person reads them in a file's story.</summary>
public sealed class TrackNoteWordsTests
{
    [Theory]
    [InlineData("Selected eng eac3 6 ch (stream 1) as the only track in the first matching language tier.", "Kept the English E-AC-3 5.1 track, the only one in the language you prefer.")]
    [InlineData("Selected eng eac3 6 ch (stream 1) over eng aac 2 ch (stream 2) within the same language tier (ranked by quality).", "Kept the English E-AC-3 5.1 track, the best quality in the language you prefer.")]
    [InlineData("Selected fre aac 2 ch (stream 2) by original language.", "Kept the French AAC 2.0 track, because it is in the original language.")]
    [InlineData("Selected fre aac 2 ch (stream 2) using quality across all languages (policy: quality across all languages).", "Kept the French AAC 2.0 track, the best quality in any language.")]
    [InlineData("Selected fre aac 2 ch (stream 2) using primary language only (strict policy).", "Kept the French AAC 2.0 track, in the main language you chose.")]
    [InlineData("Fell back to unknown aac unknown channels (stream 1) because no track matched configured language tiers (eng); ranked by quality with preferred-language matches first.", "Kept the unlabelled AAC track, because nothing was in a language you chose.")]
    [InlineData("No configured audio language slot matched any track; kept fre aac 2 ch (stream 2) by quality alone (never zero audio).", "Kept the French AAC 2.0 track, because nothing was in a language you chose.")]
    [InlineData("Removed non-selected fre aac 2 ch (stream 2) after selecting eng eac3 6 ch (stream 1).", "Removed the French AAC 2.0 track.")]
    [InlineData("Removed non-selected fre aac 2 ch (stream 2).", "Removed the French AAC 2.0 track.")]
    [InlineData("Ignored fre aac 2 ch (stream 2) because preferred languages (tiered quality) had candidates in 'eng' first.", "The French AAC 2.0 track came second to a language you prefer more.")]
    [InlineData("Excluded commentary track (stream 3) because remove commentary is enabled.", "Removed a commentary track, as this workflow's rules ask.")]
    [InlineData("You chose these tracks by hand", "You chose these tracks by hand.")]
    public void A_note_reads_as_a_sentence(string note, string plain) => Assert.Equal(plain, TrackNoteWords.Plain(note));

    [Fact]
    public void How_the_engine_sorts_is_not_told() => Assert.Null(TrackNoteWords.Plain("Track ranking: channels, then bitrate."));
}
