using UnityEngine;

namespace VirtueCore.Models
{
    // Marks a 3D model object's part (ModelGeometry.MakeModel): it has no
    // renderer of its own to fade (its model, under it, has TriLib's many),
    // so a tour scene shows or hides it whole instead (ComponentMakerBase).
    public sealed class ModelObject : MonoBehaviour
    {
    }
}
