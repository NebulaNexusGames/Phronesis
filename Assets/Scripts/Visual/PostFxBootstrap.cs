using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

/// <summary>
/// Installs the game-wide post-processing look: bloom (the neon/crystal glow
/// and the "light shafts" that used to be drawn as quads), a soft vignette,
/// ACES tonemapping and a gentle colour grade. One global volume per scene is
/// created at runtime, and the gameplay camera is switched to post-processing.
/// </summary>
public static class PostFxBootstrap
{
    private static Volume volume;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        volume = null;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        SceneManager.sceneLoaded += OnSceneLoaded;
        Apply();
    }

    private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        Apply();
    }

    private static void Apply()
    {
        Camera camera = Camera.main;
        if (camera != null)
        {
            camera.allowHDR = true;
            UniversalAdditionalCameraData data = camera.GetUniversalAdditionalCameraData();
            if (data != null) data.renderPostProcessing = true;
        }

        if (volume == null)
        {
            GameObject host = new GameObject("[PostFX]");
            volume = host.AddComponent<Volume>();
            volume.isGlobal = true;
            volume.priority = 100f;
            volume.weight = 1f;
            volume.sharedProfile = BuildProfile();
            Object.DontDestroyOnLoad(host);
        }

        // A mesh wearing the flat 2D lava shader would be see-through from the
        // inside; upgrade every authored world lava surface to the opaque 3D
        // version so it reads as a solid object.
        LavaLampMaterial.UpgradeSceneMeshes();
    }

    private static VolumeProfile BuildProfile()
    {
        VolumeProfile profile = ScriptableObject.CreateInstance<VolumeProfile>();
        profile.name = "Phronesis PostFX";
        profile.hideFlags = HideFlags.DontSave;

        // URP 17.6's build stripper scans serialized VolumeProfile assets under
        // Assets, not this runtime-created profile. DefaultVolumeProfile carries
        // the effect types and LQ Bloom used here; SampleSceneProfile also retains
        // HQ Bloom. Keep those serialized declarations while stripping is enabled.
        Bloom bloom = profile.Add<Bloom>(true);
        bloom.intensity.Override(1.35f);
        bloom.threshold.Override(0.92f);
        bloom.scatter.Override(0.72f);
        bloom.tint.Override(new Color(0.95f, 0.97f, 1f, 1f));

        Vignette vignette = profile.Add<Vignette>(true);
        vignette.intensity.Override(0.24f);
        vignette.smoothness.Override(0.55f);
        vignette.color.Override(new Color(0.02f, 0.01f, 0.05f, 1f));

        Tonemapping tonemapping = profile.Add<Tonemapping>(true);
        tonemapping.mode.Override(TonemappingMode.ACES);

        ColorAdjustments grade = profile.Add<ColorAdjustments>(true);
        grade.postExposure.Override(0.12f);
        grade.contrast.Override(9f);
        grade.saturation.Override(8f);
        grade.colorFilter.Override(new Color(1f, 0.98f, 1.02f, 1f));

        FilmGrain grain = profile.Add<FilmGrain>(true);
        grain.type.Override(FilmGrainLookup.Thin1);
        grain.intensity.Override(0.12f);
        grain.response.Override(0.7f);

        return profile;
    }
}
