using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Central gameplay sound player for the Epidemic Sound effects that live under
/// <c>Resources/SFX</c>. One-shots are spread over a small pool of persistent 2D
/// sources so overlapping actions do not cut each other off; positional sounds
/// and loops get their own source.
///
/// Clip lookup order: <c>SFX/FF_&lt;name&gt;</c>, <c>SFX/&lt;name&gt;</c>, then the
/// legacy <c>FX/Audio/&lt;name&gt;</c> folder so old call sites keep working.
/// </summary>
public static class GameSfx
{
    private const int PoolSize = 12;
    private const string Primary = "SFX/FF_";
    private const string Secondary = "SFX/";
    private const string Legacy = "FX/Audio/";

    private static readonly Dictionary<string, AudioClip> cache = new Dictionary<string, AudioClip>();
    private static readonly HashSet<string> missing = new HashSet<string>();
    private static readonly Dictionary<string, float> nextPlay = new Dictionary<string, float>();
    private static readonly AudioSource[] pool = new AudioSource[PoolSize];

    private static int nextIndex;
    private static Transform host;

    /// <summary>Clears cached assets and pooled sources between play sessions.</summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        cache.Clear();
        missing.Clear();
        nextPlay.Clear();
        for (int i = 0; i < pool.Length; i++) pool[i] = null;
        nextIndex = 0;
        host = null;
    }

    private static Transform Host
    {
        get
        {
            if (host != null) return host;
            GameObject go = new GameObject("[GameSfx]");
            Object.DontDestroyOnLoad(go);
            host = go.transform;
            return host;
        }
    }

    /// <summary>Plays a short non-positional effect.</summary>
    public static void Play(string clipName, float volume = 0.7f, float pitchJitter = 0.06f)
    {
        if (string.IsNullOrEmpty(clipName)) return;

        AudioClip clip = Clip(clipName);
        if (clip == null) return;

        AudioSource source = NextSource();
        if (source == null) return;

        source.pitch = 1f + Random.Range(-pitchJitter, pitchJitter);
        source.PlayOneShot(clip, Mathf.Clamp01(volume) * ChannelVolume);
    }

    /// <summary>Plays a short effect at a world position.</summary>
    public static void PlayAt(Vector3 position, string clipName, float volume = 0.8f,
        float spatialBlend = 1f, float maxDistance = 32f, float pitchJitter = 0.05f,
        float pitch = 1f)
    {
        if (string.IsNullOrEmpty(clipName)) return;

        AudioClip clip = Clip(clipName);
        if (clip == null) return;

        GameObject go = new GameObject("GameSfxAt");
        go.transform.SetParent(Host, false);
        go.transform.position = position;

        AudioSource source = go.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.loop = false;
        source.spatialBlend = Mathf.Clamp01(spatialBlend);
        source.rolloffMode = AudioRolloffMode.Linear;
        source.minDistance = 1f;
        source.maxDistance = Mathf.Max(1f, maxDistance);
        source.dopplerLevel = 0f;
        source.pitch = Mathf.Max(0.05f, pitch) + Random.Range(-pitchJitter, pitchJitter);
        source.PlayOneShot(clip, Mathf.Clamp01(volume) * ChannelVolume);

        Object.Destroy(go, clip.length / Mathf.Max(0.01f, source.pitch) + 0.1f);
    }

    /// <summary>
    /// Plays an already resolved clip at a world position. Used by systems that
    /// build or slice their own clips at runtime (water splashes and steps), so
    /// the clip does not have to exist under Resources by name.
    /// </summary>
    public static void PlayAt(Vector3 position, AudioClip clip, float volume = 0.8f,
        float spatialBlend = 1f, float maxDistance = 32f, float pitchJitter = 0.05f,
        float pitch = 1f)
    {
        if (clip == null) return;

        GameObject go = new GameObject("GameSfxAt");
        go.transform.SetParent(Host, false);
        go.transform.position = position;

        AudioSource source = go.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.loop = false;
        source.spatialBlend = Mathf.Clamp01(spatialBlend);
        source.rolloffMode = AudioRolloffMode.Linear;
        source.minDistance = 1f;
        source.maxDistance = Mathf.Max(1f, maxDistance);
        source.dopplerLevel = 0f;
        source.pitch = Mathf.Max(0.05f, pitch) + Random.Range(-pitchJitter, pitchJitter);
        source.PlayOneShot(clip, Mathf.Clamp01(volume) * ChannelVolume);

        Object.Destroy(go, clip.length / Mathf.Max(0.01f, source.pitch) + 0.1f);
    }

    /// <summary>Same effect, but rate-limited by name so bursts do not machine-gun.</summary>
    public static void PlayLimited(string clipName, float cooldown, float volume = 0.7f)
    {
        if (string.IsNullOrEmpty(clipName)) return;

        float now = Time.unscaledTime;
        if (nextPlay.TryGetValue(clipName, out float next) && now < next) return;
        nextPlay[clipName] = now + Mathf.Max(0f, cooldown);
        Play(clipName, volume);
    }

    /// <summary>Attaches a looping effect to an existing object and returns its source.</summary>
    public static AudioSource AttachLoop(GameObject target, string clipName, float volume = 0.4f,
        float spatialBlend = 0f, float maxDistance = 30f)
    {
        if (target == null) return null;

        AudioClip clip = Clip(clipName);
        if (clip == null) return null;

        AudioSource source = target.GetComponent<AudioSource>();
        if (source == null) source = target.AddComponent<AudioSource>();

        source.playOnAwake = false;
        source.loop = true;
        source.clip = clip;
        source.spatialBlend = Mathf.Clamp01(spatialBlend);
        source.rolloffMode = AudioRolloffMode.Linear;
        source.minDistance = 1f;
        source.maxDistance = Mathf.Max(1f, maxDistance);
        source.dopplerLevel = 0f;
        source.volume = Mathf.Clamp01(volume) * ChannelVolume;
        source.pitch = 1f;
        source.Play();
        return source;
    }

    /// <summary>Current SFX channel volume; zero while the game is paused.</summary>
    private static float ChannelVolume
    {
        get
        {
            GameSettings.EnsureLoaded();
            return GameSettings.SfxVolume;
        }
    }

    /// <summary>Resolves (and caches) an effect clip by its short name.</summary>
    public static AudioClip Clip(string clipName)
    {
        if (cache.TryGetValue(clipName, out AudioClip cached)) return cached;

        AudioClip clip = Resources.Load<AudioClip>(Primary + clipName);
        if (clip == null) clip = Resources.Load<AudioClip>(Secondary + clipName);
        if (clip == null) clip = Resources.Load<AudioClip>(Legacy + clipName);

        cache[clipName] = clip;
        if (clip == null && missing.Add(clipName))
            Debug.LogWarning("[GameSfx] Missing clip: " + clipName);

        return clip;
    }

    private static AudioSource NextSource()
    {
        int index = nextIndex;
        nextIndex = (nextIndex + 1) % PoolSize;

        AudioSource source = pool[index];
        if (source != null) return source;

        GameObject go = new GameObject("GameSfx_" + index);
        go.transform.SetParent(Host, false);
        source = go.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.loop = false;
        source.spatialBlend = 0f;
        source.dopplerLevel = 0f;
        // Authored at 1 so the pause-menu channel mixer owns the real volume.
        source.volume = 1f;
        pool[index] = source;
        return source;
    }
}
