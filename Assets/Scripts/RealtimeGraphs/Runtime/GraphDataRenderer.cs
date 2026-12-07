using System;
using System.Collections.Generic;
using UnityEngine;

namespace RealtimeGraphs
{
    // Owns the plot-only render texture. The authoritative samples remain in TimeSeriesStore; this
    // texture is a disposable cache.
    internal sealed class GraphDataRenderer : IDisposable
    {
        readonly GraphRaster raster = new GraphRaster();

        // Track the sample count at the last render for every visible channel so appended packets can
        // invalidate only affected columns.
        readonly Dictionary<TimeSeries, int> counts = new Dictionary<TimeSeries, int>();
        GraphViewport cached;
        TimeSeriesStore cachedStore;

        // Physical texture column corresponding to logical column zero (the left edge of the visible
        // graph).
        int head;
        bool valid;
        public RenderTexture Texture { get; private set; }

        // RawImage uses this horizontal UV offset and repeat wrapping to display the circular texture
        // in chronological order.
        public float UOffset => Texture ? (float)head / Texture.width : 0;

        // Force a complete redraw after a style change, store replacement or layout change.
        public void Invalidate()
        {
            valid = false;
        }

        public void Resize(int w, int h)
        {
            if (Texture && Texture.width == w && Texture.height == h && Texture.IsCreated())
                return;
            GraphRaster.Release(Texture);
            Texture = GraphRaster.CreateTexture(w, h, "Graph data", true);
            valid = false;
        }

        // C# remainder can be negative. Normalize to [0, b) so backwards pans wrap correctly.
        static int Mod(int a, int b) => (a % b + b) % b;
        public void Render(TimeSeriesStore store, IReadOnlyList<GraphSeriesStyle> styles, GraphViewport view, Color background)
        {
            if (!Texture || !view.IsValid)
                return;
            int w = Texture.width;

            // One texture column represents step seconds. A time shift is reusable only if it aligns
            // with whole columns.
            double step = view.Duration / w;
            double rawShift = (view.TimeMin - cached.TimeMin) / step;

            // A changed scale, Y range, store or fractional/oversized shift invalidates the existing
            // pixels. Otherwise the head can move without copying the texture.
            bool full = !valid
                || cachedStore != store
                || Math.Abs(view.Duration - cached.Duration) > step * 1e-5
                || view.ValueMin != cached.ValueMin
                || view.ValueMax != cached.ValueMax
                || Math.Abs(rawShift) >= w
                || Math.Abs(rawShift - Math.Round(rawShift)) > 1e-5;
            int shift = full ? 0 : (int)Math.Round(rawShift);
            if (full)
            {
                head = 0;
                counts.Clear();
            }
            else
                head = Mod(head + shift, w);
            // Dirty range in logical (visible) columns. Union of exposed strip and appended data.
            int first = w, end = 0;
            if (full)
            {
                first = 0;
                end = w;
            }

            // Moving forward exposes columns on the right; moving backwards exposes columns on the
            // left.
            else if (shift > 0)
            {
                first = w - shift;
                end = w;
            }
            else if (shift < 0)
            {
                first = 0;
                end = -shift;
            }
            if (store != null)
                foreach (var style in styles)
                {
                    if (style == null || !style.visible || string.IsNullOrEmpty(style.id) || !store.TryGet(style.id, out var s))
                        continue;

                    // Look at the previous endpoint as well as new samples: the connecting segment can
                    // extend into older columns.
                    counts.TryGetValue(s, out int old);
                    if (s.Count < old)
                    {
                        full = true;
                        first = 0;
                        end = w;
                        head = 0;
                    }
                    else if (s.Count > old)
                    {
                        double t0 = s[Math.Max(0, old - 1)].Time, t1 = s.LastTime;
                        // A newly appended segment can fill an earlier gap, including on a paused viewport.
                        if (t1 >= view.TimeMin && t0 <= view.TimeMax)
                        {
                            int a = (int)Math.Floor(Math.Max(0, Math.Min(w, (t0 - view.TimeMin) / step)));
                            int b = (int)Math.Ceiling(Math.Max(0, Math.Min(w, (t1 - view.TimeMin) / step)));

                            // Include extra columns for the stroke width and rounding, then merge the
                            // affected range with any newly exposed columns.
                            int pad = Mathf.CeilToInt(style.width) + 2;
                            first = Math.Min(first, Math.Max(0, a - pad));
                            end = Math.Max(end, Math.Min(w, b + pad));
                        }
                    }
                    counts[s] = s.Count;
                }
            if (first < end)
            {
                raster.Begin();

                // Convert the logical dirty interval to a physical texture position. Split it at the
                // wrap seam into at most two draw calls to DrawStrip (one GPU submission).
                int physical = Mod(head + first, w), length = end - first, run = Math.Min(length, w - physical);
                DrawStrip(store, styles, view, background, first, physical, run);
                if (run < length)
                    DrawStrip(store, styles, view, background, first + run, 0, length - run);

                // A full redraw clears the render target. A partial redraw loads the prior pixels and
                // replaces only the dirty strips.
                raster.Submit(Texture, full, background);
            }
            cached = view;
            cachedStore = store;
            valid = true;
        }

        // Reconstruct one contiguous physical strip from raw measurements. logical is its screen
        // column; physical is its wrapped texture column; length is its width in columns.
        void DrawStrip(TimeSeriesStore store, IReadOnlyList<GraphSeriesStyle> styles, GraphViewport view, Color background, int logical, int physical, int length)
        {
            int w = Texture.width, h = Texture.height;

            // Erase stale pixels first with the background color. Every visible series must then be
            // redrawn in this strip, including series with no new samples.
            raster.Rect(physical, 0, length, h, background);
            if (store == null)
                return;
            double step = view.Duration / w;
            double t0 = view.TimeMin + logical * step, t1 = t0 + length * step;
            Rect clip = new Rect(physical, 0, length, h);
            foreach (var style in styles)
            {
                if (style == null || !style.visible || string.IsNullOrEmpty(style.id) || !store.TryGet(style.id, out var s) || s.Count == 0)
                    continue;
                // Include neighbours so sparse segments cross strip boundaries continuously.
                int first = Math.Max(0, s.LowerBound(t0) - 1), end = Math.Min(s.Count, s.UpperBound(t1) + 1);
                if (first >= end)
                    continue;
                int previous = -1;

                // Local helper to emit a sample in chronological order, skip repeated indices and
                // connect to the previously emitted sample.
                void Point(int index)
                {
                    if (index < first || index >= end || index == previous)
                        return;
                    if (previous >= 0)
                        DrawSegment(s[previous], s[index], view, t0, step, physical, h, style, clip);
                    else if (end - first == 1)
                    {
                        var sample = s[index];
                        double x = physical + (sample.Time - t0) / step, y = (sample.Value - view.ValueMin) / view.ValueSpan * h;
                        if (x >= clip.xMin && x <= clip.xMax && y >= 0 && y <= h)
                            raster.Line(new Vector2((float)x, (float)y), new Vector2((float)x, (float)y), style.width, style.color, clip);
                    }
                    previous = index;
                }

                // For sparse data, preserve every sample. For dense data, reduce work to at most four
                // points per time bucket plus boundary neighbors.
                if (end - first <= 4 * length + 4)
                {
                    for (int i = first; i < end; i++)
                        Point(i);
                }
                else
                {
                    Point(first);
                    // Exact min/max for each time bucket, emitted in chronological order.
                    int a = s.LowerBound(t0);
                    for (int col = 0; col < length; col++)
                    {
                        int b = col == length - 1 ? s.UpperBound(t1) : s.LowerBound(t0 + (col + 1) * step);
                        if (b > a)
                        {
                            // Preserve first, min, max and last samples. Sort the extrema by index
                            // rather than magnitude so the line does not reverse time.
                            var range = s.Range(a, b);
                            Point(a);
                            Point(Math.Min(range.Min, range.Max));
                            Point(Math.Max(range.Min, range.Max));
                            Point(b - 1);
                        }
                        a = b;
                    }
                    Point(end - 1);
                }
            }
        }

        // Map timestamp/value to physical pixel coordinates; clip the line before generating the stroke
        // geometry.
        void DrawSegment(GraphSample a, GraphSample b, GraphViewport view, double t0, double step, int physical, int h, GraphSeriesStyle style, Rect clip)
        {
            // Clip in original data coordinates before casting to float.
            double x0 = (a.Time - t0) / step + physical, x1 = (b.Time - t0) / step + physical;
            double y0 = (a.Value - view.ValueMin) / view.ValueSpan * h, y1 = (b.Value - view.ValueMin) / view.ValueSpan * h;
            double dx = x1 - x0, dy = y1 - y0, lo = 0, hi = 1;
            if (!Bound(-dx, x0 - clip.xMin, ref lo, ref hi)
                || !Bound(dx, clip.xMax - x0, ref lo, ref hi)
                || !Bound(-dy, y0, ref lo, ref hi)
                || !Bound(dy, h - y0, ref lo, ref hi))
                return;
            raster.Line(new Vector2((float)(x0 + lo * dx), (float)(y0 + lo * dy)), new Vector2((float)(x0 + hi * dx), (float)(y0 + hi * dy)), style.width, style.color, clip);
        }

        // Liang-Barsky clipping: update the entering/leaving parameters of a line segment for one
        // rectangle edge. A false result means it never intersects the clip region.
        static bool Bound(double p, double q, ref double lo, ref double hi)
        {
            if (p == 0)
                return q >= 0;
            double t = q / p;
            if (p < 0)
            {
                if (t > hi)
                    return false;
                lo = Math.Max(lo, t);
            }
            else
            {
                if (t < lo)
                    return false;
                hi = Math.Min(hi, t);
            }
            return true;
        }

        // Release GPU resources; the original samples remain owned by the store.
        public void Dispose()
        {
            GraphRaster.Release(Texture);
            Texture = null;
            raster.Dispose();
        }
    }
}
