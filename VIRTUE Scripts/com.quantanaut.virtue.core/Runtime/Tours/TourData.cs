using System.Collections.Generic;

namespace VirtueCore.Tours
{
    [System.Serializable]
    public class TourHeader
    {
        public string model_file;
        public string events_file;
        public string version;

        // Tours before 3.3.0 gave camera positions in Unity's own (left-handed)
        // world coordinates; from 3.3.0 they are right-handed file coordinates
        // like model and event files (x mirrored into Unity's world). Older
        // tours are still read as they were written.
        public bool UsesUnityCoordinates =>
            version == "3.2.0" || version == "3.2.1" || version == "3.2.2";
    }

    [System.Serializable]
    public class TourText
    {
        public string title = "";
        public string body = "";
    }

    [System.Serializable]
    public class CameraSettings
    {
        // In file coordinates: right-handed, the same frame as the model and
        // event files (pre-3.3.0 tours: Unity's world coordinates, see
        // TourHeader.UsesUnityCoordinates). Read them through WorldPosition /
        // WorldFocus. Missing: VIRTUE's default view, from Unity (10, 0, 0)
        // toward the origin.
        public float[] position;
        public float[] focus;

        public static readonly UnityEngine.Vector3 DefaultWorldPosition = new UnityEngine.Vector3(10f, 0f, 0f);

        public UnityEngine.Vector3 WorldPosition(TourHeader header) => ToWorld(position, DefaultWorldPosition, header);
        public UnityEngine.Vector3 WorldFocus(TourHeader header) => ToWorld(focus, UnityEngine.Vector3.zero, header);

        private static UnityEngine.Vector3 ToWorld(float[] v, UnityEngine.Vector3 fallback, TourHeader header)
        {
            if (v == null || v.Length < 3)
                return fallback;
            bool unityCoordinates = header != null && header.UsesUnityCoordinates;
            return new UnityEngine.Vector3(unityCoordinates ? v[0] : -v[0], v[1], v[2]);
        }

        // Optional: "orthographic" (or "ortho") shows the scene with an
        // orthographic camera, looking from position toward focus, once the
        // camera has arrived; anything else (or nothing) is perspective.
        public string projection = "perspective";

        public bool IsOrthographic
        {
            get
            {
                string p = projection == null ? "" : projection.Trim().ToLowerInvariant();
                return p == "orthographic" || p == "ortho";
            }
        }

        // Orthographic zoom for this scene, sized from the camera's distance
        // to its focus the same way the Front/Side/Top views size it from
        // their distance to the origin.
        public float OrthographicSize(UnityEngine.Vector3 cameraPosition, UnityEngine.Vector3 focusPosition)
        {
            return UnityEngine.Mathf.Max(UnityEngine.Vector3.Distance(cameraPosition, focusPosition), 0.2f) / 3f;
        }
    }

    [System.Serializable]
    public class EventSettings
    {
        public int index = -1;
        public float time_before = 10f;
        public float speed = 5f;
    }

    [System.Serializable]
    public class ModelSettings
    {
        public bool all_components = false;
        public List<int> components = new List<int>();
        public List<int> lines_active = new List<int>();
    }

    [System.Serializable]
    public class TourScene
    {
        public ModelSettings model_settings = new ModelSettings();
        public EventSettings event_settings = new EventSettings();
        public CameraSettings camera_settings = new CameraSettings();
        public TourText text = new TourText();
    }

    [System.Serializable]
    public class TourFile
    {
        public TourHeader header;
        public List<TourScene> scenes;
    }
}
