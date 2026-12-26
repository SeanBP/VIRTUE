using UnityEngine;

namespace VirtueCore.Shared
{
    // Marks a model as solid: FBX models (the scene's own, such as the ePIC
    // IP6 Menagerie, and FBX files the user uploads) are walls, magnets and
    // cut-away detectors rather than see-through layers. While any solid
    // model is active, event objects are hidden behind it like behind any
    // solid object (EventMaterials.ModelsHideEvents); otherwise events draw
    // on top of the model as usual.
    public class SolidModel : MonoBehaviour
    {
        private static int active;

        private void OnEnable()
        {
            active++;
            EventMaterials.ModelsHideEvents = true;
            // (still hiding the event objects of draw order bands, which
            // reset the depth; nothing is made until a file uses a band)
            EventMaterials.AddSolidModel(gameObject);
        }

        private void OnDisable()
        {
            active = Mathf.Max(0, active - 1);
            EventMaterials.ModelsHideEvents = active > 0;
        }

#if VIRTUE_DEV
        // (DEV: VIRTUE_DEV_SOLID_CUBE="x,y,z,size" (display metres) adds a
        // grey solid cube standing in for an FBX, to check that event
        // objects behind a solid model stay hidden, draw order bands too)
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void DevCube()
        {
            string spec = System.Environment.GetEnvironmentVariable("VIRTUE_DEV_SOLID_CUBE");
            if (string.IsNullOrEmpty(spec)) return;
            string[] p = spec.Split(',');
            if (p.Length != 4) return;
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            var at = new Vector3(float.Parse(p[0], ci), float.Parse(p[1], ci), float.Parse(p[2], ci));
            GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = "DEV Solid Cube";
            Object.Destroy(cube.GetComponent<Collider>());
            cube.transform.localScale = Vector3.one * float.Parse(p[3], ci);
            cube.transform.position = at;
            Object.DontDestroyOnLoad(cube);
            var r = cube.GetComponent<MeshRenderer>();
            r.material.color = new Color(0.45f, 0.45f, 0.5f, 1f);
            WorldOrigin.Register(cube.transform, at);
            Mark(cube);
            Debug.Log("[DevCube] solid cube at " + at + ", size " + p[3]);
        }
#endif

        // Marks `model` as solid (once).
        public static void Mark(GameObject model)
        {
            if (model != null && model.GetComponent<SolidModel>() == null) model.AddComponent<SolidModel>();
        }
    }
}
