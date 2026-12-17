using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace VirtueCore.Shared
{
    // TMP_Dropdown only reports a change of value, so picking the entry that
    // is already selected does nothing. This watches the dropdown's list
    // while it's open and reports a pick of the current entry, so the file
    // it names can be reloaded.
    //
    // The dropdown builds a new list each time it opens and gives every item
    // a Toggle listener that sets the value; a second listener is added here
    // to each item once the list exists. It runs after the dropdown's own, so
    // by then a pick of a different entry has already changed the value.
    [DisallowMultipleComponent]
    public class DropdownReselect : MonoBehaviour
    {
        public event Action<int> Reselected;

        private TMP_Dropdown dropdown;
        private readonly HashSet<GameObject> hookedLists = new HashSet<GameObject>();

        // Adds the watcher to a dropdown (once) and subscribes onReselected.
        public static DropdownReselect Attach(TMP_Dropdown dropdown, Action<int> onReselected)
        {
            if (dropdown == null) return null;

            DropdownReselect watcher = dropdown.GetComponent<DropdownReselect>();
            if (watcher == null)
                watcher = dropdown.gameObject.AddComponent<DropdownReselect>();
            watcher.Reselected += onReselected;
            DropdownFileName.Attach(dropdown);   // the file dropdowns: names without folders
            return watcher;
        }

        private void Awake()
        {
            dropdown = GetComponent<TMP_Dropdown>();
        }

        // The list is created when the dropdown is clicked open (in the
        // EventSystem's Update), so it's hooked here the same frame, before
        // any item in it can be clicked.
        private void LateUpdate()
        {
            if (dropdown == null || !dropdown.IsExpanded || dropdown.template == null)
                return;

            Transform listParent = dropdown.template.parent;
            if (listParent == null) return;

            for (int i = 0; i < listParent.childCount; i++)
            {
                Transform child = listParent.GetChild(i);
                if (child == dropdown.template || child.name != "Dropdown List")
                    continue;
                if (hookedLists.Contains(child.gameObject))
                    continue;

                hookedLists.RemoveWhere(list => list == null);
                hookedLists.Add(child.gameObject);

                int valueAtOpen = dropdown.value;
                // Active items only: the list's copy of the item template is
                // inactive.
                foreach (Toggle toggle in child.GetComponentsInChildren<Toggle>())
                {
                    Toggle item = toggle;
                    item.onValueChanged.AddListener(_ => OnItemPicked(item, valueAtOpen));
                }
            }
        }

        private void OnItemPicked(Toggle item, int valueAtOpen)
        {
            // Same index the dropdown uses: the item's position among the
            // list content's children, after the template.
            int index = item.transform.GetSiblingIndex() - 1;
            if (index >= 0 && index == valueAtOpen && dropdown.value == valueAtOpen)
                Reselected?.Invoke(index);
        }
    }
}
