using System.Collections.Generic;
using UnityEngine;

namespace VirtueCore.Models
{
    // Stops drawing model parts no camera needs: parts well outside every
    // camera's view, and parts too far away to cover more than about a pixel.
    // Meant for large models (whole collider rings) on low-power devices.
    //
    //  * Hiding uses Renderer.forceRenderingOff, not renderer.enabled or
    //    SetActive, so it never interferes with ComponentFade (which owns
    //    renderer.enabled for tour fades) or with anything that finds parts
    //    by tag (e.g. the explode slider).
    //  * The view test uses a wider field of view than the camera's own
    //    (frustumMarginDegrees), so parts come back before they turn into
    //    view -- including during tour camera moves. Parts are re-checked a
    //    slice per frame, so the margin also covers the few frames until a
    //    part's next check.
    //  * Hide/show thresholds differ slightly (hysteresis), so parts near
    //    the size limit don't flicker.
    //  * Every active camera that can see the parts' layer counts, so in the
    //    stereo VR mode a part stays visible if either eye needs it.
    public sealed class PartCuller : MonoBehaviour
    {
        [Tooltip("Parts whose on-screen radius drops below this many pixels are hidden.")]
        public float hidePixelRadius = 0.5f;
        [Tooltip("Hidden parts come back once their on-screen radius reaches this many pixels.")]
        public float showPixelRadius = 0.75f;
        [Tooltip("Extra field of view, in degrees, on every side of the camera's view in which parts are kept.")]
        public float frustumMarginDegrees = 25f;
        [Tooltip("How many parts are re-checked each frame.")]
        public int partsPerFrame = 1500;

        private struct Part
        {
            public Transform transform;
            public Vector3 localCenter;
            public float localRadius;
            public Renderer[] renderers;
            public bool hidden;
        }

        private struct View
        {
            public Vector3 position, forward, right, up;
            public bool orthographic;
            public float tanX, tanY;         // perspective: tan of half-angles, with margin
            public float secX, secY;         // for widening the test by a sphere's radius
            public float halfWidth, halfHeight; // orthographic: half extents, with margin
            public float pixelsPerUnit;      // perspective: at distance 1; orthographic: absolute
        }

        private Part[] parts = new Part[0];
        private int count;
        private int cursor;
        private int layerMask;
        private readonly List<View> views = new List<View>();

        // Starts culling `list` (replacing any previous parts). Call once the
        // parts are built, while they're still at their built transforms.
        public void SetParts(IList<GameObject> list)
        {
            Clear();
            if (list == null) return;

            parts = new Part[list.Count];
            count = 0;
            layerMask = 0;

            foreach (GameObject go in list)
            {
                if (go == null) continue;

                Renderer[] renderers = go.GetComponentsInChildren<Renderer>(true);
                if (renderers.Length == 0) continue;

                // Bounds from whatever is currently drawable; inactive line
                // objects report empty bounds, but they lie on the part's
                // mesh anyway.
                bool any = false;
                Bounds bounds = default;
                foreach (Renderer r in renderers)
                {
                    if (r == null || !r.gameObject.activeInHierarchy) continue;
                    Bounds b = r.bounds;
                    if (b.size == Vector3.zero) continue;
                    if (!any) { bounds = b; any = true; }
                    else bounds.Encapsulate(b);
                }

                Transform t = go.transform;
                Vector3 lossy = t.lossyScale;
                float maxScale = Mathf.Max(Mathf.Abs(lossy.x), Mathf.Abs(lossy.y), Mathf.Abs(lossy.z));
                if (maxScale < 1e-6f) maxScale = 1f;

                parts[count++] = new Part
                {
                    transform = t,
                    localCenter = any ? t.InverseTransformPoint(bounds.center) : Vector3.zero,
                    localRadius = any ? bounds.extents.magnitude / maxScale : 0f,
                    renderers = renderers,
                    hidden = false
                };
                layerMask |= 1 << go.layer;
            }
            cursor = 0;
        }

        // Stops culling and draws every part again.
        public void Clear()
        {
            for (int i = 0; i < count; i++)
                if (parts[i].hidden) SetHidden(ref parts[i], false);
            count = 0;
            cursor = 0;
            parts = new Part[0];
        }

        private void OnDisable()
        {
            Clear();
        }

        private void LateUpdate()
        {
            if (count == 0) return;

            CollectViews();
            if (views.Count == 0) return;   // nothing to judge by: leave as is

            // While a camera is moving or turning (tour moves, flying), every
            // part is re-checked each frame: with only a slice per frame, a
            // big model (the LHC tour's ~9000 parts) took several frames to
            // bring back parts that had come into view, and on a phone those
            // tunnel sections visibly popped in. A check is a few dot
            // products, far cheaper than drawing what it hides.
            bool moving = ViewsMoved();
            int n = moving ? count : Mathf.Min(count, Mathf.Max(1, partsPerFrame));
            for (int k = 0; k < n; k++)
            {
                if (cursor >= count) cursor = 0;
                Evaluate(ref parts[cursor]);
                cursor++;
            }
        }

        [Tooltip("A camera that moves more than this many metres, or turns more than movingDegrees, in a frame counts as moving: every part is re-checked that frame.")]
        public float movingMetres = 0.02f;
        public float movingDegrees = 0.2f;

        private readonly List<View> lastViews = new List<View>();

        // Whether any camera moved or turned since the last frame.
        private bool ViewsMoved()
        {
            bool moved = views.Count != lastViews.Count;
            float cosLimit = Mathf.Cos(movingDegrees * Mathf.Deg2Rad);
            for (int i = 0; !moved && i < views.Count; i++)
            {
                View a = views[i], b = lastViews[i];
                if ((a.position - b.position).sqrMagnitude > movingMetres * movingMetres ||
                    Vector3.Dot(a.forward, b.forward) < cosLimit ||
                    a.orthographic != b.orthographic)
                    moved = true;
            }
            lastViews.Clear();
            lastViews.AddRange(views);
            return moved;
        }

        private void CollectViews()
        {
            views.Clear();
            foreach (Camera cam in Camera.allCameras)
            {
                if (cam == null || !cam.isActiveAndEnabled || (cam.cullingMask & layerMask) == 0)
                    continue;

                Transform ct = cam.transform;
                Rect px = cam.pixelRect;
                float aspect = px.height > 0f ? px.width / px.height : cam.aspect;
                View v = new View
                {
                    position = ct.position,
                    forward = ct.forward,
                    right = ct.right,
                    up = ct.up,
                    orthographic = cam.orthographic
                };

                if (cam.orthographic)
                {
                    float grow = 1f + Mathf.Tan(frustumMarginDegrees * Mathf.Deg2Rad);
                    v.halfHeight = cam.orthographicSize * grow;
                    v.halfWidth = cam.orthographicSize * aspect * grow;
                    v.pixelsPerUnit = px.height / (2f * Mathf.Max(cam.orthographicSize, 1e-4f));
                }
                else
                {
                    float halfY = cam.fieldOfView * 0.5f * Mathf.Deg2Rad;
                    float halfX = Mathf.Atan(Mathf.Tan(halfY) * aspect);
                    float margin = frustumMarginDegrees * Mathf.Deg2Rad;
                    v.tanY = Mathf.Tan(Mathf.Min(halfY + margin, 1.55f));
                    v.tanX = Mathf.Tan(Mathf.Min(halfX + margin, 1.55f));
                    v.secY = Mathf.Sqrt(1f + v.tanY * v.tanY);
                    v.secX = Mathf.Sqrt(1f + v.tanX * v.tanX);
                    v.pixelsPerUnit = px.height / (2f * Mathf.Tan(halfY));
                }
                views.Add(v);
            }
        }

        private void Evaluate(ref Part part)
        {
            if (part.transform == null) return;   // destroyed with its model

            Vector3 center = part.transform.TransformPoint(part.localCenter);
            Vector3 s = part.transform.lossyScale;
            float radius = part.localRadius * Mathf.Max(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z));
            float threshold = part.hidden ? showPixelRadius : hidePixelRadius;

            bool needed = false;
            foreach (View v in views)
            {
                if (Needed(v, center, radius, threshold)) { needed = true; break; }
            }

            if (needed == part.hidden)
                SetHidden(ref part, !needed);
        }

        private static bool Needed(View v, Vector3 center, float radius, float threshold)
        {
            Vector3 d = center - v.position;
            float z = Vector3.Dot(d, v.forward);
            float x = Mathf.Abs(Vector3.Dot(d, v.right));
            float y = Mathf.Abs(Vector3.Dot(d, v.up));

            if (v.orthographic)
            {
                if (x > v.halfWidth + radius || y > v.halfHeight + radius) return false;
                return radius * v.pixelsPerUnit >= threshold;
            }

            float dist = d.magnitude;
            if (dist <= radius) return true;       // camera inside or touching it
            if (z < -radius) return false;          // behind the camera

            // Outside the widened view pyramid (by more than the radius)?
            if (x > z * v.tanX + radius * v.secX) return false;
            if (y > z * v.tanY + radius * v.secY) return false;

            return radius / dist * v.pixelsPerUnit >= threshold;
        }

        private static void SetHidden(ref Part part, bool hidden)
        {
            part.hidden = hidden;
            foreach (Renderer r in part.renderers)
            {
                if (r != null) r.forceRenderingOff = hidden;
            }
        }
    }
}
