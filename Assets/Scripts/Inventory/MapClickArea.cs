using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>
/// Tiny click relay for the map image. Kept as its own top-level component so
/// the pointer events land on the map rectangle instead of the player object.
/// </summary>
[DisallowMultipleComponent]
public sealed class MapClickArea : MonoBehaviour, IPointerClickHandler
{
    public System.Action<PointerEventData> Clicked;

    public void OnPointerClick(PointerEventData eventData)
    {
        Clicked?.Invoke(eventData);
    }
}
