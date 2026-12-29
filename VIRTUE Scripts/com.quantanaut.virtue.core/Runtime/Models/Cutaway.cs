using System;
using UnityEngine;

namespace VirtueCore.Models
{
    // The model menu's Cutaway button: the loaded model cut open through its
    // origin, to see inside, along one of its own three planes. Each press
    // goes on to the next:
    //   Off   -> Side:  the plane across the model's x axis;
    //   Side  -> Front: the plane across its z axis;
    //   Front -> Top:   the plane across its y axis, the top half taken away;
    //   Top   -> Off.
    // For Front and Side the half on the camera's side (when pressed) goes;
    // the cut stays with the model as the camera moves round.
    // Model parts and lines are drawn with Hidden/VIRTUE/ModelDiffuse and
    // ModelLine, glowing spheroids with ModelGlow and glowing lines with
    // GlowLine (_Cut on), which drop whatever is on the far side of the
    // plane in the globals set here (a sky's stars too); events and grids
    // aren't cut. While
    // cut, the back faces of the parts the plane goes through are drawn too,
    // so an opened part shows its inside (the rest look as when whole). A
    // model loaded anew starts whole (Clear).
    public static class Cutaway
    {
        public enum Mode { Off, Front, Side, Top }

        public static Mode Current { get; private set; } = Mode.Off;
        public static event Action Changed;

        private static Shader partShader, lineShader;

        public static Shader PartShader
        {
            get
            {
                if (partShader == null) partShader = Resources.Load<Shader>("VirtueShaders/ModelDiffuse");
                return partShader != null ? partShader : Shader.Find("Transparent/Diffuse");
            }
        }

        // A part's shader while it writes depth in a draw order band
        // (EventMaterials): ModelDiffuse with a depth pass first.
        private static Shader partDepthShader;

        public static Shader PartDepthShader
        {
            get
            {
                if (partDepthShader == null) partDepthShader = Resources.Load<Shader>("VirtueShaders/ModelDiffuseDepth");
                return partDepthShader;
            }
        }

        private static bool IsPartShader(Shader s) => s != null && (s == PartShader || s == PartDepthShader);

        public static Shader LineShader
        {
            get
            {
                if (lineShader == null) lineShader = Resources.Load<Shader>("VirtueShaders/ModelLine");
                return lineShader != null ? lineShader : Shader.Find("Sprites/Default");
            }
        }

        // The button's caption: what the next press does.
        public static string Caption =>
            Current == Mode.Off ? "Cut From Side" : Current == Mode.Side ? "Cut From Front"
            : Current == Mode.Front ? "Cut From Top" : "Hide Cutaway";

        private static readonly int CutOn = Shader.PropertyToID("_VirtueCutOn");
        private static readonly int CutPlane = Shader.PropertyToID("_VirtueCutPlane");
        private static readonly int Cull = Shader.PropertyToID("_Cull");

        // The plane in the model's own space: through `centre`, the half
        // that `normal` points into kept.
        private static Transform model;
        private static Vector3 centre, normal;
        private static Updater updater;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Current = Mode.Off;
            Changed = null;
            model = null;
            updater = null;
            partShader = lineShader = partDepthShader = null;
            parts = null;
            open = null;
            moved.Clear();
            Shader.SetGlobalFloat(CutOn, 0f);
        }

        // On to the next cut, for the model under `root`, seen from `camera`.
        public static void Cycle(Transform root, Camera camera)
        {
            Mode next = Current == Mode.Off ? Mode.Side : Current == Mode.Side ? Mode.Front
                : Current == Mode.Front ? Mode.Top : Mode.Off;
            Set(next, root, camera);
        }

        public static void Set(Mode mode, Transform root, Camera camera)
        {
            if (root == null) mode = Mode.Off;
            if (mode != Mode.Off)
            {
                if (model != root) model = root;
                centre = Vector3.zero;
                if (mode == Mode.Top) normal = Vector3.down;   // the top half goes
                else
                {
                    // the half on the camera's side goes
                    Vector3 axis = mode == Mode.Front ? Vector3.forward : Vector3.right;
                    float side = camera != null ? Vector3.Dot(root.InverseTransformPoint(camera.transform.position), axis) : -1f;
                    normal = side > 0f ? -axis : axis;
                }
                if (updater == null)
                {
                    var go = new GameObject("Model Cutaway") { hideFlags = HideFlags.HideInHierarchy };
                    UnityEngine.Object.DontDestroyOnLoad(go);
                    updater = go.AddComponent<Updater>();
                }
            }
            bool wasCut = Current != Mode.Off, cut = mode != Mode.Off;
            Current = mode;
            if (cut != wasCut) SetCulling(root, cut);
            PlaceTags(cut ? root : null);
            if (!cut) model = null;
            Apply();
            Changed?.Invoke();
        }

        // Whole again: a new model, or the old one gone.
        public static void Clear(Transform root = null)
        {
            if (Current == Mode.Off) return;
            SetCulling(root != null ? root : model, false);
            PlaceTags(null);
            Current = Mode.Off;
            model = null;
            Apply();
            Changed?.Invoke();
        }

        // The menu's Cutaway button: a copy of `template` (a button of the
        // model menu) beside it, its caption kept to what the next press does.
        public static UnityEngine.UI.Button AddButton(UnityEngine.UI.Button template, Action press)
        {
            if (template == null) return null;
            Transform menu = template.transform.parent;
            Transform made = menu.Find("Toggle Cutaway");
            if (made != null) return made.GetComponent<UnityEngine.UI.Button>();
            GameObject go = UnityEngine.Object.Instantiate(template.gameObject, menu, false);
            go.name = "Toggle Cutaway";
            go.SetActive(true);
            var button = go.GetComponent<UnityEngine.UI.Button>();
            button.onClick = new UnityEngine.UI.Button.ButtonClickedEvent();
            button.onClick.AddListener(() => press?.Invoke());
            var text = go.GetComponentInChildren<UnityEngine.UI.Text>(true);
            if (text != null)
            {
                text.text = Caption;
                Changed += () => { if (text != null) text.text = Caption; };
            }
            return button;
        }

        // The model's name tags on the half kept: a tag whose text is in the
        // half taken away is mirrored through the cut, text and leader line,
        // onto the same place on the other side (most parts are alike either
        // side of the model's origin, so its leader still meets its part).
        // Put back when the cut changes or closes. (Tags are children of their
        // parts: they move with Expand and the floating origin.)
        private struct Moved { public Transform pivot; public Vector3 local; public LineRenderer line; public Vector3[] points; }
        private static readonly System.Collections.Generic.List<Moved> moved = new System.Collections.Generic.List<Moved>();

        private static void PlaceTags(Transform root)
        {
            foreach (Moved m in moved)
            {
                if (m.pivot != null) m.pivot.localPosition = m.local;
                if (m.line != null) m.line.SetPositions(m.points);
            }
            moved.Clear();
            if (root == null) return;

            Vector3 c = root.TransformPoint(centre);
            Vector3 n = root.TransformDirection(normal).normalized;
            Vector3 Mirror(Vector3 p) => p - 2f * Vector3.Dot(p - c, n) * n;
            foreach (Transform pivot in root.GetComponentsInChildren<Transform>(true))
            {
                if (pivot.name != "Text Pivot" || Vector3.Dot(pivot.position - c, n) >= 0f) continue;
                var m = new Moved { pivot = pivot, local = pivot.localPosition };
                pivot.position = Mirror(pivot.position);
                Transform lineT = pivot.parent != null ? pivot.parent.Find("Name Tag Line") : null;
                LineRenderer line = lineT != null ? lineT.GetComponent<LineRenderer>() : null;
                if (line != null)
                {
                    var points = new Vector3[line.positionCount];
                    line.GetPositions(points);
                    m.line = line;
                    m.points = (Vector3[])points.Clone();
                    for (int i = 0; i < points.Length; i++)
                    {
                        Vector3 w = line.useWorldSpace ? points[i] : lineT.TransformPoint(points[i]);
                        w = Mirror(w);
                        points[i] = line.useWorldSpace ? w : lineT.InverseTransformPoint(w);
                    }
                    line.SetPositions(points);
                }
                moved.Add(m);
            }
        }

        // Back faces too, but only on the parts the plane goes through (their
        // bounds cross it), so an opened part shows its inside while every
        // part left whole keeps its look (see-through parts drawn with their
        // back faces look more solid). Which parts are open is checked again
        // as the plane or the parts move (Apply).
        private static Renderer[] parts;
        private static bool[] open;

        private static void SetCulling(Transform root, bool cut)
        {
            if (parts != null)
                for (int i = 0; i < parts.Length; i++)
                    if (open[i]) SetOpen(parts[i], false);
            parts = null;
            open = null;
            if (!cut || root == null) return;
            var list = new System.Collections.Generic.List<Renderer>();
            foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
            {
                // (a one-sided part stays one-sided while cut)
                if (r.GetComponent<OneSided>() != null) continue;
                foreach (Material m in r.sharedMaterials)
                    if (m != null && m.HasProperty(Cull) && IsPartShader(m.shader)) { list.Add(r); break; }
            }
            parts = list.ToArray();
            open = new bool[parts.Length];
        }

        private static void SetOpen(Renderer r, bool on)
        {
            if (r == null) return;
            float cull = on ? (float)UnityEngine.Rendering.CullMode.Off : (float)UnityEngine.Rendering.CullMode.Back;
            foreach (Material m in r.sharedMaterials)
                if (m != null && m.HasProperty(Cull) && IsPartShader(m.shader)) m.SetFloat(Cull, cull);
        }

        // world plane through c, normal n (unit)
        private static void UpdateOpen(Vector3 c, Vector3 n)
        {
            if (parts == null) return;
            for (int i = 0; i < parts.Length; i++)
            {
                Renderer r = parts[i];
                if (r == null) continue;
                Bounds b = r.bounds;
                float reach = Mathf.Abs(n.x) * b.extents.x + Mathf.Abs(n.y) * b.extents.y + Mathf.Abs(n.z) * b.extents.z;
                bool crossed = Mathf.Abs(Vector3.Dot(n, b.center - c)) < reach;
                if (crossed != open[i]) { SetOpen(r, crossed); open[i] = crossed; }
            }
        }

        // The plane in world space, as the model stands now (the floating
        // origin and the model move it).
        private static void Apply()
        {
            if (Current == Mode.Off || model == null)
            {
                Shader.SetGlobalFloat(CutOn, 0f);
                if (Current != Mode.Off) { Current = Mode.Off; Changed?.Invoke(); }
                return;
            }
            Vector3 c = model.TransformPoint(centre);
            Vector3 n = model.TransformDirection(normal).normalized;
            Shader.SetGlobalVector(CutPlane, new Vector4(n.x, n.y, n.z, -Vector3.Dot(n, c)));
            Shader.SetGlobalFloat(CutOn, 1f);
            UpdateOpen(c, n);
        }

        private class Updater : MonoBehaviour
        {
            void LateUpdate()
            {
                if (Current != Mode.Off) Apply();
            }
        }
    }
}
