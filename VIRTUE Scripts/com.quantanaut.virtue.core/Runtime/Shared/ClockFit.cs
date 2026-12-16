using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using VirtueCore.Events;

namespace VirtueCore.Shared
{
    // Keeps the HUD clock on one line whatever the event's time unit: when an
    // event is loaded, the clock's box is widened (never narrowed below its
    // scene width) to fit the longest reading the event can show, growing
    // to the left so its right edge stays put. Sized once per event, not per
    // frame, so the box doesn't jump as the digits change.
    public static class ClockFit
    {
        private static readonly Dictionary<Text, (float width, float x)> original =
            new Dictionary<Text, (float width, float x)>();

        // maxAbs: the largest clock reading (in the event's unit) either side of zero.
        public static void Fit(Text clock, string unit, double maxAbs)
        {
            if (clock == null) return;
            RectTransform rt = clock.rectTransform;
            if (!original.TryGetValue(clock, out var scene))
            {
                scene = (rt.rect.width, rt.anchoredPosition.x);
                original[clock] = scene;
            }
            string longest = EventHeaderMath.FormatTime(-Math.Max(Math.Abs(maxAbs), 1.0), unit);
            TextGenerationSettings settings = clock.GetGenerationSettings(Vector2.zero);
            float need = clock.cachedTextGeneratorForLayout.GetPreferredWidth(longest, settings) / clock.pixelsPerUnit
                         + clock.fontSize * 0.25f;
            float width = Mathf.Max(scene.width, need);
            rt.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
            Vector2 p = rt.anchoredPosition;
            p.x = scene.x - (1f - rt.pivot.x) * (width - scene.width);
            rt.anchoredPosition = p;
        }
    }
}
