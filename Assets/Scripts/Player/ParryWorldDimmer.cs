using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Darkens every visible scene renderer during a parry while leaving the live
/// character (and its shield) untouched. All changes are made with runtime
/// MaterialPropertyBlocks, so no authored material or light is ever modified.
/// </summary>
public static class ParryWorldDimmer
{
    private const float Dim = 0.13f;

    private struct Entry
    {
        public Renderer Renderer;
        public MaterialPropertyBlock Original;
    }

    private static readonly List<Entry> Entries = new List<Entry>();
    private static bool applied;

    public static bool IsApplied => applied;

    public static void Apply(Transform player, Transform extraKeep)
    {
        if (ReplayManager.IsPlaying || applied) return;
        Entries.Clear();

        Renderer[] renderers = Object.FindObjectsByType<Renderer>(
            FindObjectsInactive.Include);

        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer renderer = renderers[i];
            if (renderer == null || !renderer.gameObject.activeInHierarchy) continue;
            if (IsPlayer(renderer.transform, player, extraKeep)) continue;
            // Inventory icons are rendered by their own preview cameras into
            // RenderTextures, and world prompts/FX markers are HUD-like. They are
            // not part of the world lighting, so the parry must leave them bright.
            if (IsExcluded(renderer.transform)) continue;

            MaterialPropertyBlock original = new MaterialPropertyBlock();
            renderer.GetPropertyBlock(original);

            Material shared = renderer.sharedMaterial;
            MaterialPropertyBlock dark = new MaterialPropertyBlock();

            Color baseColor = Color.white;
            SpriteRenderer sprite = renderer as SpriteRenderer;
            if (sprite != null)
                baseColor = sprite.color;
            else if (shared != null && shared.HasProperty("_Color"))
                baseColor = shared.GetColor("_Color");

            dark.SetColor("_Color", Scaled(baseColor));
            if (shared != null && shared.HasProperty("_BaseColor"))
                dark.SetColor("_BaseColor", Scaled(shared.GetColor("_BaseColor")));
            if (shared != null && shared.HasProperty("_EmissionColor"))
                dark.SetColor("_EmissionColor", Color.black);

            renderer.SetPropertyBlock(dark);
            Entries.Add(new Entry { Renderer = renderer, Original = original });
        }

        if (Entries.Count > 0) LavaLampClock.NotifyExternalPropertyBlockWrite();
        applied = Entries.Count > 0;
    }

    public static void Restore()
    {
        if (!applied) return;

        for (int i = 0; i < Entries.Count; i++)
        {
            Entry entry = Entries[i];
            if (entry.Renderer != null) entry.Renderer.SetPropertyBlock(entry.Original);
        }

        LavaLampClock.NotifyExternalPropertyBlockWrite();
        Entries.Clear();
        applied = false;
    }

    private static Color Scaled(Color color)
    {
        return new Color(color.r * Dim, color.g * Dim, color.b * Dim, color.a);
    }

    private static bool IsPlayer(Transform candidate, Transform player, Transform extraKeep)
    {
        for (Transform current = candidate; current != null; current = current.parent)
        {
            if (player != null && current == player) return true;
            if (extraKeep != null && current == extraKeep) return true;
            if (current.GetComponent<CharacterBody>() != null) return true;
            if (current.GetComponent<PlayerHealth>() != null) return true;
        }
        return false;
    }

    private static bool IsExcluded(Transform candidate)
    {
        if (candidate == null) return false;
        if (candidate.GetComponentInParent<WeaponPreviewRig>() != null) return true;
        if (candidate.GetComponentInParent<InteractionPromptViewMarker>() != null) return true;
        if (candidate.GetComponentInParent<BuildingDarknessIgnore>() != null) return true;
        return false;
    }
}
