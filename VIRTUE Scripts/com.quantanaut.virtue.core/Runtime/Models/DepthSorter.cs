using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

namespace VirtueCore.Models
{
    // Keeps the pieces of a part built as one mesh of many (a glow field, a
    // line field) drawn back to front, the furthest from the camera first, so
    // near ones cover far ones as separate see-through parts do.
    //
    // It must never cost a frame. A batch of at most InlineMost pieces is
    // re-sorted on the spot when the camera has moved (well under a
    // millisecond). A larger one is sorted on a background thread at low
    // priority (a radix sort on the distances); its new order goes to the
    // graphics card a slice a frame, into the half of the index buffer not
    // being drawn, and the mesh then draws that half. Meanwhile the last
    // finished order is drawn. At most one sort runs; the camera's latest
    // place is sorted for next, never a backlog of the ones in between.
    public sealed class DepthSorter : MonoBehaviour
    {
        public const int InlineMost = 5000;

        private Mesh mesh;
        private Renderer owner;
        private Vector3[] centres;     // each piece's middle, in the part's space
        private int[] quad;            // a piece's six indices, less its first corner
        private int n;
        private int shown;             // the half being drawn (0 or 1)
        private Material material;
        private DepthOrder work;       // the sort's arrays, kept (one sort at a time)

        // background sort
        private Task<int[]> job;
        private int[] uploading;       // a finished order going up a slice a frame
        private int sent;
        private Vector3 sortedFrom = new Vector3(float.NaN, 0f, 0f), sortedLook;
        private GraphicsBuffer direct;
        private bool directFailed;

        private static readonly int SpreadId = Shader.PropertyToID("_Spread");

        // line: the part's mesh is a line field (a piece's middle is between
        // its ends' corners 0 and 2) rather than a glow field (all four
        // corners at its middle).
        public static void Attach(GameObject part, bool line)
        {
            MeshFilter f = part.GetComponent<MeshFilter>();
            if (f == null || f.sharedMesh == null) return;
            Mesh m = f.sharedMesh;
            int[] tri = m.triangles;
            int count = tri.Length / 6;
            if (count < 2) return;
            var s = part.AddComponent<DepthSorter>();
            s.mesh = m;
            s.n = count;
            s.work = new DepthOrder(count);
            s.quad = new int[6];
            for (int k = 0; k < 6; k++) s.quad[k] = tri[k];   // (piece 0's: its corners are 0 to 3)
            Vector3[] v = m.vertices;
            s.centres = new Vector3[count];
            for (int i = 0; i < count; i++)
                s.centres[i] = line ? 0.5f * (v[4 * i] + v[4 * i + 2]) : v[4 * i];
            // Two halves: the second a copy of the first until a sort fills it.
            m.SetIndexBufferParams(2 * tri.Length, IndexFormat.UInt32);
            m.SetIndexBufferData(tri, 0, 0, tri.Length, Quiet);
            m.SetIndexBufferData(tri, 0, tri.Length, tri.Length, Quiet);
            s.Show(0);
        }

        private const MeshUpdateFlags Quiet = MeshUpdateFlags.DontRecalculateBounds |
            MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontNotifyMeshUsers;

        private void Show(int half)
        {
            shown = half;
            var d = new SubMeshDescriptor(half * 6 * n, 6 * n) { bounds = mesh.bounds };
            mesh.SetSubMesh(0, d, Quiet);
        }

        private void LateUpdate()
        {
            if (owner == null) owner = GetComponent<Renderer>();
            Camera cam = Camera.main;
            if (cam == null || owner == null || !owner.enabled || !owner.isVisible) return;

            // A finished order goes up a slice a frame, then is drawn.
            if (uploading != null)
            {
                int total = 6 * n, budget = 6 * Math.Max(16384, n / 8);
                int count = Math.Min(budget, total - sent);
                Upload(uploading, sent, (1 - shown) * total + sent, count);
                sent += count;
                if (sent >= total)
                {
                    Show(1 - shown);
                    uploading = null;
                }
                return;
            }
            if (job != null)
            {
                if (!job.IsCompleted) return;
                int[] order = null;
                try { order = job.Result; } catch (Exception ex) { Debug.LogException(ex); }
                job = null;
                if (order != null) { uploading = order; sent = 0; }
                return;
            }

            // The camera in the part's space; nothing to do if it hasn't moved.
            Transform t = transform;
            Vector3 from = t.InverseTransformPoint(cam.transform.position);
            Vector3 look = t.InverseTransformDirection(cam.transform.forward);
            if (from == sortedFrom && look == sortedLook) return;
            sortedFrom = from;
            sortedLook = look;
            material = owner.sharedMaterial;
            float spread = material != null && material.HasProperty(SpreadId) ? material.GetFloat(SpreadId) : 1f;
            bool ortho = cam.orthographic;

            if (n <= InlineMost)
            {
                int[] order = Sort(work, centres, quad, from, look, spread, ortho);
                Upload(order, 0, (1 - shown) * 6 * n, 6 * n);
                Show(1 - shown);
                return;
            }
            Vector3[] c = centres;
            int[] q = quad;
            DepthOrder w = work;
            job = Task.Run(() =>
            {
                Thread thread = Thread.CurrentThread;
                System.Threading.ThreadPriority was = thread.Priority;
                try { thread.Priority = System.Threading.ThreadPriority.BelowNormal; } catch (Exception) { }
                try { return Sort(w, c, q, from, look, spread, ortho); }
                finally { try { thread.Priority = was; } catch (Exception) { } }
            });
        }

        // Writes indices straight to the index buffer (through the mesh, every
        // write takes the graphics card a few frames).
        private void Upload(int[] data, int from, int to, int count)
        {
            if (!directFailed)
            {
                try
                {
                    direct ??= mesh.GetIndexBuffer();
                    direct.SetData(data, from, to, count);
                    return;
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[DepthSorter] Writing the index buffer directly failed; using the mesh: " + ex.Message);
                    directFailed = true;
                }
            }
            mesh.SetIndexBufferData(data, from, to, count, Quiet);
        }

        // The pieces' indices, furthest first: by distance from the camera
        // (perspective) or along its view (orthographic), a radix sort on the
        // distances' bits (DepthOrder; the indices are its array).
        private static int[] Sort(DepthOrder work, Vector3[] centres, int[] quad, Vector3 eye, Vector3 look, float spread, bool ortho)
        {
            uint[] keys = work.Keys;
            for (int i = 0; i < centres.Length; i++)
            {
                Vector3 p = centres[i] * spread;
                keys[i] = DepthOrder.Key(ortho ? Vector3.Dot(p - eye, look) : (p - eye).sqrMagnitude);
            }
            return work.Finish(quad);
        }
        private void OnDestroy()
        {
            try { job?.Wait(); } catch (Exception) { }
            direct?.Dispose();
        }
    }
}
