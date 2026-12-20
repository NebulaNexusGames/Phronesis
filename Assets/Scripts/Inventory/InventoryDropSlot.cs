using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>Drop target attached to a quick slot.</summary>
[DisallowMultipleComponent]
public class InventoryDropSlot : MonoBehaviour, IDropHandler
{
    [SerializeField] private PlayerInventory inventory;
    [SerializeField] private int slotIndex;

    public void Configure(PlayerInventory owner, int index)
    {
        inventory = owner;
        slotIndex = index;
    }

    public void OnDrop(PointerEventData eventData)
    {
        if (inventory != null) inventory.DropCellToSlot(slotIndex, eventData);
    }
}
