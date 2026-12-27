using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Real-time point lights inside the shop/house/castle interiors were authored
/// with shadows off, so their light passed straight through walls and tinted the
/// whole district (the yellow start area came from the shop lamp). Enable hard
/// shadows only for those few interior lights: the rest of the neon map uses a
/// much larger set of lamps where URP's small additional-shadow atlas would
/// produce crawling artefacts.
/// </summary>
public static class InteriorLightShadows
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        SceneManager.sceneLoaded -= HandleSceneLoaded;
        SceneManager.sceneLoaded += HandleSceneLoaded;
        Apply();
    }

    private static void HandleSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        Apply();
    }

    private static void Apply()
    {
        Light[] lights = Object.FindObjectsByType<Light>(
            FindObjectsInactive.Include);

        for (int i = 0; i < lights.Length; i++)
        {
            Light light = lights[i];
            if (light == null || !light.enabled) continue;
            if (light.type != LightType.Point && light.type != LightType.Spot) continue;
            // Interior shadow policy is for realtime lights only. Baked
            // shadows are produced by the Editor bake and must not be rewritten.
            if (BakedLightMarker.IsBaked(light)) continue;

            Transform root = light.transform;
            while (root.parent != null) root = root.parent;
            string rootName = root.name;
            if (!rootName.StartsWith("Building") && !rootName.StartsWith("Castle")) continue;

            // The neon tubes are an intentional glowing layer, never shadowers.
            if (Contains(light.transform, "NeonLighting") ||
                Contains(light.transform, "WeaponPreviewRig")) continue;

            light.shadows = LightShadows.Hard;
            light.shadowStrength = Mathf.Max(light.shadowStrength, 0.95f);
        }
    }

    private static bool Contains(Transform transform, string name)
    {
        for (Transform t = transform; t != null; t = t.parent)
        {
            if (t.name == name) return true;
        }
        return false;
    }
}
