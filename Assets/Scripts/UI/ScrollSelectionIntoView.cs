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
    private GameObject lastSelected;
    private readonly Vector3[] corners = new Vector3[4];
    private readonly Vector3[] viewCorners = new Vector3[4];

    public void Configure(ScrollRect scrollRect, RectTransform viewportRect, RectTransform contentRect)
    {
        scroll = scrollRect;
        viewport = viewportRect;
        content = contentRect;
        lastSelected = null;
    }

    private void OnEnable()
    {
        lastSelected = null;
    }

    private void LateUpdate()
    {
        if (scroll == null || viewport == null || content == null) return;

        EventSystem events = EventSystem.current;
        if (events == null) return;

        GameObject selected = events.currentSelectedGameObject;

        // ScrollRect also moves the content for wheel input and dragging. Only
        // react to a selection change: continuously chasing the old selection
        // would undo every wheel scroll because it stays on the first button.
        if (selected == lastSelected) return;
        lastSelected = selected;
        if (selected == null) return;

        RectTransform item = selected.transform as RectTransform;
        if (item == null || !item.IsChildOf(content)) return;

        item.GetWorldCorners(corners);
        viewport.GetWorldCorners(viewCorners);

        Vector2 position = content.anchoredPosition;

        float overshootTop = corners[1].y - viewCorners[1].y;
        float overshootBottom = viewCorners[0].y - corners[0].y;

        float localTopOvershoot = viewport.InverseTransformVector(Vector3.up * overshootTop).y;
        float localBottomOvershoot = viewport.InverseTransformVector(Vector3.up * overshootBottom).y;
        if (overshootTop > 0f) position.y -= localTopOvershoot;
        else if (overshootBottom > 0f) position.y += localBottomOvershoot;
        else return;

        float maxScroll = Mathf.Max(0f, content.rect.height - viewport.rect.height);
        position.y = Mathf.Clamp(position.y, 0f, maxScroll);
        content.anchoredPosition = position;
        scroll.StopMovement();
    }
}

/// <summary>
/// The viewport is the raycast target for the settings panel. Relay wheel input
/// from it to the ScrollRect explicitly so nested buttons/text cannot swallow
/// scrolling and the full content range remains reachable.
/// </summary>
[DisallowMultipleComponent]
public sealed class ScrollWheelRelay : MonoBehaviour, IScrollHandler
{
    private ScrollRect target;

    public void Configure(ScrollRect scrollRect)
    {
        target = scrollRect;
    }

    public void OnScroll(PointerEventData eventData)
    {
        if (target == null || eventData == null) return;
        target.OnScroll(eventData);
    }
}
