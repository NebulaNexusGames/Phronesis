using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Central audio handling for the pause menu:
/// - master volume through <see cref="AudioListener.volume"/>;
/// - music/sfx channel volumes on the matching AudioSources;
/// - a low-pass filter on the listener that makes everything sound muffled and
///   "underwater" while the game is paused.
/// </summary>
public static class GameAudio
{
    private const float MuffledCutoff = 650f;
    private const float NormalCutoff = 22000f;

    private sealed class SourceInfo
    {
        public float BaseVolume;
        public bool Music;
    }

    private sealed class FilterState
    {
        public bool Enabled;
        public float Cutoff;
        public float Resonance;
    }

    private static readonly Dictionary<AudioSource, SourceInfo> sources = new Dictionary<AudioSource, SourceInfo>();
    private static readonly Dictionary<AudioLowPassFilter, FilterState> sourceFilters = new Dictionary<AudioLowPassFilter, FilterState>();
    private static readonly HashSet<AudioLowPassFilter> ownedFilters = new HashSet<AudioLowPassFilter>();
    private static readonly List<AudioSource> stale = new List<AudioSource>();
    private static readonly List<AudioLowPassFilter> staleFilters = new List<AudioLowPassFilter>();
    private static AudioLowPassFilter lowpass;
    private static AudioListener listener;
    private static bool initialized;
    private static bool muffled;
    private static float nextScan;
    private static float appliedMusic = -1f;
    private static float appliedSfx = -1f;
    private static bool forceApply = true;

    public static void EnsureInitialized()
    {
        if (initialized) return;
        initialized = true;

        listener = Object.FindAnyObjectByType<AudioListener>();
        if (listener != null)
        {
            lowpass = listener.GetComponent<AudioLowPassFilter>();
            if (lowpass == null) lowpass = listener.gameObject.AddComponent<AudioLowPassFilter>();
            lowpass.cutoffFrequency = NormalCutoff;
            lowpass.lowpassResonanceQ = 1f;
            lowpass.enabled = false;
        }

        Rescan();
    }

    /// <summary>
    /// The scene was reloaded: the old listener and its filter are gone. Drop
    /// those references so the next EnsureInitialized call attaches a fresh
    /// low-pass filter to the new AudioListener.
    /// </summary>
    public static void ResetForSceneLoad()
    {
        // Restore each source to its pre-pause filter state before dropping the
        // cache. Persistent audio sources survive a scene load, so leaving an
        // owned low-pass enabled makes the next scan mistake it for authored.
        foreach (KeyValuePair<AudioLowPassFilter, FilterState> pair in sourceFilters)
        {
            AudioLowPassFilter filter = pair.Key;
            FilterState state = pair.Value;
            if (filter == null || state == null) continue;
            filter.enabled = state.Enabled;
            filter.cutoffFrequency = state.Cutoff;
            filter.lowpassResonanceQ = state.Resonance;
        }
        foreach (AudioLowPassFilter filter in ownedFilters)
        {
            if (filter == null || sourceFilters.ContainsKey(filter)) continue;
            filter.enabled = false;
            filter.cutoffFrequency = NormalCutoff;
            filter.lowpassResonanceQ = 1f;
        }

        initialized = false;
        listener = null;
        lowpass = null;
        muffled = false;
        sources.Clear();
        sourceFilters.Clear();
        ownedFilters.Clear();
        staleFilters.Clear();
        appliedMusic = -1f;
        appliedSfx = -1f;
        forceApply = true;
    }

    public static void SetMuffled(bool value)
    {
        muffled = value;
        EnsureInitialized();

        if (lowpass != null)
        {
            lowpass.enabled = value;
            lowpass.cutoffFrequency = value ? MuffledCutoff : NormalCutoff;
            lowpass.lowpassResonanceQ = value ? 2f : 1f;
        }

        foreach (KeyValuePair<AudioSource, SourceInfo> pair in sources)
            ApplyFilter(pair.Key);

        Apply();
    }

    public static void Tick(float unscaledTime)
    {
        EnsureInitialized();
        if (unscaledTime >= nextScan)
        {
            nextScan = unscaledTime + 0.75f;
            Rescan();
        }
        Apply();
    }

    public static void Apply()
    {
        EnsureInitialized();
        GameSettings.EnsureLoaded();

        if (listener == null) listener = Object.FindAnyObjectByType<AudioListener>();
        AudioListener.volume = GameSettings.MasterVolume;

        float music = GameSettings.MusicVolume;
        float sfx = GameSettings.SfxVolume;

        // Source volumes are only rewritten when a channel actually changes.
        // Some gameplay sounds animate their own AudioSource.volume (distance
        // fades), so writing every frame would fight them.
        bool changed = forceApply ||
                       Mathf.Abs(music - appliedMusic) > 0.0001f ||
                       Mathf.Abs(sfx - appliedSfx) > 0.0001f;
        if (!changed) return;

        forceApply = false;
        appliedMusic = music;
        appliedSfx = sfx;

        foreach (KeyValuePair<AudioSource, SourceInfo> pair in sources)
        {
            AudioSource source = pair.Key;
            if (source == null) continue;
            source.volume = pair.Value.BaseVolume * (pair.Value.Music ? music : sfx);
        }
    }

    private static void Rescan()
    {
        AudioSource[] all = Object.FindObjectsByType<AudioSource>(FindObjectsInactive.Include, FindObjectsSortMode.None);

        stale.Clear();
        foreach (KeyValuePair<AudioSource, SourceInfo> pair in sources)
        {
            if (pair.Key == null) stale.Add(pair.Key);
        }
        for (int i = 0; i < stale.Count; i++) sources.Remove(stale[i]);

        staleFilters.Clear();
        foreach (KeyValuePair<AudioLowPassFilter, FilterState> pair in sourceFilters)
        {
            if (pair.Key == null) staleFilters.Add(pair.Key);
        }
        for (int i = 0; i < staleFilters.Count; i++) sourceFilters.Remove(staleFilters[i]);

        staleFilters.Clear();
        foreach (AudioLowPassFilter filter in ownedFilters)
        {
            if (filter == null) staleFilters.Add(filter);
        }
        for (int i = 0; i < staleFilters.Count; i++) ownedFilters.Remove(staleFilters[i]);

        for (int i = 0; i < all.Length; i++)
        {
            AudioSource source = all[i];
            if (source == null || sources.ContainsKey(source)) continue;

            // GameSfx already multiplies its own one-shots and loops by the SFX
            // channel, so mixing them here too would apply the slider twice.
            if (source.gameObject.name.StartsWith("GameSfx")) continue;

            bool music = LooksLikeMusic(source);
            sources[source] = new SourceInfo
            {
                // Capture the authored volume once. If we already modified it, the
                // value is still the base because Apply always writes base*channel.
                BaseVolume = source.volume,
                Music = music
            };

            // Music must not change pitch when the camera moves relative to the
            // spatial source (that is the Doppler effect). The whole game is
            // side-view, so no source should shift pitch because of parallax.
            source.dopplerLevel = 0f;
            ApplyFilter(source);
            forceApply = true;
        }
    }

    /// <summary>
    /// The listener filter alone is not reliably audible on every platform, so
    /// every known source also gets its own low-pass filter. This is what makes
    /// the pause actually sound muffled/underwater.
    /// </summary>
    private static void ApplyFilter(AudioSource source)
    {
        if (source == null) return;

        AudioLowPassFilter filter = source.GetComponent<AudioLowPassFilter>();
        bool authored = filter != null && !ownedFilters.Contains(filter);
        if (filter == null)
        {
            filter = source.gameObject.AddComponent<AudioLowPassFilter>();
            ownedFilters.Add(filter);
            filter.enabled = false;
        }

        if (!sourceFilters.TryGetValue(filter, out FilterState state))
        {
            // A filter we created ourselves is not part of the scene: its
            // unmuffled state must be "off", not the component's default on/5 kHz.
            state = new FilterState
            {
                Enabled = authored && filter.enabled,
                Cutoff = authored ? filter.cutoffFrequency : NormalCutoff,
                Resonance = authored ? filter.lowpassResonanceQ : 1f
            };
            sourceFilters[filter] = state;
        }

        // Restore authored filter settings when the pause ends instead of
        // permanently disabling a low-pass the scene may have configured.
        filter.enabled = muffled || state.Enabled;
        filter.cutoffFrequency = muffled ? MuffledCutoff : state.Cutoff;
        filter.lowpassResonanceQ = muffled ? 2f : state.Resonance;
    }

    private static bool LooksLikeMusic(AudioSource source)
    {
        string clip = source.clip != null ? source.clip.name : string.Empty;
        string go = source.gameObject.name;
        return Contains(clip, "music") || Contains(clip, "theme") || Contains(clip, "song") ||
               Contains(go, "music") || Contains(go, "theme") || Contains(go, "song") ||
               string.Equals(go, "AmbientCave", System.StringComparison.OrdinalIgnoreCase);
    }

    private static bool Contains(string value, string token)
    {
        return !string.IsNullOrEmpty(value) &&
               value.IndexOf(token, System.StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
