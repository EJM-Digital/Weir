using Weir.Core.Processing;

namespace Weir.Core.Tests.Processing;

/// <summary>Which of a watched folder's videos are sample clips, and which only have the word in their title.</summary>
public sealed class SampleClipsTests
{
    private const long Mb = 1024 * 1024;

    private static IReadOnlySet<string> Among(params (string Path, long Mb)[] videos) =>
        SampleClips.Among([.. videos.Select(video => (video.Path, video.Mb * Mb))]);

    [Theory]
    [InlineData("Film (2020)/film-sample.mkv")]
    [InlineData("Film (2020)/Sample.mkv")]
    [InlineData("Film (2020)/Sample/film.mkv")]
    [InlineData("Film (2020)/samples/clip.mkv")]
    public void A_small_clip_beside_its_film_is_a_sample(string clip) =>
        Assert.Equal([clip], Among(("Film (2020)/film.mkv", 8000), (clip, 40)));

    [Fact]
    public void A_clip_in_a_sample_folder_is_one_even_while_its_film_is_still_unpacking() =>
        Assert.Equal(["Film/Sample/film.mkv"], Among(("Film/Sample/film.mkv", 40)));

    [Theory]
    [InlineData("Show/Show.S01E05.The.Sample.mkv", 250)]
    [InlineData("Film/Free.Sample.2012.mkv", 300)]
    [InlineData("Film/sampler.mkv", 20)]
    [InlineData("Sample/long.mkv", 300)]
    public void A_title_that_only_has_the_word_in_it_is_not(string path, long size) =>
        Assert.Empty(Among((path, size), ("Show/Show.S01E06.mkv", 260), ("Film/other.mkv", 900)));

    [Theory]
    [InlineData(SkipKinds.SampleClip, SkipKinds.SampleClipRemoved)]
    [InlineData(SkipKinds.BelowMinimumSize, SkipKinds.BelowMinimumSizeRemoved)]
    [InlineData(null, null)]
    public void A_removed_file_keeps_why_it_was_skipped(string? skipped, string? removed) =>
        Assert.Equal(removed, SkipKinds.AfterRemoval(skipped));

    [Fact]
    public void The_film_must_be_four_times_the_clip()
    {
        Assert.Empty(Among(("Film/a-sample.mkv", 100), ("Film/a.mkv", 399)));
        Assert.Single(Among(("Film/a-sample.mkv", 100), ("Film/a.mkv", 400)));
    }

    [Fact]
    public void Nothing_loose_in_the_watched_folder_or_alone_in_its_own_is_taken_for_a_sample()
    {
        Assert.Empty(Among(("free-sample.mkv", 100), ("other.mkv", 9000)));
        Assert.Empty(Among(("Free Sample/free-sample.mkv", 100), ("Other/other.mkv", 9000)));
    }
}
