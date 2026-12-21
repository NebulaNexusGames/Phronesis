using System.Collections.Generic;
using System.Text;
using UnityEngine;

/// <summary>
/// The object that opens a shop dialogue owns its stock. It picks a stable
/// assortment from an explicit list, or from the authored weapon preview rig
/// when no list is assigned.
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

        System.Random random = new System.Random(StableSeed());
        for (int i = source.Count - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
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

    private int StableSeed()
    {
        string sceneName = gameObject.scene.IsValid() ? gameObject.scene.name : string.Empty;
        byte[] bytes = Encoding.UTF8.GetBytes(sceneName + ":" + gameObject.name);
        unchecked
        {
            uint hash = 2166136261u;
            for (int i = 0; i < bytes.Length; i++)
            {
                hash ^= bytes[i];
                hash *= 16777619u;
            }
            return (int)hash;
        }
    }
}
