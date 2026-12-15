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
        }

        private void OnDisable()
        {
            active = Mathf.Max(0, active - 1);
            EventMaterials.ModelsHideEvents = active > 0;
        }

        // Marks `model` as solid (once).
        public static void Mark(GameObject model)
        {
            if (model != null && model.GetComponent<SolidModel>() == null) model.AddComponent<SolidModel>();
        }
    }
}
