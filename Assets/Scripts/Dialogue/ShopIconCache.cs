using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Weapon previews are RenderTextures. Shop rows use Unity UI Image objects, so
/// their icons are cached as Sprites generated from the unchanged preview renders.
/// </summary>
public static class ShopIconCache
{
    private static readonly Dictionary<WeaponDefinition, Sprite> WeaponIcons =
        new Dictionary<WeaponDefinition, Sprite>();
    private static Sprite shardIcon;

    public static Sprite WeaponIcon(WeaponPreviewRig rig, WeaponDefinition weapon)
    {
        if (rig == null || weapon == null) return null;
        Sprite cached;
        if (WeaponIcons.TryGetValue(weapon, out cached) && cached != null) return cached;

        int index = rig.FindIndex(weapon);
        Texture texture = rig.TextureAt(index);
        cached = ToSprite(texture, "ShopIcon_" + weapon.weaponName);
        if (cached == null) return null;

        WeaponIcons[weapon] = cached;
        return cached;
    }

    /// <summary>Uses the texture rendered by the authored WeaponPreviewRig/ShardIcon.</summary>
    public static Sprite ShardIcon()
    {
        if (shardIcon != null) return shardIcon;
        shardIcon = ToSprite(LoveShardCurrency.IconTexture, "ShopIcon_LoveShard");
        return shardIcon;
    }

    private static Sprite ToSprite(Texture source, string spriteName)
    {
        if (source == null) return null;

        int width = source.width;
        int height = source.height;
        if (width <= 0 || height <= 0) return null;

        RenderTexture previous = RenderTexture.active;
        Texture2D readable = new Texture2D(width, height, TextureFormat.RGBA32, false);
        try
        {
            RenderTexture render = source as RenderTexture;
            if (render != null) RenderTexture.active = render;
            readable.ReadPixels(new Rect(0f, 0f, width, height), 0, 0);
            readable.Apply(false, false);
        }
        finally
        {
            RenderTexture.active = previous;
        }

        readable.name = spriteName;
        readable.filterMode = FilterMode.Bilinear;
        readable.wrapMode = TextureWrapMode.Clamp;
        return Sprite.Create(readable, new Rect(0f, 0f, width, height), new Vector2(0.5f, 0.5f), 100f);
    }
}
