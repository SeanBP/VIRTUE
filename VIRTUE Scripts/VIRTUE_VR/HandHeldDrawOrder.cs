using UnityEngine;
using UnityEngine.SceneManagement;
using VirtueCore.Shared;

// Events draw depth-tested among themselves, after a depth reset that lets
// them show through every model (RenderOrder, EventMaterials). The controller
// models, the menus on the left controller and the HUD canvas on the camera
// were all drawn before that, so an event in front of the user covered them.
// After each scene loads, everything under the controllers and the camera is
// moved to draw after every event:
//  - canvases and renderers get RenderOrder.HandHeldSortingOrder added to
//    their sorting order (so their order among themselves is kept);
//  - materials in the opaque range (the controller models) are copied into
//    the transparent range, because Unity draws opaque queues before every
//    transparent one, whatever the sorting order.
// They still write and test depth, so a solid event really in front of a
// controller still hides it. Done in code so the scene file stays untouched.
// Anything already sorted above (the ray line at 30001, an open dropdown list
// at 30000) is left alone.
public static class HandHeldDrawOrder
{
    static readonly string[] HandNames = { "LeftController", "RightController" };
    const int HandHeldQueue = RenderOrder.EventQueue + 100;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Init()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        SceneManager.sceneLoaded += OnSceneLoaded;
        Apply();
    }

    static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        Apply();
    }

    static void Apply()
    {
        var all = Object.FindObjectsByType<Transform>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        foreach (var t in all)
        {
            if (System.Array.IndexOf(HandNames, t.name) >= 0) Lift(t);
        }
        if (Camera.main != null) Lift(Camera.main.transform);
    }

    static int Raise(int order)
    {
        int top = RenderOrder.HandHeldSortingOrder;
        if (order >= top) return order;
        return top + Mathf.Max(order, 0);
    }

    static void Lift(Transform root)
    {
        foreach (var canvas in root.GetComponentsInChildren<Canvas>(true))
        {
            // Nested canvases without overrideSorting follow their root.
            bool ownsSorting = canvas.overrideSorting
                || canvas.transform.parent == null
                || canvas.transform.parent.GetComponentInParent<Canvas>(true) == null;
            if (ownsSorting) canvas.sortingOrder = Raise(canvas.sortingOrder);
        }

        foreach (var r in root.GetComponentsInChildren<Renderer>(true))
        {
            int raised = Raise(r.sortingOrder);
            if (raised == r.sortingOrder) continue;
            r.sortingOrder = raised;

            bool opaque = false;
            foreach (var m in r.sharedMaterials)
                if (m != null && m.renderQueue <= 2500) opaque = true;
            if (!opaque) continue;

            // Per-renderer copies, so shared material assets are untouched.
            var mats = r.materials;
            foreach (var m in mats)
                if (m != null && m.renderQueue <= 2500) m.renderQueue = HandHeldQueue;
            r.materials = mats;
        }
    }
}
