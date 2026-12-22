using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The object that opens a shop dialogue owns its stock. It picks three random
/// weapons from an explicit list, or from the authored weapon preview rig when
/// no list is assigned. The picked IDs are persisted per save and seller, so
/// reopening a shop or loading the same save never rerolls its assortment.
/// </summary>
[DisallowMultipleComponent]
public class ShopStock : MonoBehaviour
{
    [SerializeField] private WeaponDefinition[] weapons = System.Array.Empty<WeaponDefinition>();

    private WeaponDefinition[] cachedStock;
    private string cachedStockKey;

    public WeaponDefinition[] PickRandom(int count)
    {
        if (count <= 0) return System.Array.Empty<WeaponDefinition>();

        string sellerId = SellerIdentity();
        string storeKey = PersistentKey(sellerId, count);
        if (cachedStock != null && cachedStockKey == storeKey) return cachedStock;

        cachedStock = PickRandomPersistent(sellerId, weapons, count);
        cachedStockKey = storeKey;
        return cachedStock;
    }

    /// <summary>
    /// Used by the dialogue fallback when no ShopStock component was authored.
    /// The caller must pass a stable seller ID (an asset name or hierarchy path).
    /// </summary>
    public static WeaponDefinition[] PickRandomPersistent(string sellerId,
        WeaponDefinition[] availableWeapons, int count)
    {
        if (count <= 0) return System.Array.Empty<WeaponDefinition>();

        List<WeaponDefinition> source = BuildSource(availableWeapons);
        if (source.Count == 0) return System.Array.Empty<WeaponDefinition>();

        string key = PersistentKey(sellerId, count);
        if (TryReadStock(key, source, Mathf.Min(count, source.Count), out WeaponDefinition[] saved))
            return saved;

        for (int i = source.Count - 1; i > 0; i--)
        {
            int j = UnityEngine.Random.Range(0, i + 1);
            WeaponDefinition tmp = source[i];
            source[i] = source[j];
            source[j] = tmp;
        }

        int take = Mathf.Min(count, source.Count);
        WeaponDefinition[] result = new WeaponDefinition[take];
        for (int i = 0; i < take; i++) result[i] = source[i];
        WriteStock(key, result);
        return result;
    }

    private string SellerIdentity()
    {
        string path = string.Empty;
        Transform node = transform;
        while (node != null)
        {
            path = "/" + node.GetSiblingIndex() + ":" + node.name.Replace("|", "_") + path;
            node = node.parent;
        }
        return gameObject.scene.name + path;
    }

    private static List<WeaponDefinition> BuildSource(WeaponDefinition[] explicitWeapons)
    {
        List<WeaponDefinition> source = new List<WeaponDefinition>();
        if (explicitWeapons != null)
        {
            for (int i = 0; i < explicitWeapons.Length; i++)
            {
                WeaponDefinition weapon = explicitWeapons[i];
                if (weapon != null && !source.Contains(weapon)) source.Add(weapon);
            }
        }

        if (source.Count == 0)
        {
            WeaponPreviewRig rig = Object.FindAnyObjectByType<WeaponPreviewRig>();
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
        return source;
    }

    private static bool TryReadStock(string key, List<WeaponDefinition> source, int expectedCount,
        out WeaponDefinition[] result)
    {
        result = null;
        string saved = PlayerPrefs.GetString(key, string.Empty);
        if (string.IsNullOrEmpty(saved)) return false;

        string[] ids = saved.Split(';');
        List<WeaponDefinition> resolved = new List<WeaponDefinition>(ids.Length);
        for (int i = 0; i < ids.Length; i++)
        {
            string id = ids[i];
            if (string.IsNullOrEmpty(id)) continue;

            WeaponDefinition match = null;
            for (int w = 0; w < source.Count; w++)
            {
                if (Identity(source[w]) != id) continue;
                match = source[w];
                break;
            }
            if (match == null || resolved.Contains(match)) return false;
            resolved.Add(match);
        }

        if (resolved.Count != expectedCount) return false;
        result = resolved.ToArray();
        return true;
    }

    private static void WriteStock(string key, WeaponDefinition[] stock)
    {
        string[] ids = new string[stock != null ? stock.Length : 0];
        for (int i = 0; i < ids.Length; i++) ids[i] = Identity(stock[i]);
        PlayerPrefs.SetString(key, string.Join(";", ids));
        PlayerPrefs.Save();
    }

    private static string Identity(WeaponDefinition weapon)
    {
        return weapon != null ? weapon.name + "|" + weapon.kind : string.Empty;
    }

    private static string PersistentKey(string sellerId, int count)
    {
        string saveIdentity = "no-active-save";
        if (SaveSystem.HasActiveSave && SaveSystem.Current != null)
        {
            saveIdentity = "slot=" + SaveSystem.ActiveSlot + ";created=" +
                SaveSystem.Current.createdAtUtc;
        }

        string source = "v1|" + saveIdentity + "|" +
            (string.IsNullOrEmpty(sellerId) ? "unknown-seller" : sellerId) + "|" + count;
        return "Phronesis.ShopStock." + StableHash(source);
    }

    private static string StableHash(string value)
    {
        unchecked
        {
            uint hash = 2166136261u;
            for (int i = 0; i < value.Length; i++)
            {
                hash ^= value[i];
                hash *= 16777619u;
            }
            return hash.ToString("X8");
        }
    }
}
