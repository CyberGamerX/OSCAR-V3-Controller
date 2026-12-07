using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace RealtimeGraphs.Editor
{
    // Editor-only checks for storage and viewport math. These do not validate shader output or GPU
    // rendering.
    public static class GraphDataChecks
    {
        [MenuItem("Tools/Realtime Graphs/Run Data Store Checks")]
        public static void Run()
        {
            var store = new TimeSeriesStore();
            var s = store.Register("s", "Sensor, one", "mm");
            var rng = new System.Random(42);
            var packet = new GraphSample[5];
            for (int i = 0; i < 10000; i += 5)
            {
                for (int j = 0; j < 5; j++)
                    packet[j] = new GraphSample((i + j) * .01, (float)(rng.NextDouble() * 100));
                s.AppendBatch(packet);
            }
            Check(s.Count == 10000, "count");
            Check(s.LowerBound(s[500].Time) == 500, "lower bound");
            Check(s.UpperBound(s[500].Time) == 501, "upper bound");
            Check(s.Nearest(s[500].Time) == 500, "nearest");

            // Compare cached min/max results against a direct scan over randomly chosen ranges.
            for (int test = 0; test < 1000; test++)
            {
                int a = rng.Next(s.Count), b = rng.Next(a + 1, s.Count + 1);
                var r = s.Range(a, b);
                float lo = s[a].Value, hi = lo;
                for (int i = a + 1; i < b; i++)
                {
                    lo = Math.Min(lo, s[i].Value);
                    hi = Math.Max(hi, s[i].Value);
                }
                Check(s[r.Min].Value == lo && s[r.Max].Value == hi, "cached range");
            }

            // Confirm that a batch with decreasing timestamps is rejected without partially changing
            // the store.
            bool rejected = false;
            try
            {
                s.AppendBatch(new[] { new GraphSample(101, 1), new GraphSample(100, 2) });
            }
            catch (ArgumentException)
            {
                rejected = true;
            }
            Check(rejected && s.Count == 10000, "atomic packet rejection");
            using (var writer = new StringWriter())
            {
                RecordingCsv.Export(store, writer);
                var imported = RecordingCsv.Import(new StringReader(writer.ToString()));
                Check(imported.TryGet("s", out var copy)
                    && copy.Name == s.Name
                    && copy.Count == s.Count
                    && copy[9999].Time == s[9999].Time
                    && copy[9999].Value == s[9999].Value, "CSV roundtrip");
            }
            var v = new GraphViewport(0, 10, 0, 100);
            v.Zoom(.5, new Vector2(.2f, .75f), true, true);
            Check(Math.Abs(v.TimeMin + v.Duration * .2 - 2) < 1e-6 && Math.Abs(v.ValueMin + v.ValueSpan * .75 - 75) < 1e-6, "zoom anchor");
            Debug.Log("Realtime Graphs: all data store checks passed (1000 random range checks, batch validation, CSV, viewport).");
        }

        static void Check(bool condition, string description)
        {
            if (!condition)
                throw new Exception("Realtime Graphs check failed: " + description);
        }
    }
}
