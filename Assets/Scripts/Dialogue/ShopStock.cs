using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The object that opens a shop dialogue owns its stock. It picks three random
/// weapons from an explicit list, or from the authored weapon preview rig when
/// no list is assigned.
/// </summary>
[DisallowMultipleComponent]
public class ShopStock : MonoBehaviour
{
    [SerializeField] private WeaponDefinition[] weapons = System.Array.Empty<WeaponDefinition>();

    // Generated once per seller and kept for the whole session so reopening
    // the shop shows the exact same assortment of weapons.
    private WeaponDefinition[] cachedStock;

    public WeaponDefinition[] PickRandom(int count)
    {
        if (cachedStock != null) return cachedStock;
        if (count <= 0) return System.Array.Empty<WeaponDefinition>();

        List<WeaponDefinition> source = new List<WeaponDefinition>();
        for (int i = 0; i < weapons.Length; i++)
        {
            if (weapons[i] != null && !source.Contains(weapons[i])) source.Add(weapons[i]);
        }

        if (source.Count == 0)
        {
            WeaponPreviewRig rig = FindAnyObjectByType<WeaponPreviewRig>();
            if (rig != null)
            {
                for (int i = 0; i < 64; i++)
                {
                    WeaponDefinition weapon = rig.WeaponAt(i);
                    if (weapon == null) break;
                    if (!rig.HasModel(i) || source.Contains(weapon)) continue;
                    source.Add(weapon);
                }
            }
        }

        for (int i = source.Count - 1; i > 0; i--)
        {
            int j = Random.Range(0, i + 1);
            WeaponDefinition tmp = source[i];
            source[i] = source[j];
            source[j] = tmp;
        }

        int take = Mathf.Min(count, source.Count);
        WeaponDefinition[] result = new WeaponDefinition[take];
        for (int i = 0; i < take; i++) result[i] = source[i];
        cachedStock = result;
        return cachedStock;
    }
}
