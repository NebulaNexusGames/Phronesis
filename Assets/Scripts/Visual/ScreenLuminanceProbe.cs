using Unity.Collections;
using UnityEngine;

/// <summary>
/// Cheap "is this place actually visible on screen?" check used by <see cref="CharacterGlow"/>.
///
/// A small camera renders a narrow, zoomed view centred on the point of interest
/// (the character's chest) and returns the average luminance of that patch. The
/// point is always centred, so it works even when the character walks to the
/// edge of the frame, and the narrow field of view keeps the render at a couple
/// of milliseconds in this heavy scene instead of re-rendering the whole map.
///
/// Character models are removed from the probe's culling mask, so the value
/// describes the world behind/around the character, not the character itself.
/// Character glows are temporarily switched off while the probe renders so a
/// glowing character cannot mark its own surroundings as "visible" and turn
/// itself off.
/// </summary>
internal static class ScreenLuminanceProbe
{
    private const int Width = 96;
    private const int Height = 54;

    /// <summary>Fraction of the probe image that is averaged (centre crop).</summary>
    private const float CentreFraction = 0.8f;

    /// <summary>Narrow field of view: roughly 6.4 x 11 world units at 15 units away.</summary>
    private const float ProbeFieldOfView = 24f;
    private const float ProbeDistance = 15f;

    /// <summary>Never probe more often than this, whatever the caller asks for.</summary>
    private const float MinimumInterval = 0.35f;

    /// <summary>Re-probe early once the character has moved this far.</summary>
    private const float MotionRecheckDistance = 1.6f;

    private static Camera probeCamera;
    private static RenderTexture target;
    private static Texture2D readback;
    private static Vector3 lastPoint;
    private static float lastTime = -999f;
    private static float lastLuminance;
    private static bool hasResult;

    /// <summary>Average luminance of the last measured patch (0 = black, 1 = white).</summary>
    public static float LastLuminance => lastLuminance;

    /// <summary>True once at least one measurement has completed.</summary>
    public static bool HasResult => hasResult;

    /// <summary>
    /// Static state survives between Play sessions when domain reload is off.
    /// A stale timer would freeze the probe, so it is reset explicitly.
    /// </summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        if (probeCamera != null) Object.Destroy(probeCamera.gameObject);
        if (target != null)
        {
            target.Release();
            Object.Destroy(target);
        }
        if (readback != null) Object.Destroy(readback);

        probeCamera = null;
        target = null;
        readback = null;
        lastPoint = Vector3.zero;
        lastTime = -999f;
        lastLuminance = 0f;
        hasResult = false;
    }

    /// <summary>
    /// Returns the brightness of the surroundings of <paramref name="worldPoint"/>.
    /// The measurement is refreshed at most every <paramref name="minInterval"/>
    /// seconds, immediately after the point moved far enough, and never more than
    /// once per <see cref="MinimumInterval"/>. The output is the latest known
    /// value, which may be a fraction of a second old.
    /// </summary>
    public static bool TryMeasure(Vector3 worldPoint, int hiddenLayers, float minInterval, out float luminance)
    {
        luminance = lastLuminance;
        if (!Application.isPlaying || Time.timeScale <= 0f) return hasResult;

        Camera view = Camera.main;
        if (view == null) return hasResult;

        float now = Time.unscaledTime;
        if (now - lastTime < MinimumInterval) return hasResult;

        bool moved = !hasResult ||
                     (worldPoint - lastPoint).sqrMagnitude > MotionRecheckDistance * MotionRecheckDistance;
        if (!moved && now - lastTime < Mathf.Max(MinimumInterval, minInterval)) return hasResult;

        if (!EnsureResources()) return hasResult;

        probeCamera.CopyFrom(view);
        probeCamera.enabled = false;
        probeCamera.targetTexture = target;
        probeCamera.rect = new Rect(0f, 0f, 1f, 1f);
        probeCamera.cullingMask = view.cullingMask & ~hiddenLayers;
        probeCamera.transform.SetPositionAndRotation(
            worldPoint - view.transform.forward * ProbeDistance,
            view.transform.rotation);

        if (view.orthographic)
        {
            probeCamera.orthographic = true;
            probeCamera.orthographicSize = Mathf.Max(0.01f, view.orthographicSize * 0.18f);
        }
        else
        {
            probeCamera.orthographic = false;
            probeCamera.fieldOfView = ProbeFieldOfView;
        }

        CharacterGlow.SetLightsSuppressed(true);
        RenderTexture previous = RenderTexture.active;
        try
        {
            probeCamera.Render();
        }
        finally
        {
            RenderTexture.active = previous;
            CharacterGlow.SetLightsSuppressed(false);
        }

        RenderTexture.active = target;
        readback.ReadPixels(new Rect(0f, 0f, Width, Height), 0, 0, false);
        RenderTexture.active = previous;

        // RGBA32 matches Color32's four-byte layout. GetPixelData returns a
        // view into Unity's CPU texture buffer instead of allocating a new
        // managed Color32[] on every probe.
        NativeArray<Color32> pixels = readback.GetPixelData<Color32>(0);
        int insetX = Mathf.RoundToInt(Width * (1f - CentreFraction) * 0.5f);
        int insetY = Mathf.RoundToInt(Height * (1f - CentreFraction) * 0.5f);
        int fromY = Mathf.Clamp(insetY, 0, Height - 1);
        int toY = Mathf.Clamp(Height - insetY, 1, Height);
        int fromX = Mathf.Clamp(insetX, 0, Width - 1);
        int toX = Mathf.Clamp(Width - insetX, 1, Width);

        double sum = 0d;
        int count = 0;
        for (int y = fromY; y < toY; y++)
        {
            int row = y * Width;
            for (int x = fromX; x < toX; x++)
            {
                Color32 pixel = pixels[row + x];
                sum += 0.2126f * pixel.r + 0.7152f * pixel.g + 0.0722f * pixel.b;
                count++;
            }
        }

        if (count == 0) return hasResult;

        lastLuminance = (float)(sum / (count * 255d));
        lastPoint = worldPoint;
        lastTime = now;
        hasResult = true;
        luminance = lastLuminance;
        return true;
    }

    private static bool EnsureResources()
    {
        if (probeCamera == null)
        {
            GameObject host = new GameObject("[ScreenLuminanceProbe]", typeof(Camera));
            host.hideFlags = HideFlags.DontSave;
            probeCamera = host.GetComponent<Camera>();
            probeCamera.enabled = false;
            probeCamera.useOcclusionCulling = false;
        }

        if (target == null)
        {
            target = new RenderTexture(Width, Height, 16, RenderTextureFormat.ARGB32)
            {
                name = "ScreenLuminanceProbe",
                hideFlags = HideFlags.DontSave
            };
            target.Create();
        }

        if (readback == null)
        {
            readback = new Texture2D(Width, Height, TextureFormat.RGBA32, false)
            {
                name = "ScreenLuminanceProbeRead",
                hideFlags = HideFlags.DontSave
            };
        }

        return probeCamera != null && target != null && readback != null;
    }
}
