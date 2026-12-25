using UnityEngine;

namespace VirtueCore.Models
{
    // Each piece's own alpha in a part built as one mesh of many (a glow
    // field, a line field: ModelGeometry.MakeGlowField, MakeLineField), so a
    // tour can show, hide and fade them one by one, by their tags, as it does
    // separate parts: drawing never depends on how the pieces are tagged.
    //
    // A small texture holds two numbers per piece, the alpha a fade starts
    // from and the one it goes to; the shader (ModelGlow, LineField) blends
    // them by _PieceFade, the share of the fade done. A fade writes the
    // texture once and then moves one number a frame. Pieces at 0 aren't
    // drawn. Without this component the shaders' texture is white: every
    // piece fully shown.
    public sealed class PieceStates : MonoBehaviour
    {
        private int count;
        private Texture2D texture;
        private Color[] texels;
        private float[] from, to;
        private float started, duration;
        private bool fading;
        private Renderer owner;

        private static readonly int StateId = Shader.PropertyToID("_PieceState");
        private static readonly int FadeId = Shader.PropertyToID("_PieceFade");

        public int Count => count;

        public static PieceStates For(GameObject part, int pieces)
        {
            PieceStates s = part.GetComponent<PieceStates>();
            if (s == null) s = part.AddComponent<PieceStates>();
            s.Prepare(pieces);
            return s;
        }

        private void Prepare(int pieces)
        {
            if (count == pieces && texture != null) return;
            count = pieces;
            int width = Mathf.Min(Mathf.Max(pieces, 1), 2048);
            int height = Mathf.Max(1, (pieces + width - 1) / width);
            if (texture != null) Destroy(texture);
            texture = new Texture2D(width, height, TextureFormat.RGHalf, false, true)
            {
                name = "Piece States",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            texels = new Color[width * height];
            from = new float[pieces];
            to = new float[pieces];
            for (int i = 0; i < pieces; i++) from[i] = to[i] = 1f;
            Upload(1f);
        }

        // The alpha each piece shows now (between a fade's ends).
        public float Now(int piece)
        {
            float f = Share();
            return Mathf.Lerp(from[piece], to[piece], f);
        }

        // Fades every piece i to targets[i] (0 hidden to 1 its own colour's
        // alpha) over `seconds`, from where each is now; at once if 0.
        public void FadeTo(float[] targets, float seconds)
        {
            float f = Share();
            bool changes = false;
            for (int i = 0; i < count; i++)
            {
                float now = Mathf.Lerp(from[i], to[i], f);
                float target = i < targets.Length ? Mathf.Clamp01(targets[i]) : 1f;
                from[i] = now;
                to[i] = target;
                changes |= !Mathf.Approximately(now, target);
            }
            duration = Mathf.Max(seconds, 0f);
            started = Time.unscaledTime;
            fading = changes && duration > 0f;
            Upload(fading ? 0f : 1f);
        }

        private float Share() => !fading ? 1f : Mathf.Clamp01((Time.unscaledTime - started) / duration);

        private void Upload(float share)
        {
            for (int i = 0; i < count; i++) texels[i] = new Color(from[i], to[i], 0f, 0f);
            texture.SetPixels(texels);
            texture.Apply(false, false);
            Bind(share);
        }

        // (onto the renderer's material as it is now: a tour fade gives the
        // part its own copy, ComponentFade)
        private void Bind(float share)
        {
            if (owner == null) owner = GetComponent<Renderer>();
            Material m = owner != null ? owner.sharedMaterial : null;
            if (m == null) return;
            m.SetTexture(StateId, texture);
            m.SetFloat(FadeId, share);
        }

        private void Update()
        {
            if (!fading) return;
            float f = Share();
            Bind(f);
            if (f >= 1f) fading = false;
        }

        private void OnDestroy()
        {
            if (texture != null) Destroy(texture);
        }
    }
}
