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
    private sealed class ReplayAudioObject
    {
        public GameObject gameObject;
        public float expiresAt;
    }
    private static readonly List<ReplayAudioObject> replayAudioObjects =
        new List<ReplayAudioObject>();

    private static int nextIndex;
    private static Transform host;

    /// <summary>Clears cached assets and pooled sources between play sessions.</summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        cache.Clear();
        missing.Clear();
        nextPlay.Clear();
        replayAudioObjects.Clear();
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
        if (ReplayManager.IsPlaying || string.IsNullOrEmpty(clipName)) return;

        AudioClip clip = Clip(clipName);
        if (clip == null) return;

        AudioSource source = NextSource();
        if (source == null) return;

        float pitch = 1f + Random.Range(-pitchJitter, pitchJitter);
        GameAudio.SetSourcePitch(source, pitch);
        float actualVolume = Mathf.Clamp01(volume) * ChannelVolume;
        source.PlayOneShot(clip, actualVolume);
        ReplayManager.RecordAudioEvent(clipName, Vector3.zero, actualVolume, pitch, 0f, 0f);
    }

    /// <summary>Plays a short effect at a world position.</summary>
    public static void PlayAt(Vector3 position, string clipName, float volume = 0.8f,
        float spatialBlend = 1f, float maxDistance = 32f, float pitchJitter = 0.05f,
        float pitch = 1f)
    {
        if (ReplayManager.IsPlaying || string.IsNullOrEmpty(clipName)) return;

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
        float actualPitch = Mathf.Max(0.05f, pitch) + Random.Range(-pitchJitter, pitchJitter);
        GameAudio.SetSourcePitch(source, actualPitch);
        float actualVolume = Mathf.Clamp01(volume) * ChannelVolume;
        source.PlayOneShot(clip, actualVolume);
        ReplayManager.RecordAudioEvent(clipName, position, actualVolume, actualPitch,
            Mathf.Clamp01(spatialBlend), maxDistance);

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
        if (ReplayManager.IsPlaying || clip == null) return;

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
        float actualPitch = Mathf.Max(0.05f, pitch) + Random.Range(-pitchJitter, pitchJitter);
        GameAudio.SetSourcePitch(source, actualPitch);
        float actualVolume = Mathf.Clamp01(volume) * ChannelVolume;
        source.PlayOneShot(clip, actualVolume);
        ReplayManager.RecordAudioEvent(clip.name, position, actualVolume, actualPitch,
            Mathf.Clamp01(spatialBlend), maxDistance);

        Object.Destroy(go, clip.length / Mathf.Max(0.01f, source.pitch) + 0.1f);
    }

    /// <summary>Same effect, but rate-limited by name so bursts do not machine-gun.</summary>
    public static void PlayLimited(string clipName, float cooldown, float volume = 0.7f)
    {
        if (ReplayManager.IsPlaying || string.IsNullOrEmpty(clipName)) return;

        float now = Time.unscaledTime;
        if (nextPlay.TryGetValue(clipName, out float next) && now < next) return;
        nextPlay[clipName] = now + Mathf.Max(0f, cooldown);
        Play(clipName, volume);
    }

    /// <summary>Attaches a looping effect to an existing object and returns its source.</summary>
    public static AudioSource AttachLoop(GameObject target, string clipName, float volume = 0.4f,
        float spatialBlend = 0f, float maxDistance = 30f)
    {
        if (ReplayManager.IsPlaying || target == null) return null;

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
        GameAudio.SetSourcePitch(source, 1f);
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

    /// <summary>Removes replay one-shots after their audio has elapsed in real time.</summary>
    public static void TickReplayAudio()
    {
        if (replayAudioObjects.Count == 0) return;

        float now = Time.unscaledTime;
        for (int i = replayAudioObjects.Count - 1; i >= 0; i--)
        {
            ReplayAudioObject audioObject = replayAudioObjects[i];
            if (audioObject != null && audioObject.gameObject != null && now < audioObject.expiresAt)
                continue;

            if (audioObject != null && audioObject.gameObject != null)
                Object.Destroy(audioObject.gameObject);
            replayAudioObjects.RemoveAt(i);
        }
    }

    /// <summary>Stops one-shots left over from the scene before a saved replay.</summary>
    public static void StopTransientAudioForReplay()
    {
        for (int i = 0; i < pool.Length; i++)
            if (pool[i] != null) pool[i].Stop();

        if (host != null)
        {
            for (int i = host.childCount - 1; i >= 0; i--)
            {
                Transform child = host.GetChild(i);
                if (child == null || child.name != "GameSfxAt") continue;
                AudioSource[] sources = child.GetComponentsInChildren<AudioSource>(true);
                for (int sourceIndex = 0; sourceIndex < sources.Length; sourceIndex++)
                    if (sources[sourceIndex] != null) sources[sourceIndex].Stop();
                Object.Destroy(child.gameObject);
            }
        }

        GameplayFx.StopTransientAudioForReplay();
        replayAudioObjects.Clear();
    }

    /// <summary>Plays an archived one-shot without recording it a second time.</summary>
    public static void PlayReplayEvent(string clipName, Vector3 position, float volume,
        float pitch, float spatialBlend, float maxDistance)
    {
        if (string.IsNullOrEmpty(clipName)) return;

        AudioClip clip = GameplayFx.ResolveReplayClip(clipName);
        if (clip == null && clipName.StartsWith("WaterStep"))
            clip = WaterSfx.ResolveReplayClip(clipName);
        if (clip == null) clip = Clip(clipName);
        if (clip == null) return;

        float actualPitch = Mathf.Max(0.05f, pitch);
        float actualVolume = Mathf.Clamp01(volume);
        float actualSpatialBlend = Mathf.Clamp01(spatialBlend);
        if (actualSpatialBlend <= 0.001f)
        {
            AudioSource pooled = NextSource();
            if (pooled == null) return;
            GameAudio.SetSourcePitch(pooled, actualPitch);
            pooled.PlayOneShot(clip, actualVolume);
            return;
        }

        GameObject go = new GameObject("GameSfxAt");
        go.transform.SetParent(Host, false);
        go.transform.position = position;

        AudioSource source = go.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.loop = false;
        source.spatialBlend = actualSpatialBlend;
        source.rolloffMode = AudioRolloffMode.Linear;
        source.minDistance = 1f;
        source.maxDistance = Mathf.Max(1f, maxDistance);
        source.dopplerLevel = 0f;
        GameAudio.SetSourcePitch(source, actualPitch);
        source.PlayOneShot(clip, actualVolume);
        replayAudioObjects.Add(new ReplayAudioObject
        {
            gameObject = go,
            expiresAt = Time.unscaledTime + clip.length / Mathf.Max(0.01f, source.pitch) + 0.1f
        });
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
