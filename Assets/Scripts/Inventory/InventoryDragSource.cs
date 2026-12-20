using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>Drag source attached to an inventory item cell.</summary>
[DisallowMultipleComponent]
public class InventoryDragSource : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
{
    [SerializeField] private PlayerInventory inventory;
    [SerializeField] private int cellIndex;

    public int CellIndex => cellIndex;

    public void Configure(PlayerInventory owner, int index)
    {
        inventory = owner;
        cellIndex = index;
    }

    public void OnBeginDrag(PointerEventData eventData)
    {
        if (inventory != null) inventory.BeginCellDrag(cellIndex, eventData);
    }

    public void OnDrag(PointerEventData eventData)
    {
        if (inventory != null) inventory.DragCell(eventData);
    }

    public void OnEndDrag(PointerEventData eventData)
    {
        if (inventory != null) inventory.EndCellDrag(eventData);
    }
}
