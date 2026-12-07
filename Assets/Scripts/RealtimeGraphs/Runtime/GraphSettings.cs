using System;
using UnityEngine;

namespace RealtimeGraphs
{
    // Per-view channel presentation. Several graphs may display the same channel using different
    // styles.
    [Serializable]
    public sealed class GraphSeriesStyle
    {
        // Must match the ID used when registering the channel in TimeSeriesStore.
        public string id = "sensor1";
        public Color color = new Color(.25f, .65f, 1f);

        // Stroke width in render texture pixels, not necessarily screen pixels.
        [Range(1, 6)]
        public float width = 1.5f;
        public bool visible = true;
    }

    // Serialized configuration for GraphView. Initial bounds are read on enable; use SetViewport to
    // change a running viewport.
    [Serializable]
    public sealed class GraphSettings
    {
        [Min(0.01f)]
        public float timeWindow = 10;
        public float valueMin = 0, valueMax = 100;

        // Maximum normal render refresh rate, not sampling frequency. Input invalidations may render
        // sooner.
        [Range(5, 120)]
        public int refreshHz = 60;

        // Cap the longest render texture dimension to reduce GPU cost while keeping the UI layout
        // independent.
        [Range(128, 4096)]
        public int maxTextureDimension = 1024;
        public Color background = new Color(.075f, .09f, .12f, 1),
            grid = new Color(.38f, .43f, .5f, .36f),
            axis = new Color(.62f, .68f, .75f, 1),
            text = new Color(.85f, .89f, .94f, 1);

        // Approximate desired separation of major ticks, measured in render texture pixels.
        [Min(40)]
        public int majorTickPixels = 95;
        [Range(10, 32)]
        public int fontPixels = 15;
        public string valueUnit = "mm";
        public bool followLive = true;
    }
}
