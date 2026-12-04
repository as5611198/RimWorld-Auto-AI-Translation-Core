using System;
using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace AutoTranslator_Core
{
    internal sealed class WorkflowListSelection
    {
        private readonly HashSet<string> _selected;
        private readonly HashSet<string> _visited;
        private bool _dragging;

        internal WorkflowListSelection(HashSet<string> selected)
        {
            _selected = selected;
            _visited = new HashSet<string>(selected.Comparer);
        }

        internal void StopDrag()
        {
            _dragging = false;
            _visited.Clear();
        }

        internal void Update(bool enabled)
        {
            Event current = Event.current;
            if (!enabled || !Application.isFocused || !Input.GetMouseButton(0) ||
                (current.rawType == EventType.MouseUp && current.button == 0))
                StopDrag();
        }

        internal void Handle(Rect rect, string identity, bool enabled)
        {
            if (!enabled || string.IsNullOrWhiteSpace(identity)) return;
            Event current = Event.current;
            if (current.button != 0 || !rect.Contains(current.mousePosition)) return;
            if (current.type == EventType.MouseDown)
            {
                _dragging = true;
                _visited.Clear();
            }
            else if (current.type != EventType.MouseDrag || !_dragging) return;

            ToggleOnce(identity);
            current.Use();
        }

        internal void AutoScroll<T>(Rect list, IList<T> rows, Func<T, string> identity,
            float rowHeight, float maximumScroll, ref Vector2 scroll)
        {
            if (!_dragging || Event.current.type != EventType.Repaint) return;
            Vector2 mouse = Event.current.mousePosition;
            if (mouse.x < list.x - 10f || mouse.x > list.x + 45f) return;
            float overflow = mouse.y < list.y ? mouse.y - list.y : Mathf.Max(0f, mouse.y - list.yMax);
            const float start = 4f;
            float distance = Mathf.Abs(overflow);
            if (distance <= start) return;
            float normalized = Mathf.Clamp01((distance - start) / (90f - start));
            float speed = Mathf.Lerp(35f, 420f, normalized * normalized);
            float elapsed = Mathf.Clamp(Time.unscaledDeltaTime, 1f / 240f, 0.05f);
            float next = Mathf.Clamp(scroll.y + Mathf.Sign(overflow) * speed * elapsed, 0f, maximumScroll);
            if (Mathf.Approximately(scroll.y, next)) return;
            scroll.y = next;
            float edge = overflow < 0f ? next : next + list.height - 1f;
            int index = Mathf.FloorToInt(edge / rowHeight);
            if (index >= 0 && index < rows.Count) ToggleOnce(identity(rows[index]));
        }

        private void ToggleOnce(string identity)
        {
            if (string.IsNullOrWhiteSpace(identity) || !_visited.Add(identity)) return;
            if (!_selected.Remove(identity)) _selected.Add(identity);
        }

        internal static void DrawMark(Rect rect, bool selected, bool enabled, bool protectedItem = false)
        {
            GameFont previousFont = Text.Font;
            TextAnchor previousAnchor = Text.Anchor;
            Color previousColor = GUI.color;
            Text.Font = GameFont.Medium;
            Text.Anchor = TextAnchor.MiddleCenter;
            GUI.color = protectedItem ? new Color(0.48f, 0.50f, 0.52f) :
                !enabled ? Color.grey : selected ? WorkflowUiStyle.GoodText : new Color(0.86f, 0.34f, 0.31f);
            Widgets.Label(rect, selected && !protectedItem ? "✓" : "×");
            GUI.color = previousColor;
            Text.Anchor = previousAnchor;
            Text.Font = previousFont;
        }
    }
}
