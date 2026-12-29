using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace VirtueCore.Recording
{
    // Draws the HUD (detector and event titles, the clock, the colour bar)
    // and the tour's text box into screenshots and video frames. The HUD lives in the screen overlay
    // canvas, which the scene camera never draws, so for a capture its
    // objects are moved (Attach) into a canvas of their own drawn by a
    // hidden camera straight over the frame, laid out as on a screen of the
    // frame's shape (the screen canvas's scaling), and moved back afterwards
    // (Detach). Whatever the HUD shows --
    // or nothing, if the user has hidden it -- is what's captured.
    public sealed class HudLayer : IDisposable
    {
        private struct Home
        {
            public RectTransform item;
            public Transform parent;
            public int sibling;
        }

        private readonly List<RectTransform> items = new List<RectTransform>();
        private readonly CanvasScaler sourceScaler;
        private readonly List<Home> homes = new List<Home>();
        private GameObject canvasObject;
        private Canvas canvas;
        private Camera uiCamera;

        public bool Attached { get; private set; }

        public HudLayer(IEnumerable<GameObject> hud)
        {
            foreach (GameObject go in hud)
            {
                if (go == null) continue;
                RectTransform rt = go.transform as RectTransform;
                if (rt != null) items.Add(rt);
                if (sourceScaler == null)
                {
                    Canvas parentCanvas = go.GetComponentInParent<Canvas>(true);
                    if (parentCanvas != null)
                        sourceScaler = parentCanvas.rootCanvas.GetComponent<CanvasScaler>();
                }
            }
        }

        public IEnumerable<RectTransform> Items => items;

        public void Attach()
        {
            if (Attached || items.Count == 0) return;
            EnsureCanvas();
            homes.Clear();
            foreach (RectTransform item in items)
            {
                if (item == null) continue;
                homes.Add(new Home { item = item, parent = item.parent, sibling = item.GetSiblingIndex() });
                item.SetParent(canvas.transform, false);
            }
            Attached = true;
        }

        public void Detach()
        {
            if (!Attached) return;
            foreach (Home h in homes)
            {
                if (h.item == null || h.parent == null) continue;
                h.item.SetParent(h.parent, false);
                h.item.SetSiblingIndex(h.sibling);
            }
            homes.Clear();
            Attached = false;
        }

        // Draws the HUD over `target` (already holding the frame).
        public void RenderOnto(RenderTexture target)
        {
            if (!Attached) return;
            uiCamera.targetTexture = target;
            Canvas.ForceUpdateCanvases();
            uiCamera.Render();
            uiCamera.targetTexture = null;
        }

        private void EnsureCanvas()
        {
            if (canvasObject != null) return;

            int layer = items.Count > 0 ? items[0].gameObject.layer : 5;
            int mask = 0;
            foreach (RectTransform item in items)
                foreach (Transform t in item.GetComponentsInChildren<Transform>(true))
                    mask |= 1 << t.gameObject.layer;

            var cameraObject = new GameObject("Recorder HUD Camera");
            cameraObject.transform.position = new Vector3(0f, -100000f, 0f);   // nowhere near the scene
            uiCamera = cameraObject.AddComponent<Camera>();
            uiCamera.enabled = false;
            uiCamera.clearFlags = CameraClearFlags.Nothing;   // draw over the frame
            uiCamera.cullingMask = mask;
            uiCamera.orthographic = true;
            uiCamera.nearClipPlane = 0.1f;
            uiCamera.farClipPlane = 10f;
            uiCamera.allowHDR = false;
            uiCamera.allowMSAA = false;

            canvasObject = new GameObject("Recorder HUD Canvas", typeof(RectTransform));
            canvasObject.layer = layer;
            canvas = canvasObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = uiCamera;
            canvas.planeDistance = 1f;
            CanvasScaler scaler = canvasObject.AddComponent<CanvasScaler>();
            if (sourceScaler != null)
            {
                scaler.uiScaleMode = sourceScaler.uiScaleMode;
                scaler.referenceResolution = sourceScaler.referenceResolution;
                scaler.screenMatchMode = sourceScaler.screenMatchMode;
                scaler.matchWidthOrHeight = sourceScaler.matchWidthOrHeight;
                scaler.scaleFactor = sourceScaler.scaleFactor;
                scaler.referencePixelsPerUnit = sourceScaler.referencePixelsPerUnit;
            }
        }

        public void Dispose()
        {
            Detach();
            if (canvasObject != null) UnityEngine.Object.Destroy(canvasObject);
            if (uiCamera != null) UnityEngine.Object.Destroy(uiCamera.gameObject);
        }
    }
}
