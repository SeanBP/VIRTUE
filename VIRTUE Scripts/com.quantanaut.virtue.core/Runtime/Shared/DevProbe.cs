#if VIRTUE_DEV
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace VirtueCore.Shared
{
    // DEV builds only, for checking a change of file format against the
    // build before it:
    //
    //  * Load times: watches the editions' loading flags (ComponentMaker
    //    .loadingModel, EventLoader.loadingEvent / loadingTour, TourMaker's
    //    tour load) by name, and logs "[Load] <flag> <ms> ms <file>" each time
    //    one goes back to false. Nothing in the editions changes.
    //
    //  * Dump=<tag>: writes what is drawn now, whatever file format it came
    //    from, to <VIRTUE_DEV_SHOTS>/dump_<tag>.jsonl: one line per renderer
    //    (meshes: world-space bounds, colour, shown or not, and their unique
    //    world-space corners when there are few; lines: their world-space
    //    points and width; name tags: text and place). A script compares two
    //    dumps object by object.
    public class DevProbe : MonoBehaviour
    {
        private sealed class Watch
        {
            public string label;
            public MonoBehaviour owner;
            public FieldInfo field;
            public bool on;
            public float since;
        }

        private readonly List<Watch> watches = new List<Watch>();
        private float nextScan;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Init()
        {
            GameObject go = new GameObject("DevProbe");
            DontDestroyOnLoad(go);
            go.AddComponent<DevProbe>().Scan();
        }

        // "[Load] ready": the first frame (after the first) with no loading
        // flag on -- the startup load from the saved settings done.
        private bool readyLogged, anyWasOn;
        private float busySince;

        private static readonly string[][] Flags =
        {
            new[] { "ComponentMaker", "loadingModel" },
            new[] { "EventLoader", "loadingEvent" },
            new[] { "EventLoader", "loadingTour" },
            new[] { "TourMaker", "activeTourLoadCoroutine" },
        };

        private void Update()
        {
            if (Time.unscaledTime >= nextScan)
            {
                nextScan = Time.unscaledTime + 1f;
                Scan();
            }
            bool anyOn = false;
            foreach (Watch w in watches)
            {
                if (w.owner == null) continue;
                object v = w.field.GetValue(w.owner);
                bool on = v is bool b ? b : v != null;
                anyOn |= on;
                if (on == w.on) continue;
                w.on = on;
                if (on) w.since = Time.realtimeSinceStartup;
                else Debug.Log(string.Format(CultureInfo.InvariantCulture, "[Load] {0} {1:F0} ms {2}",
                    w.label, (Time.realtimeSinceStartup - w.since) * 1000f, FileOf(w.owner)));
            }
            if (!readyLogged && !anyOn && Time.frameCount > 1)
            {
                readyLogged = true;
                Debug.Log(string.Format(CultureInfo.InvariantCulture, "[Load] ready {0:F2} s after start (frame {1})",
                    Time.realtimeSinceStartup, Time.frameCount));
            }
            if (anyOn && !anyWasOn) busySince = Time.realtimeSinceStartup;
            if (!anyOn && anyWasOn && readyLogged)
                Debug.Log(string.Format(CultureInfo.InvariantCulture, "[Load] idle after {0:F0} ms",
                    (Time.realtimeSinceStartup - busySince) * 1000f));
            anyWasOn = anyOn;
        }

        private void Scan()
        {
            const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            foreach (MonoBehaviour mb in FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include))
                foreach (string[] f in Flags)
                {
                    if (mb.GetType().Name != f[0]) continue;
                    if (watches.Exists(w => w.owner == mb && w.field.Name == f[1])) continue;
                    FieldInfo field = mb.GetType().GetField(f[1], Any);
                    if (field == null) continue;
                    watches.Add(new Watch { label = f[0] + "." + f[1], owner = mb, field = field });
                }
        }

        private static string FileOf(MonoBehaviour mb)
        {
            const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            FieldInfo f = mb.GetType().GetField("filename", Any);
            return f != null ? f.GetValue(mb) as string ?? "" : "";
        }

        // ---- Dump ----

        private const int MaxCorners = 64;

        public void Dump(string tag)
        {
            string dir = System.Environment.GetEnvironmentVariable("VIRTUE_DEV_SHOTS");
            if (string.IsNullOrEmpty(dir)) dir = Application.persistentDataPath;
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "dump_" + tag + ".jsonl");
            int n = 0;
            using (var w = new StreamWriter(path, false, new UTF8Encoding(false)))
            {
                foreach (Renderer r in FindObjectsByType<Renderer>(FindObjectsInactive.Include))
                {
                    if (r.gameObject.layer == 5 || r is ParticleSystemRenderer) continue;   // UI
                    w.WriteLine(Line(r));
                    n++;
                }
                // (where the camera is: e.g. where walking with gravity came to rest)
                Camera cam = Camera.main;
                if (cam != null) w.WriteLine("{\"camera\":" + V(cam.transform.position) + "}");
            }
            Debug.Log("DevProbe: dumped " + n + " renderers to " + path);
        }

        private static string Line(Renderer r)
        {
            var sb = new StringBuilder(256);
            bool shown = r.enabled && r.gameObject.activeInHierarchy && !r.forceRenderingOff;
            sb.Append("{\"path\":").Append(Q(PathOf(r.transform)));
            sb.Append(",\"kind\":").Append(Q(r is LineRenderer ? "line" : r is MeshRenderer ? "mesh" : r.GetType().Name));
            sb.Append(",\"shown\":").Append(shown ? "true" : "false");
            if (!shown)
                sb.Append(",\"why\":").Append(Q((r.enabled ? "" : "disabled ") + (r.gameObject.activeInHierarchy ? "" : "inactive ") + (r.forceRenderingOff ? "forced off" : "")));
            sb.Append(",\"order\":").Append(r.sortingOrder.ToString(CultureInfo.InvariantCulture));
            // (a collider on the same object: enabled, and its mesh's triangles)
            MeshCollider mc = r.GetComponent<MeshCollider>();
            if (mc != null)
                sb.Append(",\"collider\":").Append(mc.enabled ? "true" : "false")
                  .Append(",\"colliderTris\":").Append(mc.sharedMesh != null ? (mc.sharedMesh.triangles.Length / 3).ToString(CultureInfo.InvariantCulture) : "0");
            Material m = r.sharedMaterial;
            if (m != null)
            {
                sb.Append(",\"shader\":").Append(Q(m.shader != null ? m.shader.name : ""));
                sb.Append(",\"queue\":").Append(m.renderQueue.ToString(CultureInfo.InvariantCulture));
                if (m.HasProperty("_Color")) sb.Append(",\"color\":").Append(V(m.color));
            }
            if (r is LineRenderer lr)
            {
                var pts = new Vector3[lr.positionCount];
                lr.GetPositions(pts);
                sb.Append(",\"width\":").Append(F(lr.startWidth * (lr.useWorldSpace ? 1f : lr.transform.lossyScale.x)));
                sb.Append(",\"lcolor\":").Append(V(lr.startColor));
                sb.Append(",\"points\":[");
                for (int i = 0; i < pts.Length; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(V(lr.useWorldSpace ? pts[i] : lr.transform.TransformPoint(pts[i])));
                }
                sb.Append(']');
            }
            else
            {
                Bounds b = r.bounds;
                sb.Append(",\"center\":").Append(V(b.center)).Append(",\"size\":").Append(V(b.size));
                MeshFilter mf = r.GetComponent<MeshFilter>();
                Mesh mesh = mf != null ? mf.sharedMesh : null;
                if (mesh != null && mesh.isReadable)
                {
                    sb.Append(",\"verts\":").Append(mesh.vertexCount.ToString(CultureInfo.InvariantCulture));
                    if (mesh.vertexCount <= 4 * MaxCorners)
                    {
                        var seen = new HashSet<string>();
                        var corners = new List<string>();
                        foreach (Vector3 v in mesh.vertices)
                        {
                            string s = V(r.transform.TransformPoint(v));
                            if (seen.Add(s)) corners.Add(s);
                        }
                        if (corners.Count <= MaxCorners)
                        {
                            corners.Sort(System.StringComparer.Ordinal);
                            sb.Append(",\"corners\":[").Append(string.Join(",", corners)).Append(']');
                        }
                    }
                }
                TextMesh tm = r.GetComponent<TextMesh>();
                if (tm != null) sb.Append(",\"text\":").Append(Q(tm.text)).Append(",\"at\":").Append(V(r.transform.position));
            }
            sb.Append('}');
            return sb.ToString();
        }

        private static string PathOf(Transform t)
        {
            var parts = new List<string>();
            for (; t != null; t = t.parent) parts.Add(t.name);
            parts.Reverse();
            return string.Join("/", parts);
        }

        private static string F(float f) => f.ToString("0.#####", CultureInfo.InvariantCulture);
        private static string V(Vector3 v) => "[" + F(v.x) + "," + F(v.y) + "," + F(v.z) + "]";
        private static string V(Color c) => "[" + F(c.r) + "," + F(c.g) + "," + F(c.b) + "," + F(c.a) + "]";

        private static string Q(string s)
        {
            var sb = new StringBuilder(s.Length + 2).Append('"');
            foreach (char ch in s)
            {
                if (ch == '"' || ch == '\\') sb.Append('\\').Append(ch);
                else if (ch < ' ') sb.Append("\\u").Append(((int)ch).ToString("x4"));
                else sb.Append(ch);
            }
            return sb.Append('"').ToString();
        }
    }
}
#endif
