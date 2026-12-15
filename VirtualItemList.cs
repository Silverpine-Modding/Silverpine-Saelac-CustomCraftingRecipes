#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;

namespace SilverpineMods.CustomCraftingRecipes;

internal static class VirtualItemList
{
    internal const float EditorRowHeight = 52;

    internal static int DrawRows(int count, ref Vector2 scroll, Func<int,string> label, int selected)
    {
        Rect viewport = GUILayoutUtility.GetRect(0, 0, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
        int clicked = -1;
        var content = Begin(viewport, ref scroll, count, EditorRowHeight, out int first, out int last);
        Color original = GUI.backgroundColor;
        for (int i = first; i < last; i++)
        {
            if (i == selected) GUI.backgroundColor = new Color(0.55f, 0.75f, 0.92f);
            if (GUI.Button(new Rect(0, i * EditorRowHeight, content.width, EditorRowHeight - 4), label(i))) clicked = i;
            GUI.backgroundColor = original;
        }
        GUI.EndScrollView();
        return clicked;
    }

    private static Rect Begin(Rect viewport, ref Vector2 scroll, int count, float rowHeight, out int first, out int last)
    {
        Rect content = new(0, 0, Math.Max(1, viewport.width - 22), count * rowHeight);
        scroll.y = Math.Clamp(scroll.y, 0, Math.Max(0, content.height - viewport.height));
        scroll = GUI.BeginScrollView(viewport, scroll, content);
        first = Math.Max(0, (int)(scroll.y / rowHeight));
        last = Math.Min(count, first + (int)Math.Ceiling(viewport.height / rowHeight) + 1);
        return content;
    }

    // Fixed-height rows allow large custom-item libraries without constructing
    // thousands of off-screen IMGUI controls on every event.
    internal static T? Draw<T>(IReadOnlyList<T> items, ref Vector2 scroll, Func<T, string> label, float height = 650,
        Func<T,string?>? lockedReason = null) where T : class
    {
        const float rowHeight = 44;
        Rect viewport = GUILayoutUtility.GetRect(0, height, GUILayout.ExpandWidth(true));
        var content = Begin(viewport, ref scroll, items.Count, rowHeight, out int first, out int last);
        T? selected = null;
        bool enabled = GUI.enabled;
        for (int index = first; index < last; index++)
        {
            var item = items[index];
            string caption = label(item);
            string? reason = lockedReason?.Invoke(item);
            if (reason != null)
            {
                int line = caption.IndexOf('\n');
                caption = "Locked: " + (line < 0 ? caption : caption.Substring(0,line)) + "\n" + reason;
            }
            GUI.enabled = enabled && reason == null;
            if (GUI.Button(new Rect(0, index * rowHeight, content.width, rowHeight - 4), caption)) selected = item;
        }
        GUI.enabled = enabled;
        GUI.EndScrollView();
        return selected;
    }
}
