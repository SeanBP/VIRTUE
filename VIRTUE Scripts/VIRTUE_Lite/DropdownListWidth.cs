using TMPro;
using UnityEngine;

// Added to each dropdown at startup (MenuDropdownLayout): widens the open
// list (the dropdown's template) to fit its longest name, keeping the list's
// right edge where the scene put it, since the lists open to the left of
// their fields. Rechecked whenever the options change (files are listed
// after startup and again on refresh); never narrower than the scene's width
// and never wider than MaxWidth.
[RequireComponent(typeof(TMP_Dropdown))]
public class DropdownListWidth : MonoBehaviour
{
    private const float MaxWidth = 450f;

    private TMP_Dropdown dropdown;
    private float sceneWidth = -1f;
    private int lastSignature;

    void Awake()
    {
        dropdown = GetComponent<TMP_Dropdown>();
    }

    void LateUpdate()
    {
        if (dropdown == null || dropdown.template == null || dropdown.itemText == null) return;

        int signature = dropdown.options.Count;
        foreach (TMP_Dropdown.OptionData o in dropdown.options)
            signature = signature * 31 + (o.text?.Length ?? 0);
        if (signature == lastSignature) return;
        lastSignature = signature;

        Fit();
    }

    private void Fit()
    {
        RectTransform template = dropdown.template;
        if (template.anchorMin.x != template.anchorMax.x) return; // stretched: leave alone
        if (sceneWidth < 0f) sceneWidth = template.sizeDelta.x;

        TMP_Text item = dropdown.itemText;
        // Room the list keeps around the item text (checkmark, margins,
        // scrollbar): the template's width minus the text's.
        float textWidth = item.rectTransform.rect.width;
        float extra = textWidth > 0f ? template.sizeDelta.x - textWidth : 50f;

        float longest = 0f;
        foreach (TMP_Dropdown.OptionData o in dropdown.options)
        {
            if (string.IsNullOrEmpty(o.text)) continue;
            longest = Mathf.Max(longest, item.GetPreferredValues(o.text).x);
        }

        float width = Mathf.Clamp(Mathf.Ceil(longest + extra + 4f), sceneWidth, Mathf.Max(sceneWidth, MaxWidth));
        if (Mathf.Approximately(width, template.sizeDelta.x)) return;

        // Keep the right edge fixed.
        float right = template.anchoredPosition.x + (1f - template.pivot.x) * template.sizeDelta.x;
        template.sizeDelta = new Vector2(width, template.sizeDelta.y);
        template.anchoredPosition = new Vector2(right - (1f - template.pivot.x) * width, template.anchoredPosition.y);
    }
}
