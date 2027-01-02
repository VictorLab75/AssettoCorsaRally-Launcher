using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;

namespace AcrLauncher.Core;

/// <summary>
/// One launcher open at a time: the first one holds a named mutex and listens on a pipe. The next one asks it, through
/// the pipe, to come to the front, and closes. Debug builds count apart (<see cref="Name"/>).
/// </summary>
public sealed class SingleInstance : IDisposable
{
    /// <summary>The same for every copy of this kind of build, whatever its folder.</summary>
    public const string Name = "AcrLauncher"
#if DEBUG
        + ".Debug"
#endif
        ;

    /// <summary>How long an open launcher that doesn't answer (closing, or frozen) is waited for.</summary>
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    readonly CancellationTokenSource _stop = new();
    Mutex? _mutex;
    volatile Func<Task>? _show;

    SingleInstance(Mutex? mutex, string pipe)
    {
        _mutex = mutex;
        if (mutex != null) _ = Task.Run(() => AnswerAsync(pipe));
    }

    /// <summary>Brings the window to the front. Until it is set, the launcher is still starting: the next one just closes.</summary>
    public Func<Task>? Show { set => _show = value; }

    /// <summary>This launcher's claim, or null when another one is open (it was asked to come to the front). One that
    /// doesn't answer in time is frozen: this one opens all the same, so that nobody is locked out.</summary>
    public static SingleInstance? Claim(string name = Name, TimeSpan? patience = null)
    {
        // on Linux a "session" is one terminal or one menu entry's start, not the player's desktop: left out
        var session = 0;
        if (OperatingSystem.IsWindows()) using (var me = Process.GetCurrentProcess()) session = me.SessionId;
        var pipe = $"{name}.{session}.{Environment.UserName}"; // pipes are seen by the whole PC, the mutex by this session
        var until = DateTime.UtcNow + (patience ?? Patience);
        while (true)
        {
            if (Take(name) is { } m) return new SingleInstance(m, pipe);
            var left = until - DateTime.UtcNow;
            if (left <= TimeSpan.Zero) return new SingleInstance(null, pipe);
            if (Ask(pipe, left)) return null;
            Thread.Sleep(100);
        }
    }

    static Mutex? Take(string name)
    {
        Mutex? m = null;
        try
        {
            m = new Mutex(false, Locks.Name(name + ".Open"));
            if (m.WaitOne(0)) return m;
        }
        catch (AbandonedMutexException) { return m; } // the last one crashed
        catch (Exception e) when (e is UnauthorizedAccessException or IOException) { } // held by one run as administrator, or no locks here
        m?.Dispose();
        return null;
    }

    static bool Ask(string pipe, TimeSpan left)
    {
        try
        {
            if (OperatingSystem.IsWindows()) AllowSetForegroundWindow(-1); // only the program just started may hand the front over
            // read only: also allowed towards a launcher run as administrator
            using var c = new NamedPipeClientStream(".", pipe, PipeDirection.In, PipeOptions.Asynchronous);
            using var ct = new CancellationTokenSource(left);
            c.Connect(500);
            return c.ReadAsync(new byte[1], ct.Token).AsTask().GetAwaiter().GetResult() == 1;
        }
        catch (Exception e) when (e is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException) { return false; }
    }

    async Task AnswerAsync(string pipe)
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var s = new NamedPipeServerStream(pipe, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await s.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                if (_show is { } show) await show().WaitAsync(Patience, _stop.Token).ConfigureAwait(false);
                await s.WriteAsync(new byte[] { 1 }, _stop.Token).ConfigureAwait(false);
                if (OperatingSystem.IsWindows()) s.WaitForPipeDrain();
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { return; }
            catch (Exception)
            {
                try { await Task.Delay(200, _stop.Token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
            }
        }
    }

    /// <summary>Lets the next launcher open. On the thread that made the claim (a mutex belongs to it).</summary>
    public void Dispose()
    {
        _stop.Cancel();
        if (_mutex is not { } m) return;
        _mutex = null;
        try { m.ReleaseMutex(); } catch (ApplicationException) { }
        m.Dispose();
    }

    [DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(int processId);
}
