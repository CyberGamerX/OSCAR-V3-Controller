using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace RealtimeGraphs
{
    // UGUI presentation controller. Owns view state and render resources, but never starts, stops or
    // stores acquisition samples.
    [DisallowMultipleComponent, RequireComponent(typeof(RectTransform))]
    public sealed class GraphView : MonoBehaviour
    {
        [SerializeField]
        TimeSeriesManager source;
        [SerializeField]
        GraphSettings settings = new GraphSettings();
        [SerializeField]
        List<GraphSeriesStyle> series = new List<GraphSeriesStyle> { new GraphSeriesStyle() };
        [SerializeField]
        GraphLinkGroup linkGroup;
        public GraphSettings Settings => settings;
        internal GraphLinkGroup Group => linkGroup;
        public List<GraphSeriesStyle> Series => series;
        public GraphViewport Viewport => view;
        public bool FollowingLive { get; private set; }

        // Explicit Bind(store) takes priority; otherwise read the current manager.Store each time. A
        // manager can replace its store between recordings.
        public TimeSeriesStore Store => boundStore ?? (source ? source.Store : null);
        public RectTransform PlotRect => dataImage ? dataImage.rectTransform : null;
        public RectTransform Root => (RectTransform)transform;

        // Registry for the shared input manager and link groups. Only enabled views are registered.
        internal static readonly List<GraphView> Active = new List<GraphView>();

        // boundStore is an explicit binding; lastStore tracks which store was rendered most recently.
        TimeSeriesStore boundStore, lastStore;

        // Current viewport and the bounds used for the last axis overlay draw.
        GraphViewport view, lastAxis;
        GraphDataRenderer dataRenderer;
        GraphAxisRenderer axisRenderer;
        RawImage dataImage, axisImage;
        RectTransform cursorRoot, verticalCursor, horizontalCursor;
        Text tooltip;
        Rect axisPlot;
        Vector2 previousSize;
        int previousHash;

        // axisDirty forces overlay redraw; force bypasses refresh throttling. Other flags track cursor
        // and interval-selection states.
        bool axisDirty = true, force = true, pinned, selecting, linkedCursor;
        double pinnedTime, pinnedValue, selectionStart, linkedTime;
        RectTransform selectionRect;
        double nextRender;
        readonly System.Text.StringBuilder cursorText = new System.Text.StringBuilder(256);

        // Application extension point: emitted on a completed interval drag; arguments are ordered
        // start/end timestamps in seconds.
        public event Action<double, double> IntervalSelected;

        private TimeSeriesStore selectionStore;
        private double selectedTimeMin;
        private double selectedTimeMax;

        // Use the scene manager as the data source and clear any explicit binding. This is convenient
        // when the manager creates new recordings.
        public void SetSource(TimeSeriesManager manager)
        {
            source = manager;
            boundStore = null;
            Invalidate();
        }

        // Use an independently owned recording. If that owner replaces the store object, it must bind
        // the new object explicitly.
        public void Bind(TimeSeriesStore store)
        {
            boundStore = store;
            Invalidate();
        }

        public void SetLinkGroup(GraphLinkGroup group)
        {
            linkGroup = group;
        }

        // Invalidate rendering caches, not recorded measurements. Use after changes that need a full
        // repaint.
        public void Invalidate()
        {
            force = true;
            axisDirty = true;
            dataRenderer?.Invalidate();
        }

        // Initialize viewport and rendering resources. Re-enabling resets the viewport to initial
        // settings; it does not clear the store.
        void OnEnable()
        {
            if (!Active.Contains(this))
                Active.Add(this);
            view = new GraphViewport(-Math.Max(.01, settings.timeWindow), 0, settings.valueMin, Math.Max(settings.valueMin + .001, settings.valueMax));
            FollowingLive = settings.followLive;
            dataRenderer = new GraphDataRenderer();
            axisRenderer = new GraphAxisRenderer();
            CreateUI();
            Invalidate();
        }

        // Unregister and release textures/meshes/materials. Retain generated UI objects for re-enable
        // and leave acquisition data untouched.
        void OnDisable()
        {
            Active.Remove(this);
            dataRenderer?.Dispose();
            axisRenderer?.Dispose();
            dataRenderer = null;
            axisRenderer = null;
            if (dataImage)
                dataImage.texture = null;
            if (axisImage)
                axisImage.texture = null;
            ClearSelection();
        }

        void OnDestroy()
        {
            if (dataImage)
                Destroy(dataImage.gameObject);
            if (axisImage)
                Destroy(axisImage.gameObject);
            if (cursorRoot)
                Destroy(cursorRoot.gameObject);
        }

        // Build three UGUI layers: plot RawImage, transparent axis RawImage, then ordinary
        // cursor/selection/tooltip objects. No UI Toolkit.
        void CreateUI()
        {
            if (dataImage)
                return;
            dataImage = MakeRaw("Plot texture", Root);
            axisImage = MakeRaw("Axis texture", Root);
            Stretch(axisImage.rectTransform);
            axisImage.rectTransform.SetAsLastSibling();
            cursorRoot = MakeRect("Graph interaction overlay", Root);
            Stretch(cursorRoot);
            selectionRect = MakeImage("Selection", cursorRoot, new Color(.3f, .65f, 1, .18f));
            verticalCursor = MakeImage("Time cursor", cursorRoot, new Color(.8f, .85f, .9f, .8f));
            horizontalCursor = MakeImage("Value cursor", cursorRoot, new Color(.8f, .85f, .9f, .8f));
            var t = new GameObject("Measurement tooltip", typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
            t.transform.SetParent(cursorRoot, false);
            tooltip = t.GetComponent<Text>();
            tooltip.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            tooltip.fontSize = 14;
            tooltip.color = Color.white;
            tooltip.raycastTarget = false;
            tooltip.alignment = TextAnchor.UpperLeft;
            tooltip.horizontalOverflow = HorizontalWrapMode.Overflow;
            tooltip.verticalOverflow = VerticalWrapMode.Overflow;
            var outline = t.AddComponent<Outline>();
            outline.effectColor = Color.black;
            outline.effectDistance = new Vector2(1, -1);
            HideCursor();
            selectionRect.gameObject.SetActive(false);
        }

        static RectTransform MakeRect(string name, Transform parent)
        {
            var g = new GameObject(name, typeof(RectTransform));
            g.transform.SetParent(parent, false);
            return (RectTransform)g.transform;
        }

        static RawImage MakeRaw(string name, Transform parent)
        {
            var g = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(RawImage));
            g.transform.SetParent(parent, false);
            var r = g.GetComponent<RawImage>();
            r.raycastTarget = false;
            return r;
        }

        static RectTransform MakeImage(string name, Transform parent, Color color)
        {
            var g = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            g.transform.SetParent(parent, false);
            var i = g.GetComponent<Image>();
            i.color = color;
            i.raycastTarget = false;
            return i.rectTransform;
        }

        static void Stretch(RectTransform t)
        {
            t.anchorMin = Vector2.zero;
            t.anchorMax = Vector2.one;
            t.offsetMin = Vector2.zero;
            t.offsetMax = Vector2.zero;
        }

        // Position a child using bottom-left anchors and pivot; x/y are local UGUI units, not texture
        // pixels.
        static void Place(RectTransform t, float x, float y, float w, float h)
        {
            t.anchorMin = t.anchorMax = Vector2.zero;
            t.pivot = Vector2.zero;
            t.anchoredPosition = new Vector2(x, y);
            t.sizeDelta = new Vector2(w, h);
        }

        // Choose render target resolution from the Canvas scale and configured maximum, then reserve
        // margins for axis labels.
        bool Layout()
        {
            var size = Root.rect.size;
            if (size.x < 100 || size.y < 75)
                return false;
            var canvas = GetComponentInParent<Canvas>();
            float sf = canvas ? canvas.scaleFactor : 1;
            float scale = Mathf.Min(Mathf.Max(.1f, sf), Mathf.Max(128, settings.maxTextureDimension) / Mathf.Max(size.x, size.y));
            int w = Mathf.Max(32, Mathf.RoundToInt(size.x * scale)), h = Mathf.Max(32, Mathf.RoundToInt(size.y * scale));

            // Axis margins in local UI units. Convert them to texture pixels below and clamp so at
            // least two plot columns/rows remain.
            float left = Mathf.Min(92, size.x * .30f),
                right = Mathf.Min(12, size.x * .06f),
                bottom = Mathf.Min(48, size.y * .35f),
                top = Mathf.Min(24, size.y * .20f);
            int l = Mathf.Clamp(Mathf.RoundToInt(left * w / size.x), 1, w - 3), r = Mathf.Clamp(Mathf.RoundToInt(right * w / size.x), 1, w - l - 2);
            int b = Mathf.Clamp(Mathf.RoundToInt(bottom * h / size.y), 1, h - 3), t = Mathf.Clamp(Mathf.RoundToInt(top * h / size.y), 1, h - b - 2);
            Rect p = new Rect(l, b, w - l - r, h - b - t);

            // Recreate targets only when layout or native texture validity changes; place the plot
            // RawImage inside the full overlay.
            if (previousSize != size
                || axisPlot != p
                || !axisRenderer.Texture
                || !axisRenderer.Texture.IsCreated()
                || axisRenderer.Texture.width != w
                || axisRenderer.Texture.height != h
                || !dataRenderer.Texture
                || !dataRenderer.Texture.IsCreated())
            {
                previousSize = size;
                axisPlot = p;
                dataRenderer.Resize((int)p.width, (int)p.height);
                axisRenderer.Resize(w, h);
                dataImage.texture = dataRenderer.Texture;
                axisImage.texture = axisRenderer.Texture;
                Place(dataImage.rectTransform, l * size.x / w, b * size.y / h, p.width * size.x / w, p.height * size.y / h);
                Invalidate();
            }
            return true;
        }

        // Detect Inspector/API appearance changes without requiring each caller to manually invalidate.
        // Hashes are cache keys, not persistent IDs.
        int StyleHash()
        {
            unchecked
            {
                int hash = 17;
                foreach (var s in series)
                {
                    if (s == null)
                        continue;
                    hash = hash * 31 + (s.id?.GetHashCode() ?? 0);
                    hash = hash * 31 + s.color.GetHashCode();
                    hash = hash * 31 + s.width.GetHashCode();
                    hash = hash * 31 + s.visible.GetHashCode();
                }
                hash = hash * 31 + settings.background.GetHashCode();
                hash = hash * 31 + settings.grid.GetHashCode();
                hash = hash * 31 + settings.axis.GetHashCode();
                hash = hash * 31 + settings.text.GetHashCode();
                hash = hash * 31 + settings.fontPixels;
                hash = hash * 31 + settings.majorTickPixels;
                hash = hash * 31 + (settings.valueUnit?.GetHashCode() ?? 0);
                return hash;
            }
        }

        // Rendering coordinator: layout, change detection, throttle, live time update, data texture,
        // axis texture and cursor placement. Runs after normal Update ingestion.
        void LateUpdate()
        {
            if (!Layout())
                return;
            int hash = StyleHash();
            if (hash != previousHash || lastStore != Store)
            {
                previousHash = hash;
                lastStore = Store;
                Invalidate();
            }
            double now = Time.unscaledTimeAsDouble;
            if (!force && now < nextRender)
                return;
            nextRender = now + 1.0 / Math.Max(5, settings.refreshHz);

            // Only a live view or its group leader advances the window. Historical views retain their
            // time bounds while ingestion continues.
            if (FollowingLive && (!linkGroup || linkGroup.IsLeader(this)))
            {
                double last;
                if (linkGroup ? linkGroup.Latest(out last) : Bounds(out _, out last))
                {
                    // Snap the right edge to a whole texture column. This enables integer-pixel rolling
                    // updates rather than full redraws.
                    double step = view.Duration / dataRenderer.Texture.width;
                    double end = (Math.Floor(last / step) + 1) * step;
                    if (end != view.TimeMax)
                    {
                        double duration = view.Duration;
                        view.TimeMax = end;
                        view.TimeMin = end - duration;
                    }
                }
                PublishTime();
            }

            // Update the plot cache and shift only its UVs; the fixed axis overlay is redrawn when the
            // displayed bounds change.
            dataRenderer.Render(Store, series, view, settings.background);
            dataImage.uvRect = new Rect(dataRenderer.UOffset, 0, 1, 1);
            if (axisDirty || !Same(view, lastAxis))
            {
                axisRenderer.Render(view, axisPlot, settings);
                lastAxis = view;
                axisDirty = false;
            }
            force = false;
            if (pinned)
                DrawCursor(pinnedTime, pinnedValue);
            else if (linkedCursor)
                DrawLinkedCursor(linkedTime);
            if (selecting)
            {
                DrawSelection(selectionStart, pinnedTime);
            }
            else if (selectionStore != null && selectionStore == Store)
            {
                DrawSelection(selectedTimeMin, selectedTimeMax);
            }
            else
            {
                selectionRect.gameObject.SetActive(false);
            }
        }

        static bool Same(GraphViewport a, GraphViewport b) => a.TimeMin == b.TimeMin
            && a.TimeMax == b.TimeMax
            && a.ValueMin == b.ValueMin
            && a.ValueMax == b.ValueMax;

        // Find the time extent across visible channels only. Empty or hidden series do not contribute.
        internal bool Bounds(out double first, out double last)
        {
            first = double.PositiveInfinity;
            last = double.NegativeInfinity;
            var store = Store;
            if (store == null)
                return false;
            foreach (var style in series)
                if (style != null && style.visible && !string.IsNullOrEmpty(style.id) && store.TryGet(style.id, out var s) && s.Count > 0)
                {
                    first = Math.Min(first, s.FirstTime);
                    last = Math.Max(last, s.LastTime);
                }
            return first <= last;
        }

        void PublishTime()
        {
            if (linkGroup)
                linkGroup.Publish(this);
        }

        // Apply another group member's time bounds and live flag without copying Y bounds or
        // rebroadcasting.
        internal void ReceiveTime(GraphViewport other, bool following)
        {
            if (view.TimeMin == other.TimeMin && view.TimeMax == other.TimeMax && FollowingLive == following)
                return;
            view.TimeMin = other.TimeMin;
            view.TimeMax = other.TimeMax;
            FollowingLive = following;
            force = true;
        }

        // Public API for application-defined zoom/pan/reset. Invalid bounds are ignored.
        public void SetViewport(GraphViewport newView, bool follow = false)
        {
            if (!newView.IsValid)
                return;
            view = newView;
            FollowingLive = follow;
            force = true;
            PublishTime();
        }

        // Presentation setting only: does not start/stop external acquisition or create/clear
        // recordings.
        public void SetFollowLive(bool value)
        {
            FollowingLive = value;
            force = true;
            PublishTime();
        }

        // Drag fractions describe pointer motion, so the data viewport moves in the opposite direction.
        // Horizontal navigation leaves live mode.
        public void Pan(Vector2 fraction, bool x = true, bool y = true)
        {
            if (x)
                FollowingLive = false;
            view.Pan(x ? -fraction.x : 0, y ? -fraction.y : 0);
            force = true;
            if (x)
                PublishTime();
        }

        // Cursor-anchored scale change. X zoom leaves live mode; Y-only zoom does not.
        public void Zoom(double factor, Vector2 anchor, bool x, bool y)
        {
            if (factor <= 0 || double.IsNaN(factor) || double.IsInfinity(factor))
                return;
            if (x)
                FollowingLive = false;
            view.Zoom(factor, anchor, x, y);
            force = true;
            if (x)
                PublishTime();
        }

        // Fit this graph's visible channels in time, then fit values. Publishes the fitted time range
        // to linked graphs.
        public void FitAll()
        {
            if (Bounds(out double a, out double b))
            {
                double pad = Math.Max(.001, (b - a) * .02);
                view.TimeMin = a - pad;
                view.TimeMax = b + pad;
                FollowingLive = false;
                AutoScale();
                force = true;
                PublishTime();
            }
        }

        // Fit Y bounds to raw extrema within the current visible time interval; add padding for
        // readability and nonzero range.
        public void AutoScale()
        {
            double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
            var store = Store;
            if (store == null)
                return;
            foreach (var style in series)
                if (style != null && style.visible && !string.IsNullOrEmpty(style.id) && store.TryGet(style.id, out var s))
                {
                    int a = s.LowerBound(view.TimeMin), b = s.UpperBound(view.TimeMax);
                    if (a >= b)
                        continue;
                    var r = s.Range(a, b);
                    lo = Math.Min(lo, s[r.Min].Value);
                    hi = Math.Max(hi, s[r.Max].Value);
                }
            if (lo <= hi)
            {
                double pad = Math.Max((hi - lo) * .08, Math.Max(.001, Math.Abs(lo) * .01));
                view.ValueMin = lo - pad;
                view.ValueMax = hi + pad;
                force = true;
            }
        }

        public Camera EventCamera
        {
            get
            {
                var c = GetComponentInParent<Canvas>();
                return c && c.renderMode != RenderMode.ScreenSpaceOverlay ? (c.worldCamera ? c.worldCamera : Camera.main) : null;
            }
        }

        public bool Contains(Vector2 screen) => isActiveAndEnabled
            && RectTransformUtility.RectangleContainsScreenPoint(Root, screen, EventCamera);

        // Map a screen point into normalized plot coordinates. Values outside 0..1 are useful for axis
        // hit tests and drag capture.
        public Vector2 Normalized(Vector2 screen)
        {
            if (!PlotRect || !RectTransformUtility.ScreenPointToLocalPointInRectangle(PlotRect, screen, EventCamera, out var p))
                return Vector2.zero;
            Rect r = PlotRect.rect;
            return new Vector2((p.x - r.xMin) / r.width, (p.y - r.yMin) / r.height);
        }

        // Convert pointer position to a data-space cursor. A pinned cursor or active selection is not
        // replaced by hovering.
        public void Hover(Vector2 normalized)
        {
            if (pinned || selecting)
                return;
            if (normalized.x < 0 || normalized.x > 1 || normalized.y < 0 || normalized.y > 1)
            {
                ClearHover();
                return;
            }
            linkedCursor = false;
            double time = view.TimeMin + normalized.x * view.Duration;
            DrawCursor(time, view.ValueMin + normalized.y * view.ValueSpan);
            if (linkGroup)
                linkGroup.PublishCursor(this, time);
        }

        public void ClearHover()
        {
            if (!pinned && !selecting)
            {
                linkedCursor = false;
                HideCursor();
                if (linkGroup)
                    linkGroup.PublishCursor(this, null);
            }
        }

        // A linked cursor shares only a timestamp and is ignored while this graph has a pinned cursor
        // or selection.
        internal void ReceiveCursor(double? time)
        {
            if (pinned || selecting)
                return;
            linkedCursor = time.HasValue;
            if (linkedCursor)
            {
                linkedTime = time.Value;
                DrawLinkedCursor(linkedTime);
            }
            else
                HideCursor();
        }

        void DrawLinkedCursor(double time)
        {
            if (!PlotRect)
                return;
            double n = (time - view.TimeMin) / view.Duration;
            if (n < 0 || n > 1)
            {
                HideCursor();
                return;
            }
            var p = PlotRect;
            Place(verticalCursor, p.anchoredPosition.x + (float)n * p.rect.width, p.anchoredPosition.y, 1, p.rect.height);
            verticalCursor.gameObject.SetActive(true);
            horizontalCursor.gameObject.SetActive(false);
            tooltip.gameObject.SetActive(false);
        }

        // Store the actual time/value coordinates, not screen positions, so the cursor follows later
        // viewport changes.
        public void Pin(Vector2 n)
        {
            pinned = true;
            pinnedTime = view.TimeMin + Mathf.Clamp01(n.x) * view.Duration;
            pinnedValue = view.ValueMin + Mathf.Clamp01(n.y) * view.ValueSpan;
            DrawCursor(pinnedTime, pinnedValue);
            if (linkGroup)
                linkGroup.PublishCursor(this, pinnedTime);
        }

        // A click begins a selection and pins its starting timestamp. EndSelection decides whether it
        // was a click or interval drag.
        public void BeginSelection(Vector2 n)
        {
            selectionStore = null;

            selectionRect.gameObject.SetActive(false);

            Pin(n);
            selectionStart = pinnedTime;
            selecting = true;
        }

        public void UpdateSelection(Vector2 n)
        {
            if (!selecting)
                return;
            Pin(n);
            DrawSelection(selectionStart, pinnedTime);
        }

        // Report a meaningful interval only when the drag exceeds 0.3% of the current visible time
        // range.
        public void EndSelection()
        {
            if (!selecting)
                return;

            selecting = false;

            if (Math.Abs(pinnedTime - selectionStart) > view.Duration * .003)
            {
                selectedTimeMin = Math.Min(selectionStart, pinnedTime);
                selectedTimeMax = Math.Max(selectionStart, pinnedTime);

                selectionStore = Store;

                IntervalSelected?.Invoke(selectedTimeMin, selectedTimeMax);
            }
            else
            {
                selectionStore = null;
                selectionRect.gameObject.SetActive(false);
            }
        }
        public void ClearSelection()
        {
            selectionStore = null;

            pinned = false;
            selecting = false;
            linkedCursor = false;

            HideCursor();

            if (linkGroup)
                linkGroup.PublishCursor(this, null);

            if (selectionRect)
                selectionRect.gameObject.SetActive(false);
        }

        void HideCursor()
        {
            if (verticalCursor)
                verticalCursor.gameObject.SetActive(false);
            if (horizontalCursor)
                horizontalCursor.gameObject.SetActive(false);
            if (tooltip)
                tooltip.gameObject.SetActive(false);
        }

        // Project the selected time interval back into UGUI coordinates and clip its visual rectangle
        // to the plot.
        void DrawSelection(double a, double b)
        {
            if (!PlotRect)
                return;
            var p = PlotRect;
            float x = (float)((Math.Min(a, b) - view.TimeMin) / view.Duration), y = (float)((Math.Max(a, b) - view.TimeMin) / view.Duration);
            float l = Mathf.Clamp01(x), r = Mathf.Clamp01(y);
            Place(selectionRect, p.anchoredPosition.x + l * p.rect.width, p.anchoredPosition.y, (r - l) * p.rect.width, p.rect.height);
            selectionRect.gameObject.SetActive(r > l);
        }

        // Project the cursor into UI coordinates. Tooltip values are nearest recorded samples, not
        // interpolated pixels.
        void DrawCursor(double time, double value)
        {
            if (!PlotRect)
                return;
            double nx = (time - view.TimeMin) / view.Duration, ny = (value - view.ValueMin) / view.ValueSpan;
            if (nx < 0 || nx > 1 || ny < 0 || ny > 1)
            {
                HideCursor();
                return;
            }
            var p = PlotRect;
            float x = p.anchoredPosition.x + (float)nx * p.rect.width, y = p.anchoredPosition.y + (float)ny * p.rect.height;
            Place(verticalCursor, x, p.anchoredPosition.y, 1, p.rect.height);
            Place(horizontalCursor, p.anchoredPosition.x, y, p.rect.width, 1);
            verticalCursor.gameObject.SetActive(true);
            horizontalCursor.gameObject.SetActive(true);

            // Reuse the StringBuilder; look up each visible channel independently because channels may
            // have different timestamps.
            var sb = cursorText;
            sb.Clear();
            sb.Append("t = ").Append(time.ToString("0.000")).Append(" s");
            var store = Store;
            if (store != null)
                foreach (var style in series)
                    if (style != null
                        && style.visible
                        && !string.IsNullOrEmpty(style.id)
                        && store.TryGet(style.id, out var s)
                        && s.Count > 0
                        && time >= s.FirstTime
                        && time <= s.LastTime)
                    {
                        var sample = s[s.Nearest(time)];
                        sb.Append('\n').Append(s.Name).Append(": ").Append(sample.Value.ToString("0.###")).Append(' ').Append(s.Unit);
                    }
            string text = sb.ToString();
            if (tooltip.text != text)
                tooltip.text = text;
            Place(tooltip.rectTransform, Mathf.Clamp(x + 8, 0, Mathf.Max(0, Root.rect.width - 165)), Mathf.Clamp(y - 85, 0, Mathf.Max(0, Root.rect.height - 80)), 165, 80);
            tooltip.gameObject.SetActive(true);
        }

        public bool TryGetExportInterval(out double start, out double end)
        {
            start = selectedTimeMin;
            end = selectedTimeMax;

            return selectionStore != null
                && selectionStore == Store
                && !selecting
                && end > start;
        }
    }
    
}
