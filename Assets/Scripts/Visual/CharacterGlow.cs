using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal;

/// <summary>
/// A soft light living inside a playable character (Blu, Rose, Love).
///
/// The light stays completely off while the character stands in a lit place and
/// smoothly fades up to the authored brightness only when the character is in
/// real darkness. That keeps the trio readable in unlit corridors and black
/// building interiors without brightening the rooms that already have lamps.
///
/// Two checks decide whether the character is really in darkness:
/// - the authored lamp level around the character (with building dimming);
/// - what the place actually looks like on screen. A dark corner of the map can
///   still be perfectly readable thanks to light shafts, neon or a bright
///   background, and in that case the glow must not switch on. The screen check
///   is what makes the difference between "no lamp nearby" and "not visible".
///
/// The glow light ignores the character model layers, so it shines through the
/// character and lights the world around it instead of turning the character
/// into a lamp.
/// </summary>
[DisallowMultipleComponent]
public class CharacterGlow : MonoBehaviour
{
    [Header("Свет в темноте")]
    [Tooltip("Цвет внутреннего света персонажа.")]
    [SerializeField] private Color glowColor = new Color(1f, 1f, 1f, 1f);
    [Tooltip("Яркость, к которой плавно выходит свет в кромешной темноте.")]
    [SerializeField] private float maxIntensity = 65f;
    [Tooltip("Радиус освещения вокруг персонажа.")]
    [SerializeField] private float range = 22f;
    [Tooltip("Точка проверки темноты (обычно грудь). Сам источник света всегда стоит в нуле родителя.")]
    [SerializeField] private Vector3 localOffset = new Vector3(0f, 1.05f, -0.75f);

    [Header("Слои")]
    [Tooltip("Слои моделей игроков: собственный свет проходит сквозь них и не подсвечивает их.")]
    [SerializeField] private LayerMask ignoredLayers = 1 << 8;

    [Header("Темнота")]
    [Tooltip("Освещённость, ниже которой персонаж считается стоящим в кромешной темноте.")]
    [SerializeField] private float darknessThreshold = 0.12f;
    [Tooltip("Секунд на плавное появление света.")]
    [SerializeField] private float fadeInDuration = 1.1f;
    [Tooltip("Секунд на плавное угасание на свету.")]
    [SerializeField] private float fadeOutDuration = 0.8f;

    [Header("Видимость участка")]
    [Tooltip("Средняя яркость экрана вокруг персонажа, выше которой участок считается видимым и свет не включается, даже если ламп рядом нет.")]
    [SerializeField] private float visibleLuminance = 0.06f;
    [Tooltip("Секунд между проверками того, как участок выглядит на экране.")]
    [SerializeField] private float screenCheckInterval = 1f;

    private static readonly List<CharacterGlow> Instances = new List<CharacterGlow>();
    private static Light[] sceneLights;
    private static bool[] sceneLightSkip;
    private static float nextLightScan;

    // URP Forward+ ignores Light.cullingMask and culls additional lights with
    // rendering layers instead. Player models live on their own rendering layer,
    // every normal light opts into it, and the glow lights do not.
    private const uint WorldRenderingLayer = 1u;
    private const uint CharacterRenderingLayer = 1u << 1;

    private Light glow;
    private UniversalAdditionalLightData glowData;
    private float appliedGlowIntensity;
    private bool appliedGlowEnabled;
    private float intensity;
    private float scanTimer;
    private float lightLevel;
    private bool lightsDark;
    private bool areaVisible;
    private bool inDarkness;
    private float screenLuminance;

    /// <summary>Current authored brightness, useful for debugging and effects.</summary>
    public float CurrentIntensity => intensity;

    /// <summary>Screen brightness of the surroundings from the last check (0 = black).</summary>
    public float CurrentScreenLuminance => screenLuminance;

    /// <summary>
    /// Unity keeps static fields alive between Play sessions when domain reload
    /// is disabled, so a stale scan timer would block the light scan for the
    /// first minutes of a new session. Everything static is reset explicitly.
    /// </summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        Instances.Clear();
        sceneLights = null;
        sceneLightSkip = null;
        nextLightScan = 0f;
    }

    private void Awake()
    {
        BuildLight();
    }

    private void OnEnable()
    {
        if (!Instances.Contains(this)) Instances.Add(this);
        intensity = 0f;
        scanTimer = 0f;
        lightLevel = 0f;
        lightsDark = false;
        areaVisible = false;
        inDarkness = false;
        if (glow != null)
        {
            glow.intensity = 0f;
            appliedGlowIntensity = 0f;
        }
    }

    private void OnDisable()
    {
        Instances.Remove(this);
        intensity = 0f;
        if (glow != null)
        {
            glow.intensity = 0f;
            glow.enabled = false;
            appliedGlowIntensity = 0f;
            appliedGlowEnabled = false;
        }
    }

    private void BuildLight()
    {
        glow = GetComponentInChildren<Light>(true);
        if (glow == null)
        {
            GameObject lightObject = new GameObject("GlowLight");
            lightObject.transform.SetParent(transform, false);
            glow = lightObject.AddComponent<Light>();
            glow.type = LightType.Point;
        }

        // The glow source always sits at the parent's origin. Its light passes
        // through the character model (rendering layers) and lights the world;
        // the separate localOffset is only a point for darkness measurements.
        glow.transform.localPosition = Vector3.zero;
        glow.color = glowColor;
        glow.range = Mathf.Max(0.1f, range);
        glow.intensity = 0f;
        glow.shadows = LightShadows.None;
        glow.renderMode = LightRenderMode.Auto;
        // The layer mask is the "shine through the character" switch: the light
        // ignores the player models entirely and only lights the world. URP's
        // Forward+ path uses rendering layers instead, so the light is also kept
        // on the world rendering layer only.
        glow.cullingMask = ~ignoredLayers.value;
        glowData = glow.GetUniversalAdditionalLightData();
        if (glowData != null) glowData.renderingLayers = WorldRenderingLayer;
        glow.gameObject.SetActive(true);
        appliedGlowIntensity = glow.intensity;
        appliedGlowEnabled = glow.enabled;

        ApplyCharacterRenderingLayer();
    }

    /// <summary>
    /// Puts the player model on the dedicated rendering layer. Normal lamps opt
    /// into that layer during the periodic light scan; the glow light does not,
    /// so it shines through the model and only lights the surroundings.
    /// </summary>
    private void ApplyCharacterRenderingLayer()
    {
        Transform model = transform.Find("Model");
        if (model == null) return;

        Renderer[] renderers = model.GetComponentsInChildren<Renderer>(true);
        for (int i = 0; i < renderers.Length; i++)
        {
            if (renderers[i] != null) renderers[i].renderingLayerMask = CharacterRenderingLayer;
        }
    }

    private void Update()
    {
        if (glow == null) return;

        scanTimer -= Time.unscaledDeltaTime;
        if (scanTimer <= 0f)
        {
            scanTimer = 0.12f;

            int lightMask = ~ignoredLayers.value;
            if (glow.cullingMask != lightMask) glow.cullingMask = lightMask;

            // Keep this light on the world rendering layer only. A merged-out
            // character is inactive, so the periodic lamp scan cannot tell this
            // light belongs to a CharacterGlow and would otherwise add the
            // character layer to it; after a merge the glow must not start
            // lighting the models.
            if (glowData == null) glowData = glow.GetUniversalAdditionalLightData();
            if (glowData != null && glowData.renderingLayers.value != WorldRenderingLayer)
                glowData.renderingLayers = WorldRenderingLayer;

            lightLevel = MeasureLight();
            EvaluateDarkness();
        }

        float target = inDarkness ? maxIntensity : 0f;
        float duration = target > intensity ? fadeInDuration : fadeOutDuration;
        float speed = maxIntensity / Mathf.Max(0.05f, duration);
        intensity = Mathf.MoveTowards(intensity, target, speed * Time.deltaTime);

        if (appliedGlowIntensity != intensity)
        {
            glow.intensity = intensity;
            appliedGlowIntensity = intensity;
        }
        bool shouldEnable = intensity > 0.001f;
        if (appliedGlowEnabled != shouldEnable)
        {
            glow.enabled = shouldEnable;
            appliedGlowEnabled = shouldEnable;
        }
    }

    /// <summary>
    /// Decides whether the glow should be on. The lamp level gets a small
    /// hysteresis so a character on the threshold does not flicker; the screen
    /// check then cancels the glow in places that look lit even without lamps.
    /// </summary>
    private void EvaluateDarkness()
    {
        float enter = darknessThreshold;
        float leave = darknessThreshold * 1.6f;
        bool darkByLights = lightsDark ? lightLevel < leave : lightLevel <= enter;
        lightsDark = darkByLights;

        if (!darkByLights)
        {
            inDarkness = false;
            return;
        }

        bool measured = ScreenLuminanceProbe.TryMeasure(
            transform.TransformPoint(localOffset),
            ignoredLayers.value,
            screenCheckInterval,
            out screenLuminance);

        if (!measured)
        {
            // No camera or no measurement yet: fall back to the lamp level only.
            inDarkness = true;
            return;
        }

        if (screenLuminance >= visibleLuminance) areaVisible = true;
        else if (screenLuminance <= visibleLuminance * 0.65f) areaVisible = false;

        inDarkness = !areaVisible;
    }

    private float MeasureLight()
    {
        Vector3 point = transform.TransformPoint(localOffset);
        float level = Mathf.Max(0f, RenderSettings.ambientIntensity) *
                      Luminance(RenderSettings.ambientLight);

        RefreshLights();
        for (int i = 0; i < sceneLights.Length; i++)
        {
            if (sceneLightSkip[i]) continue;
            Light light = sceneLights[i];
            if (light == null || light == glow) continue;
            if (!light.isActiveAndEnabled) continue;

            if (light.type == LightType.Directional)
            {
                level += light.intensity * 0.25f;
                continue;
            }

            // Another character's glow must not count as ambient light, or two
            // characters standing together would keep switching each other off.
            // sceneLightSkip is refreshed with the same CharacterGlow test used
            // by RefreshLights, so inactive merged-out glows are skipped too.
            Vector3 delta = light.transform.position - point;
            float lightRange = light.range;
            float sqrDistance = delta.x * delta.x + delta.y * delta.y + delta.z * delta.z;
            if (sqrDistance >= lightRange * lightRange) continue;
            float distance = Mathf.Sqrt(sqrDistance);

            float falloff = 1f - distance / lightRange;
            level += light.intensity * falloff * falloff / Mathf.Max(1f, distance * distance);
        }

        // Building interiors darken every visible surface. Raw lamps inside the
        // room must not keep the glow off in an almost black interior.
        level *= Mathf.Clamp01(BuildingDarkness.Brightness);
        return level;
    }

    /// <summary>
    /// Temporarily switches every character glow off so a screen probe measures
    /// the world alone. Called synchronously around the probe render.
    /// </summary>
    internal static void SetLightsSuppressed(bool suppressed)
    {
        for (int i = 0; i < Instances.Count; i++)
        {
            CharacterGlow other = Instances[i];
            if (other == null || other.glow == null) continue;
            bool enabled = !suppressed && other.intensity > 0.001f;
            other.glow.enabled = enabled;
            other.appliedGlowEnabled = enabled;
        }
    }

    private static float Luminance(Color color)
    {
        return 0.2126f * color.r + 0.7152f * color.g + 0.0722f * color.b;
    }

    private static void RefreshLights()
    {
        float now = Time.unscaledTime;
        if (sceneLights != null && now < nextLightScan) return;

        nextLightScan = now + 1f;
        sceneLights = FindObjectsByType<Light>(FindObjectsInactive.Include);
        if (sceneLightSkip == null || sceneLightSkip.Length != sceneLights.Length)
            sceneLightSkip = new bool[sceneLights.Length];

        // URP Forward+ ignores Light.cullingMask and culls lights with rendering
        // layers. Every normal lamp has to opt into the player-model layer, so
        // the characters stay lit by the world; the glow lights themselves skip
        // this step and therefore never light the models.
        for (int i = 0; i < sceneLights.Length; i++)
        {
            Light light = sceneLights[i];
            if (light == null)
            {
                sceneLightSkip[i] = true;
                continue;
            }
            if (light.GetComponentInParent<CharacterGlow>(true) != null)
            {
                sceneLightSkip[i] = true;
                continue;
            }
            sceneLightSkip[i] = false;

            // Baked lights keep their authored rendering layers. They still
            // count in MeasureLight, but must not be modified at runtime.
            if (BakedLightMarker.IsBaked(light)) continue;

            UniversalAdditionalLightData data = light.GetUniversalAdditionalLightData();
            if (data == null) continue;
            if ((data.renderingLayers.value & CharacterRenderingLayer) == 0)
                data.renderingLayers = data.renderingLayers.value | CharacterRenderingLayer;
        }
    }
}
