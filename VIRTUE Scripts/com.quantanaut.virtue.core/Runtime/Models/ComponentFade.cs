using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

namespace VirtueCore.Models
{
    // Fades a model's components (and their outline lines) to new alphas for
    // a tour scene.
    //
    // What keeps tour camera moves smooth:
    //  * Fully transparent parts and lines have their renderers switched OFF.
    //    Unity still draws a material at alpha 0, so a tour model with most
    //    parts hidden used to draw every one of them (and up to 12 outline
    //    lines each) every frame -- a cost that depended on what was in view,
    //    which is why some transitions stuttered and others didn't. They're
    //    switched back on when they fade in.
    //  * Each part's renderer, material and lines are looked up once per
    //    model (the Cache), not every frame -- and so are their current
    //    alphas and on/off states, which the cache then keeps up to date as
    //    it changes them. Working out which parts a scene changes is then
    //    plain array work, done in the first frame of the scene change, so
    //    the fades start together with the camera move. (Reading those
    //    values back from Unity for every part, spread over frames, took
    //    longer than the whole camera move on phones with the large tour
    //    models, so lines only appeared once the camera had arrived.)
    //  * Only parts (and lines) whose alpha actually changes are animated;
    //    those are updated every frame, so fades stay smooth.
    //  * The one-off pass over every part (building the cache) is spread
    //    over frames within a small time budget.
    //
    // Anything that changes these parts' alphas or renderer on/off states
    // other than through Fade must drop the cache (set it to null), so the
    // next fade rebuilds it from the parts as they actually are.
    public static class ComponentFade
    {
        public const float DefaultFrameBudgetMs = 1.5f;
        private const int MinPartsPerFrame = 50;

        // On/off state of a part's renderer or of its lines.
        private const sbyte StateOff = 0, StateOn = 1, StateUnknown = -1;

        // Per-model lookups. Rebuilt when the part list is replaced (a new
        // model) or grows.
        public sealed class Cache
        {
            internal List<GameObject> source;
            internal int sourceCount;
            internal Renderer[] renderers;
            internal Material[] materials;
            internal LineRenderer[][] lines;

            // Current values, as last read or written.
            internal float[] meshAlpha;
            internal float[][] lineAlpha;
            internal sbyte[] meshState;
            internal sbyte[] lineState;   // all of a part's lines together

            public bool Matches(List<GameObject> parts)
            {
                return parts != null && ReferenceEquals(parts, source) && parts.Count == sourceCount;
            }
        }

        // Builds the cache for `parts` (spread over frames), storing it with
        // `store` once complete.
        // `progress`, if given, hears the share done (0..1) at each pause.
        public static IEnumerator BuildCache(List<GameObject> parts, System.Action<Cache> store,
                                             float frameBudgetMs = DefaultFrameBudgetMs,
                                             System.Action<float> progress = null)
        {
            int count = parts.Count;
            Cache cache = new Cache
            {
                source = parts,
                sourceCount = count,
                renderers = new Renderer[count],
                materials = new Material[count],
                lines = new LineRenderer[count][],
                meshAlpha = new float[count],
                lineAlpha = new float[count][],
                meshState = new sbyte[count],
                lineState = new sbyte[count]
            };

            Stopwatch watch = Stopwatch.StartNew();
            int done = 0;
            for (int i = 0; i < count; i++)
            {
                GameObject part = parts[i];
                LineRenderer[] partLines;
                if (part != null)
                {
                    Renderer renderer = part.GetComponent<Renderer>();
                    cache.renderers[i] = renderer;
                    // .material: the renderer's own instance (made once), so
                    // changing alpha never touches a material shared with
                    // other parts.
                    Material material = renderer != null ? renderer.material : null;
                    cache.materials[i] = material;
                    if (material != null) cache.meshAlpha[i] = material.color.a;
                    cache.meshState[i] = renderer == null ? StateUnknown
                                       : renderer.enabled ? StateOn : StateOff;
                    // (outlines: a line part's own LineRenderer is its
                    // mesh, faded by its material above)
                    partLines = System.Array.FindAll(part.GetComponentsInChildren<LineRenderer>(true),
                        l => l.gameObject != part);
                }
                else
                {
                    partLines = new LineRenderer[0];
                    cache.meshState[i] = StateUnknown;
                }

                cache.lines[i] = partLines;
                float[] alphas = new float[partLines.Length];
                for (int j = 0; j < partLines.Length; j++)
                    if (partLines[j] != null) alphas[j] = partLines[j].startColor.a;
                cache.lineAlpha[i] = alphas;
                // Lines may be in mixed states; the first SetLines call
                // settles them.
                cache.lineState[i] = StateUnknown;

                if (++done >= MinPartsPerFrame && watch.Elapsed.TotalMilliseconds > frameBudgetMs)
                {
                    progress?.Invoke((float)(i + 1) / count);
                    yield return null;
                    watch.Restart();
                    done = 0;
                }
            }

            store(cache);
        }

        // Fades every part i to meshTargets[i] (its material alpha) and
        // lineTargets[i] (its lines' alpha) over `duration` seconds, from
        // whatever alphas the parts have now.
        public static IEnumerator Fade(Cache cache, float[] meshTargets, float[] lineTargets, float duration,
                                       float frameBudgetMs = DefaultFrameBudgetMs)
        {
            int count = cache.sourceCount;

            // 1. Starting alphas and which parts change -- from the cache, so
            //    this is quick enough for every part in one frame. Parts
            //    already at an alpha of 0 that stay there are switched off on
            //    the way.
            List<int> changing = new List<int>();
            float[] meshStart = new float[count];
            float[][] lineStart = new float[count][];

            for (int i = 0; i < count; i++)
            {
                bool changes = false;

                if (cache.materials[i] != null)
                {
                    meshStart[i] = cache.meshAlpha[i];
                    if (!Mathf.Approximately(meshStart[i], meshTargets[i]))
                        changes = true;
                    else if (meshTargets[i] <= 0f)
                        SetMesh(cache, i, false);
                }

                float[] alphas = cache.lineAlpha[i];
                float[] starts = (float[])alphas.Clone();
                bool linesChange = false;
                for (int j = 0; j < starts.Length; j++)
                {
                    if (cache.lines[i][j] != null && !Mathf.Approximately(starts[j], lineTargets[i]))
                        linesChange = true;
                }
                if (linesChange)
                    changes = true;
                else if (lineTargets[i] <= 0f)
                    SetLines(cache, i, false);
                lineStart[i] = starts;

                if (changes) changing.Add(i);
            }

            if (changing.Count == 0)
                yield break;

            // 2. Anything fading in has to be drawn from the start.
            foreach (int i in changing)
            {
                if (meshTargets[i] > 0f && cache.materials[i] != null)
                    SetMesh(cache, i, true);

                if (lineTargets[i] > 0f)
                    SetLines(cache, i, true);
            }

            // 3. Animate every changing part every frame.
            float fadeStart = Time.time;
            while (true)
            {
                // A recording being rendered drives these colours itself.
                if (VirtueCore.Recording.RecordingHooks.Rendering)
                {
                    yield return null;
                    continue;
                }

                float s =duration > 0f ? Mathf.Clamp01((Time.time - fadeStart) / duration) : 1f;

                foreach (int i in changing)
                    Apply(cache, i, meshStart[i], meshTargets[i], lineStart[i], lineTargets[i], s);

                if (s >= 1f)
                    break;
                yield return null;
            }

            // 4. Faded all the way out: stop drawing them.
            foreach (int i in changing)
            {
                if (meshTargets[i] <= 0f)
                    SetMesh(cache, i, false);

                if (lineTargets[i] <= 0f)
                    SetLines(cache, i, false);
            }
        }

        private static void Apply(Cache cache, int i, float meshStart, float meshTarget,
                                  float[] lineStarts, float lineTarget, float s)
        {
            Material material = cache.materials[i];
            if (material != null && !Mathf.Approximately(meshStart, meshTarget))
            {
                float a = Mathf.Lerp(meshStart, meshTarget, s);
                Color c = material.color;
                c.a = a;
                material.color = c;
                cache.meshAlpha[i] = a;
                VirtueCore.Recording.RecordingHooks.NotifyColorChanged(cache.renderers[i]);
            }

            LineRenderer[] partLines = cache.lines[i];
            float[] alphas = cache.lineAlpha[i];
            for (int j = 0; j < partLines.Length; j++)
            {
                LineRenderer line = partLines[j];
                if (line == null || Mathf.Approximately(lineStarts[j], lineTarget)) continue;

                float a = Mathf.Lerp(lineStarts[j], lineTarget, s);
                Color sc = line.startColor;
                Color ec = line.endColor;
                sc.a = a;
                ec.a = a;
                line.startColor = sc;
                line.endColor = ec;
                alphas[j] = a;
                VirtueCore.Recording.RecordingHooks.NotifyColorChanged(line);
            }
        }

        private static void SetMesh(Cache cache, int i, bool enabled)
        {
            sbyte want = enabled ? StateOn : StateOff;
            if (cache.meshState[i] == want) return;

            Renderer renderer = cache.renderers[i];
            if (renderer == null) return;
            if (renderer.enabled != enabled) renderer.enabled = enabled;
            cache.meshState[i] = want;
        }

        private static void SetLines(Cache cache, int i, bool enabled)
        {
            sbyte want = enabled ? StateOn : StateOff;
            if (cache.lineState[i] == want) return;

            foreach (LineRenderer line in cache.lines[i])
            {
                if (line != null && line.enabled != enabled)
                    line.enabled = enabled;
            }
            cache.lineState[i] = want;
        }
    }
}
