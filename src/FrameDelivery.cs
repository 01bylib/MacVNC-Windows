using System;
using System.Threading;
using System.Windows;

namespace MacVNC
{
    // Keep nearby changes together, without turning distant cursor/clock updates into a full copy.
    internal sealed class DirtyRegions
    {
        const int Limit = 32;
        readonly Int32Rect[] areas = new Int32Rect[Limit];
        public int Count { get; private set; }
        public Int32Rect this[int index] { get { return areas[index]; } }
        public void Clear() { Count = 0; }
        public void Add(int x, int y, int w, int h)
        {
            int right = x + w, bottom = y + h;
            for (int i = Count - 1; i >= 0; --i)
            {
                Int32Rect r = areas[i];
                if (x > r.X + r.Width || right < r.X || y > r.Y + r.Height || bottom < r.Y) continue;
                int left = Math.Min(r.X, x), top = Math.Min(r.Y, y);
                int width = Math.Max(r.X + r.Width, right) - left;
                int height = Math.Max(r.Y + r.Height, bottom) - top;
                if (width * height > w * h + r.Width * r.Height) continue;
                x = left; y = top; w = width; h = height;
                right = left + width; bottom = top + height;
                areas[i] = areas[--Count];
            }
            if (Count == Limit)
            {
                for (int i = 0; i < Count; ++i)
                {
                    Int32Rect r = areas[i];
                    x = Math.Min(x, r.X); y = Math.Min(y, r.Y);
                    right = Math.Max(right, r.X + r.Width); bottom = Math.Max(bottom, r.Y + r.Height);
                }
                Count = 0;
            }
            areas[Count++] = new Int32Rect(x, y, right - x, bottom - y);
        }

        public void Include(DirtyRegions other)
        {
            for (int i = 0; i < other.Count; i++)
            {
                var r = other[i];
                Add(r.X, r.Y, r.Width, r.Height);
            }
        }
    }

    // One motion can arrive as several RFB updates. Keep the reader's dirty list
    // open across short gaps, including intervening cursor, bell and empty messages.
    internal sealed class UpdateBatch
    {
        readonly long frequency;
        int count;
        bool drag, complete;
        long started, lastPixel;
        Int32Rect first;
        public long WaitUntil { get; private set; }
        public bool Pending { get { return count > 0; } }

        public UpdateBatch(long ticksPerSecond) { frequency = ticksPerSecond; }
        long Ms(int ms) { return frequency * ms / 1000; }
        public void Clear() { count = 0; WaitUntil = 0; }

        public bool CanContinue(long now, bool dragging)
        {
            if (drag != dragging || complete) return false;
            return drag ? count < 32 && now - started < Ms(24)
                        : count < 8 && now - started < Ms(4);
        }

        // A repeat of the leading band, even for a single-strip motion, usually starts
        // the next motion. Publish BEFORE it overwrites part of this picture.
        public bool StartsNextPass(int x, int y, int w, int h)
        {
            if (!drag || !Pending || first.IsEmpty) return false;
            int dx = Math.Min(x + w, first.X + first.Width) - Math.Max(x, first.X);
            int dy = Math.Min(y + h, first.Y + first.Height) - Math.Max(y, first.Y);
            return dx > 0 && dy > 0 &&
                3L * dx * dy >= 2L * Math.Max((long)w*h, (long)first.Width*first.Height);
        }

        public void Add(long now, bool dragging, int x, int y, int w, int h, bool coversScreen)
        {
            if (count++ == 0)
            {
                started = lastPixel = now;
                drag = dragging;
                first = Int32Rect.Empty;
            }
            complete = drag && coversScreen;
            if (!drag || complete) return;
            int span = Math.Max(w, h);
            if (span < 160) return; // Tiny damage alone does not warrant a wait.
            long quiet;
            if (first.IsEmpty)
            {
                first = new Int32Rect(x, y, w, h);
                // A narrow leading strip is more likely to need a companion.
                // A large body can also arrive before its title bar.
                quiet = Ms(span >= 2 * Math.Min(w, h) ? 20 : 8);
            }
            else
            {
                // Allow further pieces, but never restart the overall budget.
                quiet = Math.Min(Ms(16), Math.Max(Ms(8), now - lastPixel + Ms(2)));
            }
            lastPixel = now;
            WaitUntil = Math.Min(started + Ms(24), now + quiet);
        }
    }

    // Borrow the decoder's completed frame until the next update starts. Only a busy UI
    // needs a snapshot. One queued dispatcher operation covers any number of updates.
    internal sealed class FrameMailbox
    {
        readonly object gate = new object();
        Framebuffer ready, snapshot;
        public bool Publish(Framebuffer source)
        {
            lock (gate)
            {
                bool schedule = ready == null;
                if (ready != null && ready != source && Matches(ready, source))
                    source.Changes.Include(ready.Changes);
                ready = source;
                return schedule;
            }
        }

        static bool Matches(Framebuffer a, Framebuffer b)
        {
            return a != null && a.Width == b.Width && a.Height == b.Height && a.Bpp == b.Bpp;
        }

        // Called on the reader before any pixel or dirty-list mutation. No network read holds gate.
        public void BeforeDecode(Framebuffer source)
        {
            lock (gate)
            {
                if (ready != source) return;
                if (!Matches(snapshot, source))
                    snapshot = new Framebuffer(source.Width, source.Height, source.Bpp);
                snapshot.ResetDirty();
                snapshot.Changes.Include(source.Changes);
                int stride = source.Width * source.Bpp;
                for (int i = 0; i < snapshot.Changes.Count; ++i)
                {
                    Int32Rect r = snapshot.Changes[i];
                    int offset = r.Y * stride + r.X * source.Bpp;
                    if (r.Width == source.Width)
                        Buffer.BlockCopy(source.Pixels, offset, snapshot.Pixels, offset, r.Height * stride);
                    else for (int row = 0; row < r.Height; ++row, offset += stride)
                        Buffer.BlockCopy(source.Pixels, offset, snapshot.Pixels, offset, r.Width * source.Bpp);
                }
                ready = snapshot;
            }
        }

        public bool TryPresent(Func<Framebuffer, bool> present)
        {
            if (!Monitor.TryEnter(gate)) return false;
            try
            {
                if (ready == null) return true;
                if (!present(ready)) return false;
                ready = null;
                return true;
            }
            finally { Monitor.Exit(gate); }
        }
    }
}
