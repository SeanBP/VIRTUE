using System;
using UnityEngine;

namespace VirtueCore.Recording
{
    // Renders a camera's view off-screen for screenshots and video frames:
    // the HUD (if shown) but no menus or cursor, the VIRTUE logo in the
    // bottom-right corner, at Width x Height. The view is drawn
    // at twice that size with anti-aliasing and scaled down, so thin
    // outlines and tracks come out smooth.
    public sealed class FrameCapture : IDisposable
    {
        public const int Width = 1920, Height = 1080;

        // The logo's height and its margin from the bottom-right corner, as
        // fractions of the frame height.
        public const float LogoHeight = 0.065f, LogoMargin = 0.025f;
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
            float h = Height * LogoHeight;
            float w = h * logo.width / logo.height;
            float margin = Height * LogoMargin;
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

        public void Dispose()
        {
            if (large != null) { large.Release(); UnityEngine.Object.Destroy(large); large = null; }
            if (output != null) { output.Release(); UnityEngine.Object.Destroy(output); output = null; }
            if (readback != null) { UnityEngine.Object.Destroy(readback); readback = null; }
        }
    }
}
