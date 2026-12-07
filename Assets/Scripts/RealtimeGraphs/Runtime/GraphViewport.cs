using System;
using UnityEngine;

namespace RealtimeGraphs
{
    // Pure viewport math: four data-space bounds, independent of UI or render texture size.
    [Serializable]
    public struct GraphViewport
    {
        // Time is measured in seconds; values use the channel's measurement units.
        public double TimeMin, TimeMax, ValueMin, ValueMax;
        public double Duration => TimeMax - TimeMin;
        public double ValueSpan => ValueMax - ValueMin;
        public GraphViewport(double t0, double t1, double y0, double y1)
        {
            TimeMin = t0;
            TimeMax = t1;
            ValueMin = y0;
            ValueMax = y1;
        }

        // Reject non-finite bounds and spans that are zero, negative or overflowed.
        public bool IsValid => Finite(TimeMin)
            && Finite(TimeMax)
            && Finite(ValueMin)
            && Finite(ValueMax)
            && Finite(Duration)
            && Finite(ValueSpan)
            && Duration > 0
            && ValueSpan > 0;
        static bool Finite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);

        // Translate by a fraction of the visible span, preserving the span on each axis.
        public void Pan(double xFraction, double yFraction)
        {
            double dx = xFraction * Duration, dy = yFraction * ValueSpan;
            TimeMin += dx;
            TimeMax += dx;
            ValueMin += dy;
            ValueMax += dy;
        }

        // factor < 1 zooms in; factor > 1 zooms out. Anchor coordinates are normalized to the plot
        // (0..1). Axis flags allow independent time/value zoom.
        public void Zoom(double factor, Vector2 anchor, bool x, bool y)
        {
            if (x)
                ZoomAxis(ref TimeMin, ref TimeMax, factor, anchor.x, 0.00001, 1e9);
            if (y)
                ZoomAxis(ref ValueMin, ref ValueMax, factor, anchor.y, 0.000001, 1e15);
        }

        // Keep the original data coordinate under the cursor fixed while clamping the new span to the
        // supported range.
        static void ZoomAxis(ref double min, ref double max, double factor, double anchor, double low, double high)
        {
            double old = max - min, span = Math.Max(low, Math.Min(high, old * factor)), pivot = min + old * anchor;
            double a = pivot - span * anchor, b = a + span;
            if (b > a)
            {
                min = a;
                max = b;
            }
        }
    }
}
