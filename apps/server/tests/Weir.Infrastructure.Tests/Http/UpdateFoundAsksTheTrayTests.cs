using System.Globalization;
using Microsoft.Extensions.Logging;
using Weir.Core.Json;
using Weir.Core.Updates;
using Weir.Infrastructure.Http;
using Weir.Infrastructure.Runtime;
using Weir.Infrastructure.Settings;
using Weir.Infrastructure.Tests.Platform;

namespace Weir.Infrastructure.Tests.Http;

/// <summary>A newer release Weir learns of is fetched by the tray at once, not at the tray's own next look, where the tray would take it by itself.</summary>
public sealed class UpdateFoundAsksTheTrayTests : IDisposable
{
    private readonly StoreFixture _fixture = new(("WEIR_VERSION", "3.2.16"), ("WEIR_RUNTIME", "windows"));
    private readonly Catalog _catalog = new();
    private readonly Warnings _log = new();
    private readonly UpdateFiles _files;
    private readonly UpdateStatusReader _reader;

    public UpdateFoundAsksTheTrayTests()
    {
        _files = new UpdateFiles(_fixture.Options, _fixture.Clock);
        _reader = new UpdateStatusReader(_catalog, _fixture.Options, _fixture.Database, new SuiteSettingsStore(_fixture.Users), _files, _log);
        _files.WriteSettings("Auto", true, 60, checkForUpdates: true);
        TrayBeats();
    }

    public void Dispose() => _fixture.Dispose();

    private string Flag => Path.Join(_fixture.Home.Path, UpdateFiles.CheckFlagFileName);

    private void TrayBeats() =>
        File.WriteAllText(Path.Join(_fixture.Home.Path, UpdateFiles.TrayHeartbeatFileName), string.Create(CultureInfo.InvariantCulture, $"{{\"at\": \"{_fixture.Clock.GetUtcNow():O}\"}}"));

    private void TraySays(string state) => File.WriteAllText(Path.Join(_fixture.Home.Path, UpdateFiles.StateFileName), state);

    private async Task<string> ReadAsync() => WireConvert.Str((await _reader.ReadAsync(CancellationToken.None))["status"]);

    [Theory]
    [InlineData("Auto")]
    [InlineData("DownloadOnly")]
    public async Task A_newer_release_asks_the_tray_to_look_now(string mode)
    {
        _files.WriteSettings(mode, true, 60, checkForUpdates: true);

        Assert.Equal("update_available", await ReadAsync());

        Assert.True(File.Exists(Flag));
    }

    [Fact]
    public async Task Each_version_is_asked_for_once_and_a_newer_one_again()
    {
        await ReadAsync();
        File.Delete(Flag);

        await ReadAsync();
        Assert.False(File.Exists(Flag));

        _catalog.Version = "3.4.0";
        await ReadAsync();
        Assert.True(File.Exists(Flag));
    }

    [Fact]
    public async Task Notify_only_asks_for_nothing_until_the_mode_changes()
    {
        _files.WriteSettings("NotifyOnly", true, 60, checkForUpdates: true);
        await ReadAsync();
        Assert.False(File.Exists(Flag));

        _files.WriteSettings("Auto", true, 60, checkForUpdates: true);
        await ReadAsync();
        Assert.True(File.Exists(Flag));
    }

    [Fact]
    public async Task An_install_that_is_up_to_date_asks_for_nothing()
    {
        _catalog.Version = "3.2.16";

        Assert.Equal("up_to_date", await ReadAsync());

        Assert.False(File.Exists(Flag));
    }

    [Fact]
    public async Task With_no_tray_to_answer_nothing_is_asked_and_it_is_once_the_tray_is_back()
    {
        _fixture.Clock.Advance(UpdateFiles.TrayHeartbeatMaxAge + TimeSpan.FromSeconds(1));
        await ReadAsync();
        Assert.False(File.Exists(Flag));

        TrayBeats();
        await ReadAsync();
        Assert.True(File.Exists(Flag));
    }

    [Theory]
    [InlineData("{\"state\": \"checking\", \"downloaded\": false}")]
    [InlineData("{\"state\": \"downloading\", \"downloaded\": false, \"version\": \"3.3.0\"}")]
    [InlineData("{\"state\": \"failed\", \"downloaded\": false, \"version\": \"3.3.0\", \"failure\": \"No room.\"}")]
    [InlineData("{\"state\": \"downloaded\", \"downloaded\": true, \"version\": \"3.3.0\"}")]
    public async Task A_tray_that_is_already_dealing_with_it_is_left_alone(string state)
    {
        TraySays(state);

        await ReadAsync();

        Assert.False(File.Exists(Flag));
    }

    [Fact]
    public async Task A_request_that_cannot_be_written_still_tells_of_the_update_and_is_logged()
    {
        Directory.CreateDirectory(Flag);

        Assert.Equal("update_available", await ReadAsync());

        Assert.Contains("could not be asked to fetch it now", Assert.Single(_log.Lines), StringComparison.Ordinal);
    }

    private sealed class Catalog : IReleaseCatalogClient
    {
        public string Version { get; set; } = "3.3.0";

        public Task<GitHubReleaseRecord?> FetchLatestAsync(string currentVersion, CancellationToken cancellationToken) =>
            Task.FromResult<GitHubReleaseRecord?>(new GitHubReleaseRecord($"v{Version}", Version, null, null, null, false, false, []));
    }

    private sealed class Warnings : ILogger<UpdateStatusReader>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Warning)
            {
                Lines.Add(formatter(state, exception));
            }
        }
    }
}
