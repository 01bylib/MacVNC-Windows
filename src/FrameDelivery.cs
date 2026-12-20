using System;
using System.Diagnostics;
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

    // Only geometry is retained. Compare coverage relative to the motion's
    // bounds: a translated window can arrive in a different order on each pass.
    internal sealed class DragPattern
    {
        Int32Rect[] previous = new Int32Rect[16], current = new Int32Rect[16];
        int length, used, repeats;
        bool matches;
        Int32Rect bounds, priorBounds;

        public void Reset() { length = used = repeats = 0; }

        public static bool SameRegion(Int32Rect region, int x, int y, int w, int h)
        {
            int dx = Math.Min(x+w, region.X+region.Width) - Math.Max(x, region.X);
            int dy = Math.Min(y+h, region.Y+region.Height) - Math.Max(y, region.Y);
            return dx > 0 && dy > 0 && 3L*dx*dy >= 2L*Math.Max((long)w*h, (long)region.Width*region.Height);
        }

        public bool Revisits(int x, int y, int w, int h)
        {
            for (int i = 0; i < Math.Min(used,current.Length); i++)
                if (SameRegion(current[i],x,y,w,h)) return true;
            return false;
        }

        static bool Similar(int a, int b)
        {
            return Math.Abs(a-b) <= Math.Max(16, Math.Max(a,b) / 4);
        }

        bool SameLayout()
        {
            if (length != used || !Similar(bounds.Width,priorBounds.Width) ||
                !Similar(bounds.Height,priorBounds.Height)) return false;
            int taken = 0;
            for (int i = 0; i < used; ++i)
            {
                var rect = current[i];
                int j;
                for (j = 0; j < length; ++j)
                {
                    if ((taken & (1 << j)) != 0) continue;
                    var old = previous[j];
                    if (Similar(rect.Width,old.Width) && Similar(rect.Height,old.Height) &&
                        Math.Abs((rect.X-bounds.X) - (old.X-priorBounds.X)) <= Math.Max(16,old.Width/5) &&
                        Math.Abs((rect.Y-bounds.Y) - (old.Y-priorBounds.Y)) <= Math.Max(16,old.Height/5))
                        break;
                }
                if (j == length) return false;
                taken |= 1 << j;
            }
            return true;
        }

        public bool Observe(Int32Rect rect)
        {
            if (used >= current.Length) { used++; return false; }
            if (used == 0) bounds = rect;
            else
            {
                int left = Math.Min(bounds.X,rect.X), top = Math.Min(bounds.Y,rect.Y);
                bounds = new Int32Rect(left,top,Math.Max(bounds.X+bounds.Width,rect.X+rect.Width)-left,
                    Math.Max(bounds.Y+bounds.Height,rect.Y+rect.Height)-top);
            }
            current[used++] = rect;
            matches = SameLayout();
            return matches && repeats >= (length == 1 ? 3 : 2);
        }

        public void Finish()
        {
            if (used == 0 || used > current.Length) { Reset(); return; }
            repeats = matches && used == length ? Math.Min(3, repeats+1) : 1;
            var swap = previous;
            previous = current;
            current = swap;
            length = used;
            priorBounds = bounds;
            used = 0;
        }
    }

    // One motion can arrive as several RFB updates. Keep the reader's dirty list
    // open across short gaps, including intervening cursor, bell and empty messages.
    internal sealed class UpdateBatch
    {
        readonly long frequency;
        int count;
        bool drag, complete;
        long started, lastPixel, waited;
        readonly DragPattern pattern;
        int gesture;
        public long Waited { get { return waited; } }
        Int32Rect first;
        public long WaitUntil { get; private set; }
        public bool Pending { get { return count > 0; } }

        public UpdateBatch(long ticksPerSecond, bool adaptive = false)
        {
            frequency = ticksPerSecond;
            if (adaptive) pattern = new DragPattern();
        }
        long Ms(int ms) { return frequency * ms / 1000; }

        public void Clear()
        {
            if (pattern != null) pattern.Finish();
            count = 0;
            WaitUntil = 0;
        }

        public void Reset()
        {
            Clear();
            if (pattern != null) pattern.Reset();
        }

        public bool CanContinue(long now, bool dragging)
        {
            if (drag != dragging || complete) return false;
            if (!drag) return count < 8 && now - started < Ms(4);
            // A large body can itself take longer than 24 ms in flight. Do not
            // split the picture there when its next band is already arriving.
            return count < 32 && now - started < Ms(pattern != null ? 80 : 24);
        }

        // A repeat of the leading band, even for a single-strip motion, usually starts
        // the next motion. Publish BEFORE it overwrites part of this picture.
        public bool StartsNextPass(int x, int y, int w, int h)
        {
            if (!drag || !Pending || first.IsEmpty) return false;
            return pattern != null ? pattern.Revisits(x,y,w,h) : DragPattern.SameRegion(first,x,y,w,h);
        }

        public void Add(long now, bool dragging, int x, int y, int w, int h, bool coversScreen,
            long headerAt = 0, int gestureId = 0)
        {
            if (count++ == 0)
            {
                if (pattern != null && (gesture != gestureId || now - lastPixel > Ms(160)))
                    pattern.Reset();
                gesture = gestureId;
                started = lastPixel = now;
                waited = 0;
                drag = dragging;
                first = Int32Rect.Empty;
            }
            complete = drag && coversScreen;
            if (!drag || complete) return;
            int span = Math.Max(w, h);
            if (span < 160) return; // Tiny damage alone does not warrant a wait.
            long quiet;
            bool leading = first.IsEmpty;
            if (leading)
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
            if (pattern == null)
            {
                WaitUntil = Math.Min(started + Ms(24), now + quiet);
            }
            else
            {
                // Spend the 24 ms budget only on gaps before the next header,
                // not on receiving/decoding the pixels of a continuing motion.
                long gap = Math.Max(0, headerAt - lastPixel);
                waited += Math.Min(gap, Math.Max(0, WaitUntil - lastPixel));
                if (!leading) quiet = Math.Min(Ms(16), Math.Max(Ms(12), gap + Ms(3)));
                bool likelyDone = pattern.Observe(new Int32Rect(x,y,w,h));
                long remaining = Math.Max(0, Ms(24) - waited);
                // Buffered continuations are still decoded before delivery.
                WaitUntil = likelyDone ? 0 : Math.Min(started + Ms(80), now + Math.Min(remaining, quiet));
            }
            lastPixel = now;
        }
    }

    // Keep at most two complete pictures using the existing snapshot buffer.
    // The decoder owns the latest pixels. If an older picture is skipped, all
    // of its dirty regions must still be applied to the next visible picture.
    internal sealed class FrameMailbox
    {
        readonly object gate = new object();
        Framebuffer ready, snapshot, previous;
        long readyAt, previousAt;
        bool overloaded;

        public bool Publish(Framebuffer source)
        {
            lock (gate)
            {
                bool schedule = ready == null;
                if (ready != null && ready != source && Matches(ready, source))
                {
                    previous = ready;
                    previousAt = readyAt;
                }
                else
                {
                    previous = null;
                    overloaded = false;
                }
                ready = source;
                readyAt = Stopwatch.GetTimestamp();
                return schedule;
            }
        }

        void MergePrevious()
        {
            if (previous == null) return;
            ready.Changes.Include(previous.Changes);
            previous = null;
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
                if (previous != null)
                {
                    overloaded = true;
                    MergePrevious();
                }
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

        public bool TryPresent(Func<Framebuffer, bool> present, int rate = 0)
        {
            if (!Monitor.TryEnter(gate)) return false;
            try
            {
                if (ready == null) return false;
                // Absorb a pair that arrived in a burst. Do not trail the
                // decoder after a long pause or more than two pending frames.
                if (previous != null && !overloaded && rate > 0 &&
                    Stopwatch.GetTimestamp() - previousAt <= Stopwatch.Frequency * 3 / (2 * rate))
                {
                    if (!present(previous)) return false;
                    previous = null;
                    return true;
                }
                MergePrevious();
                if (!present(ready)) return false;
                ready = null;
                overloaded = false;
                return true;
            }
            finally { Monitor.Exit(gate); }
        }
    }
}
