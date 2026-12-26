using System.Diagnostics;
using BuckshotAdvisor.Installer;

namespace BuckshotAdvisor.Core.Overlay;

/// <summary>
/// An <see cref="IAdviceSink"/> that starts the overlay window (BuckshotAdvisor.Overlay.exe, next to
/// this app) and feeds it one JSON line per update over its standard input. The overlay is a
/// separate process so the advisor stays a plain cross-platform console app.
///
/// If the window goes away on its own (crashed, killed), the next update starts it again. If the
/// player quit it with Ctrl+Alt+Q (exit code <see cref="QuitByUserExitCode"/>) it stays closed and
/// <see cref="QuitByUser"/> fires, so live mode can stop too.
///
/// When the overlay crashes, what it wrote to its error output (the runtime's report of the
/// exception) goes into the session log, which is kept for the next launch (<see cref="CrashLog"/>).
///
/// The overlay talks back on its standard output for its two switches only: the cheat switch behind its
/// screws (<see cref="CheatSwitched"/>) and blind mode, the eye button (<see cref="BlindSwitched"/>). The
/// cheat state is sent again to an overlay that restarted.
///
/// Never throws: if the overlay is missing or not on Windows, updates are dropped and
/// <see cref="Problem"/> says why. Dispose closes the overlay.
/// </summary>
public sealed class OverlayProcessSink : IAdviceSink, ICheatSwitch, IDisposable
{
    public const string ExeName = "BuckshotAdvisor.Overlay.exe";

    /// <summary>The overlay's exit code when the player pressed Ctrl+Alt+Q.</summary>
    public const int QuitByUserExitCode = 3;

    // Guards everything below: updates come from several threads.
    private readonly object _gate = new();
    // The overlay exe and the arguments it is started with.
    private readonly string _exePath;
    private readonly string _arguments;
    private readonly string? _firstArguments; // added to the very first start only (see Start)
    // The running overlay and the pipe to its standard input.
    private Process? _process;
    private StreamWriter? _stdin;
    // When it was last started, and how many times.
    private DateTime _startedAt;
    private int _starts;
    // Shutting down / quit with Ctrl+Alt+Q / QuitByUser already raised.
    private bool _disposed, _quitByUser, _quitReported;
    // What a reopened overlay needs to show the same as before: the advice or status, then the
    // explanations or match stats that go with it.
    private string? _lastMain, _lastExplain;
    private bool _lastIsStats; // _lastExplain is match stats, which outlast some statuses
    private string? _lastStatus; // the last status sent, which decides that with the one after it
    private bool _cheat; // cheat mode as last sent; a reopened overlay is told when it's on
    private bool _shellsSeen; // the same for the shells seen in cheat mode still counting
    private double _volume; // the game's volume as last sent; a reopened overlay is told it too

    /// <summary>Why the overlay can't show anything right now, if it can't.</summary>
    public string? Problem { get; private set; }
    public bool Available { get { lock (_gate) return _stdin != null && _process is { HasExited: false }; } }

    /// <summary>How many times the window was started, the first time included.</summary>
    public int Starts { get { lock (_gate) return _starts; } }

    /// <summary>Wait at least this long between starts, so a window that keeps crashing isn't restarted on every update.</summary>
    public TimeSpan RestartAfter { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Raised once, from a background thread, when the player quits the window with Ctrl+Alt+Q.</summary>
    public event Action? QuitByUser;

    /// <summary>
    /// Raised from a background thread when the player flips the cheat switch in the overlay: true for
    /// on. Live mode acts on it and then calls <see cref="ShowCheat"/>, which the overlay already shows.
    /// </summary>
    public event Action<bool>? CheatSwitched;

    /// <summary>Raised from a background thread when the player turns blind mode on or off in the overlay; false when a new overlay starts.</summary>
    public event Action<bool>? BlindSwitched;

    /// <summary>True once the player quit the window with Ctrl+Alt+Q.</summary>
    public bool WasQuitByUser { get { lock (_gate) { IsRunning(); return _quitByUser; } } }

    private OverlayProcessSink(string exePath, string arguments, string? firstArguments)
    {
        _exePath = exePath;
        _arguments = arguments;
        _firstArguments = firstArguments;
    }

    /// <summary>The overlay's flag for opening on the splash line (see <see cref="Start"/>).</summary>
    public const string SplashArgument = "--splash";

    /// <summary>
    /// Starts the overlay. <paramref name="exePath"/> defaults to the exe next to this app;
    /// <paramref name="arguments"/> is only changed by tests. With <paramref name="splash"/> the
    /// first window opens on the splash line rather than the overlay's usual "waiting" line, so its
    /// very first frame already says the right thing; a window reopened later goes back to what it
    /// showed, so it doesn't get it.
    /// </summary>
    public static OverlayProcessSink Start(string? exePath = null, string arguments = "--stdin", bool splash = false)
    {
        var sink = new OverlayProcessSink(exePath ?? FindExe(), arguments, splash ? SplashArgument : null);
        lock (sink._gate) sink.Launch();
        return sink;
    }

    // Caller holds _gate.
    private void Launch()
    {
        // Forget the old process before starting a new one.
        _stdin = null;
        _process?.Dispose();
        _process = null;
        _startedAt = DateTime.UtcNow;
        // The overlay is a Windows Forms app.
        if (!OperatingSystem.IsWindows()) { Problem = "the overlay only runs on Windows"; return; }
        if (!File.Exists(_exePath)) { Problem = $"overlay not found at {_exePath}"; return; }
        // Start it with its input and output redirected to us.
        var process = new Process
        {
            StartInfo = new ProcessStartInfo(_exePath, _starts == 0 && _firstArguments != null ? $"{_arguments} {_firstArguments}" : _arguments)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true, // the cheat and blind switches, see ReadSwitches
                RedirectStandardError = true, // a crash's report, see OnExited
                CreateNoWindow = true,
                StandardInputEncoding = new System.Text.UTF8Encoding(false),
            },
            EnableRaisingEvents = true,
        };
        // Notice when it exits (crash, kill or Ctrl+Alt+Q), with what it wrote to its error output.
        Task<string>? errors = null;
        process.Exited += (_, _) => OnExited(process, errors);
        _process = process; // before Start, so even a very quick exit is recognised as ours
        try
        {
            process.Start();
            _starts++;
            // Lines we write go straight through.
            _stdin = process.StandardInput;
            _stdin.AutoFlush = true;
            Problem = null;
            // Listen for the cheat and blind switches in the background.
            var stdout = process.StandardOutput;
            Task.Run(() => ReadSwitches(stdout));
            // Its error output, read to the end: a crash's report.
            errors = process.StandardError.ReadToEndAsync();
        }
        catch (Exception e)
        {
            _process = null;
            process.Dispose();
            Problem = $"the overlay didn't start: {e.Message}";
        }
    }

    /// <summary>
    /// Reads the overlay's output until it closes: cheat lines raise <see cref="CheatSwitched"/>,
    /// blind lines <see cref="BlindSwitched"/>. A new overlay starts with blind mode off.
    /// </summary>
    private void ReadSwitches(StreamReader stdout)
    {
        // A new overlay starts with blind mode off.
        BlindSwitched?.Invoke(false);
        try
        {
            // One message per line.
            while (stdout.ReadLine() is { } line)
                switch (OverlayMessage.TryParse(line))
                {
                    case { Type: OverlayMessage.CheatType, On: { } on }: CheatSwitched?.Invoke(on); break;
                    case { Type: OverlayMessage.BlindType, On: { } on }: BlindSwitched?.Invoke(on); break;
                }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The overlay went away; a restarted one gets a new reader.
        }
    }

    private void OnExited(Process process, Task<string>? errors)
    {
        int code;
        try { code = process.ExitCode; }
        catch (InvalidOperationException) { return; } // already let go
        // Any way out but Ctrl+Alt+Q that left an error behind is a crash: into the log, kept for the
        // next launch. Even when a new overlay already took its place.
        if (code is not (0 or QuitByUserExitCode) && Crash(errors) is { } error) CrashLog.Record("The overlay", error);
        bool report;
        lock (_gate)
        {
            // Ignore exits after Dispose and of old processes.
            if (_disposed || process != _process) return;
            // Exit code 3 means the player pressed Ctrl+Alt+Q.
            if (code == QuitByUserExitCode) _quitByUser = true;
            // Raise QuitByUser only once.
            report = _quitByUser && !_quitReported;
            _quitReported |= report;
        }
        if (report) QuitByUser?.Invoke();
    }

    /// <summary>What the overlay wrote to its error output before it exited, if anything (it writes nothing else there).</summary>
    private static string? Crash(Task<string>? errors)
    {
        try
        {
            // The pipe ends with the process: the rest is there in a moment.
            if (errors == null || !errors.Wait(TimeSpan.FromSeconds(2))) return null;
            string text = errors.Result.Trim();
            return text.Length > 0 ? text : null;
        }
        catch (Exception) { return null; } // the pipe broke: nothing to go on
    }

    // Caller holds _gate. Notices a Ctrl+Alt+Q exit even before the Exited event has run.
    private bool IsRunning()
    {
        // Never started, or the pipe broke.
        if (_stdin == null || _process == null) return false;
        if (!_process.HasExited) return true;
        if (_process.ExitCode == QuitByUserExitCode) _quitByUser = true;
        return false;
    }

    /// <summary>
    /// Next to this app when published together; otherwise, when run from Visual Studio, the overlay
    /// project's own output folder (see <see cref="AppFolder.DevOverlayFolder"/>).
    /// </summary>
    private static string FindExe()
    {
        string here = AppContext.BaseDirectory;
        return Path.Combine(AppFolder.DevOverlayFolder(here) ?? here, ExeName);
    }

    // Each update becomes one JSON line for the overlay.
    public void ShowAdvice(Advice advice) => Send(OverlayMessage.ForAdvice(advice));
    public void ShowStatus(string message) => Send(OverlayMessage.ForStatus(message));
    public void ShowExplanations(IReadOnlyList<MoveExplanation> explanations) => Send(OverlayMessage.ForExplanations(explanations));
    public void ShowWaiver(string status, string name) => Send(OverlayMessage.ForStatus(status, name));

    public void ShowCheat(bool on)
    {
        // Remember the cheat state for an overlay that restarts.
        lock (_gate) _cheat = on;
        Send(OverlayMessage.ForCheat(on));
    }

    public void ShowShellsSeen(bool on)
    {
        // Remember it for an overlay that restarts.
        lock (_gate) _shellsSeen = on;
        Send(OverlayMessage.ForShellsSeen(on));
    }

    public void SetVolume(double volume)
    {
        // Remember the volume for an overlay that restarts.
        lock (_gate) _volume = volume;
        Send(OverlayMessage.ForVolume(volume));
    }

    public void PlayCue(SoundCue cue) => Send(OverlayMessage.ForCue(cue));

    /// <summary>The list stays in the session log (the console sink); the pop-up just says it.</summary>
    public void ShowGameUpdated(IReadOnlyList<string> missing) => Send(OverlayMessage.GameUpdated());

    public void ShowMatchStats(MatchStats stats) => Send(OverlayMessage.ForStats(stats));

    /// <summary>
    /// Reopens an overlay that went away (not by Ctrl+Alt+Q) without waiting for the next update,
    /// showing what it showed before. Cheap when it's running; call it every second or two.
    /// </summary>
    public void KeepRunning() => Send(null);

    private void Send(OverlayMessage? m)
    {
        lock (_gate)
        {
            if (_disposed) return;
            // The line to send (null when only checking the window is up).
            string? line = m?.ToLine();
            // Remember the newest advice/status and its explanation first, so a window started later
            // (even one that is down right now and not yet due a restart) catches up on this one.
            bool caughtUp = false;
            if (m != null)
            {
                if (m.Type is OverlayMessage.ExplainType or OverlayMessage.StatsType)
                {
                    _lastExplain = line; // each comes after its main one
                    _lastIsStats = m.Type == OverlayMessage.StatsType;
                    caughtUp = true;
                }
                else if (m.Type is OverlayMessage.AdviceType or OverlayMessage.StatusType)
                {
                    _lastMain = line;
                    if (!(_lastIsStats && m.Status is { } status && StatusText.KeepsStats(status, _lastStatus))) _lastExplain = null;
                    _lastStatus = m.Status;
                    caughtUp = true;
                }
            }
            // The overlay isn't running: start it again (not if the player quit, or it just started).
            if (!IsRunning())
            {
                if (_quitByUser || DateTime.UtcNow - _startedAt < RestartAfter) return;
                Launch();
                if (_stdin == null) return;
                // Catch the new window up on what it showed before, this line included.
                if (_cheat) Write(OverlayMessage.ForCheat(true).ToLine());
                if (_shellsSeen) Write(OverlayMessage.ForShellsSeen(true).ToLine());
                if (_volume > 0) Write(OverlayMessage.ForVolume(_volume).ToLine());
                if (_lastMain != null) Write(_lastMain);
                if (_lastExplain != null) Write(_lastExplain);
                if (caughtUp) return; // already sent just now
            }
            if (line != null) Write(line);
        }
    }

    // Caller holds _gate.
    private void Write(string line)
    {
        if (_stdin == null) return;
        try { _stdin.WriteLine(line); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            _stdin = null; // gone; a later update starts it again
        }
    }

    public void Dispose()
    {
        Process? process;
        lock (_gate)
        {
            // Ask the overlay to close, then drop the pipe.
            _disposed = true;
            if (_stdin != null)
            {
                try { _stdin.WriteLine(OverlayMessage.Quit().ToLine()); _stdin.Close(); } catch { /* already gone */ }
                _stdin = null;
            }
            process = _process;
            _process = null;
        }
        // Outside the lock: the Exited handler takes it too.
        if (process != null)
        {
            // Give it a second to close on its own, then kill it.
            try { if (!process.WaitForExit(1000)) process.Kill(); } catch { /* already gone */ }
            process.Dispose();
        }
    }
}
