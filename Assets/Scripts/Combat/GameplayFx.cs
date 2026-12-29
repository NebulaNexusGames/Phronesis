using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Central access point for the downloaded CC0 combat effects.
/// Audio is played through a small pool of persistent 2D sources so volume does not
/// depend on camera distance and overlapping hits do not cut each other off.
/// Sprites live under Resources/FX and are never written at runtime.
/// </summary>
public static class GameplayFx
{
    private const string AudioRoot = "FX/Audio/";
    private const string SpriteRoot = "FX/Sprites/";
    // Debris is the project's standard opaque white square. Keep the old Spark
    // name as a replay-compatible alias, but never load the old spark texture.
    private const string SquareSpriteName = "Debris";
    private const string LegacySparkSpriteName = "Spark";

    private static readonly Dictionary<string, AudioClip> AudioCache = new Dictionary<string, AudioClip>();
    private static readonly Dictionary<string, Sprite> SpriteCache = new Dictionary<string, Sprite>();
    private static readonly HashSet<string> MissingAssets = new HashSet<string>();
    private static readonly Dictionary<string, float> NextHitSoundTimes = new Dictionary<string, float>();
    private static PhysicsMaterial debrisBounce;
    private static Collider[] debrisOverlapBuffer;
    private static readonly List<MonoBehaviour> GameplayBehaviourBuffer = new List<MonoBehaviour>();

    private const int SourceCount = 5;

    private static readonly AudioSource[] Sources = new AudioSource[SourceCount];
    private static int nextSource;

    private static AudioSource Source
    {
        get
        {
            int index = nextSource;
            nextSource = (nextSource + 1) % SourceCount;

            if (Sources[index] == null)
            {
                GameObject host = new GameObject("GameplayFxAudio_" + index);
                Object.DontDestroyOnLoad(host);
                AudioSource source = host.AddComponent<AudioSource>();
                source.playOnAwake = false;
                source.loop = false;
                source.spatialBlend = 0f;
                // Fixed per-source pitch keeps overlapping one-shots independent.
                GameAudio.SetSourcePitch(source, 0.95f + index * 0.025f);
                Sources[index] = source;
            }

            return Sources[index];
        }
    }

    public static void Play(string clipName, float volume = 0.7f)
    {
        if (ReplayManager.IsPlaying || string.IsNullOrEmpty(clipName)) return;

        AudioClip clip = Clip(clipName);
        if (clip == null) return;

        AudioSource source = Source;
        float actualVolume = Mathf.Clamp01(volume);
        source.PlayOneShot(clip, actualVolume);
        ReplayManager.RecordAudioEvent(clipName, Vector3.zero,
            source.volume * actualVolume, GameAudio.GetBasePitch(source), 0f, 0f);
    }

    /// <summary>One-shot effect heard clearly at any distance from its source.</summary>
    public static void PlayAt(Vector3 position, string clipName, float volume = 0.7f)
    {
        if (ReplayManager.IsPlaying || string.IsNullOrEmpty(clipName)) return;

        AudioClip clip = Clip(clipName);
        if (clip == null) return;

        // Keep combat impacts non-positional, but send them through GameSfx so
        // the SFX channel, replay capture, and replay cleanup stay consistent.
        GameSfx.PlayAt(position, clip, volume, 0f, 60f, 0f, 1f);
    }

    /// <summary>Looping flight sound owned by the projectile, stopped when it is destroyed.</summary>
    public static AudioSource AttachLoop(GameObject host, string clipName, float volume = 0.2f)
    {
        if (ReplayManager.IsPlaying || host == null) return null;

        AudioClip clip = Clip(clipName);
        if (clip == null) return null;

        AudioSource source = host.GetComponent<AudioSource>();
        if (source == null) source = host.AddComponent<AudioSource>();

        source.playOnAwake = false;
        source.loop = true;
        source.clip = clip;
        // Spatial flight: the source lives on the projectile, so distance from the
        // camera/player listener attenuates it naturally.
        source.spatialBlend = 1f;
        source.rolloffMode = AudioRolloffMode.Linear;
        source.minDistance = 1f;
        source.maxDistance = 22f;
        source.dopplerLevel = 0f;
        source.volume = Mathf.Clamp01(volume);
        GameAudio.SetSourcePitch(source, 1f);
        source.Play();
        return source;
    }

    private static AudioClip Clip(string clipName)
    {
        AudioClip clip;
        if (!AudioCache.TryGetValue(clipName, out clip))
        {
            // The Epidemic Sound replacement pack is the primary source; the old
            // CC0 pack remains as a fallback for anything that was not replaced.
            clip = Resources.Load<AudioClip>("SFX/FF_" + clipName);
            if (clip == null) clip = Resources.Load<AudioClip>(AudioRoot + clipName);
            AudioCache[clipName] = clip;
        }

        if (clip == null) WarnOnce(AudioRoot + clipName);
        return clip;
    }

    /// <summary>Stops pooled combat one-shots before replay starts.</summary>
    internal static void StopTransientAudioForReplay()
    {
        for (int i = 0; i < Sources.Length; i++)
            if (Sources[i] != null) Sources[i].Stop();
    }

    /// <summary>Rebuilds short combat voices that are generated at runtime.</summary>
    internal static AudioClip ResolveReplayClip(string clipName)
    {
        if (clipName == "PlayerHurtBlu") return ShortBluHurt();
        if (clipName == "PlayerHurtRose") return ShortRoseHurt();
        if (clipName == "PlayerHurtDuo") return ShortDuoHurt();
        if (clipName == "PlayerDeathBlu") return ShortBluDeath();
        if (clipName == "PlayerDeathRose") return ShortRoseDeath();
        return null;
    }

    public static void SpawnImpact(Vector3 position, Color color, float size = 1f)
    {
        Spawn("ImpactBurst", position, color, 0.45f * size, 1.5f * size, 0.22f, 240f, 60);
    }

    public static void SpawnSpark(Vector3 position, Color color, float size = 1f)
    {
        Spawn(SquareSpriteName, position, color, 0.2f * size, 0.85f * size, 0.18f, -180f, 61,
            recordName: LegacySparkSpriteName);
    }

    public static void SpawnRing(Vector3 position, Color color, float startSize, float endSize, float duration)
    {
        Spawn("ShockwaveRing", position, color, startSize, endSize, duration, 0f, 59);
    }

    /// <summary>Blue/green parry marker. The lifetime is the star's lit window.</summary>
    public static GameObject SpawnStar(Vector3 position, Color color, float lifetime)
    {
        Sprite sprite = SpriteAsset("ParryStar");
        if (sprite == null) return null;

        GameObject go = new GameObject("ParryStarFx");
        go.transform.position = new Vector3(position.x, position.y, position.z - 0.35f);

        SpriteRenderer renderer = go.AddComponent<SpriteRenderer>();
        renderer.sprite = sprite;
        renderer.color = color;
        renderer.sortingOrder = 64;

        TransientSpriteFx effect = go.AddComponent<TransientSpriteFx>();
        effect.Initialize(0.9f, 0.75f, lifetime, 0f, color);
        ReplayManager.RecordFxEvent("ParryStar", go.transform.position, color,
            0.9f, 0.75f, lifetime, 0f, 0f, 64);
        return go;
    }

    /// <summary>Small fading sprite left behind by dashes and flying projectiles.</summary>
    public static void SpawnTrail(Vector3 position, Color color, float size, float lifetime,
        string spriteName = "Debris")
    {
        // Safety net for heavy fights; normal single-projectile trails are untouched.
        if (TransientSpriteFx.LiveCount >= GamePerformanceBudget.MaxLiveTrailFx) return;
        Spawn(spriteName, position, color, size, size * 0.5f, lifetime, 0f, 58);
    }

    /// <summary>
    /// Physics-driven square shards: real Rigidbody gravity/velocity/angular velocity
    /// and a bouncy collider, so they arc and scatter under the engine's physics.
    /// </summary>
    public static void SpawnDebris(Vector3 position, Color color, int count, float speed, float size)
    {
        SpawnDebris(position, color, color, count, speed, size);
    }

    /// <summary>Alternates two colors per shard, e.g. blue/pink acid glass.</summary>
    public static void SpawnDebris(Vector3 position, Color colorA, Color colorB,
        int count, float speed, float size)
    {
        Sprite sprite = SpriteAsset("Debris");
        if (sprite == null) return;

        if (debrisBounce == null)
        {
            debrisBounce = new PhysicsMaterial("CombatDebrisBounce")
            {
                bounciness = 0.35f,
                dynamicFriction = 0.4f,
                staticFriction = 0.4f,
                bounceCombine = PhysicsMaterialCombine.Maximum
            };
        }

        Vector3 spawn = new Vector3(position.x, position.y, position.z - 0.2f);
        int nearbyCount = DamageQueryFilter.OverlapSphereNonAlloc(spawn, 1.5f, ~0,
            QueryTriggerInteraction.Ignore, ref debrisOverlapBuffer);

        for (int i = 0; i < count; i++)
        {
            Color tint = Random.value < 0.5f ? colorA : colorB;

            GameObject go = new GameObject("DebrisFx");
            go.transform.position = spawn;
            go.transform.rotation = Quaternion.Euler(0f, 0f, Random.Range(0f, 360f));

            SpriteRenderer renderer = go.AddComponent<SpriteRenderer>();
            renderer.sprite = sprite;
            renderer.color = tint;
            renderer.sortingOrder = 63;

            BoxCollider collider = go.AddComponent<BoxCollider>();
            collider.size = Vector3.one * 2.2f;
            collider.material = debrisBounce;

            Rigidbody body = go.AddComponent<Rigidbody>();
            body.mass = 0.05f;
            body.useGravity = true;
            body.constraints = RigidbodyConstraints.FreezePositionZ |
                               RigidbodyConstraints.FreezeRotationX |
                               RigidbodyConstraints.FreezeRotationY;
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;

            // Debris must not shove characters or register as hits; it only bounces on scenery.
            for (int n = 0; n < nearbyCount; n++)
            {
                Collider nearbyCollider = debrisOverlapBuffer[n];
                if (nearbyCollider == null || nearbyCollider == collider) continue;
                if (IsGameplayCollider(nearbyCollider))
                    Physics.IgnoreCollision(collider, nearbyCollider, true);
            }

            Vector2 direction = Random.insideUnitCircle;
            if (direction.sqrMagnitude < 0.001f) direction = Random.insideUnitCircle.normalized;
            direction.Normalize();

            body.linearVelocity = new Vector3(
                direction.x * speed * Random.Range(0.65f, 1.2f),
                Mathf.Abs(direction.y) * speed + Random.Range(1f, 3f),
                0f);
            body.angularVelocity = Vector3.forward * Random.Range(-900f, 900f);

            TransientSpriteFx fx = go.AddComponent<TransientSpriteFx>();
            float debrisDuration = Random.Range(0.9f, 1.4f);
            fx.Initialize(size, size * 0.55f, debrisDuration, 0f, tint);
            ReplayManager.RecordFxEvent("Debris", spawn, tint, size, size * 0.55f,
                debrisDuration, 0f, go.transform.rotation.eulerAngles.z, 63);
        }
    }

    private static bool IsGameplayCollider(Collider c)
    {
        DamageQueryFilter.GetBehaviours(c, GameplayBehaviourBuffer);
        for (int i = 0; i < GameplayBehaviourBuffer.Count; i++)
        {
            MonoBehaviour behaviour = GameplayBehaviourBuffer[i];
            if (behaviour is PlayerHealth || behaviour is CharacterBody ||
                behaviour is MobHealth || behaviour is IDamageable) return true;
        }
        return false;
    }

    /// <summary>Visual-only hit feedback. Never plays a sound for a training dummy.</summary>
    public static void SpawnHit(Vector3 position, float size = 1f)
    {
        SpawnSpark(position, new Color(1f, 0.95f, 0.6f, 1f), size);
        SpawnSpark(position + new Vector3(0f, 0.12f * size, 0f),
            new Color(0.7f, 0.95f, 1f, 1f), size * 0.55f);
    }

    /// <summary>Mob damage feedback. hitSound may be a weapon-specific CC0 clip.</summary>
    public static void SpawnMobHit(Vector3 position, string hitSound = "MobHit")
    {
        SpawnHit(position, 1.1f);

        // Acid clouds can damage several times per second; keep that from turning
        // into a machine-gun of identical impact sounds.
        float nextTime;
        if (!NextHitSoundTimes.TryGetValue(hitSound, out nextTime) || Time.unscaledTime >= nextTime)
        {
            Play(hitSound, 0.5f);
            NextHitSoundTimes[hitSound] = Time.unscaledTime + 0.06f;
        }
    }

    /// <summary>Which half of the party a vocal effect belongs to.</summary>
    public enum PlayerHurtVoice
    {
        Love,
        Blu,
        Rose
    }

    public static void SpawnPlayerHurt(Vector3 position, PlayerHurtVoice voice = PlayerHurtVoice.Love)
    {
        if (ReplayManager.IsPlaying) return;

        SpawnSpark(position, new Color(1f, 0.28f, 0.3f, 1f), 1f);
        SpawnSpark(position + Vector3.up * 0.15f, new Color(1f, 0.55f, 0.35f, 1f), 0.7f);

        // One hit, one voice: the take is picked by whoever lost the HP, never by
        // the merge state. Love only survives as a fallback when a caller has no
        // damaged half at all; normal damage always passes Blu or Rose.
        AudioClip clip = voice == PlayerHurtVoice.Blu ? ShortBluHurt()
            : voice == PlayerHurtVoice.Rose ? ShortRoseHurt()
            : ShortDuoHurt();
        if (clip != null)
        {
            AudioSource source = Source;
            const float volume = 0.85f;
            source.PlayOneShot(clip, volume);
            ReplayManager.RecordAudioEvent(clip.name, Vector3.zero,
                source.volume * volume, GameAudio.GetBasePitch(source), 0f, 0f);
            return;
        }

        Play("PlayerHurt", 0.8f);
    }

    private static AudioClip shortDuoHurt;
    private static AudioClip shortBluHurt;
    private static AudioClip shortRoseHurt;
    private static AudioClip shortBluDeath;
    private static AudioClip shortRoseDeath;
    private static float lastPlayerDeathAt = -10f;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetHurtClips()
    {
        // These are runtime-created clips, not Resources assets; release them so
        // a new play session does not leak the previous takes.
        Object.Destroy(shortDuoHurt);
        Object.Destroy(shortBluHurt);
        Object.Destroy(shortRoseHurt);
        Object.Destroy(shortBluDeath);
        Object.Destroy(shortRoseDeath);

        shortDuoHurt = null;
        shortBluHurt = null;
        shortRoseHurt = null;
        shortBluDeath = null;
        shortRoseDeath = null;
        lastPlayerDeathAt = -10f;
    }

    /// <summary>Where the generated combat takes live inside Resources.</summary>
    private const string CombatVoiceRoot = "SFX/";

    /// <summary>Blu's hurt: a short pained cry in his dialogue voice (CosyVoice 3).</summary>
    private static AudioClip ShortBluHurt()
    {
        if (shortBluHurt != null) return shortBluHurt;
        shortBluHurt = BuildTtsTake("FF_PlayerHurtBlu", "PlayerHurtBlu")
            ?? BuildExhale("PlayerHurtBlu", 0.32f, 120f, 92f, 500f, 1150f,
                0.5f, 0.14f, 0.05f, 0f, 0.03f, 0.34f, 6500f)
            ?? BuildHalfVoice(Clip("PlayerHurt"), 0.92f, true, 0.45f, "PlayerHurtBlu");
        return shortBluHurt;
    }

    /// <summary>Rose's hurt: a short pained cry in her dialogue voice (CosyVoice 3).</summary>
    private static AudioClip ShortRoseHurt()
    {
        if (shortRoseHurt != null) return shortRoseHurt;
        shortRoseHurt = BuildTtsTake("FF_PlayerHurtRose", "PlayerHurtRose")
            ?? BuildExhale("PlayerHurtRose", 0.29f, 176f, 142f, 640f, 1480f,
                0.48f, 0.12f, 0.04f, 0f, 0.03f, 0.34f, 7200f)
            ?? BuildHalfVoice(Clip("PlayerHurt"), 1.22f, false, 0.45f, "PlayerHurtRose");
        return shortRoseHurt;
    }

    /// <summary>Blu's death: the recorded cry, played exactly as voiced.</summary>
    private static AudioClip ShortBluDeath()
    {
        if (shortBluDeath != null) return shortBluDeath;
        shortBluDeath = BuildTtsTake("FF_PlayerDeathBlu", "PlayerDeathBlu")
            ?? BuildExhale("PlayerDeathBlu", 1.15f, 98f, 68f, 420f, 980f,
                0.58f, 0.52f, 0.16f, 0.45f, 0.07f, 0.45f, 1800f)
            ?? BuildHalfVoice(Clip("PlayerDeath"), 0.8f, true, 1.45f, "PlayerDeathBlu");
        return shortBluDeath;
    }

    /// <summary>Rose's death: the recorded cry, played exactly as voiced.</summary>
    private static AudioClip ShortRoseDeath()
    {
        if (shortRoseDeath != null) return shortRoseDeath;
        shortRoseDeath = BuildTtsTake("FF_PlayerDeathRose", "PlayerDeathRose")
            ?? BuildExhale("PlayerDeathRose", 1f, 142f, 100f, 540f, 1250f,
                0.55f, 0.46f, 0.12f, 0.38f, 0.07f, 0.45f, 2100f)
            ?? BuildHalfVoice(Clip("PlayerDeath"), 1.22f, false, 1.1f, "PlayerDeathRose");
        return shortRoseDeath;
    }

    /// <summary>
    /// Loads an Epidemic Sound take in the active language, preferring the
    /// Russian master when the English one is missing. Returns null so the
    /// caller can fall back to the synthesized breath.
    /// </summary>
    private static AudioClip LoadCombatVoice(string baseName)
    {
        string language = Localization.Language == GameLanguage.English ? "_en" : "_ru";
        AudioClip clip = Resources.Load<AudioClip>(CombatVoiceRoot + baseName + language);
        if (clip == null) clip = Resources.Load<AudioClip>(CombatVoiceRoot + baseName + "_ru");
        return clip;
    }

    /// <summary>
    /// Turns a recorded voiceover into a combat take. Leading and trailing
    /// silence is trimmed (TTS pads its output, which would delay the sound off
    /// the hit), then the take is normalised and given micro-fades. The voice is
    /// otherwise untouched: hurt and death must stay the sharp, expressive cry
    /// that was recorded, with no pitch drop, modulation, noise or low-pass.
    /// </summary>
    private static AudioClip BuildTtsTake(string baseName, string name)
    {
        AudioClip source = LoadCombatVoice(baseName);
        if (source == null) return null;

        int channels = Mathf.Max(1, source.channels);
        int frequency = Mathf.Max(1, source.frequency);
        int total = source.samples;
        if (total <= 1) return null;

        float[] input = new float[total * channels];
        if (!source.GetData(input, 0)) return null;

        int startFrame = 0;
        int endFrame = total - 1;
        if (!TrimSilence(input, total, channels, frequency, ref startFrame, ref endFrame)) return null;

        int outputFrames = endFrame - startFrame + 1;
        if (outputFrames <= 1) return null;

        float[] output = new float[outputFrames * channels];
        for (int i = 0; i < outputFrames; i++)
        {
            float value = 0f;
            for (int c = 0; c < channels; c++)
                value += input[(startFrame + i) * channels + c];
            value /= channels;
            for (int c = 0; c < channels; c++) output[i * channels + c] = value;
        }

        float peak = 0f;
        for (int i = 0; i < output.Length; i++) peak = Mathf.Max(peak, Mathf.Abs(output[i]));
        if (peak > 0.0001f)
        {
            float gain = 0.9f / peak;
            for (int i = 0; i < output.Length; i++) output[i] = Mathf.Clamp(output[i] * gain, -1f, 1f);
        }

        int attack = Mathf.Clamp(Mathf.RoundToInt(frequency * 0.004f), 0, Mathf.Max(1, outputFrames / 4));
        int release = Mathf.Clamp(Mathf.RoundToInt(frequency * 0.03f), 1, Mathf.Max(1, outputFrames / 2));

        for (int i = 0; i < outputFrames; i++)
        {
            float g = 1f;
            if (attack > 0 && i < attack) g *= i / (float)attack;
            int fromEnd = outputFrames - 1 - i;
            if (fromEnd < release) g *= fromEnd / (float)release;
            for (int c = 0; c < channels; c++) output[i * channels + c] *= g;
        }

        AudioClip clip = AudioClip.Create(name, outputFrames, channels, frequency, false);
        clip.SetData(output, 0);
        return clip;
    }

    /// <summary>
    /// Finds the first and last audible frame of a take, with a small pad so the
    /// attack and tail are not clipped. Threshold follows the clip's own peak so
    /// a quiet recording is not mistaken for silence.
    /// </summary>
    private static bool TrimSilence(float[] data, int total, int channels, int frequency,
        ref int startFrame, ref int endFrame)
    {
        float peak = 0f;
        for (int i = 0; i < total; i++)
        {
            for (int c = 0; c < channels; c++)
                peak = Mathf.Max(peak, Mathf.Abs(data[i * channels + c]));
        }

        if (peak <= 0.0005f) return false;

        float threshold = peak * 0.05f;
        int pad = Mathf.RoundToInt(frequency * 0.02f);

        int first = 0;
        while (first < total && FrameLevel(data, first, channels) < threshold) first++;
        int last = total - 1;
        while (last > first && FrameLevel(data, last, channels) < threshold) last--;

        startFrame = Mathf.Clamp(first - pad, 0, total - 1);
        endFrame = Mathf.Clamp(last + pad, startFrame, total - 1);
        return endFrame > startFrame;
    }

    private static float FrameLevel(float[] data, int frame, int channels)
    {
        float level = 0f;
        for (int c = 0; c < channels; c++)
            level = Mathf.Max(level, Mathf.Abs(data[frame * channels + c]));
        return level;
    }

    /// <summary>
    /// Builds all four combat takes ahead of time so no first hit or first death
    /// pays for loading and trimming the recordings. Keeping them ready also
    /// guarantees that resetting the static cache can never leave a silent hit.
    /// </summary>
    public static void PrewarmPlayerVoices()
    {
        ShortBluHurt();
        ShortRoseHurt();
        ShortBluDeath();
        ShortRoseDeath();
    }

    /// <summary>
    /// The takes are language-specific recordings, so a language switch must
    /// rebuild them; otherwise English dialogue plays over Russian combat yells.
    /// </summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void WatchLanguage()
    {
        Localization.LanguageChanged -= OnLanguageChanged;
        Localization.LanguageChanged += OnLanguageChanged;
    }

    private static void OnLanguageChanged()
    {
        ResetHurtClips();
        PrewarmPlayerVoices();
    }

    /// <summary>
    /// Builds a breath-first vocal effect. A short breath noise is shaped by two
    /// vowel formants and mixed with a weak glottal buzz; the result reads as an
    /// exhaled "uh" without any word, pitch contour or recorded speech. Death
    /// takes lower formants, a longer body and heavy slow-noise modulation, which
    /// turns the same breath into a rasp.
    /// </summary>
    private static AudioClip BuildExhale(string name, float seconds,
        float pitchStart, float pitchEnd, float formant1, float formant2,
        float breathMix, float roughness, float rasp, float growl,
        float attack, float releaseStart, float lowPassHz)
    {
        const int frequency = 48000;
        int samples = Mathf.Max(1, Mathf.RoundToInt(frequency * seconds));
        float[] data = new float[samples];

        Biquad band1 = Biquad.BandPass(formant1, 4.5f, frequency);
        Biquad band2 = Biquad.BandPass(formant2, 6f, frequency);

        float lowPass = 1f - Mathf.Exp(-2f * Mathf.PI * Mathf.Clamp(lowPassHz, 200f, 12000f) / frequency);
        uint state = SeedFromName(name);

        float phase = 0f;
        float slowNoise = 0f;
        float filtered = 0f;

        for (int i = 0; i < samples; i++)
        {
            float t = samples > 1 ? i / (float)(samples - 1) : 0f;

            // Two noise draws per sample: a fast one for the breath itself and
            // a heavily smoothed one for the hoarse, breaking texture.
            float noise = NextNoise(ref state);
            slowNoise += (NextNoise(ref state) - slowNoise) * 0.0025f;

            float pitch = Mathf.Lerp(pitchStart, pitchEnd, t);
            if (roughness > 0.25f) pitch *= 1f + 0.04f * slowNoise;

            phase += pitch / frequency;
            phase -= Mathf.Floor(phase);

            // A handful of harmonics is enough: the formant filters sculpt the
            // buzz into a vowel, and the band limit keeps the synthesis clean.
            float voiced = 0f;
            for (int harmonic = 1; harmonic <= 8; harmonic++)
            {
                float partial = pitch * harmonic;
                if (partial > frequency * 0.45f) break;
                voiced += Mathf.Sin(2f * Mathf.PI * phase * harmonic) / harmonic;
            }
            voiced *= 0.6f;

            if (growl > 0f)
                voiced *= 1f - growl * (0.5f + 0.5f * slowNoise);

            // The breath is instant, the voicing swells over ~25 ms, which is
            // what separates a grunt from a hiss.
            float voiceRamp = Mathf.Clamp01(i / (frequency * 0.025f));
            float source = (1f - breathMix) * voiced * voiceRamp + breathMix * noise;

            float value = band1.Process(source) * 0.9f + band2.Process(source) * 0.4f;
            value *= 1f - roughness * (0.5f + 0.5f * slowNoise);
            value += rasp * noise * (0.35f + 0.65f * (1f - voiceRamp));

            filtered += (value - filtered) * lowPass;
            value = filtered * AmplitudeEnvelope(t, attack, releaseStart);

            data[i] = value;
        }

        float peak = 0f;
        for (int i = 0; i < samples; i++) peak = Mathf.Max(peak, Mathf.Abs(data[i]));
        float gain = peak > 0.0001f ? 0.9f / peak : 1f;
        for (int i = 0; i < samples; i++) data[i] = Mathf.Clamp(data[i] * gain, -1f, 1f);

        AudioClip clip = AudioClip.Create(name, samples, 1, frequency, false);
        clip.SetData(data, 0);
        return clip;
    }

    /// <summary>Soft attack, full body, then a squared decay to silence.</summary>
    private static float AmplitudeEnvelope(float t, float attack, float releaseStart)
    {
        if (t <= 0f || t >= 1f) return 0f;

        float envelope = 1f;
        if (attack > 0f && t < attack) envelope = t / attack;

        if (t > releaseStart)
        {
            float q = (1f - t) / Mathf.Max(0.001f, 1f - releaseStart);
            envelope *= q * q;
        }

        return envelope;
    }

    /// <summary>Deterministic xorshift noise so every build of a take is identical.</summary>
    private static float NextNoise(ref uint state)
    {
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        return (state & 0xFFFFFF) / 8388608f - 1f;
    }

    private static uint SeedFromName(string name)
    {
        uint hash = 2166136261u;
        for (int i = 0; i < name.Length; i++)
        {
            hash ^= name[i];
            hash *= 16777619u;
        }

        return hash | 1u;
    }

    /// <summary>Two-pole resonant band used as a vowel formant.</summary>
    private struct Biquad
    {
        private float b0, b1, b2, a1, a2, z1, z2;

        public static Biquad BandPass(float frequency, float q, int sampleRate)
        {
            float w0 = 2f * Mathf.PI * Mathf.Clamp(frequency, 20f, sampleRate * 0.45f) / sampleRate;
            float alpha = Mathf.Sin(w0) / (2f * Mathf.Max(0.1f, q));
            float a0 = 1f + alpha;

            Biquad filter = default;
            filter.b0 = alpha / a0;
            filter.b1 = 0f;
            filter.b2 = -alpha / a0;
            filter.a1 = -2f * Mathf.Cos(w0) / a0;
            filter.a2 = (1f - alpha) / a0;
            return filter;
        }

        public float Process(float input)
        {
            float output = b0 * input + z1;
            z1 = b1 * input - a1 * output + z2;
            z2 = b2 * input - a2 * output;
            return output;
        }
    }

    /// <summary>
    /// Plays the death cry of the half that just died, at its body. Blu and Rose
    /// each get their own take so a death always identifies the character that
    /// fell, instead of one shared clip for both.
    /// </summary>
    public static void PlayPlayerDeath(Vector3 position, PlayerHurtVoice voice)
    {
        if (ReplayManager.IsPlaying) return;

        // A merged body can kill both halves in the same frame (crush). That is
        // one event, so only the first cry of the frame is allowed through.
        float now = Time.unscaledTime;
        if (now - lastPlayerDeathAt < 0.2f) return;
        lastPlayerDeathAt = now;

        AudioClip clip = voice == PlayerHurtVoice.Blu ? ShortBluDeath()
            : voice == PlayerHurtVoice.Rose ? ShortRoseDeath()
            : null;

        if (clip != null)
        {
            GameSfx.PlayAt(position, clip, volume: 0.9f, spatialBlend: 1f,
                maxDistance: 32f, pitchJitter: 0f);
            return;
        }

        GameSfx.PlayAt(position, "PlayerDeath", 0.85f, 0.85f, 30f);
    }

    /// <summary>
    /// Builds a single-voice take from a one-voice source clip. The source is
    /// cropped to <paramref name="keepSeconds"/>, resampled to change the pitch
    /// and run through a one-pole filter to make Blu darker and Rose brighter.
    /// Only one voice ever comes out, so a hit or death can never play the other
    /// character on top.
    /// </summary>
    private static AudioClip BuildHalfVoice(AudioClip source, float pitch, bool lowVoice,
        float keepSeconds, string name)
    {
        if (source == null) return null;

        int channels = Mathf.Max(1, source.channels);
        int keep = Mathf.Clamp(Mathf.RoundToInt(source.frequency * keepSeconds), 1, source.samples);
        if (keep <= 1) return null;

        float[] input = new float[keep * channels];
        if (!source.GetData(input, 0)) return null;

        int outputSamples = Mathf.Max(1, Mathf.RoundToInt(keep / pitch));
        float[] output = new float[outputSamples * channels];

        // One-pole smoothing coefficient: dark for Blu, gentle for Rose's high-pass.
        float a = lowVoice ? 0.30f : 0.10f;
        float gain = lowVoice ? 1.15f : 1.35f;
        float[] low = new float[channels];

        for (int i = 0; i < outputSamples; i++)
        {
            float pos = i * pitch;
            int i0 = Mathf.Min(keep - 1, Mathf.FloorToInt(pos));
            int i1 = Mathf.Min(keep - 1, i0 + 1);
            float frac = pos - i0;

            for (int c = 0; c < channels; c++)
            {
                float x = Mathf.Lerp(input[i0 * channels + c], input[i1 * channels + c], frac);
                low[c] += a * (x - low[c]);
                float y = lowVoice ? low[c] : (x - low[c]);
                output[i * channels + c] = Mathf.Clamp(y * gain, -1f, 1f);
            }
        }

        int fade = Mathf.Min(Mathf.RoundToInt(source.frequency * 0.005f), outputSamples / 4);
        for (int i = 0; i < fade; i++)
        {
            float g = i / (float)fade;
            for (int c = 0; c < channels; c++)
            {
                output[i * channels + c] *= g;
                output[(outputSamples - 1 - i) * channels + c] *= g;
            }
        }

        AudioClip clip = AudioClip.Create(name, outputSamples, channels, source.frequency, false);
        clip.SetData(output, 0);
        return clip;
    }

    /// <summary>
    /// The authored <c>PlayerHurtLove</c> clip mixes Blu's and Rose's new pained
    /// cries in unison. It is already short, so this keeps the first attack with
    /// a soft release in case a future take runs long.
    /// </summary>
    private static AudioClip ShortDuoHurt()
    {
        if (shortDuoHurt != null) return shortDuoHurt;

        AudioClip source = Clip("PlayerHurtLove");
        if (source == null) return null;

        const float keepSeconds = 0.38f;
        const float releaseSeconds = 0.12f;
        const float attackSeconds = 0.006f;

        int channels = Mathf.Max(1, source.channels);
        int keep = Mathf.Clamp(Mathf.RoundToInt(source.frequency * keepSeconds), 1, source.samples);
        float[] samples = new float[keep * channels];
        source.GetData(samples, 0);

        int release = Mathf.Clamp(Mathf.RoundToInt(source.frequency * releaseSeconds), 1, keep);
        int attack = Mathf.Clamp(Mathf.RoundToInt(source.frequency * attackSeconds), 1, keep);
        for (int i = 0; i < keep; i++)
        {
            float gain = 1f;
            if (i < attack) gain = i / (float)attack;
            int fromEnd = keep - i;
            if (fromEnd <= release) gain *= fromEnd / (float)release;
            for (int c = 0; c < channels; c++) samples[i * channels + c] *= gain;
        }

        shortDuoHurt = AudioClip.Create("PlayerHurtDuo", keep, channels, source.frequency, false);
        shortDuoHurt.SetData(samples, 0);
        return shortDuoHurt;
    }

    private static void Spawn(string spriteName, Vector3 position, Color color,
        float startScale, float endScale, float duration, float spin, int sortingOrder,
        float angle = 0f, string recordName = null)
    {
        Sprite sprite = SpriteAsset(spriteName);
        if (sprite == null) return;

        GameObject go = new GameObject(spriteName + "Fx");
        go.transform.position = new Vector3(position.x, position.y, position.z - 0.35f);
        go.transform.rotation = Quaternion.Euler(0f, 0f, angle);

        SpriteRenderer renderer = go.AddComponent<SpriteRenderer>();
        renderer.sprite = sprite;
        renderer.color = color;
        renderer.sortingOrder = sortingOrder;

        TransientSpriteFx effect = go.AddComponent<TransientSpriteFx>();
        effect.Initialize(startScale, endScale, duration, spin, color);
        ReplayManager.RecordFxEvent(string.IsNullOrEmpty(recordName) ? spriteName : recordName,
            go.transform.position, color, startScale, endScale, duration, spin, angle, sortingOrder);
    }

    /// <summary>Recreates one recorded transient FX during replay playback.
    /// Position is the final world position (no gameplay offsets applied).</summary>
    public static void PlaybackSpawnFx(string spriteName, Vector3 position, Color color,
        float startScale, float endScale, float duration, float spin, float angle,
        int sortingOrder)
    {
        Sprite sprite = SpriteAsset(spriteName);
        if (sprite == null) return;

        GameObject go = new GameObject(spriteName + "Fx");
        go.transform.position = position;
        go.transform.rotation = Quaternion.Euler(0f, 0f, angle);

        SpriteRenderer renderer = go.AddComponent<SpriteRenderer>();
        renderer.sprite = sprite;
        renderer.color = color;
        renderer.sortingOrder = sortingOrder;

        TransientSpriteFx effect = go.AddComponent<TransientSpriteFx>();
        effect.Initialize(startScale, endScale, duration, spin, color);
    }

    private static Sprite SpriteAsset(string spriteName)
    {
        // Older archives can still contain Spark events. Resolve those events to
        // the same square used by new trails instead of reviving the old texture.
        string assetName = spriteName == LegacySparkSpriteName ? SquareSpriteName : spriteName;
        Sprite sprite;
        if (!SpriteCache.TryGetValue(assetName, out sprite))
        {
            sprite = Resources.Load<Sprite>(SpriteRoot + assetName);
            SpriteCache[assetName] = sprite;
        }

        if (sprite == null) WarnOnce(SpriteRoot + assetName);
        return sprite;
    }

    private static void WarnOnce(string resourcePath)
    {
        if (!MissingAssets.Add(resourcePath)) return;
        Debug.LogWarning("[GameplayFx] Missing resource: " + resourcePath);
    }
}
