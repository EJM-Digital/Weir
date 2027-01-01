using System.Diagnostics;
using System.Reflection;

using Weir.Tray.LanAccess;
using Xunit;

namespace Weir.Tray.Tests;

/// <summary>
/// The edges of the server host, with real stand-in servers on a fake clock as in ServerHostTests: a watchdog that finds the server
/// running, a restart that gives up, a server that cannot be found, hung or killed, and a change of who may connect that works,
/// goes back, or cannot go back.
/// </summary>
public sealed class ServerHostEdgeTests
{
    private const int TestTimeoutMs = 120_000;
    private const string ExitCode = "WEIR_STANDIN_EXIT_CODE";

    private static Func<TimeSpan, Task> After(Func<Task> condition) => async delay =>
    {
        if (delay == ServerHealth.RetryDelay)
        {
            await condition();
        }
    };

    private static async Task<StartGaveUpException> GiveUpAsync(StartRig rig, Task start, Func<TimeSpan, Task>? whenParked = null)
    {
        try
        {
            await rig.DriveAsync(start, whenParked);
        }
        catch (StartGaveUpException gaveUp)
        {
            return gaveUp;
        }

        throw new InvalidOperationException("The start was expected to give up and did not.");
    }

    private static async Task KillAsync(int pid)
    {
        using var running = Process.GetProcessById(pid);
        running.Kill();
        await running.WaitForExitAsync();
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task A_move_after_the_watchdog_was_told_to_stop_does_not_start_it_again()
    {
        using var rig = new StartRig();
        await rig.StartReadyAsync();
        using var stop = new CancellationTokenSource();
        rig.Host.Watch(() => { }, stop.Token);
        await stop.CancelAsync();
        await StartRig.UntilAsync(() => !rig.Host.IsWatching, "the watchdog to end");

        await rig.Host.MoveToScopeAsync(ListenScope.ThisPcOnly, CancellationToken.None);

        Assert.False(rig.Host.IsWatching);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task A_start_policy_the_host_is_given_decides_how_many_tries_it_makes()
    {
        using var rig = new StartRig(StartPolicy.Default with { StartLimitBurst = 2 });
        StartRig.Steer(ExitCode, "3");

        var gaveUp = await GiveUpAsync(rig, rig.Host.StartAsync(CancellationToken.None), After(rig.LatestExitedAsync));

        Assert.Equal(2, gaveUp.Attempts);
        Assert.Equal(2, rig.Starts.Count);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task A_watchdog_that_finds_the_server_running_leaves_it_alone_and_keeps_watching()
    {
        using var rig = new StartRig();
        await rig.StartReadyAsync();
        Assert.False(rig.Host.IsWatching);
        rig.Host.Watch(() => throw new Xunit.Sdk.XunitException("The watchdog gave up on a server that is running."), CancellationToken.None);

        while (await rig.Clock.NextDelay() != ServerHost.WatchInterval)
        {
        }
        rig.Clock.Advance(ServerHost.WatchInterval);
        await StartRig.UntilAsync(() => rig.Host.WatchLooks == 1, "the watchdog to look at the server");

        Assert.Single(rig.Starts);
        Assert.True(rig.Host.IsWatching);
        Assert.True(rig.Host.ServerIsRunning);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task A_server_a_move_has_already_replaced_is_not_restarted_for_having_exited()
    {
        using var rig = new StartRig();
        await rig.StartReadyAsync();
        using var someoneElse = Process.GetCurrentProcess();

        var back = await rig.Host.RestartAfterExitAsync(someoneElse, CancellationToken.None);

        Assert.True(back);
        Assert.Single(rig.Starts);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task A_process_the_host_does_not_hold_is_not_taken_for_its_failed_server()
    {
        using var rig = new StartRig();
        await rig.StartReadyAsync();
        using var someoneElse = Process.GetCurrentProcess();

        rig.Host.ForgetFailedProcess(someoneElse);

        Assert.True(rig.Host.ServerIsRunning);
        Assert.False(someoneElse.HasExited);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task The_process_of_a_failed_attempt_is_let_go_of_and_released()
    {
        using var rig = new StartRig();
        await rig.StartReadyAsync();
        var held = (Process)typeof(ServerHost).GetField("_process", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(rig.Host)!;
        using var server = Process.GetProcessById(held.Id);

        rig.Host.ForgetFailedProcess(held);
        server.Kill();
        await server.WaitForExitAsync();

        Assert.Null(rig.Host.Running);
        Assert.Throws<InvalidOperationException>(() => held.Id);
    }

    [Fact]
    public void A_process_that_was_never_started_has_no_start_time_so_it_began_no_later_than_now()
    {
        using var never = new Process();

        var started = ServerHost.StartTimeUtc(never);

        Assert.InRange(started, DateTime.UtcNow - TimeSpan.FromMinutes(1), DateTime.UtcNow);
    }

    [Fact]
    public void Windows_starting_nothing_is_a_failure_to_start_and_says_which_program()
    {
        var failure = Assert.Throws<InvalidOperationException>(() => ServerHost.Started(null));

        Assert.Equal("Failed to start WeirServer.exe", failure.Message);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task The_running_server_is_known_only_while_its_process_is()
    {
        using var rig = new StartRig();
        Assert.Null(rig.Host.Running);

        await rig.StartReadyAsync();
        var pid = rig.Starts[0].Pid;
        Assert.Equal(pid, rig.Host.Running?.ProcessId);

        await KillAsync(pid);
        Assert.Null(rig.Host.Running);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task Restart_Weir_that_cannot_bring_the_server_back_gives_up_and_leaves_Weir_stopped()
    {
        using var rig = new StartRig();
        StartRig.Steer(ExitCode, "3");

        var restart = rig.Host.RestartNowAsync(CancellationToken.None);
        await rig.DriveAsync(restart, After(rig.LatestExitedAsync));

        Assert.False(await restart);
        Assert.Equal(ServerPhase.Stopped, rig.Host.Phase);
        Assert.Equal(StartPolicy.Default.StartLimitBurst, rig.Host.GaveUpAfterAttempts);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task A_server_program_that_is_not_there_is_a_failed_start_that_says_so()
    {
        using var rig = new StartRig();
        File.Delete(Path.Combine(rig.Server, "WeirServer.exe"));

        var gaveUp = await GiveUpAsync(rig, rig.Host.StartAsync(CancellationToken.None));

        Assert.Contains("could not be started: Bundled server host is missing.", gaveUp.Reason, StringComparison.Ordinal);
        Assert.Empty(rig.Starts);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task A_start_with_no_port_and_no_way_to_find_one_is_a_failed_start_that_says_so()
    {
        using var rig = new StartRig(portUnknown: true);

        var gaveUp = await GiveUpAsync(rig, rig.Host.StartAsync(CancellationToken.None));

        Assert.Contains("no port is known", gaveUp.Reason, StringComparison.Ordinal);
        Assert.Empty(rig.Starts);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public Task A_hung_server_that_is_reported_stopped_cleanly_is_taken_as_gone_and_tried_again() =>
        HungServerIsGoneAsync(ServerStopOutcome.StoppedCleanly);

    [Fact(Timeout = TestTimeoutMs)]
    public Task A_hung_server_that_had_already_exited_when_it_was_stopped_is_taken_as_gone_and_tried_again() =>
        HungServerIsGoneAsync(ServerStopOutcome.AlreadyExited);

    private static async Task HungServerIsGoneAsync(ServerStopOutcome reported)
    {
        using var rig = new StartRig();
        StartRig.Steer("WEIR_STANDIN_PHASE", "opening_database");
        StartRig.Steer("WEIR_STANDIN_NO_STOP_EVENT", "1");
        StartRig.Steer("WEIR_STANDIN_READY_FILE", rig.ReadyFile);
        rig.Host.StopHung = async process =>
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            return reported;
        };

        var gaveUp = await GiveUpAsync(rig, rig.Host.StartAsync(CancellationToken.None), After(rig.LatestReportedAsync));

        Assert.Equal(StartPolicy.Default.StartLimitBurst, gaveUp.Attempts);
        Assert.StartsWith("hung in phase 'opening the database'", gaveUp.Reason, StringComparison.Ordinal);
        await rig.AllExitedAsync();
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task A_server_that_exits_after_it_reported_a_phase_names_the_phase_it_was_in()
    {
        using var rig = new StartRig();
        StartRig.Steer("WEIR_STANDIN_PHASE", "opening_database");
        StartRig.Steer("WEIR_STANDIN_READY_FILE", rig.ReadyFile);
        var looked = new HashSet<int>();

        var gaveUp = await GiveUpAsync(rig, rig.Host.StartAsync(CancellationToken.None), async delay =>
        {
            if (delay != ServerHealth.RetryDelay)
            {
                return;
            }

            await rig.LatestReportedAsync();
            var pid = rig.Starts[^1].Pid;
            if (!looked.Add(pid))
            {
                // The start has seen the report on the delay before this one, so it has a phase to name when the server ends.
                await KillAsync(pid);
            }
        });

        Assert.Contains("(last phase:", gaveUp.Reason, StringComparison.Ordinal);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task A_watchdog_that_finds_no_exited_server_by_the_time_it_acts_changes_nothing()
    {
        // A quit can clear the server between the watchdog's look and its restart: there is then nothing that exited.
        using var rig = new StartRig();
        var phase = rig.Host.Phase;

        var back = await rig.Host.RestartAfterExitAsync(null, CancellationToken.None);

        Assert.True(back);
        Assert.Equal(phase, rig.Host.Phase);
        Assert.Empty(rig.Starts);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task The_server_is_started_without_a_window_of_its_own_and_with_its_output_taken_by_the_tray()
    {
        using var rig = new StartRig();
        ProcessStartInfo? seen = null;
        rig.Host.Launch = info =>
        {
            seen = info;
            return Process.Start(info);
        };

        await rig.StartReadyAsync();

        Assert.NotNull(seen);
        Assert.True(seen.CreateNoWindow);
        Assert.False(seen.UseShellExecute);
        Assert.True(seen.RedirectStandardOutput);
        Assert.True(seen.RedirectStandardError);
        Assert.Equal(Path.Combine(rig.Server, "WeirServer.exe"), seen.FileName);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task A_host_the_test_owns_takes_no_more_changes_once_disposed()
    {
        using var home = TempDirectory.AsWeirHome();
        var install = Path.Combine(home.Path, "install");
        StandInServers.Install(Path.Combine(install, "server"));
        var host = new ServerHost(home.Path, install, 0, ListenScope.ThisPcOnly, null, new DelayWatchingTimeProvider(), () => 0);
        host.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => host.MoveToScopeAsync(ListenScope.OtherDevices, CancellationToken.None));
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task A_server_in_the_folder_above_the_install_folder_is_found_and_started()
    {
        using var rig = new StartRig(serverBesideInstall: true);

        await rig.StartReadyAsync();

        Assert.Single(rig.Starts);
        Assert.Equal(ServerPhase.Running, rig.Host.Phase);
        Assert.Contains($"Starting bundled server host: {Path.Combine(rig.Server, "WeirServer.exe")} (attempt 1)", rig.TrayLog, StringComparison.Ordinal);
        Assert.Contains($"Bundled server host pid={rig.Starts[0].Pid}", rig.TrayLog, StringComparison.Ordinal);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task Choosing_the_devices_the_server_already_listens_for_changes_nothing()
    {
        using var rig = new StartRig();
        await rig.StartReadyAsync();

        var change = await rig.Host.MoveToScopeAsync(ListenScope.ThisPcOnly, CancellationToken.None);

        Assert.Equal(ScopeChange.Unchanged, change);
        Assert.Single(rig.Starts);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task Choosing_other_devices_restarts_the_server_for_them()
    {
        using var rig = new StartRig();
        await rig.StartReadyAsync();

        var move = rig.Host.MoveToScopeAsync(ListenScope.OtherDevices, CancellationToken.None);
        await rig.DriveAsync(move, After(rig.LatestListeningAsync));

        Assert.Equal(ScopeChange.Applied, await move);
        Assert.Equal(ListenScope.OtherDevices, rig.Host.Scope);
        Assert.Equal(ServerPhase.Running, rig.Host.Phase);
        Assert.Equal(2, rig.Starts.Count);
        Assert.Contains(
            $"LAN access: restarting the server so that {ListenScope.OtherDevices.Describe()} (it was: {ListenScope.ThisPcOnly.Describe()}).",
            rig.TrayLog,
            StringComparison.Ordinal);

        // The change has let go of the host: the next one is not kept waiting.
        using var ceiling = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Assert.Equal(ScopeChange.Unchanged, await rig.Host.MoveToScopeAsync(ListenScope.OtherDevices, ceiling.Token));
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task A_server_that_will_not_start_for_other_devices_goes_back_to_this_PC_only()
    {
        using var rig = new StartRig();
        await rig.StartReadyAsync();
        var before = rig.Starts.Count;
        StartRig.Steer(ExitCode, "3");

        var move = rig.Host.MoveToScopeAsync(ListenScope.OtherDevices, CancellationToken.None);
        await rig.DriveAsync(move, async delay =>
        {
            if (delay != ServerHealth.RetryDelay)
            {
                return;
            }

            if (rig.Starts.Count == before + 1)
            {
                await rig.LatestExitedAsync();
                StartRig.Steer(ExitCode, null);
            }
            else
            {
                await rig.LatestListeningAsync();
            }
        });

        Assert.Equal(ScopeChange.Failed, await move);
        Assert.Equal(ListenScope.ThisPcOnly, rig.Host.Scope);
        Assert.Equal(ServerPhase.Running, rig.Host.Phase);
        Assert.Contains($"The server did not start on port {rig.Host.Port} ({ListenScope.OtherDevices.Describe()}): exited with code 3", rig.TrayLog, StringComparison.Ordinal);
        Assert.Contains(
            $"LAN access: the server did not start that way, so it goes back to how it was: {ListenScope.ThisPcOnly.Describe()}.",
            rig.TrayLog,
            StringComparison.Ordinal);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task A_move_for_other_devices_that_cannot_go_back_either_leaves_Weir_stopped()
    {
        using var rig = new StartRig();
        await rig.StartReadyAsync();
        StartRig.Steer(ExitCode, "3");

        var move = rig.Host.MoveToScopeAsync(ListenScope.OtherDevices, CancellationToken.None);
        await rig.DriveAsync(move, After(rig.LatestExitedAsync));

        Assert.Equal(ScopeChange.Failed, await move);
        Assert.Equal(ServerPhase.Stopped, rig.Host.Phase);
    }

    [Fact(Timeout = TestTimeoutMs)]
    public async Task A_move_whose_hung_server_cannot_be_stopped_leaves_Weir_stopped_and_starts_nothing_beside_it()
    {
        using var rig = new StartRig();
        StartRig.Steer("WEIR_STANDIN_PHASE", "opening_database");
        StartRig.Steer("WEIR_STANDIN_NO_STOP_EVENT", "1");
        StartRig.Steer("WEIR_STANDIN_READY_FILE", rig.ReadyFile);
        File.WriteAllText(rig.ReadyFile, string.Empty);
        await rig.StartReadyAsync();
        File.Delete(rig.ReadyFile);
        rig.Host.StopHung = _ => Task.FromResult(ServerStopOutcome.KillFailed);

        var phases = new List<ServerPhase>();
        rig.Host.PhaseChanged += () => phases.Add(rig.Host.Phase);

        var move = rig.Host.MoveToScopeAsync(ListenScope.OtherDevices, CancellationToken.None);
        await rig.DriveAsync(move, After(rig.LatestReportedAsync));

        Assert.Equal(ScopeChange.Failed, await move);
        Assert.Equal(ServerPhase.Stopped, rig.Host.Phase);
        // The first try ends Stopped on its own, and going back starts again and ends Stopped again.
        Assert.Equal([ServerPhase.Starting, ServerPhase.Stopped, ServerPhase.Starting, ServerPhase.Stopped], phases);
        Assert.Contains("It is still running, so nothing is started beside it.", rig.TrayLog, StringComparison.Ordinal);
    }
}
