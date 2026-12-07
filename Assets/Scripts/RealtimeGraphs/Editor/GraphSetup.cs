using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace RealtimeGraphs.Editor
{
    // Editor-only convenience tools. These commands are not needed by the runtime renderer or external
    // acquisition controller.
    public static class GraphSetup
    {
        // Add the Graph map to the project-wide Input Actions asset, preserving existing maps and IDs.
        // The user must confirm before saving.
        [MenuItem("Tools/Realtime Graphs/Add Graph Actions to Global Asset")]
        public static void AddActions()
        {
            var asset = InputSystem.actions;
            if (!asset)
            {
                EditorUtility.DisplayDialog("Global Input Actions missing", "Create or assign your project-wide Input Actions asset in Edit > Project Settings > Input System Package, then run this command again.", "OK");
                return;
            }
            var path = AssetDatabase.GetAssetPath(asset);
            if (string.IsNullOrEmpty(path) || !path.StartsWith("Assets/") || !path.EndsWith(".inputactions"))
            {
                EditorUtility.DisplayDialog("Cannot edit asset", "The global asset must be a writable .inputactions file under Assets. Add the Graph actions manually using the README.", "OK");
                return;
            }
            if (asset.FindActionMap("Graph", false) != null)
            {
                EditorUtility.DisplayDialog("Graph map already exists", "No changes were made. Compare the existing map with the README and add any missing actions manually.", "OK");
                return;
            }
            // Edit a copy; preserve all pre-existing action maps, IDs, bindings and control schemes.
            var copy = InputActionAsset.FromJson(asset.ToJson());
            var map = new InputActionMap("Graph");
            copy.AddActionMap(map);
            Add(map, "PointerPosition", InputActionType.PassThrough, "<Mouse>/position", "Vector2");
            Add(map, "PointerDelta", InputActionType.PassThrough, "<Mouse>/delta", "Vector2");
            Add(map, "Scroll", InputActionType.PassThrough, "<Mouse>/scroll", "Vector2");
            Add(map, "Pan", InputActionType.Button, "<Mouse>/middleButton", "Button");
            Add(map, "Select", InputActionType.Button, "<Mouse>/leftButton", "Button");
            Add(map, "ContextMenu", InputActionType.Button, "<Mouse>/rightButton", "Button");
            Add(map, "Shift", InputActionType.Button, "<Keyboard>/leftShift", "Button").AddBinding("<Keyboard>/rightShift");
            Add(map, "Control", InputActionType.Button, "<Keyboard>/leftCtrl", "Button").AddBinding("<Keyboard>/rightCtrl");
            Add(map, "Fit", InputActionType.Button, "<Keyboard>/home", "Button");
            Add(map, "AutoScale", InputActionType.Button, "<Keyboard>/f", "Button");
            Add(map, "FollowLive", InputActionType.Button, "<Keyboard>/l", "Button");
            Add(map, "PauseView", InputActionType.Button, "<Keyboard>/space", "Button");
            Add(map, "Cancel", InputActionType.Button, "<Keyboard>/escape", "Button");
            Add(map, "ToggleTestAcquisition", InputActionType.Button, "<Keyboard>/t", "Button");
            if (EditorUtility.DisplayDialog("Add Graph action map?", "This updates your existing global asset at:\n" + path + "\nExisting maps will be retained. Save any pending Input Actions editor changes first.", "Add map", "Cancel"))
            {
                File.WriteAllText(path, copy.ToJson());
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                Debug.Log("Graph action map added to " + path);
            }
            Object.DestroyImmediate(copy);
        }

        static InputAction Add(InputActionMap map, string name, InputActionType type, string binding, string control) => map.AddAction(name, type, binding, null, null, null, control);

        // Create a self-contained UGUI demo in the current scene. GraphTestSource and TimeSeriesManager
        // share the root; both graph panels share a link group.
        [MenuItem("Tools/Realtime Graphs/Create Demo in Current Scene")]
        public static void CreateDemo()
        {
            if (GameObject.Find("Realtime Graph Demo"))
            {
                EditorUtility.DisplayDialog("Demo exists", "Remove the existing Realtime Graph Demo first.", "OK");
                return;
            }
            var root = new GameObject("Realtime Graph Demo");
            Undo.RegisterCreatedObjectUndo(root, "Create graph demo");
            var manager = root.AddComponent<TimeSeriesManager>();
            root.AddComponent<GraphTestSource>();
            root.AddComponent<GraphInputManager>();
            var link = root.AddComponent<GraphLinkGroup>();
            var canvasGO = new GameObject("Graph Canvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGO.transform.SetParent(root.transform, false);
            var canvas = canvasGO.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            var scaler = canvasGO.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1280, 720);
            scaler.matchWidthOrHeight = .5f;
            var parent = (RectTransform)canvasGO.transform;
            var bg = Rect("Background", parent, new Vector2(0, 0), new Vector2(1, 1), Vector2.zero, Vector2.zero);
            var image = bg.gameObject.AddComponent<Image>();
            image.color = new Color(.045f, .055f, .075f, 1);
            image.raycastTarget = false;
            Label("Title", parent, "REALTIME GRAPHS   /   100 Hz, 5 samples per packet", new Vector2(0, .94f), new Vector2(1, 1), new Vector2(20, 0), new Vector2(-20, 0), 22, TextAnchor.MiddleLeft);
            Label("Controls", parent, "Middle drag: pan   |   Wheel: time   |   Shift: value   |   Ctrl: both   |   L: live   |   Space: freeze   |   F: autoscale   |   Home: fit   |   T: stop/restart test", new Vector2(0, 0), new Vector2(1, .06f), new Vector2(20, 0), new Vector2(-20, 0), 13, TextAnchor.MiddleLeft);

            // First graph displays the individual sensor channels.
            var a = Graph("Sensor channels", parent, manager, link, new Vector2(0, .49f), new Vector2(1, .90f));
            a.Series.Clear();
            a.Series.Add(Style("sensor1", new Color(.25f, .65f, 1), 1.5f));
            a.Series.Add(Style("sensor2", new Color(1, .65f, .22f), 1.5f));
            Label("Sensor legend", parent, "SENSOR 1 (blue)    SENSOR 2 (orange)", new Vector2(0, .90f), new Vector2(1, .94f), new Vector2(112, 0), new Vector2(-20, 0), 15, TextAnchor.MiddleLeft);

            // Second graph displays the average channel, with its own Y scale and the same linked time
            // range.
            var b = Graph("Average channel", parent, manager, link, new Vector2(0, .06f), new Vector2(1, .45f));
            b.Series.Clear();
            b.Series.Add(Style("average", new Color(.30f, .90f, .52f), 1.8f));
            Label("Average legend", parent, "AVERAGE (green)   /   linked time axis", new Vector2(0, .45f), new Vector2(1, .49f), new Vector2(112, 0), new Vector2(-20, 0), 15, TextAnchor.MiddleLeft);
            Selection.activeGameObject = root;
            EditorSceneManager.MarkSceneDirty(root.scene);
        }

        static GraphSeriesStyle Style(string id, Color color, float width) => new GraphSeriesStyle { id = id, color = color, width = width, visible = true };

        // Set up a graph panel using scene references; the GraphView component generates its RawImages
        // and overlays at runtime.
        static GraphView Graph(string name, RectTransform parent, TimeSeriesManager source, GraphLinkGroup link, Vector2 min, Vector2 max)
        {
            var r = Rect(name, parent, min, max, new Vector2(20, 0), new Vector2(-20, 0));
            var graph = r.gameObject.AddComponent<GraphView>();
            graph.SetSource(source);
            graph.SetLinkGroup(link);
            return graph;
        }

        static RectTransform Rect(string name, RectTransform parent, Vector2 min, Vector2 max, Vector2 offMin, Vector2 offMax)
        {
            var g = new GameObject(name, typeof(RectTransform));
            var r = (RectTransform)g.transform;
            r.SetParent(parent, false);
            r.anchorMin = min;
            r.anchorMax = max;
            r.offsetMin = offMin;
            r.offsetMax = offMax;
            return r;
        }

        static void Label(string name, RectTransform parent, string text, Vector2 min, Vector2 max, Vector2 offMin, Vector2 offMax, int size, TextAnchor anchor)
        {
            var r = Rect(name, parent, min, max, offMin, offMax);
            var label = r.gameObject.AddComponent<Text>();
            label.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            label.text = text;
            label.fontSize = size;
            label.color = new Color(.85f, .9f, .95f, 1);
            label.alignment = anchor;
            label.raycastTarget = false;
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.verticalOverflow = VerticalWrapMode.Overflow;
        }
    }
}
