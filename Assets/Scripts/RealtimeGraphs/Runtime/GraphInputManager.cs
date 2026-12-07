using UnityEngine;
using UnityEngine.InputSystem;

namespace RealtimeGraphs
{
    // One shared input router. Reads the project-wide InputSystem.actions asset only; does not control
    // external acquisition.
    [DisallowMultipleComponent]
    public sealed class GraphInputManager : MonoBehaviour
    {
        [SerializeField]
        string actionMap = "Graph";
        [SerializeField, Min(1.01f)]
        float zoomPerNotch = 1.15f;
        [SerializeField, Min(.01f)]
        float scrollUnitsPerNotch = 1;
        InputAction position, scroll, pan, select, context, shift, control, fit, autoScale, live, pause, cancel;

        // hovered = pointer target; captured = drag owner until release; selected = keyboard fallback
        // when no graph is hovered.
        GraphView hovered, captured, selected;
        Vector2 previous;
        bool panX, panY, selecting;
        double lastClick = -10;
        GraphView lastClicked;
        InputActionAsset asset;

        // Application extension point: subscribe to build your own context menu. The graph does not
        // create one.
        public event System.Action<GraphView, Vector2> ContextRequested;

        public bool disableGraphs = false;

        // Resolve action references once from the existing project-wide action map. No PlayerInput or
        // per-graph assets.
        void Start()
        {
            asset = InputSystem.actions;
            if (!asset)
            {
                Debug.LogError("Assign the project-wide Input Actions asset in Project Settings > Input System Package.", this);
                enabled = false;
                return;
            }
            var map = asset.FindActionMap(actionMap, false);
            if (map == null)
            {
                Debug.LogError("Missing global Graph action map. Use Realtime Graphs > Add Graph Actions to Global Asset.", this);
                enabled = false;
                return;
            }
            position = map.FindAction("PointerPosition", true);
            scroll = map.FindAction("Scroll", true);
            pan = map.FindAction("Pan", true);
            select = map.FindAction("Select", true);
            context = map.FindAction("ContextMenu", true);
            shift = map.FindAction("Shift", true);
            control = map.FindAction("Control", true);
            fit = map.FindAction("Fit", true);
            autoScale = map.FindAction("AutoScale", true);
            live = map.FindAction("FollowLive", true);
            pause = map.FindAction("PauseView", true);
            cancel = map.FindAction("Cancel", true);
            map.Enable();
        }

        void Update()
        {
            if(disableGraphs) return;

            if (position == null)
                return;
            Vector2 mouse = position.ReadValue<Vector2>();

            // Rectangular hit test against the active graphs. The last matching graph wins; this does
            // not arbitrate overlapping modal UI.
            GraphView hit = null;
            foreach (var g in GraphView.Active)
                if (g && g.Contains(mouse))
                    hit = g;
            if (hovered != hit)
            {
                if (hovered)
                    hovered.ClearHover();
                hovered = hit;
            }
            if (captured && !captured.isActiveAndEnabled)
            {
                captured = null;
                selecting = false;
            }

            // Capture the initial graph and determine allowed pan axes from whether the pointer is
            // inside the plot horizontally/vertically.
            if (pan.WasPressedThisFrame() && hit && !captured)
            {
                captured = selected = hit;
                previous = mouse;
                var n = hit.Normalized(mouse);
                panX = n.x >= 0 && n.x <= 1;
                panY = n.y >= 0 && n.y <= 1;
                if (!panX && !panY)
                {
                    panX = panY = true;
                }
            }

            // Continue panning the captured graph even when the pointer leaves its bounds; calculate
            // displacement in normalized plot coordinates.
            if (captured && !selecting)
            {
                if (pan.IsPressed())
                {
                    Vector2 d = captured.Normalized(mouse) - captured.Normalized(previous);
                    if (d.sqrMagnitude > 0)
                        captured.Pan(d, panX, panY);
                    previous = mouse;
                }
                else
                    captured = null;
            }

            // Left-click in the plot pins a cursor or starts an interval selection. A second click
            // within 0.3 seconds fits the data.
            if (select.WasPressedThisFrame() && hit && !captured)
            {
                var n = hit.Normalized(mouse);
                selected = hit;
                if (n.x >= 0 && n.x <= 1 && n.y >= 0 && n.y <= 1)
                {
                    double now = Time.unscaledTimeAsDouble;
                    if (lastClicked == hit && now - lastClick < .3)
                    {
                        hit.ClearSelection();
                        hit.FitAll();
                        lastClick = -10;
                    }
                    else
                    {
                        lastClicked = hit;
                        lastClick = now;
                        captured = hit;
                        selecting = true;
                        hit.BeginSelection(n);
                    }
                }
            }

            // Selection uses the same capture mechanism as panning. Release finalizes the time
            // interval.
            if (captured && selecting)
            {
                if (select.IsPressed())
                    captured.UpdateSelection(captured.Normalized(mouse));
                else
                {
                    captured.EndSelection();
                    captured = null;
                    selecting = false;
                }
            }
            if (hit && !captured)
            {
                Vector2 n = hit.Normalized(mouse);
                hit.Hover(n);

                // Scroll direction and modifier keys select a zoom factor and axes. Ctrl takes
                // precedence; Shift or the side axis selects Y-only.
                float wheel = scroll.ReadValue<Vector2>().y;
                if (Mathf.Abs(wheel) > .001f)
                {
                    selected = hit;
                    bool x = true, y = false;
                    if (control.IsPressed())
                    {
                        x = y = true;
                    }
                    else if (shift.IsPressed() || n.x < 0 || n.x > 1)
                    {
                        x = false;
                        y = true;
                    }

                    // Normalize native scroll units and clamp extreme wheel deltas. Exponential zoom
                    // gives consistent relative scale changes.
                    double steps = Mathf.Clamp(wheel / scrollUnitsPerNotch, -12, 12);
                    hit.Zoom(System.Math.Pow(zoomPerNotch, -steps), new Vector2(Mathf.Clamp01(n.x), Mathf.Clamp01(n.y)), x, y);
                }
                if (context.WasPressedThisFrame())
                {
                    selected = hit;
                    ContextRequested?.Invoke(hit, mouse);
                }
            }

            // Keyboard shortcuts go to the hovered graph, otherwise the last selected graph. Space only
            // toggles view following.
            var target = hovered ? hovered : selected;
            if (!target || !target.isActiveAndEnabled)
                return;
            if (fit.WasPressedThisFrame())
                target.FitAll();
            if (autoScale.WasPressedThisFrame())
                target.AutoScale();
            if (live.WasPressedThisFrame())
                target.SetFollowLive(true);
            if (pause.WasPressedThisFrame())
                target.SetFollowLive(!target.FollowingLive);
            if (cancel.WasPressedThisFrame())
                target.ClearSelection();
        }
    }
}
