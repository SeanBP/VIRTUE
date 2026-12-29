using System;
using UnityEngine;

namespace VirtueCore.Recording
{
    // Renders a camera's view off-screen for screenshots and video frames:
    // the HUD (if shown) but no menus or cursor, the VIRTUE logo in the
    // bottom-right corner, at Width x Height (SetSize; the window's shape,
    // SizeFor). The view is drawn at twice that size with anti-aliasing and
    // scaled down, so thin outlines and tracks come out smooth.
    public sealed class FrameCapture : IDisposable
    {
        // The frame's short side, and the most its long side may be (H.264).
        public const int ShortSide = 1080, MaxLongSide = 4096;

        public int Width { get; private set; } = 1920;
        public int Height { get; private set; } = ShortSide;

        // The logo's height and its margin from the bottom-right corner, as
        // fractions of the frame's short side (its height in a 16:9 frame).
        public const float LogoHeight = 0.065f, LogoMargin = 0.025f;

        // A frame of the window's shape: the short side ShortSide and the
        // long side in proportion, both even (video encoders need even
        // sizes). A window so long and thin that the long side would pass
        // MaxLongSide keeps its shape: the long side is MaxLongSide and the
        // short side shrinks to match.
        public static Vector2Int SizeFor(int windowWidth, int windowHeight)
        {
            if (windowWidth <= 0 || windowHeight <= 0) return new Vector2Int(1920, ShortSide);
            bool wide = windowWidth >= windowHeight;
            float ratio = wide ? windowWidth / (float)windowHeight : windowHeight / (float)windowWidth;
            int shortSide = ShortSide;
            int longSide = 2 * Mathf.RoundToInt(ShortSide * ratio / 2f);
            if (longSide > MaxLongSide)
            {
                longSide = MaxLongSide;
                shortSide = Mathf.Max(2, 2 * Mathf.RoundToInt(MaxLongSide / ratio / 2f));
            }
            return wide ? new Vector2Int(longSide, shortSide) : new Vector2Int(shortSide, longSide);
        }

        // The size of the frames from now on (the render targets are made
        // again when it changes).
        public void SetSize(Vector2Int size)
        {
            if (size.x == Width && size.y == Height) return;
            ReleaseTargets();
            Width = size.x;
            Height = size.y;
        }
        private const int Supersample = 2;

        private readonly Texture2D logo;
        private RenderTexture large, output;

        // Off for images that mustn't carry the logo (press releases,
        // figures in papers).
        public bool ShowLogo { get; set; } = true;

        // Drawn over the view when attached (see HudLayer).
        public HudLayer Hud { get; set; }
        private Texture2D readback;
        private byte[] pixels;

        public FrameCapture(Texture2D logo)
        {
            this.logo = logo;
        }

        // The frame as RGBA bytes, bottom row first (Unity's order). The
        // array is reused by the next call.
        public byte[] Render(Camera camera)
        {
            EnsureTargets();

            RenderTexture previousTarget = camera.targetTexture;
            camera.targetTexture = large;
            camera.aspect = (float)Width / Height;
            camera.Render();
            camera.targetTexture = previousTarget;
            camera.ResetAspect();

            Graphics.Blit(large, output);
            if (Hud != null) Hud.RenderOnto(output);

            RenderTexture previousActive = RenderTexture.active;
            RenderTexture.active = output;
            DrawLogo();
            readback.ReadPixels(new Rect(0, 0, Width, Height), 0, 0, false);
            RenderTexture.active = previousActive;

            readback.GetRawTextureData<byte>().CopyTo(pixels);
            // The camera clears to a transparent background and the
            // see-through parts don't write alpha, so the frame's alpha is
            // meaningless (mostly 0): make it opaque, or PNGs would be blank.
            for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            return pixels;
        }

        private void DrawLogo()
        {
            if (logo == null || !ShowLogo) return;
            int shortSide = Mathf.Min(Width, Height);
            float h = shortSide * LogoHeight;
            float w = h * logo.width / logo.height;
            float margin = shortSide * LogoMargin;
            GL.PushMatrix();
            GL.LoadPixelMatrix(0, Width, Height, 0);
            Graphics.DrawTexture(new Rect(Width - margin - w, Height - margin - h, w, h), logo);
            GL.PopMatrix();
        }

        private void EnsureTargets()
        {
            if (large == null)
            {
                large = new RenderTexture(Width * Supersample, Height * Supersample, 24, RenderTextureFormat.ARGB32)
                {
                    antiAliasing = 2,
                    name = "Recorder Frame (large)"
                };
                large.Create();
            }
            if (output == null)
            {
                output = new RenderTexture(Width, Height, 0, RenderTextureFormat.ARGB32)
                {
                    filterMode = FilterMode.Bilinear,
                    name = "Recorder Frame"
                };
                output.Create();
            }
            if (readback == null)
            {
                readback = new Texture2D(Width, Height, TextureFormat.RGBA32, false);
                pixels = new byte[Width * Height * 4];
            }
        }

        public void Dispose() => ReleaseTargets();

        private void ReleaseTargets()
        {
            if (large != null) { large.Release(); UnityEngine.Object.Destroy(large); large = null; }
            if (output != null) { output.Release(); UnityEngine.Object.Destroy(output); output = null; }
            if (readback != null) { UnityEngine.Object.Destroy(readback); readback = null; }
            pixels = null;
        }
    }
}
