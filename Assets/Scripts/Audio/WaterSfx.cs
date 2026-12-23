using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Water splashes and footsteps. All sounds are derived from the authored
/// <c>AcidSplash</c> clip: the full clip is the body entering the water, and a
/// few short slices with a soft fade are the footsteps. Slicing at runtime
/// avoids shipping extra audio files and lets each step pick a different slice,
/// so walking through water does not sound like a looping sample.
/// </summary>
public static class WaterSfx
{
    private const string SourceClip = "AcidSplash";

    private static AudioClip splash;
    private static readonly List<AudioClip> steps = new List<AudioClip>();
    private static AudioClip[] stepBuffer;
    private static int nextStep;
    private static bool failed;

    /// <summary>Static caches survive between Play sessions when domain reload is off.</summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        // Only the step slices are runtime-created clips; the splash is a
        // Resources asset and must never be destroyed.
        for (int i = 0; i < steps.Count; i++)
            if (steps[i] != null) Object.Destroy(steps[i]);

        splash = null;
        steps.Clear();
        stepBuffer = null;
        nextStep = 0;
        failed = false;
    }

    /// <summary>
    /// Big splash when a body breaks the surface. <paramref name="strength"/> is
    /// 0..1: heavier falls are louder, lower and longer.
    /// </summary>
    public static void PlaySplash(Vector3 position, float strength = 0.5f)
    {
        AudioClip clip = Splash();
        if (clip == null) return;

        float s = Mathf.Clamp01(strength);
        GameSfx.PlayAt(position, clip,
            Mathf.Lerp(0.30f, 0.75f, s), 1f, 26f, 0.05f, Mathf.Lerp(1.08f, 0.82f, s));
    }

    /// <summary>A short step through shallow water.</summary>
    public static void PlayStep(Vector3 position, float speed = 3f)
    {
        AudioClip[] clips = Steps();
        if (clips == null || clips.Length == 0) return;

        AudioClip clip = clips[nextStep % clips.Length];
        nextStep = (nextStep + 1) % clips.Length;

        float volume = Mathf.Clamp01(0.10f + speed * 0.016f);
        GameSfx.PlayAt(position, clip, volume, 0.9f, 20f, 0.09f, 1f);
    }

    internal static AudioClip ResolveReplayClip(string clipName)
    {
        if (clipName == SourceClip) return Splash();
        const string stepPrefix = "WaterStep";
        if (string.IsNullOrEmpty(clipName) || !clipName.StartsWith(stepPrefix)) return null;
        if (!int.TryParse(clipName.Substring(stepPrefix.Length), out int index)) return null;

        AudioClip[] clips = Steps();
        return clips != null && index >= 0 && index < clips.Length ? clips[index] : null;
    }

    private static AudioClip Splash()
    {
        if (splash != null || failed) return splash;
        splash = GameSfx.Clip(SourceClip);
        if (splash == null) failed = true;
        return splash;
    }

    /// <summary>
    /// Builds the step slices on first use. Each slice is a short window of the
    /// splash with short fades at both ends, so it reads as a wet tap rather
    /// than a cut-off splash.
    /// </summary>
    private static AudioClip[] Steps()
    {
        if (stepBuffer != null) return stepBuffer;

        AudioClip source = Splash();
        if (source == null) return null;

        if (!source.LoadAudioData()) return null;

        int frequency = source.frequency;
        int channels = Mathf.Max(1, source.channels);
        int totalFrames = source.samples;
        if (totalFrames <= 0) return null;

        // Three windows spread through the clip; the body of a splash has the
        // most water-like noise after the initial attack.
        float[] starts = { 0.04f, 0.16f, 0.30f };
        float window = 0.22f;

        for (int i = 0; i < starts.Length; i++)
        {
            int first = Mathf.RoundToInt(starts[i] * frequency) * channels;
            int frames = Mathf.RoundToInt(window * frequency);
            int count = frames * channels;
            if (first + count > totalFrames * channels)
                count = Mathf.Max(0, totalFrames * channels - first);
            if (count <= 0) continue;

            float[] data = new float[count];
            if (!source.GetData(data, first / channels)) continue;

            int fade = Mathf.Min(Mathf.RoundToInt(frequency * 0.03f), frames / 3);
            int actualFrames = count / channels;
            for (int f = 0; f < fade; f++)
            {
                float gain = f / (float)fade;
                for (int c = 0; c < channels; c++)
                {
                    data[f * channels + c] *= gain;
                    data[(actualFrames - 1 - f) * channels + c] *= gain;
                }
            }

            AudioClip clip = AudioClip.Create("WaterStep" + i, actualFrames, channels, frequency, false);
            clip.SetData(data, 0);
            steps.Add(clip);
        }

        stepBuffer = steps.ToArray();
        return stepBuffer;
    }
}
