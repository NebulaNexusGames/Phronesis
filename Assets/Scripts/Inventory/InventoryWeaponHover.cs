using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>
/// Tracks pointer hover on an inventory weapon slot (grid cell or inventory
/// quick slot) and forwards it to <see cref="WeaponTooltipUI"/>. Only active
/// while the inventory is open and the weapons section is shown. Deliberately
/// does not implement drag interfaces so InventoryDragSource keeps handling
/// item dragging untouched.
/// </summary>
[DisallowMultipleComponent]
public sealed class InventoryWeaponHover : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
{
    private PlayerInventory inventory;
    private WeaponTooltipUI tooltip;
    private GameObject weaponsSection;
    private int index;
    private bool quickSlot;
    private bool hovered;

    public bool IsHovered =>
        hovered && inventory != null && inventory.IsOpen &&
        weaponsSection != null && weaponsSection.activeInHierarchy;

    public void Configure(PlayerInventory owner, WeaponTooltipUI tip,
        GameObject sectionObject, int itemIndex, bool isQuickSlot)
    {
        inventory = owner;
        tooltip = tip;
        weaponsSection = sectionObject;
        index = itemIndex;
        quickSlot = isQuickSlot;
    }

    public WeaponDefinition CurrentWeapon()
    {
        if (inventory == null || !inventory.IsOpen) return null;
        if (weaponsSection == null || !weaponsSection.activeInHierarchy) return null;

        if (quickSlot) return inventory.QuickSlotWeapon(index);

        IReadOnlyList<WeaponDefinition> owned = inventory.OwnedWeapons;
        if (owned == null || index < 0 || index >= owned.Count) return null;
        return owned[index];
    }

    public void OnPointerEnter(PointerEventData eventData)
    {
        hovered = true;
        if (tooltip == null) return;
        if (!IsHovered || CurrentWeapon() == null)
        {
            tooltip.NotifyExit(this);
            return;
        }
        tooltip.NotifyEnter(this);
    }

    public void OnPointerExit(PointerEventData eventData)
    {
        hovered = false;
        if (tooltip != null) tooltip.NotifyExit(this);
    }

    private void OnDisable()
    {
        hovered = false;
        if (tooltip != null) tooltip.NotifyExit(this);
    }
}
