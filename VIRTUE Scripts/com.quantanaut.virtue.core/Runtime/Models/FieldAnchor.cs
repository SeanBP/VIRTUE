using UnityEngine;

namespace VirtueCore.Models
{
    // A named line's place inside a line field part (ModelGeometry.
    // MakeLineField): its rod, never drawn, carries its name tag. The explode
    // slider moves it to home times the spread, as the shader moves the line
    // (ModelGeometry.SpreadGlowField).
    public sealed class FieldAnchor : MonoBehaviour
    {
        public Vector3 home;
    }
}
