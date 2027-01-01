using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Tizen.System;

namespace HyperTizen
{
    // Keeps native capture calls away from standby transitions. On Tizen 5.5 the service died
    // when the TV went to standby while capturing. That firmware raises Display.StateChanged with the
    // undocumented value -1 when it is switched off (Display.State keeps reading Normal) and with
    // Normal on wake-up, so both the event and the polled state are checked before every frame.
    public static class DisplayGuard
    {
        private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(3);
        private static readonly object _lock = new object();
        private static DisplayState? _last;
        private static bool _readFailed;
        private static bool _offByEvent;
        private static long _normalSince;
        private static long _captureStarted;

        // Logs state changes and capture calls that do not return, independently of the capture loop.
        public static void StartWatcher()
        {
            _ = Task.Run(async () =>
            {
                bool reported = false;
                while (true)
                {
                    CanCapture();
                    long started = System.Threading.Interlocked.Read(ref _captureStarted);
                    bool hanging = started != 0 && Elapsed(started) > TimeSpan.FromSeconds(1);
                    if (hanging && !reported) Diag.Log("DisplayGuard: capture call has not returned for 1s");
                    reported = hanging;
                    await Task.Delay(200);
                }
            });
        }

        public static void OnStateChanged(DisplayState state)
        {
            // Dim is not "off": the picture is still on screen.
            if (state == DisplayState.Dim) return;
            lock (_lock)
            {
                bool off = state != DisplayState.Normal;
                if (off == _offByEvent) return;
                _offByEvent = off;
                if (!off) _normalSince = Stopwatch.GetTimestamp();
                Diag.Log(off ? "DisplayGuard: capture paused" : "DisplayGuard: display back, capture resumes in 3s");
            }
        }

        public static bool CanCapture()
        {
            lock (_lock)
            {
                if (_offByEvent) return false;

                DisplayState state;
                try { state = Display.State; }
                catch (Exception ex)
                {
                    // Unknown state: behave as before rather than never capturing.
                    if (!_readFailed) Diag.Log("DisplayGuard: cannot read display state: " + ex.Message);
                    _readFailed = true;
                    return true;
                }

                if (_last != state)
                {
                    Diag.Log($"DisplayGuard: display {(_last.HasValue ? _last.ToString() : "?")} -> {state}");
                    // No settle time at service start, only after a real transition.
                    _normalSince = state == DisplayState.Normal && _last.HasValue ? Stopwatch.GetTimestamp() : 0;
                    _last = state;
                }

                if (state != DisplayState.Normal) return false;
                return _normalSince == 0 || Elapsed(_normalSince) >= SettleTime;
            }
        }

        public static void CaptureBegin() => System.Threading.Interlocked.Exchange(ref _captureStarted, Stopwatch.GetTimestamp());
        public static void CaptureEnd() => System.Threading.Interlocked.Exchange(ref _captureStarted, 0);

        private static TimeSpan Elapsed(long since) =>
            TimeSpan.FromSeconds((Stopwatch.GetTimestamp() - since) / (double)Stopwatch.Frequency);
    }
}
