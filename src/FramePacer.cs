using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;

namespace MacVNC
{
    // Use an absolute 1/60 second grid. Rounding each interval to 16 or 17 ms
    // would drift. After an idle period or a stall, never replay missed slots.
    internal sealed class FrameClock
    {
        public const int Rate = 60;
        readonly long frequency;
        long anchor, slot;
        public long Due { get; private set; }

        public FrameClock(long ticksPerSecond) { frequency = ticksPerSecond; }

        public void Presented(long now, long arrival)
        {
            if (slot == 0 || now - Due > frequency / (Rate * 2))
            {
                anchor = now;
                slot = 0;
            }
            else if (arrival > Due)
            {
                // Move the grid to the latest source phase after a late arrival.
                // A late timer or a busy renderer alone must never accumulate drift.
                anchor += arrival - Due;
            }
            Due = anchor + (++slot * frequency + Rate - 1) / Rate;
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

    // FrameMailbox notifies only on empty -> nonempty. Keep that work pending
    // until a successful WPF write. No periodic wake-ups on a static desktop.
    internal sealed class FramePacer : IDisposable
    {
        readonly FrameClock clock = new FrameClock(Stopwatch.Frequency);
        readonly Dispatcher dispatcher;
        readonly Func<bool> present;
        readonly Action run;
        readonly FrameAlarm alarm = new FrameAlarm();
        readonly RegisteredWaitHandle registration;
        readonly DispatcherTimer fallback;
        volatile bool disposed;
        long arrival;
        bool paused, waitingForRestore;
        int posted;

        public FramePacer(Dispatcher dispatcher, Func<bool> present)
        {
            this.dispatcher = dispatcher;
            this.present = present;
            run = PresentWhenDue;
            fallback = new DispatcherTimer(DispatcherPriority.Input, dispatcher);
            fallback.Tick += delegate { fallback.Stop(); PresentWhenDue(); };
            if (!alarm.SafeWaitHandle.IsInvalid)
                registration = ThreadPool.RegisterWaitForSingleObject(alarm, delegate { Post(); },
                    null, Timeout.Infinite, false);
        }

        // Pending pixels stay in the mailbox while the window is minimized.
        public void SetPaused(bool value)
        {
            paused = value;
            if (paused || !waitingForRestore) return;
            waitingForRestore = false;
            Post();
        }

        public void Notify()
        {
            Interlocked.Exchange(ref arrival, Stopwatch.GetTimestamp());
            Post();
        }

        void Post()
        {
            if (!disposed && !dispatcher.HasShutdownStarted && Interlocked.Exchange(ref posted, 1) == 0)
                dispatcher.BeginInvoke(DispatcherPriority.Input, run);
        }

        void PresentWhenDue()
        {
            Interlocked.Exchange(ref posted, 0);
            if (disposed) return;
            if (paused) { waitingForRestore = true; return; }
            long now = Stopwatch.GetTimestamp();
            long remaining = clock.Due - now;
            if (remaining <= 0)
            {
                long arrived = Interlocked.Read(ref arrival);
                if (present())
                {
                    clock.Presented(now, arrived);
                    return;
                }
                // A locked bitmap or an in-progress snapshot does not use a slot.
                remaining = Math.Max(1L, Stopwatch.Frequency / 1000);
            }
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
