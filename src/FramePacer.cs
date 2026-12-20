using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;

namespace MacVNC
{
    // A single absolute timeline runs independently of packet arrival. Missed
    // deadlines are skipped, never replayed in a burst on the dispatcher.
    internal sealed class FrameClock
    {
        public const int DefaultRate = 60;
        readonly long frequency;
        long anchor, slot;
        public long Due { get; private set; }
        public int Rate { get; private set; }

        public FrameClock(long ticksPerSecond, int rate = DefaultRate)
        {
            frequency = ticksPerSecond;
            Start(0, rate);
        }

        public void Start(long now, int rate)
        {
            if (rate != 60 && rate != 30) throw new ArgumentOutOfRangeException("rate");
            Rate = rate;
            slot = 0;
            anchor = Due = now;
        }

        public void Advance(long now)
        {
            // Leave at least half a period before the following tick, even if
            // Windows resumed this dispatcher several deadlines late.
            long elapsed = Math.Max(0L, now - anchor);
            slot = Math.Max(slot + 1, (elapsed * Rate + frequency / 2) / frequency + 1);
            Due = anchor + (slot * frequency + Rate - 1) / Rate;
        }
    }

    // Auto-reset one-shot timer. Older Windows builds may reject the high
    // resolution flag. The caller can fall back without changing system timers.
    internal sealed class FrameAlarm : WaitHandle
    {
        [DllImport("kernel32.dll", ExactSpelling = true)]
        static extern SafeWaitHandle CreateWaitableTimerExW(IntPtr attributes, IntPtr name, uint flags, uint access);

        [DllImport("kernel32.dll", ExactSpelling = true)]
        static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long due, int period,
            IntPtr callback, IntPtr state, bool resume);

        public FrameAlarm()
        {
            const uint HighResolution = 2, ModifyAndSynchronize = 0x00100002;
            SafeWaitHandle = CreateWaitableTimerExW(IntPtr.Zero, IntPtr.Zero, HighResolution, ModifyAndSynchronize);
        }

        public bool Arm(long ticks)
        {
            long relative = -Math.Max(1L, ticks * TimeSpan.TicksPerSecond / Stopwatch.Frequency);
            return !SafeWaitHandle.IsInvalid &&
                SetWaitableTimer(SafeWaitHandle, ref relative, 0, IntPtr.Zero, IntPtr.Zero, false);
        }
    }

    // Only the first completed picture starts the clock. Later arrivals update
    // the mailbox without posting extra UI work or moving the deadlines.
    internal sealed class FramePacer : IDisposable
    {
        readonly FrameClock clock = new FrameClock(Stopwatch.Frequency);
        readonly Dispatcher dispatcher;
        readonly Func<bool> present;
        readonly Action<bool> output;
        readonly Action run;
        readonly FrameAlarm alarm = new FrameAlarm();
        readonly RegisteredWaitHandle registration;
        readonly DispatcherTimer fallback;
        volatile bool disposed;
        int started;
        bool paused, sleeping, cold = true;
        int rate;

        public FramePacer(Dispatcher dispatcher, Func<bool> present,
            int rate = FrameClock.DefaultRate, Action<bool> output = null)
        {
            this.dispatcher = dispatcher;
            this.present = present;
            this.output = output;
            SetRate(rate);
            run = PresentWhenDue;
            fallback = new DispatcherTimer(DispatcherPriority.Input, dispatcher);
            fallback.Tick += delegate { fallback.Stop(); PresentWhenDue(); };
            if (!alarm.SafeWaitHandle.IsInvalid)
                registration = ThreadPool.RegisterWaitForSingleObject(alarm, delegate { Post(); },
                    null, Timeout.Infinite, false);
        }

        public void SetRate(int value)
        {
            if (value != 30 && value != 60) throw new ArgumentOutOfRangeException("value");
            rate = value;
        }

        public void SetPaused(bool value)
        {
            paused = value;
            if (paused || !sleeping) return;
            sleeping = false;
            cold = true;
            Post();
        }

        public void Notify()
        {
            if (Interlocked.Exchange(ref started, 1) == 0) Post();
        }

        void Post()
        {
            if (!disposed && !dispatcher.HasShutdownStarted)
                dispatcher.BeginInvoke(DispatcherPriority.Input, run);
        }

        void PresentWhenDue()
        {
            if (disposed) return;
            if (paused) { sleeping = true; return; }
            long now = Stopwatch.GetTimestamp();
            if (cold)
            {
                // A short initial cushion places the sampling point away from
                // the typical arrival edge. It is paid once, not on each update.
                clock.Start(now + Stopwatch.Frequency / 125, rate);
                cold = false;
            }
            if (now >= clock.Due)
            {
                if (clock.Rate != rate) clock.Start(now, rate);
                bool fresh = present();
                if (disposed) return;
                if (output != null) output(fresh);
                if (disposed) return;
                // A bitmap copy may take more than half a slot. Use its start
                // time so an on-time 10 ms upload still gets the next 60 Hz slot.
                clock.Advance(now);
            }
            long remaining = Math.Max(1L, clock.Due - Stopwatch.GetTimestamp());
            if (!alarm.Arm(remaining))
            {
                fallback.Interval = TimeSpan.FromMilliseconds(Math.Max(1, Math.Ceiling(
                    remaining * 1000.0 / Stopwatch.Frequency)));
                fallback.Start();
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            fallback.Stop();
            if (registration != null) registration.Unregister(null);
            alarm.Dispose();
        }
    }
}
