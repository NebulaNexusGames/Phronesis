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

    private sealed class PitchInfo
    {
        public float BasePitch;
        public float AppliedPitch;
    }

    private static readonly Dictionary<AudioSource, SourceInfo> sources = new Dictionary<AudioSource, SourceInfo>();
    private static readonly Dictionary<AudioSource, PitchInfo> pitchSources = new Dictionary<AudioSource, PitchInfo>();
    private static readonly List<AudioSource> stalePitchSources = new List<AudioSource>();
    private static readonly Dictionary<AudioLowPassFilter, FilterState> sourceFilters = new Dictionary<AudioLowPassFilter, FilterState>();
    private static readonly HashSet<AudioLowPassFilter> ownedFilters = new HashSet<AudioLowPassFilter>();
    private static readonly List<AudioSource> stale = new List<AudioSource>();
    private static readonly List<AudioLowPassFilter> staleFilters = new List<AudioLowPassFilter>();
    private static AudioLowPassFilter lowpass;
    private static AudioListener listener;
    private static bool initialized;
    private static bool muffled;
    private static float pitchMultiplier = 1f;
    private static float nextScan;
    private static float appliedMusic = -1f;
    private static float appliedSfx = -1f;
    private static bool forceApply = true;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetPitchStatics()
    {
        // With domain reload disabled, a previous play session must not keep
        // either its multiplier or its scaled AudioSources alive.
        RestorePitchSources();
        pitchMultiplier = 1f;
    }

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

    /// <summary>Current Death time-scale multiplier applied to audio pitch.</summary>
    public static float PitchMultiplier => pitchMultiplier;

    /// <summary>
    /// Sets the pitch multiplier without losing each source's authored pitch.
    /// Passing 1 restores every tracked source immediately, including sources
    /// owned by persistent pools that survive a scene change.
    /// </summary>
    public static void SetPitchMultiplier(float value)
    {
        value = Mathf.Max(0.01f, value);
        if (Mathf.Approximately(value, pitchMultiplier))
        {
            // Tick owns the periodic scan while accelerated. Avoid another
            // FindObjectsByType pass on every Death Update with the same value.
            if (pitchMultiplier <= 1.0001f && pitchSources.Count > 0) RestorePitchSources();
            return;
        }

        // Sync before changing the multiplier so a pitch written by gameplay
        // since the last Tick is treated as a new authored value, not as our
        // previous scaled value. Only tracked sources need this; newly created
        // sources were never scaled and are handled by the next active Tick.
        if (pitchMultiplier > 1.0001f) SynchronizeTrackedPitchSources();
        pitchMultiplier = value;
        if (pitchMultiplier <= 1.0001f) RestorePitchSources();
        else ApplyPitchMultiplier(true);
    }

    /// <summary>
    /// Writes a source's unscaled pitch and applies the current multiplier.
    /// GameSfx/GameplayFx use this so newly created one-shots do not wait for
    /// the next scene-wide scan.
    /// </summary>
    public static void SetSourcePitch(AudioSource source, float basePitch)
    {
        if (source == null) return;
        if (pitchMultiplier <= 1.0001f)
        {
            if (pitchSources.Count > 0) RestorePitchSources();
            if (!Mathf.Approximately(source.pitch, basePitch)) source.pitch = basePitch;
            return;
        }

        if (!pitchSources.TryGetValue(source, out PitchInfo info))
        {
            info = new PitchInfo();
            pitchSources.Add(source, info);
        }
        info.BasePitch = basePitch;
        float scaled = Mathf.Max(0.01f, basePitch * pitchMultiplier);
        if (!Mathf.Approximately(source.pitch, scaled)) source.pitch = scaled;
        info.AppliedPitch = scaled;
    }

    /// <summary>Returns the pitch to record, without Death's temporary scaling.</summary>
    public static float GetBasePitch(AudioSource source)
    {
        if (source == null) return 1f;
        return pitchSources.TryGetValue(source, out PitchInfo info) ? info.BasePitch : source.pitch;
    }

    private static void ApplyPitchMultiplier(bool rescan = false)
    {
        if (pitchMultiplier <= 1.0001f)
        {
            if (pitchSources.Count > 0) RestorePitchSources();
            return;
        }

        stalePitchSources.Clear();
        foreach (KeyValuePair<AudioSource, PitchInfo> pair in pitchSources)
            if (pair.Key == null || pair.Value == null) stalePitchSources.Add(pair.Key);
        for (int i = 0; i < stalePitchSources.Count; i++)
            pitchSources.Remove(stalePitchSources[i]);

        if (rescan)
        {
            // New scene actors and loops are picked up on the periodic audio
            // rescan. GameSfx/GameplayFx register their own sources immediately
            // through SetSourcePitch, so they do not wait for this scan.
            AudioSource[] all = Object.FindObjectsByType<AudioSource>(FindObjectsInactive.Include);
            for (int i = 0; i < all.Length; i++)
            {
                AudioSource source = all[i];
                if (source == null || pitchSources.ContainsKey(source)) continue;
                pitchSources.Add(source, new PitchInfo
                {
                    BasePitch = source.pitch,
                    AppliedPitch = source.pitch
                });
            }
        }

        foreach (KeyValuePair<AudioSource, PitchInfo> pair in pitchSources)
        {
            AudioSource source = pair.Key;
            PitchInfo info = pair.Value;
            if (source == null || info == null) continue;
            if (!Mathf.Approximately(source.pitch, info.AppliedPitch))
            {
                // Another system changed pitch (for example a looping enemy
                // sound). That value is the new base, not a reason to compound
                // the Death multiplier on top of our previous result.
                info.BasePitch = source.pitch;
            }

            float scaled = Mathf.Max(0.01f, info.BasePitch * pitchMultiplier);
            if (!Mathf.Approximately(source.pitch, scaled)) source.pitch = scaled;
            info.AppliedPitch = scaled;
        }
    }

    private static void SynchronizeTrackedPitchSources()
    {
        foreach (KeyValuePair<AudioSource, PitchInfo> pair in pitchSources)
        {
            AudioSource source = pair.Key;
            PitchInfo info = pair.Value;
            if (source == null || info == null) continue;
            if (!Mathf.Approximately(source.pitch, info.AppliedPitch))
                info.BasePitch = source.pitch;
        }
    }

    private static void RestorePitchSources()
    {
        SynchronizeTrackedPitchSources();
        foreach (KeyValuePair<AudioSource, PitchInfo> pair in pitchSources)
        {
            if (pair.Key != null && pair.Value != null)
                pair.Key.pitch = pair.Value.BasePitch;
        }
        pitchSources.Clear();
        stalePitchSources.Clear();
    }

    /// <summary>
    /// The scene was reloaded: the old listener and its filter are gone. Drop
    /// those references so the next EnsureInitialized call attaches a fresh
    /// low-pass filter to the new AudioListener.
    /// </summary>
    public static void ResetForSceneLoad()
    {
        // Pitch is scene-local effect state too. Restore persistent sources
        // before dropping the caches so no source leaves Death accelerated.
        RestorePitchSources();
        pitchMultiplier = 1f;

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
        bool rescan = unscaledTime >= nextScan;
        if (rescan)
        {
            nextScan = unscaledTime + 0.75f;
            Rescan();
        }
        Apply();
        // Do not perform a scene-wide AudioSource search every frame while
        // Death is accelerating. The rescan discovers new sources; ordinary
        // frames only update the tracked set.
        ApplyPitchMultiplier(rescan);
    }

    /// <summary>Returns the channel volume for a source's current clip/role.</summary>
    public static float GetChannelVolume(AudioSource source)
    {
        GameSettings.EnsureLoaded();
        return source != null && LooksLikeMusic(source)
            ? GameSettings.MusicVolume
            : GameSettings.SfxVolume;
    }

    public static void Apply()
    {
        EnsureInitialized();
        GameSettings.EnsureLoaded();

        if (listener == null) listener = Object.FindAnyObjectByType<AudioListener>();
        // AudioListener.volume is static in Unity; the listener reference is
        // only used to detect whether a listener exists in the scene.
        if (listener != null) AudioListener.volume = GameSettings.MasterVolume;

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
            // DistanceFadeAudio owns the time-varying volume and applies the
            // channel itself. Writing BaseVolume here would undo its fade (and
            // could apply the channel twice) whenever a slider changes.
            if (source.GetComponent<DistanceFadeAudio>() != null) continue;
            source.volume = pair.Value.BaseVolume * (pair.Value.Music ? music : sfx);
        }
    }

    private static void Rescan()
    {
        AudioSource[] all = Object.FindObjectsByType<AudioSource>(FindObjectsInactive.Include);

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
