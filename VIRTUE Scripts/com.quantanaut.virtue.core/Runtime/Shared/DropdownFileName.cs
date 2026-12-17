using TMPro;
using UnityEngine;

namespace VirtueCore.Shared
{
    // Shows just the file's name in a model or event dropdown's field: its
    // entries are paths ("Particle Physics/CERN/LHC/ATLAS"), which the file
    // browser (or VR's open list) uses, but which are too long for the field.
    // TMP_Dropdown writes the whole entry there whenever the selection
    // changes, so it's shortened afterwards, before the frame is drawn.
    [DisallowMultipleComponent]
    public sealed class DropdownFileName : MonoBehaviour
    {
        private TMP_Dropdown dropdown;

        public static void Attach(TMP_Dropdown dropdown)
        {
            if (dropdown == null || dropdown.GetComponent<DropdownFileName>() != null) return;
            dropdown.gameObject.AddComponent<DropdownFileName>().dropdown = dropdown;
        }

        private void LateUpdate()
        {
            if (dropdown == null) return;
            Shorten(dropdown.captionText);
            Shorten(dropdown.placeholder as TMP_Text);   // a hidden file's name (FileSelection.ShowUnlisted)
        }

        private static void Shorten(TMP_Text text)
        {
            if (text == null || string.IsNullOrEmpty(text.text)) return;
            int slash = text.text.LastIndexOf('/');
            if (slash >= 0) text.text = text.text.Substring(slash + 1);
        }
    }
}
