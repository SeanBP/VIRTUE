using UnityEngine;

namespace VirtueCore.Models
{
    // Marks a part seen from one side only (a triangle): Cutaway leaves its
    // back face hidden while the cutaway plane goes through it, as a flat
    // face has no inside to show.
    public sealed class OneSided : MonoBehaviour
    {
    }
}
