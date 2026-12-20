using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// Keeps the currently selected UI element inside a scroll view. Without this,
/// keyboard/dpad navigation can move the selection past the visible part of a
/// long settings list and the player loses sight of it.
/// </summary>
[DisallowMultipleComponent]
public sealed class ScrollSelectionIntoView : MonoBehaviour
{
    private ScrollRect scroll;
    private RectTransform viewport;
    private RectTransform content;
    private readonly Vector3[] corners = new Vector3[4];
    private readonly Vector3[] viewCorners = new Vector3[4];

    public void Configure(ScrollRect scrollRect, RectTransform viewportRect, RectTransform contentRect)
    {
        scroll = scrollRect;
        viewport = viewportRect;
        content = contentRect;
    }

    private void LateUpdate()
    {
        if (scroll == null || viewport == null || content == null) return;

        EventSystem events = EventSystem.current;
        if (events == null) return;

        GameObject selected = events.currentSelectedGameObject;
        if (selected == null) return;

        RectTransform item = selected.transform as RectTransform;
        if (item == null || !item.IsChildOf(content)) return;

        item.GetWorldCorners(corners);
        viewport.GetWorldCorners(viewCorners);

        Vector2 position = content.anchoredPosition;

        float overshootTop = corners[1].y - viewCorners[1].y;
        float overshootBottom = viewCorners[0].y - corners[0].y;

        if (overshootTop > 0f) position.y -= overshootTop;
        else if (overshootBottom > 0f) position.y += overshootBottom;
        else return;

        content.anchoredPosition = position;
    }
}
