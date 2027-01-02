using Weir.Infrastructure.IO;
using Weir.Infrastructure.Processing;

namespace Weir.Infrastructure.Tests.Processing;

public sealed class ReleaseFolderRemovalTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    private string Root => Directory.CreateDirectory(_dir.Join("watched")).FullName;

    private string Write(string relative, int bytes = 16)
    {
        var path = Path.Join(Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    [Fact]
    public void A_pack_with_another_film_keeps_the_folder_and_the_other_film()
    {
        var film = Write(Path.Join("Pack", "One.mkv"));
        var other = Write(Path.Join("Pack", "Two.mkv"));

        var removal = ReleaseFolderRemoval.Remove(Root, film, null);

        Assert.Equal(ReleaseRemovalKind.FileOnly, removal.Kind);
        Assert.Equal(ReleaseFolderRemoval.OtherVideosReason, removal.Reason);
        Assert.False(File.Exists(film));
        Assert.True(File.Exists(other));
    }

    [Fact]
    public void A_film_in_a_subfolder_of_the_release_counts_as_another_video()
    {
        var film = Write(Path.Join("Pack", "One.mkv"));
        var nested = Write(Path.Join("Pack", "Bonus", "Two.avi"));

        var removal = ReleaseFolderRemoval.Remove(Root, film, null);

        Assert.Equal(ReleaseRemovalKind.FileOnly, removal.Kind);
        Assert.True(File.Exists(nested));
    }

    [Fact]
    public void An_extension_the_library_adds_counts_as_a_video()
    {
        var film = Write(Path.Join("Pack", "One.mkv"));
        var transport = Write(Path.Join("Pack", "Two.ts"));

        var removal = ReleaseFolderRemoval.Remove(Root, film, ".mkv,.ts");

        Assert.Equal(ReleaseRemovalKind.FileOnly, removal.Kind);
        Assert.True(File.Exists(transport));
    }

    [Fact]
    public void A_release_with_only_its_sample_and_extras_is_removed_whole()
    {
        var film = Write(Path.Join("Film.2024", "Film.2024.mkv"));
        Write(Path.Join("Film.2024", "Sample", "film.2024.mkv"));
        Write(Path.Join("Film.2024", "film.2024-sample.mkv"));
        Write(Path.Join("Film.2024", "Film.2024.nfo"));

        var removal = ReleaseFolderRemoval.Remove(Root, film, null);

        Assert.Equal(ReleaseRemovalKind.FolderRemoved, removal.Kind);
        Assert.False(Directory.Exists(Path.Join(Root, "Film.2024")));
    }

    [Fact]
    public void A_sample_clip_never_takes_its_release_folder_with_it()
    {
        // The film is still packed: the sample is the only video there, and everything else in the folder is the film.
        var sample = Write(Path.Join("Film.2024", "sample-film.2024.mkv"));
        var archive = Write(Path.Join("Film.2024", "film.2024.rar"));

        var removal = ReleaseFolderRemoval.Remove(Root, sample, null);

        Assert.Equal(ReleaseRemovalKind.FileOnly, removal.Kind);
        Assert.Equal(ReleaseFolderRemoval.SampleReason, removal.Reason);
        Assert.False(File.Exists(sample));
        Assert.True(File.Exists(archive));
    }

    [Fact]
    public void A_film_with_sample_in_its_name_is_no_sample_from_the_size_limit_up()
    {
        var folder = Directory.CreateDirectory(Path.Join(Root, "The.Sample.2019")).FullName;
        var film = Path.Join(folder, "The.Sample.2019.mkv");
        using (var stream = File.Create(film))
        {
            stream.SetLength(ReleaseFolderRemoval.SampleMaxBytes);
        }

        var removal = ReleaseFolderRemoval.Remove(Root, film, null);

        Assert.NotEqual(ReleaseFolderRemoval.SampleReason, removal.Reason);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void A_folder_that_cannot_be_read_in_full_is_never_listed_as_if_it_had_been()
    {
        var film = Write(Path.Join("Film", "Film.mkv"));
        var files = new FaultingFileSystem();

        Assert.False(ReleaseFolderRemoval.HoldsOtherVideos(Path.GetDirectoryName(film)!, film, new HashSet<string> { ".mkv" }, files));

        Assert.False(files.LastEnumeration!.IgnoreInaccessible);
    }

    [Fact]
    public void A_full_size_film_with_sample_in_its_name_still_counts()
    {
        var film = Write(Path.Join("Pack", "One.mkv"));
        var namedSample = Path.Join(Root, "Pack", "The.Sample.2019.mkv");
        using (var stream = File.Create(namedSample))
        {
            stream.SetLength(ReleaseFolderRemoval.SampleMaxBytes);
        }

        var removal = ReleaseFolderRemoval.Remove(Root, film, null);

        Assert.Equal(ReleaseRemovalKind.FileOnly, removal.Kind);
        Assert.True(File.Exists(namedSample));
    }

    [Fact]
    public void A_release_folder_reached_through_a_link_is_left_alone()
    {
        var elsewhere = Directory.CreateDirectory(_dir.Join("elsewhere", "Film")).FullName;
        var film = Path.Join(elsewhere, "Film.mkv");
        File.WriteAllBytes(film, new byte[16]);
        var linked = Path.Join(Root, "Film");
        FolderLinks.Create(linked, elsewhere);

        var removal = ReleaseFolderRemoval.Remove(Root, Path.Join(linked, "Film.mkv"), null);

        Assert.Equal(ReleaseRemovalKind.NothingRemoved, removal.Kind);
        Assert.Equal(ReleaseFolderRemoval.LinkedFolderReason, removal.Reason);
        Assert.True(File.Exists(film));
    }

    [Fact]
    public void Only_a_folder_reached_through_a_link_counts_as_linked()
    {
        var elsewhere = Directory.CreateDirectory(_dir.Join("elsewhere", "Category", "Film")).FullName;
        var linked = Path.Join(Root, "Category");
        FolderLinks.Create(linked, Path.GetDirectoryName(elsewhere)!);

        Assert.True(PathContainment.HasLinkBelowRoot(Root, Path.Join(linked, "Film")));
        Assert.False(PathContainment.HasLinkBelowRoot(Root, Directory.CreateDirectory(Path.Join(Root, "Plain")).FullName));
    }

    [Theory]
    [InlineData("Sample/film.mkv", true)]
    [InlineData("samples/film.mkv", true)]
    [InlineData("film-sample.mkv", true)]
    [InlineData("Film.2024.SAMPLE.mkv", true)]
    [InlineData("Film.Sampled.2024.mkv", false)]
    [InlineData("Film.2024.mkv", false)]
    public void Samples_are_recognised_by_folder_or_by_word(string relative, bool expected) =>
        Assert.Equal(expected, ReleaseFolderRemoval.IsSample(relative));

    [Fact]
    public void A_file_outside_the_workflow_folder_is_left_alone_and_the_reason_says_so()
    {
        var outside = Path.Join(_dir.Join("elsewhere"), "Film", "Film.mkv");
        Directory.CreateDirectory(Path.GetDirectoryName(outside)!);
        File.WriteAllBytes(outside, new byte[16]);

        var removal = ReleaseFolderRemoval.Remove(Root, outside, null);

        Assert.Equal(ReleaseRemovalKind.NothingRemoved, removal.Kind);
        Assert.Equal("The release folder is not inside the workflow's folder, so Weir did not change it.", removal.Reason);
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public void A_file_directly_in_the_workflow_folder_is_not_inside_a_release_folder_so_nothing_is_removed()
    {
        var film = Write("Film.mkv");

        var removal = ReleaseFolderRemoval.Remove(Root, film, null);

        Assert.Equal(ReleaseRemovalKind.NothingRemoved, removal.Kind);
        Assert.True(File.Exists(film));
    }

    [Fact]
    public void A_lone_film_takes_its_whole_folder_with_it()
    {
        var film = Write(Path.Join("Film", "Film.mkv"));
        Write(Path.Join("Film", "Film.nfo"));

        var removal = ReleaseFolderRemoval.Remove(Root, film, null);

        Assert.Equal(ReleaseRemovalKind.FolderRemoved, removal.Kind);
        Assert.Null(removal.Reason);
        Assert.False(Directory.Exists(Path.GetDirectoryName(film)));
        Assert.True(Directory.Exists(Root));
    }

    [Fact]
    public void A_folder_that_is_already_gone_holds_no_other_video()
    {
        var gone = Path.Join(Root, "Gone");

        Assert.False(ReleaseFolderRemoval.HoldsOtherVideos(gone, Path.Join(gone, "Film.mkv"), ReleaseFolderRemoval.VideoExtensions(null)));
    }

    [Fact]
    public void The_film_itself_is_never_another_video_but_the_same_name_in_another_case_is_one_only_where_names_are_case_sensitive()
    {
        var film = Write(Path.Join("Pack", "Film.mkv"));
        var extensions = ReleaseFolderRemoval.VideoExtensions(null);
        var differentCase = Path.Join(Path.GetDirectoryName(film)!, "FILM.MKV");

        Assert.False(ReleaseFolderRemoval.HoldsOtherVideos(Path.GetDirectoryName(film)!, film, extensions));
        Assert.Equal(!OperatingSystem.IsWindows(), ReleaseFolderRemoval.HoldsOtherVideos(Path.GetDirectoryName(film)!, differentCase, extensions));
    }

    [Fact]
    public void Names_are_compared_exactly_where_case_matters_and_ignoring_case_where_it_does_not()
    {
        Assert.Equal(StringComparison.Ordinal, ReleaseFolderRemoval.NameComparison(caseSensitiveNames: true));
        Assert.Equal(StringComparison.OrdinalIgnoreCase, ReleaseFolderRemoval.NameComparison(caseSensitiveNames: false));
        Assert.False(string.Equals("Film.mkv", "FILM.MKV", ReleaseFolderRemoval.NameComparison(true)));
        Assert.True(string.Equals("Film.mkv", "FILM.MKV", ReleaseFolderRemoval.NameComparison(false)));
    }

    [Fact]
    public void A_path_with_nothing_in_it_is_not_a_sample()
    {
        Assert.False(ReleaseFolderRemoval.IsSample(string.Empty));
        Assert.False(ReleaseFolderRemoval.IsSample("/"));
    }

    [Fact]
    public void With_no_library_list_the_video_containers_are_exactly_the_built_in_ones()
    {
        Assert.Equal(Weir.Core.Rules.RemuxRules.MediaExtensions.Order(), ReleaseFolderRemoval.VideoExtensions(null).Order());
        Assert.Equal(Weir.Core.Rules.RemuxRules.MediaExtensions.Order(), ReleaseFolderRemoval.VideoExtensions("  ,, ").Order());
    }

    [Fact]
    public void The_library_list_is_trimmed_lower_cased_and_given_its_dot()
    {
        var extensions = ReleaseFolderRemoval.VideoExtensions(" M2TS , .OGV,,  ");

        Assert.True(extensions.SetEquals([.. Weir.Core.Rules.RemuxRules.MediaExtensions, ".m2ts", ".ogv"]));
    }

    [Fact]
    public void A_removal_that_took_nothing_is_not_a_removed_file()
    {
        Assert.False(new ReleaseRemoval(ReleaseRemovalKind.NothingRemoved, "Left.").FileRemoved);
        Assert.True(new ReleaseRemoval(ReleaseRemovalKind.FileOnly, null).FileRemoved);
        Assert.True(new ReleaseRemoval(ReleaseRemovalKind.FolderRemoved, null).FileRemoved);
    }

    [Fact]
    public void A_file_at_the_top_of_a_drive_has_no_release_folder_to_remove()
    {
        var top = Path.GetPathRoot(Path.GetFullPath(_dir.Join("x")))!;

        var removal = ReleaseFolderRemoval.Remove(Root, top, null);

        Assert.Equal(ReleaseRemovalKind.NothingRemoved, removal.Kind);
    }

    [Fact]
    public void A_film_already_gone_from_a_folder_that_holds_another_video_removes_nothing_and_says_it_kept_the_other()
    {
        var other = Write(Path.Join("Pack", "Two.mkv"));
        var gone = Path.Join(Root, "Pack", "One.mkv");

        var removal = ReleaseFolderRemoval.Remove(Root, gone, null);

        Assert.Equal(ReleaseRemovalKind.FileOnly, removal.Kind);
        Assert.True(File.Exists(other));
    }

    [Fact]
    public void A_release_folder_already_gone_is_a_removed_folder_with_nothing_to_delete()
    {
        var gone = Path.Join(Root, "Pack", "One.mkv");

        var removal = ReleaseFolderRemoval.Remove(Root, gone, null);

        Assert.Equal(ReleaseRemovalKind.FolderRemoved, removal.Kind);
    }
}
