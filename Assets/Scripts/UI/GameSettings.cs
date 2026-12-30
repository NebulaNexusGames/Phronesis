using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

/// <summary>All rebindable gameplay actions. The first seven exist for both
/// layouts; the Love-only extras are only used by the merged Love character.</summary>
public enum PlayerAction
{
    Right = 0,
    Left = 1,
    Jump = 2,
    Dash = 3,
    Crouch = 4,
    Interact = 5,
    Run = 6,
    Heal = 7,
    Merge = 8,
    Attack = 9,
    Shield = 10
}

/// <summary>Coarse graphics preset. Only used to seed the individual toggles.</summary>
public enum GraphicsQuality
{
    Low = 0,
    Medium = 1,
    High = 2,
    Ultra = 3
}

/// <summary>
/// User settings: key binds for both layouts, language, the three volume
/// channels and graphics options. Values are loaded once from PlayerPrefs and
/// written back whenever a setting changes.
/// </summary>
public static class GameSettings
{
    public const int LayoutCount = 2;
    public const int ActionCount = 11;
    private const string PreferencesPrefix = "Phronesis.Settings.v1.";

    private static readonly KeyCode[,] binds = new KeyCode[LayoutCount, ActionCount];
    private static bool loaded;

    public static float MasterVolume { get; private set; } = 1f;
    public static float MusicVolume { get; private set; } = 1f;
    public static float SfxVolume { get; private set; } = 1f;
    public static GameLanguage Language { get; private set; } = GameLanguage.Russian;

    // ------------------------------------------------------------- graphics ---

    public static GraphicsQuality Quality { get; private set; } = GraphicsQuality.High;
    public static float RenderScale { get; private set; } = 1f;
    public static int AntiAliasing { get; private set; } = 4;
    public static bool Shadows { get; private set; } = true;
    public static bool VSync { get; private set; } = true;
    public static bool Fullscreen { get; private set; } = true;

    /// <summary>0 means unlimited; otherwise the target frames per second.</summary>
    public static int FpsLimit { get; private set; } = 0;

    // ------------------------------------------------------------- gameplay ---

    /// <summary>Mob damage values are opt-in so the normal HUD stays clean.</summary>
    public static bool DamageNumbersEnabled { get; private set; } = false;

    /// <summary>The run timer is opt-in and starts at the first crystal break.</summary>
    public static bool GameTimeEnabled { get; private set; } = false;

    public static event System.Action GraphicsChanged;

    // "Enter Play Mode Options" skips the domain reload, so in-memory settings
    // would silently carry over between play sessions. Reset them explicitly.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        loaded = false;
        MasterVolume = 1f;
        MusicVolume = 1f;
        SfxVolume = 1f;
        Language = GameLanguage.Russian;
        Quality = GraphicsQuality.High;
        RenderScale = 1f;
        AntiAliasing = 4;
        Shadows = true;
        VSync = true;
        Fullscreen = true;
        FpsLimit = 0;
        DamageNumbersEnabled = false;
        GameTimeEnabled = false;
        GraphicsChanged = null;

        for (int l = 0; l < LayoutCount; l++)
            for (int a = 0; a < ActionCount; a++)
                binds[l, a] = DefaultFor(l, a);
    }

    public static void EnsureLoaded()
    {
        if (loaded) return;
        loaded = true;

        for (int l = 0; l < LayoutCount; l++)
            for (int a = 0; a < ActionCount; a++)
                binds[l, a] = DefaultFor(l, a);

        bool hasSavedSettings = PlayerPrefs.GetInt(PreferencesPrefix + "Version", 0) > 0;
        if (hasSavedSettings)
        {
            MasterVolume = ReadFloat("MasterVolume", 1f, 0f, 1f);
            MusicVolume = ReadFloat("MusicVolume", 1f, 0f, 1f);
            SfxVolume = ReadFloat("SfxVolume", 1f, 0f, 1f);

            int language = PlayerPrefs.GetInt(PreferencesPrefix + "Language", (int)Language);
            if (Enum.IsDefined(typeof(GameLanguage), language)) Language = (GameLanguage)language;

            int quality = PlayerPrefs.GetInt(PreferencesPrefix + "Quality", (int)Quality);
            if (Enum.IsDefined(typeof(GraphicsQuality), quality)) Quality = (GraphicsQuality)quality;
            RenderScale = ReadFloat("RenderScale", RenderScale, 0.5f, 1.5f);
            AntiAliasing = Mathf.Clamp(PlayerPrefs.GetInt(PreferencesPrefix + "AntiAliasing", AntiAliasing), 0, 8);
            Shadows = PlayerPrefs.GetInt(PreferencesPrefix + "Shadows", Shadows ? 1 : 0) != 0;
            VSync = PlayerPrefs.GetInt(PreferencesPrefix + "VSync", VSync ? 1 : 0) != 0;
            Fullscreen = PlayerPrefs.GetInt(PreferencesPrefix + "Fullscreen", Screen.fullScreen ? 1 : 0) != 0;
            FpsLimit = Mathf.Max(0, PlayerPrefs.GetInt(PreferencesPrefix + "FpsLimit", FpsLimit));
            // Both gameplay displays are opt-in, including for older saves that
            // predate these preference keys.
            DamageNumbersEnabled = PlayerPrefs.GetInt(PreferencesPrefix + "DamageNumbers", 0) != 0;
            GameTimeEnabled = PlayerPrefs.GetInt(PreferencesPrefix + "GameTime", 0) != 0;

            for (int l = 0; l < LayoutCount; l++)
            {
                for (int a = 0; a < ActionCount; a++)
                {
                    int value = PlayerPrefs.GetInt(BindPreferenceKey(l, a), (int)DefaultFor(l, a));
                    if (Enum.IsDefined(typeof(KeyCode), value)) binds[l, a] = (KeyCode)value;
                }
            }
        }
        else
        {
            Fullscreen = Screen.fullScreen;
        }

        Localization.SetLanguage(Language);
        ApplyGraphics();
    }

    private static float ReadFloat(string key, float fallback, float min, float max)
    {
        float value = PlayerPrefs.GetFloat(PreferencesPrefix + key, fallback);
        if (float.IsNaN(value) || float.IsInfinity(value)) return fallback;
        return Mathf.Clamp(value, min, max);
    }

    private static string BindPreferenceKey(int layout, int action)
    {
        return PreferencesPrefix + "Bind." + layout + "." + action;
    }

    private static void Persist()
    {
        PlayerPrefs.SetInt(PreferencesPrefix + "Version", 1);
        PlayerPrefs.SetFloat(PreferencesPrefix + "MasterVolume", MasterVolume);
        PlayerPrefs.SetFloat(PreferencesPrefix + "MusicVolume", MusicVolume);
        PlayerPrefs.SetFloat(PreferencesPrefix + "SfxVolume", SfxVolume);
        PlayerPrefs.SetInt(PreferencesPrefix + "Language", (int)Language);
        PlayerPrefs.SetInt(PreferencesPrefix + "Quality", (int)Quality);
        PlayerPrefs.SetFloat(PreferencesPrefix + "RenderScale", RenderScale);
        PlayerPrefs.SetInt(PreferencesPrefix + "AntiAliasing", AntiAliasing);
        PlayerPrefs.SetInt(PreferencesPrefix + "Shadows", Shadows ? 1 : 0);
        PlayerPrefs.SetInt(PreferencesPrefix + "VSync", VSync ? 1 : 0);
        PlayerPrefs.SetInt(PreferencesPrefix + "Fullscreen", Fullscreen ? 1 : 0);
        PlayerPrefs.SetInt(PreferencesPrefix + "FpsLimit", FpsLimit);
        PlayerPrefs.SetInt(PreferencesPrefix + "DamageNumbers", DamageNumbersEnabled ? 1 : 0);
        PlayerPrefs.SetInt(PreferencesPrefix + "GameTime", GameTimeEnabled ? 1 : 0);

        for (int l = 0; l < LayoutCount; l++)
            for (int a = 0; a < ActionCount; a++)
                PlayerPrefs.SetInt(BindPreferenceKey(l, a), (int)binds[l, a]);

        PlayerPrefs.Save();
    }

    public static KeyCode GetKey(ControlLayout layout, PlayerAction action)
    {
        EnsureLoaded();
        int l = Mathf.Clamp((int)layout, 0, LayoutCount - 1);
        return binds[l, (int)action];
    }

    public static void SetKey(ControlLayout layout, PlayerAction action, KeyCode key)
    {
        EnsureLoaded();
        int l = Mathf.Clamp((int)layout, 0, LayoutCount - 1);
        binds[l, (int)action] = key;
        Persist();
    }

    public static void ResetKey(ControlLayout layout, PlayerAction action)
    {
        EnsureLoaded();
        int l = Mathf.Clamp((int)layout, 0, LayoutCount - 1);
        binds[l, (int)action] = DefaultFor(l, (int)action);
        Persist();
    }

    public static void SetMasterVolume(float value)
    {
        EnsureLoaded();
        MasterVolume = Mathf.Clamp01(value);
        Persist();
    }

    public static void SetMusicVolume(float value)
    {
        EnsureLoaded();
        MusicVolume = Mathf.Clamp01(value);
        Persist();
    }

    public static void SetSfxVolume(float value)
    {
        EnsureLoaded();
        SfxVolume = Mathf.Clamp01(value);
        Persist();
    }

    public static void SetLanguage(GameLanguage language)
    {
        EnsureLoaded();
        Language = Enum.IsDefined(typeof(GameLanguage), language) ? language : GameLanguage.Russian;
        Localization.SetLanguage(Language);
        Persist();
    }

    public static void SetDamageNumbersEnabled(bool value)
    {
        EnsureLoaded();
        DamageNumbersEnabled = value;
        Persist();
    }

    public static void SetGameTimeEnabled(bool value)
    {
        EnsureLoaded();
        GameTimeEnabled = value;
        Persist();
    }

    // -------------------------------------------------------------- graphics ---

    public static void SetQuality(GraphicsQuality quality)
    {
        EnsureLoaded();
        Quality = Enum.IsDefined(typeof(GraphicsQuality), quality) ? quality : GraphicsQuality.High;

        switch (Quality)
        {
            case GraphicsQuality.Low:
                RenderScale = 0.7f;
                AntiAliasing = 0;
                Shadows = false;
                break;
            case GraphicsQuality.Medium:
                RenderScale = 0.85f;
                AntiAliasing = 2;
                Shadows = true;
                break;
            case GraphicsQuality.High:
                RenderScale = 1f;
                AntiAliasing = 4;
                Shadows = true;
                break;
            case GraphicsQuality.Ultra:
                RenderScale = 1f;
                AntiAliasing = 8;
                Shadows = true;
                break;
        }

        ApplyGraphics();
        GraphicsChanged?.Invoke();
        Persist();
    }

    public static void SetRenderScale(float value)
    {
        EnsureLoaded();
        RenderScale = Mathf.Clamp(value, 0.5f, 1.5f);
        ApplyGraphics();
        GraphicsChanged?.Invoke();
        Persist();
    }

    public static void SetAntiAliasing(int samples)
    {
        EnsureLoaded();
        AntiAliasing = Mathf.Clamp(samples, 0, 8);
        ApplyGraphics();
        GraphicsChanged?.Invoke();
        Persist();
    }

    public static void SetShadows(bool enabled)
    {
        EnsureLoaded();
        Shadows = enabled;
        ApplyGraphics();
        GraphicsChanged?.Invoke();
        Persist();
    }

    public static void SetVSync(bool enabled)
    {
        EnsureLoaded();
        VSync = enabled;
        ApplyGraphics();
        GraphicsChanged?.Invoke();
        Persist();
    }

    public static void SetFullscreen(bool enabled)
    {
        EnsureLoaded();
        Fullscreen = enabled;
        Screen.fullScreen = enabled;
        ApplyGraphics();
        GraphicsChanged?.Invoke();
        Persist();
    }

    public static void SetFpsLimit(int limit)
    {
        EnsureLoaded();
        FpsLimit = Mathf.Max(0, limit);
        ApplyGraphics();
        GraphicsChanged?.Invoke();
        Persist();
    }

    /// <summary>Pushes every graphics option to Unity and the active URP asset.</summary>
    public static void ApplyGraphics()
    {
        QualitySettings.vSyncCount = VSync ? 1 : 0;
        Application.targetFrameRate = FpsLimit <= 0 ? -1 : FpsLimit;

        QualitySettings.shadows = Shadows ? UnityEngine.ShadowQuality.All : UnityEngine.ShadowQuality.Disable;
        QualitySettings.shadowResolution = Quality >= GraphicsQuality.Ultra
            ? UnityEngine.ShadowResolution.VeryHigh
            : Quality >= GraphicsQuality.High ? UnityEngine.ShadowResolution.High : UnityEngine.ShadowResolution.Medium;
        QualitySettings.antiAliasing = AntiAliasing;
        QualitySettings.realtimeReflectionProbes = Quality >= GraphicsQuality.Medium;
        QualitySettings.anisotropicFiltering = Quality >= GraphicsQuality.Medium
            ? AnisotropicFiltering.Enable
            : AnisotropicFiltering.Disable;

        if (Screen.fullScreen != Fullscreen) Screen.fullScreen = Fullscreen;

        UniversalRenderPipelineAsset urp =
            GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
        if (urp == null) return;

        urp.renderScale = RenderScale;
        urp.msaaSampleCount = Mathf.Max(1, AntiAliasing);
        urp.shadowDistance = Quality >= GraphicsQuality.Ultra ? 180f
            : Quality >= GraphicsQuality.High ? 140f
            : Quality >= GraphicsQuality.Medium ? 90f : 50f;
        urp.supportsHDR = Quality >= GraphicsQuality.High;
    }

    private static KeyCode DefaultFor(int layout, int action)
    {
        PlayerAction a = (PlayerAction)action;
        if (layout == 0)
        {
            switch (a)
            {
                case PlayerAction.Right: return KeyCode.D;
                case PlayerAction.Left: return KeyCode.A;
                case PlayerAction.Jump: return KeyCode.W;
                case PlayerAction.Dash: return KeyCode.LeftControl;
                case PlayerAction.Crouch: return KeyCode.S;
                case PlayerAction.Interact: return KeyCode.E;
                case PlayerAction.Run: return KeyCode.LeftShift;
                case PlayerAction.Heal: return KeyCode.R;
                case PlayerAction.Merge: return KeyCode.F;
                case PlayerAction.Attack: return KeyCode.Mouse0;
                case PlayerAction.Shield: return KeyCode.Mouse1;
            }
        }
        else
        {
            switch (a)
            {
                case PlayerAction.Right: return KeyCode.RightArrow;
                case PlayerAction.Left: return KeyCode.LeftArrow;
                case PlayerAction.Jump: return KeyCode.UpArrow;
                case PlayerAction.Dash: return KeyCode.RightControl;
                case PlayerAction.Crouch: return KeyCode.DownArrow;
                case PlayerAction.Interact: return KeyCode.Return;
                case PlayerAction.Run: return KeyCode.RightShift;
            }
        }
        return KeyCode.None;
    }
}
