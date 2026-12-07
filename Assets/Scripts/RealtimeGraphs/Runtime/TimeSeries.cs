using System;
using System.Collections.Generic;

namespace RealtimeGraphs
{
    // One immutable measurement. Time is elapsed device time in seconds, not Unity packet-arrival time.
    public readonly struct GraphSample
    {
        public readonly double Time;
        public readonly float Value;
        public GraphSample(double time, float value)
        {
            Time = time;
            Value = value;
        }
    }
    // Plain C# storage. No Unity objects, rendering, or input dependencies.
    // Single writer/reader thread; marshal serial packets to the Unity thread later.
    public sealed class TimeSeries
    {
        // Raw samples are append-only. Allocate in chunks so growing a recording does not repeatedly
        // copy its history.
        const int BlockSize = 4096;
        readonly List<GraphSample[]> blocks = new List<GraphSample[]>();
        // Level k contains completed blocks of 16 * 2^k samples. Raw storage is separate.
        readonly List<List<Summary>> levels = new List<List<Summary>>();
        public string Id { get; }
        public string Name { get; }
        public string Unit { get; }
        public int Count { get; private set; }
        public double FirstTime => Count == 0 ? double.NaN : this[0].Time;
        public double LastTime => Count == 0 ? double.NaN : this[Count - 1].Time;

        // Translate a global sample index into its block number and offset. Count excludes unused slots
        // in the final block.
        public GraphSample this[int i] => i >= 0
            && i < Count ? blocks[i / BlockSize][i % BlockSize] : throw new ArgumentOutOfRangeException(nameof(i));

        // Extrema are sample indices rather than just values, preserving the timestamps and ordering of
        // peaks.
        public readonly struct Summary
        {
            public readonly int Min, Max;
            public Summary(int min, int max)
            {
                Min = min;
                Max = max;
            }
        }

        public TimeSeries(string id, string name, string unit)
        {
            Id = id ?? throw new ArgumentNullException(nameof(id));
            Name = name ?? id;
            Unit = unit ?? "";
        }

        // Append a single sample. Each channel accepts equal timestamps but rejects decreasing
        // timestamps and non-finite values.
        public void Append(double time, float value)
        {
            Validate(time, value, Count == 0 ? double.NegativeInfinity : LastTime);
            AppendUnchecked(new GraphSample(time, value));
        }
        // Atomic validation: a malformed packet never leaves a partially appended channel.
        public void AppendBatch(IReadOnlyList<GraphSample> samples)
        {
            if (samples == null)
                throw new ArgumentNullException(nameof(samples));
            double previous = Count == 0 ? double.NegativeInfinity : LastTime;
            for (int i = 0; i < samples.Count; i++)
            {
                Validate(samples[i].Time, samples[i].Value, previous);
                previous = samples[i].Time;
            }
            for (int i = 0; i < samples.Count; i++)
                AppendUnchecked(samples[i]);
        }

        // The same validation is used by individual samples and multi-channel packets.
        internal static void Validate(double t, float v, double previous)
        {
            if (double.IsNaN(t) || double.IsInfinity(t) || t < previous || float.IsNaN(v) || float.IsInfinity(v))
                throw new ArgumentException("Samples must be finite and timestamps nondecreasing within each series.");
        }

        // Only call after validation. Update raw storage, then update completed summary blocks
        // incrementally.
        internal void AppendUnchecked(GraphSample s)
        {
            if (Count % BlockSize == 0)
                blocks.Add(new GraphSample[BlockSize]);
            blocks[Count / BlockSize][Count % BlockSize] = s;
            Count++;
            // Start at 16 samples to keep cache memory low. Higher levels combine pairs.
            if ((Count & 15) != 0)
                return;
            Summary summary = new Summary(Count - 16, Count - 16);
            for (int i = Count - 15; i < Count; i++)
                summary = Merge(summary, new Summary(i, i));

            // n counts completed blocks at the current level. Every second block completes a parent
            // block, so merge the last pair and carry upward.
            int n = Count / 16, level = 0;
            while (true)
            {
                if (levels.Count == level)
                    levels.Add(new List<Summary>());
                var list = levels[level];
                list.Add(summary);
                if ((n & 1) != 0)
                    break;
                summary = Merge(list[list.Count - 2], list[list.Count - 1]);
                n >>= 1;
                level++;
            }
        }

        // Combine two summaries without rescanning the samples; ties choose the earlier argument.
        Summary Merge(Summary a, Summary b) => new Summary(this[a.Min].Value <= this[b.Min].Value ? a.Min : b.Min, this[a.Max].Value >= this[b.Max].Value ? a.Max : b.Max);

        // Binary search: first sample with Time >= t, or Count if none. Used to locate the left edge of
        // a time range.
        public int LowerBound(double t)
        {
            int lo = 0, hi = Count;
            while (lo < hi)
            {
                int m = lo + (hi - lo) / 2;
                if (this[m].Time < t)
                    lo = m + 1;
                else
                    hi = m;
            }
            return lo;
        }

        // Binary search: first sample with Time > t, or Count if none. Together with LowerBound this
        // includes duplicate timestamps.
        public int UpperBound(double t)
        {
            int lo = 0, hi = Count;
            while (lo < hi)
            {
                int m = lo + (hi - lo) / 2;
                if (this[m].Time <= t)
                    lo = m + 1;
                else
                    hi = m;
            }
            return lo;
        }

        // Return the closest actual sample for cursor measurements. If two are equally close, choose
        // the earlier candidate.
        public int Nearest(double t)
        {
            if (Count == 0)
                return -1;
            int i = LowerBound(t);
            if (i == 0)
                return 0;
            if (i == Count)
                return Count - 1;
            return t - this[i - 1].Time <= this[i].Time - t ? i - 1 : i;
        }
        // Exact extrema on [first,end), using aligned cached blocks plus raw edge samples.
        public Summary Range(int first, int end)
        {
            if (first < 0 || end > Count || first >= end)
                throw new ArgumentOutOfRangeException();
            Summary result = new Summary(first, first);
            int i = first;
            while (i < end)
            {
                // k = -1 means use an individual sample. Otherwise choose the largest aligned, fully
                // contained cached block.
                int k = -1;
                if ((i & 15) == 0 && end - i >= 16)
                {
                    k = 0;
                    while (k + 1 < levels.Count && k < 25)
                    {
                        // The bit mask checks alignment to a power-of-two block boundary. Never use a
                        // block that extends beyond end.
                        int size = 16 << (k + 1);
                        if ((i & (size - 1)) != 0 || size > end - i)
                            break;
                        k++;
                    }
                }
                if (k < 0)
                {
                    result = Merge(result, new Summary(i, i));
                    i++;
                }
                else
                {
                    int size = 16 << k;
                    result = Merge(result, levels[k][i / size]);
                    i += size;
                }
            }
            return result;
        }
    }

    // Acquisition-facing API. Owns channels but knows nothing about views, Unity, or whether
    // acquisition is running.
    public sealed class TimeSeriesStore
    {
        readonly Dictionary<string, TimeSeries> series = new Dictionary<string, TimeSeries>(StringComparer.Ordinal);
        public IEnumerable<TimeSeries> Series => series.Values;

        // Register channel metadata before appending. Re-registering an ID returns the existing series
        // without changing its metadata.
        public TimeSeries Register(string id, string name = null, string unit = "")
        {
            if (series.TryGetValue(id, out var existing))
                return existing;
            var s = new TimeSeries(id, name, unit);
            series.Add(id, s);
            return s;
        }

        public bool TryGet(string id, out TimeSeries value) => series.TryGetValue(id, out value);
        public void Append(string id, double time, float value) => series[id].Append(time, value);
        public void AppendBatch(string id, IReadOnlyList<GraphSample> batch) => series[id].AppendBatch(batch);
        // Validate every channel before committing any channel in a received packet.
        // Call on the owning thread; packet contents must not change during this call.
        public void AppendPacket(IReadOnlyDictionary<string, IReadOnlyList<GraphSample>> packet)
        {
            if (packet == null)
                throw new ArgumentNullException(nameof(packet));

            // First pass: validate all channels against the current store. No samples are committed
            // until the entire packet is valid.
            foreach (var entry in packet)
            {
                var s = series[entry.Key];
                var batch = entry.Value;
                if (batch == null)
                    throw new ArgumentNullException(nameof(packet));
                double previous = s.Count == 0 ? double.NegativeInfinity : s.LastTime;
                for (int i = 0; i < batch.Count; i++)
                {
                    TimeSeries.Validate(batch[i].Time, batch[i].Value, previous);
                    previous = batch[i].Time;
                }
            }

            // Second pass: append the validated samples. The caller can reuse the packet arrays after
            // this synchronous call returns.
            foreach (var entry in packet)
            {
                var s = series[entry.Key];
                var batch = entry.Value;
                for (int i = 0; i < batch.Count; i++)
                    s.AppendUnchecked(batch[i]);
            }
        }
    }
}
