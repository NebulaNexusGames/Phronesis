using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// The death screen ("Great Core"): an endless white void with a slow, stripped
/// version of Love. The scene opens on the painting of the last death, placed at
/// a random point of the background, then the camera glides down to the
/// character and hands control over. The player walks forward over platforms
/// that rise ahead and sink behind at one constant level. A huge cyan-pink light
/// at the end pulls the character in and returns to the last save; the blurred
/// darkness that always follows behind drags the player to the menu if they turn
/// around.
/// </summary>
[DisallowMultipleComponent]
public sealed class DeathSceneController : MonoBehaviour
{
    private const float PlatformWidth = 4.25f;
    private const float PlatformSpacing = PlatformWidth;
    private const float TrackLength = 420f;
    private const float PlatformHeight = 2.4f;
    private const float PlatformRiseSpeed = 7f;
    private const float HideDepth = 9f;
    private const float BackgroundZ = 22f;
    private const float IntroHoldSeconds = 2.4f;
    private const float IntroGlideSeconds = 1.8f;
    private const float FastTimeScale = 4f;
    private const float DeathCameraPullbackDistance = 5f;

    private sealed class PlatformState
    {
        public Transform Transform;
        public float BaseTop;
        public float CurrentTop;
    }

    /// <summary>
    /// One painting in the background gallery. Pieces start below the void and
    /// scale in as the player walks past their x, so the wall of deaths grows
    /// behind the walk instead of being there from the first frame.
    /// </summary>
    private sealed class GalleryPiece
    {
        public Transform Transform;
        public Vector3 TargetPosition;
        public Vector3 TargetScale;
        public float RevealX;
        public float Reveal;
    }

    private MergeController merge;
    private CharacterBody love;
    private FollowCamera follow;
    private Camera viewCamera;
    private Animator deathPlayerAnimator;
    private float deathPlayerAnimatorBaseSpeed = 1f;
    private DeathSpeedLines speedLines;
    private Volume deathVolume;
    private VolumeProfile deathProfile;

    private CanvasGroup titleGroup;
    private CanvasGroup hintGroup;
    private TextMeshProUGUI titleLabel;
    private TextMeshProUGUI subtitleLabel;

    private Transform darkness;
    private Transform lightSource;
    private Texture2D lightGlowTexture;
    private Vector3 lightCenter;
    private Transform platformTemplate;
    private Vector3 platformTemplateScale;
    private PhysicsMaterial platformPhysicsMaterial;
    private int platformCount;

    private readonly List<PlatformState> platforms = new List<PlatformState>();
    private readonly List<Material> ownedMaterials = new List<Material>();
    private readonly List<GalleryPiece> gallery = new List<GalleryPiece>(16);

    private GalleryPiece introPainting;
    private Texture2D darknessTexture;
    private Vector3 startPosition;
    private float footOffset;
    private float introStarted;
    private bool introRunning;
    private bool introSkipped;
    private bool ready;
    private bool pulling;
    private bool replayPlayback;
    private int lastReplayFrame = -1;

    private float darkTurnTimer;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Bootstrap()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        SceneManager.sceneLoaded += OnSceneLoaded;
        TryCreate(SceneManager.GetActiveScene());
    }

    private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (mode == LoadSceneMode.Additive) return;
        TryCreate(scene);
    }

    private static void TryCreate(Scene scene)
    {
        if (scene.name != DeathFlow.DeathScene) return;
        if (Object.FindAnyObjectByType<DeathSceneController>() != null) return;
        GameObject host = new GameObject("[DeathScene]");
        host.AddComponent<DeathSceneController>();
    }

    private void Start()
    {
        if (SceneManager.GetActiveScene().name != DeathFlow.DeathScene)
        {
            Destroy(gameObject);
            return;
        }

        replayPlayback = ACEReplayArchive.HasPendingReplayFor(DeathFlow.DeathScene);
        if (!replayPlayback)
        {
            DeathFlow.Busy = false;
            // Leaving the death screen through the menu must bring the player
            // back to the beginning of the death walk, not gameplay.
            DeathFlow.DeathScenePending = true;
            SaveSystem.SetPendingDeathScene(true);
        }
        DeathRunMode.Active = true;
        DeathLog.EnsureLoaded();

        merge = MergeController.Instance;
        if (merge == null) merge = FindAnyObjectByType<MergeController>();
        if (merge == null || merge.Love == null)
        {
            Debug.LogWarning("[DeathScene] No player found; returning to the menu.");
            DeathFlow.ReturnToMenu();
            return;
        }

        love = merge.Love;
        viewCamera = Camera.main;
        follow = love.GetComponent<FollowCamera>();
        deathPlayerAnimator = love.GetComponentInChildren<Animator>(true);
        if (deathPlayerAnimator != null)
        {
            // A shield/parry can leave the animator at zero before the Death scene
            // starts. Restore a usable base speed once; the scaled world clock then
            // accelerates animation without any per-frame speed compensation.
            deathPlayerAnimatorBaseSpeed = deathPlayerAnimator.speed > 0.01f
                ? deathPlayerAnimator.speed
                : 1f;
            deathPlayerAnimator.speed = deathPlayerAnimatorBaseSpeed;
        }

        PrepareWorld();
        PreparePlayer();
        BuildPlatforms();
        BuildGallery();
        BuildLight();
        BuildDarkness();
        BuildUI();
        BuildSpeedLines();

        ready = true;
        if (replayPlayback)
        {
            PrepareForReplay();
            return;
        }

        introRunning = true;
        introStarted = Time.unscaledTime;
        StartCoroutine(IntroRoutine());
    }

    /// <summary>Stops death-walk gameplay while a saved replay drives the actors.</summary>
    public void PrepareForReplay()
    {
        replayPlayback = true;
        GameAudio.SetPitchMultiplier(1f);
        introRunning = false;
        pulling = false;
        darkTurnTimer = 0f;
        StopAllCoroutines();
        if (speedLines != null) speedLines.SetEmitting(false);
        if (follow != null)
        {
            follow.SetDeathPullback(false, DeathCameraPullbackDistance);
            follow.enabled = false;
        }
        if (deathPlayerAnimator != null)
        {
            AnimatorSafety.EnsureReady(deathPlayerAnimator);
            deathPlayerAnimator.speed = deathPlayerAnimatorBaseSpeed;
        }
    }

    private void PrepareWorld()
    {
        Scene scene = SceneManager.GetActiveScene();
        GameObject[] roots = scene.GetRootGameObjects();
        for (int i = 0; i < roots.Length; i++)
        {
            GameObject root = roots[i];
            switch (root.name)
            {
                case "Lightning":
                case "DeveloperMenu":
                case "SaveGameLoader":
                case "WeaponPreviewRig":
                    root.SetActive(false);
                    break;
            }
        }

        // Use a white camera clear color for the background only. The custom
        // skybox pass was covering scene geometry in this URP setup.
        RenderSettings.skybox = null;
        RenderSettings.fog = false;
        // Neutral, ordinary URP fill light; authored scene lights still provide
        // local shape and color without tinting the whole room.
        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientLight = new Color(0.22f, 0.22f, 0.24f, 1f);
        RenderSettings.ambientIntensity = 1f;
        RenderSettings.reflectionIntensity = 0f;

        GameObject fillObject = new GameObject("DeathNeutralFill");
        Light fill = fillObject.AddComponent<Light>();
        fill.type = LightType.Directional;
        fill.color = Color.white;
        fill.intensity = 0.25f;
        fill.shadows = LightShadows.None;
        fillObject.transform.rotation = Quaternion.Euler(35f, -25f, 0f);

        if (viewCamera != null)
        {
            viewCamera.clearFlags = CameraClearFlags.SolidColor;
            viewCamera.backgroundColor = Color.white;
            viewCamera.allowHDR = true;
            viewCamera.transform.rotation = Quaternion.identity;

            // Enable URP post-processing on the gameplay camera. The scene-local
            // volume below adds the Death-specific bloom and colour grade.
            UniversalAdditionalCameraData data = viewCamera.GetUniversalAdditionalCameraData();
            if (data != null) data.renderPostProcessing = true;
        }
        PrepareDeathPostProcessing();

        // Keep the authored platform in the scene as a hidden template. Its
        // children contain the intended platform mesh and colliders.
        GameObject authoredPlatform = GameObject.Find("Platform");
        if (authoredPlatform != null)
        {
            platformTemplate = authoredPlatform.transform;
            platformTemplateScale = platformTemplate.localScale;
            authoredPlatform.SetActive(false);
        }

        // The death scene is not a gameplay level: hide the HUD and the old
        // death panel, and make sure no preview camera can take over the frame.
        GameObject canvas = GameObject.Find("Canvas");
        if (canvas != null)
        {
            string[] hide = { "HUD", "LoveShardCounter", "InventoryPanel", "Dialogue", "DeathScreen", "Text (TMP)" };
            for (int c = 0; c < canvas.transform.childCount; c++)
            {
                Transform child = canvas.transform.GetChild(c);
                for (int h = 0; h < hide.Length; h++)
                    if (child.name == hide[h]) child.gameObject.SetActive(false);
            }
        }

        Camera[] cameras = FindObjectsByType<Camera>(FindObjectsInactive.Exclude);
        for (int i = 0; i < cameras.Length; i++)
            if (cameras[i] != viewCamera && cameras[i] != null) cameras[i].enabled = false;

        // The stasis crystal from the gameplay scene must never be shown here.
        Transform crystal = love.transform.Find("StasisCrystal");
        if (crystal != null) crystal.gameObject.SetActive(false);
    }

    private void PreparePlayer()
    {
        if (follow != null) follow.enabled = false;

        // Store the distance from the root to the soles so the character stands
        // exactly on the first platform.
        Bounds bounds = love.ActiveCollider != null ? love.ActiveCollider.bounds : new Bounds(love.Position, Vector3.one);
        footOffset = Mathf.Max(0.1f, love.Position.y - bounds.min.y);

        startPosition = new Vector3(0f, footOffset, 0f);
        love.Teleport(startPosition);
        love.FacingDirection = 1f;
        love.ApplyFacing();
        love.frozen = true;
        love.axisInput = 0f;

        // The death walk uses the pink/blue lava finish on Love's model. Its
        // world material was previously left on the ordinary flat blue model,
        // which made the lava animation and its blobs disappear entirely.
        ApplyDeathWalkMaterial();

        PlayerShield shield = GetComponentInParent<PlayerShield>();
        if (shield == null) shield = FindAnyObjectByType<PlayerShield>();
        if (shield != null) shield.enabled = false;

        PlayerCombat combat = GetComponentInParent<PlayerCombat>();
        if (combat == null) combat = FindAnyObjectByType<PlayerCombat>();
        if (combat != null) combat.enabled = false;

        PlayerAnimator animator = love.GetComponent<PlayerAnimator>();
        if (animator != null) animator.HideWeaponVisuals();
    }

    private void ApplyDeathWalkMaterial()
    {
        Transform model = love.transform.Find("Model");
        GameObject target = model != null ? model.gameObject : love.gameObject;
        Material lava = Resources.Load<Material>("Materials/LavaLampPinkBlu3D");
        if (lava == null) lava = LavaLampMaterial.Shared3D;
        if (lava == null) return;

        Renderer[] renderers = target.GetComponentsInChildren<Renderer>(true);
        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer renderer = renderers[i];
            if (renderer == null || renderer is SpriteRenderer) continue;
            Material[] materials = renderer.sharedMaterials;
            if (materials == null || materials.Length == 0) continue;
            for (int m = 0; m < materials.Length; m++) materials[m] = lava;
            renderer.sharedMaterials = materials;
        }
    }

    private void BuildPlatforms()
    {
        // Generate enough equal-sized segments to reach the configured route
        // length. Spacing matches the authored platform width exactly.
        platformCount = Mathf.Max(1, Mathf.CeilToInt(TrackLength / PlatformSpacing));
        platformPhysicsMaterial = new PhysicsMaterial("DeathPlatformFrictionless")
        {
            staticFriction = 0f,
            dynamicFriction = 0f,
            frictionCombine = PhysicsMaterialCombine.Minimum
        };

        // A single continuous collider supports the whole route; the animated
        // segments below stay purely visual, with no gaps or edges to catch on.
        GameObject floor = new GameObject("DeathWalkCollider");
        float colliderHeight = PlatformHeight;
        floor.transform.position = new Vector3(platformCount * PlatformSpacing * 0.5f,
            -colliderHeight * 0.5f, 0f);
        BoxCollider routeCollider = floor.AddComponent<BoxCollider>();
        routeCollider.size = new Vector3(platformCount * PlatformSpacing + PlatformWidth,
            colliderHeight, 10f);
        routeCollider.sharedMaterial = platformPhysicsMaterial;

        // The starting ledge.
        MakePlatform("DeathStartPlatform", new Vector3(0f, -HideDepth - PlatformHeight * 0.5f, 0f),
            new Vector3(PlatformWidth, PlatformHeight, 10f));
        platforms.Add(new PlatformState
        {
            Transform = GameObject.Find("DeathStartPlatform").transform,
            BaseTop = 0f,
            CurrentTop = -HideDepth
        });

        for (int i = 1; i <= platformCount; i++)
        {
            float x = i * PlatformSpacing;
            GameObject platform = MakePlatform("DeathPlatform_" + i,
                new Vector3(x, -HideDepth - PlatformHeight * 0.5f, 0f),
                new Vector3(PlatformWidth, PlatformHeight, 10f));

            platforms.Add(new PlatformState
            {
                Transform = platform.transform,
                // Every platform arrives at the same height: the walk is one
                // level, and only the platform's own rise/sink animation moves.
                BaseTop = 0f,
                CurrentTop = -HideDepth
            });
        }
    }

    private GameObject MakePlatform(string name, Vector3 center, Vector3 size)
    {
        if (platformTemplate == null)
        {
            Material platformMaterial = OwnMaterial(new Color(0.34f, 0.37f, 0.42f, 1f), 0.12f, true);
            GameObject fallback = MakeCube(name, center, size, platformMaterial, true);
            Collider[] fallbackColliders = fallback.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < fallbackColliders.Length; i++)
                if (fallbackColliders[i] != null) fallbackColliders[i].enabled = false;
            return fallback;
        }

        GameObject geometry = Instantiate(platformTemplate.gameObject, center, Quaternion.identity);
        geometry.name = name + "_Geometry";
        geometry.SetActive(true);
        geometry.transform.localScale = platformTemplateScale;

        // The authored template's upper cube is the walkable surface. Resize
        // only its root uniformly so the original silhouette and proportions
        // stay intact while each segment meets the next without gaps.
        Bounds bounds = new Bounds(geometry.transform.position, Vector3.zero);
        Collider[] colliders = geometry.GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < colliders.Length; i++)
        {
            if (colliders[i] == null || colliders[i].isTrigger) continue;
            if (bounds.size == Vector3.zero) bounds = colliders[i].bounds;
            else bounds.Encapsulate(colliders[i].bounds);
        }

        float authoredWidth = Mathf.Max(0.01f, bounds.size.x);
        float authoredHeight = Mathf.Max(0.01f, bounds.size.y);
        float authoredDepth = Mathf.Max(0.01f, bounds.size.z);
        float scaleX = size.x / authoredWidth;
        float scaleY = size.y / authoredHeight;
        float scaleZ = size.z / authoredDepth;
        geometry.transform.localScale = Vector3.Scale(platformTemplateScale, new Vector3(scaleX, scaleY, scaleZ));

        // Center the resized collider hierarchy around the platform state pivot.
        // AnimatePlatforms moves that pivot by half the requested slab height.
        Vector3 scaleRatio = new Vector3(scaleX, scaleY, scaleZ);
        Vector3 centerOffset = Vector3.Scale(bounds.center - center, scaleRatio);
        geometry.transform.position = center - centerOffset;

        // Separate the moving/colliding pivot from the authored visual model.
        // The pivot remains the exact center of the generated slab throughout
        // its rise animation, even if the source prefab has an offset origin.
        GameObject platform = new GameObject(name);
        platform.transform.position = center;
        geometry.transform.SetParent(platform.transform, true);

        // The authored template includes overlapping support colliders. They
        // create invisible lips, so only the visual meshes are kept here.
        for (int i = 0; i < colliders.Length; i++)
            if (colliders[i] != null) colliders[i].enabled = false;
        MovingWaypointObject mover = geometry.GetComponent<MovingWaypointObject>();
        if (mover != null) mover.enabled = false;

        Renderer[] renderers = geometry.GetComponentsInChildren<Renderer>(true);
        for (int i = 0; i < renderers.Length; i++)
        {
            if (renderers[i] == null) continue;
            renderers[i].shadowCastingMode = ShadowCastingMode.Off;
            renderers[i].receiveShadows = false;
        }
        return platform;
    }

    private void BuildGallery()
    {
        // The last death is the opening shot; the rest of the run's deaths form
        // the background gallery behind the walk.
        List<string> causes = new List<string>();
        IReadOnlyList<string> history = DeathLog.History;
        for (int i = history.Count - 1; i >= 0 && causes.Count < 15; i--)
        {
            string cause = history[i];
            if (string.IsNullOrEmpty(cause)) continue;
            causes.Add(cause);
        }
        if (causes.Count == 0 && !string.IsNullOrEmpty(DeathLog.LastCause))
            causes.Add(DeathLog.LastCause);
        if (causes.Count == 0) causes.Add(DeathLog.Crash);

        List<Bounds> placedPaintingBounds = new List<Bounds>(causes.Count);
        for (int i = 0; i < causes.Count; i++)
        {
            GameObject prefab = LoadPainting(causes[i]);
            if (prefab == null) continue;

            GameObject painting = Instantiate(prefab);
            painting.name = "DeathPainting_" + causes[i];
            painting.transform.rotation = Quaternion.identity;

            bool isIntro = i == 0;
            float scale = isIntro ? 1.15f : 0.9f;
            Vector3 targetScale = Vector3.one * scale;
            painting.transform.localScale = targetScale;
            float x = isIntro ? Random.Range(12f, 20f) : 26f + (i - 1) * 16f;
            float y = Random.Range(4.5f, 9.5f);
            Bounds paintingBounds = new Bounds();
            for (int attempt = 0; attempt < 40; attempt++)
            {
                painting.transform.position = new Vector3(x, y, BackgroundZ);
                paintingBounds = RendererBounds(painting);
                bool overlaps = false;
                for (int p = 0; p < placedPaintingBounds.Count; p++)
                {
                    Bounds padded = placedPaintingBounds[p];
                    padded.Expand(new Vector3(3f, 2f, 0f));
                    if (padded.Intersects(paintingBounds)) { overlaps = true; break; }
                }
                if (!overlaps) break;
                x += Random.Range(9f, 14f);
                y += Random.Range(-3f, 3f);
            }
            Vector3 targetPosition = new Vector3(x, y, BackgroundZ);
            painting.transform.position = targetPosition;
            placedPaintingBounds.Add(paintingBounds);

            Collider[] colliders = painting.GetComponentsInChildren<Collider>(true);
            for (int c = 0; c < colliders.Length; c++)
                if (colliders[c] != null) colliders[c].enabled = false;

            // No gameplay can touch the gallery; it is pure scenery.
            Rigidbody[] bodies = painting.GetComponentsInChildren<Rigidbody>(true);
            for (int b = 0; b < bodies.Length; b++)
                if (bodies[b] != null) Destroy(bodies[b]);

            GalleryPiece piece = new GalleryPiece
            {
                Transform = painting.transform,
                TargetPosition = targetPosition,
                TargetScale = targetScale,
                // The opening painting is already on screen; every other piece
                // waits under the void until the player walks near its x.
                RevealX = isIntro ? -1000f : x - 9f,
                Reveal = isIntro ? 1f : 0f
            };

            painting.transform.position = isIntro
                ? targetPosition
                : targetPosition + Vector3.down * 2.5f;
            painting.transform.localScale = isIntro ? targetScale : Vector3.one * 0.001f;

            gallery.Add(piece);
            if (isIntro) introPainting = piece;
        }

        // The scene opens on the last-death painting, not on a UI card.
        if (viewCamera != null)
        {
            if (introPainting != null)
            {
                Vector3 target = introPainting.TargetPosition;
                viewCamera.transform.position = new Vector3(target.x, target.y, startPosition.z - 15f);
                viewCamera.transform.rotation = Quaternion.LookRotation(Vector3.forward);
            }
            else
            {
                viewCamera.transform.position = new Vector3(startPosition.x, startPosition.y + 1.2f, startPosition.z - 15f);
                viewCamera.transform.rotation = Quaternion.identity;
            }
        }
    }

    private void BuildLight()
    {
        // Keep the destination visibly beyond the final platform, with enough
        // open space that the light cannot appear inside the walkway geometry.
        float endX = platformCount * PlatformSpacing + PlatformSpacing * 2f;
        lightCenter = new Vector3(endX, 2.5f, 0f);

        GameObject lightObject = new GameObject("DeathLightSource");
        lightObject.transform.position = lightCenter;
        Light light = lightObject.AddComponent<Light>();
        light.type = LightType.Point;
        light.color = new Color(0.55f, 0.88f, 1f, 1f);
        light.intensity = 4f;
        light.range = 24f;
        light.shadows = LightShadows.None;

        // A soft PNG-like glow reads as light rather than a solid plastic orb.
        lightGlowTexture = BuildLightGlowTexture();
        GameObject glow = GameObject.CreatePrimitive(PrimitiveType.Quad);
        glow.name = "DeathLightGlow";
        glow.transform.position = new Vector3(lightCenter.x, lightCenter.y, 0.5f);
        glow.transform.localScale = new Vector3(24f, 28f, 1f);
        Collider glowCollider = glow.GetComponent<Collider>();
        if (glowCollider != null) Destroy(glowCollider);
        Renderer glowRenderer = glow.GetComponent<Renderer>();
        if (glowRenderer != null)
        {
            Shader glowShader = Shader.Find("Sprites/Default");
            Material glowMaterial = new Material(glowShader) { name = "DeathLightGlowMaterial" };
            glowMaterial.mainTexture = lightGlowTexture;
            glowMaterial.color = new Color(0.8f, 0.92f, 1f, 0.78f);
            glowMaterial.renderQueue = 3000;
            glowRenderer.sharedMaterial = glowMaterial;
            glowRenderer.shadowCastingMode = ShadowCastingMode.Off;
            glowRenderer.receiveShadows = false;
            ownedMaterials.Add(glowMaterial);
        }
    }

    private static Texture2D BuildLightGlowTexture()
    {
        const int size = 256;
        Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            name = "DeathLightSoftGlow",
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear
        };

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float nx = (x / (size - 1f)) * 2f - 1f;
                float ny = (y / (size - 1f)) * 2f - 1f;
                float distance = Mathf.Sqrt(nx * nx + ny * ny);
                float alpha = 1f - Mathf.SmoothStep(0.03f, 1f, distance);
                alpha *= 0.72f;
                texture.SetPixel(x, y, new Color(0.82f, 0.94f, 1f, alpha));
            }
        }

        texture.Apply();
        return texture;
    }

    private void BuildDarkness()
    {
        DeathDarkness authored = FindAnyObjectByType<DeathDarkness>();
        if (authored == null)
        {
            GameObject root = new GameObject("DeathDarkness");
            authored = root.AddComponent<DeathDarkness>();
        }
        authored.Initialize(ownedMaterials);
        darkness = authored.transform;
    }

    private void MakeDarknessQuad(Transform parent, Vector3 localPosition, Vector3 size, float alpha)
    {
        GameObject quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
        quad.name = "DeathDarknessLayer";
        quad.transform.SetParent(parent, false);
        quad.transform.localPosition = localPosition;
        quad.transform.localRotation = Quaternion.identity;
        quad.transform.localScale = size;

        Collider collider = quad.GetComponent<Collider>();
        if (collider != null) Destroy(collider);

        Renderer renderer = quad.GetComponent<Renderer>();
        if (renderer != null)
        {
            renderer.sharedMaterial = DarknessMaterial(alpha);
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }
    }

    private Material DarknessMaterial(float alpha)
    {
        Shader shader = Shader.Find("Phronesis/Death Darkness");
        if (shader == null) shader = Shader.Find("Sprites/Default");
        if (shader == null) shader = Shader.Find("Universal Render Pipeline/Unlit");

        Material material = new Material(shader) { name = "DeathDarknessMaterial" };
        if (darknessTexture != null)
        {
            if (material.HasProperty("_MainTex")) material.SetTexture("_MainTex", darknessTexture);
            if (material.HasProperty("_BaseMap")) material.SetTexture("_BaseMap", darknessTexture);
        }
        material.color = new Color(0f, 0f, 0f, alpha);
        material.renderQueue = 3000;
        ownedMaterials.Add(material);
        return material;
    }

    private static Texture2D BuildDarknessTexture()
    {
        const int size = 128;
        Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            name = "DeathDarknessMask"
        };

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float u = x / (size - 1f);
                // Solid opaque wall; only the edge facing the player is blurred.
                // Zero transparency across the base. Fade only at the distant
                // edge, well beyond the player's view of the wall's solid part.
                float alpha = 1f - Mathf.SmoothStep(0.975f, 1f, u);
                texture.SetPixel(x, y, new Color(0f, 0f, 0f, Mathf.Clamp01(alpha)));
            }
        }

        texture.Apply();
        return texture;
    }

    private void BuildSpeedLines()
    {
        GameObject canvasObject = RuntimeUI.CreateCanvas("[DeathSpeedLines]", 940);
        canvasObject.transform.SetParent(transform, false);
        GraphicRaycaster raycaster = canvasObject.GetComponent<GraphicRaycaster>();
        if (raycaster != null) raycaster.enabled = false;

        speedLines = canvasObject.AddComponent<DeathSpeedLines>();
        speedLines.Build(32);
    }

    private void PrepareDeathPostProcessing()
    {
        if (deathVolume != null) return;

        GameObject host = new GameObject("DeathPostFX");
        host.transform.SetParent(transform, false);
        deathVolume = host.AddComponent<Volume>();
        deathVolume.isGlobal = true;
        deathVolume.priority = 200f;
        deathVolume.weight = 1f;

        deathProfile = ScriptableObject.CreateInstance<VolumeProfile>();
        deathProfile.name = "Death Scene PostFX";
        deathProfile.hideFlags = HideFlags.DontSave;

        Bloom bloom = deathProfile.Add<Bloom>(true);
        bloom.intensity.Override(2.1f);
        bloom.threshold.Override(0.72f);
        bloom.scatter.Override(0.85f);
        bloom.tint.Override(new Color(0.82f, 0.92f, 1f, 1f));

        Vignette vignette = deathProfile.Add<Vignette>(true);
        vignette.intensity.Override(0.32f);
        vignette.smoothness.Override(0.7f);
        vignette.color.Override(new Color(0.08f, 0.04f, 0.14f, 1f));

        Tonemapping tonemapping = deathProfile.Add<Tonemapping>(true);
        tonemapping.mode.Override(TonemappingMode.ACES);

        ColorAdjustments grade = deathProfile.Add<ColorAdjustments>(true);
        grade.postExposure.Override(0.22f);
        grade.contrast.Override(12f);
        grade.saturation.Override(14f);
        grade.colorFilter.Override(new Color(0.96f, 0.98f, 1.08f, 1f));

        FilmGrain grain = deathProfile.Add<FilmGrain>(true);
        grain.type.Override(FilmGrainLookup.Thin1);
        grain.intensity.Override(0.08f);
        grain.response.Override(0.65f);

        deathVolume.sharedProfile = deathProfile;
    }

    private void BuildUI()
    {
        GameObject canvasObject = RuntimeUI.CreateCanvas("[DeathUI]", 950);
        canvasObject.transform.SetParent(transform, false);

        // Zone title shown once control is returned.
        RectTransform titleRect = RuntimeUI.Rect(canvasObject.transform, "Title");
        RuntimeUI.Place(titleRect, new Vector2(0.5f, 0.82f), new Vector2(0.5f, 0.82f),
            new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1200f, 150f));
        titleGroup = titleRect.gameObject.AddComponent<CanvasGroup>();
        titleGroup.alpha = 0f;

        RectTransform zoneRect = RuntimeUI.Rect(titleRect, "Zone");
        RuntimeUI.Place(zoneRect, new Vector2(0f, 0.5f), new Vector2(1f, 0.5f),
            new Vector2(0.5f, 0.5f), new Vector2(0f, 22f), new Vector2(0f, 82f));
        ZoneTitleTrigger territory = FindAnyObjectByType<ZoneTitleTrigger>(FindObjectsInactive.Include);
        string zone = territory != null ? territory.ZoneName : Localization.T("Великое Ядро");
        string region = territory != null ? territory.RegionName : string.Empty;
        if (Localization.Language == GameLanguage.English && territory != null)
        {
            if (!string.IsNullOrEmpty(territory.ZoneNameEnglish)) zone = territory.ZoneNameEnglish;
            if (!string.IsNullOrEmpty(territory.RegionNameEnglish)) region = territory.RegionNameEnglish;
        }
        titleLabel = RuntimeUI.AddText(zoneRect, zone, 58f, TextAlignmentOptions.Center,
            new Color(0.10f, 0.09f, 0.15f, 1f));
        titleLabel.characterSpacing = 3f;

        RectTransform subRect = RuntimeUI.Rect(titleRect, "Subtitle");
        RuntimeUI.Place(subRect, new Vector2(0f, 0.5f), new Vector2(1f, 0.5f),
            new Vector2(0.5f, 0.5f), new Vector2(0f, -36f), new Vector2(0f, 40f));
        subtitleLabel = RuntimeUI.AddText(subRect, region,
            28f, TextAlignmentOptions.Center, new Color(0.28f, 0.26f, 0.36f, 1f));
        subtitleLabel.characterSpacing = 7f;

        hintGroup = null;
    }

    private IEnumerator IntroRoutine()
    {
        // 1. Hold on the last-death painting. The camera was placed there in
        // BuildGallery, so the scene literally starts on the painting.
        float hold = 0f;
        while (hold < IntroHoldSeconds && !introSkipped)
        {
            hold += Time.unscaledDeltaTime;
            if (Time.unscaledTime - introStarted > 0.7f && SkipPressed()) introSkipped = true;
            yield return null;
        }

        // 2. Glide from the painting down to the character, then hand over.
        float duration = introSkipped ? 0.35f : IntroGlideSeconds;
        Vector3 from = viewCamera != null ? viewCamera.transform.position : Vector3.zero;
        Quaternion fromRotation = viewCamera != null ? viewCamera.transform.rotation : Quaternion.identity;
        Vector3 goal = new Vector3(startPosition.x, startPosition.y + 1.25f, startPosition.z - 15f);

        float t = 0f;
        while (t < duration && viewCamera != null)
        {
            t += Time.unscaledDeltaTime;
            float k = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / duration));
            viewCamera.transform.position = Vector3.Lerp(from, goal, k);
            viewCamera.transform.rotation = Quaternion.Slerp(fromRotation, Quaternion.identity, k);
            yield return null;
        }

        if (viewCamera != null)
        {
            viewCamera.transform.position = goal;
            viewCamera.transform.rotation = Quaternion.identity;
        }

        introRunning = false;
        love.frozen = false;
        if (follow != null) follow.enabled = true;

        StartCoroutine(ShowTitleRoutine());
    }

    private IEnumerator ShowTitleRoutine()
    {
        yield return Fade(titleGroup, 0f, 1f, 0.7f);
        yield return new WaitForSecondsRealtime(4.0f);
        yield return Fade(titleGroup, 1f, 0f, 0.9f);
    }

    private static IEnumerator Fade(CanvasGroup group, float from, float to, float duration)
    {
        if (group == null) yield break;
        float t = 0f;
        group.alpha = from;
        while (t < duration)
        {
            t += Time.unscaledDeltaTime;
            group.alpha = Mathf.Lerp(from, to, Mathf.Clamp01(t / Mathf.Max(0.01f, duration)));
            yield return null;
        }
        group.alpha = to;
    }

    private void UpdateTimeScale()
    {
        // Pause, photo mode, replay and the shield's parry freeze own their time
        // scale. The scripted pull also stays at normal speed and cannot be skipped.
        bool suspended = ReplayManager.IsPlaying || GameFlow.Paused || GameFlow.PhotoMode ||
                         GameFlow.PhotoModePaused || PlayerShield.WorldFrozen ||
                         PlayerShield.IsParrying || SceneFade.IsTransitioning;
        bool fast = !suspended && !pulling && ShiftHeld();

        // AudioSource.pitch is independent of Time.timeScale. Drive it from the
        // same fast/suspended decision so release, pause and replay cannot leave
        // a pitch shift behind.
        GameAudio.SetPitchMultiplier(fast ? FastTimeScale : 1f);

        // Camera and screen-space feedback use unscaled time, so they remain
        // readable while the gameplay clock is accelerated.
        if (follow != null) follow.SetDeathPullback(fast, DeathCameraPullbackDistance);
        if (speedLines != null) speedLines.SetEmitting(fast);
        if (suspended) return;

        SetWorldTimeScale(fast ? FastTimeScale : 1f);
    }

    private void SetWorldTimeScale(float scale)
    {
        if (ReplayManager.IsPlaying) return;
        scale = Mathf.Max(0.01f, scale);

        // Do not divide velocity, gravity, or animator speed by the time scale.
        // Those compensations used to cancel the requested acceleration and made
        // Shift appear to do nothing. Unity's scaled clock now drives all of them.
        if (!Mathf.Approximately(Time.timeScale, scale)) Time.timeScale = scale;
    }

    private static bool ShiftHeld()
    {
        return PlayerInput.KeyHeldRaw(KeyCode.LeftShift) ||
               PlayerInput.KeyHeldRaw(KeyCode.RightShift);
    }

    private void Update()
    {
        if (!ready) return;
        if (replayPlayback)
        {
            UpdateReplayWorld();
            return;
        }

        UpdateTimeScale();
        AnimatePlatforms(Time.deltaTime);
        RevealGallery(Time.deltaTime);
        FollowDarkness();

        if (introRunning)
        {
            if (Time.unscaledTime - introStarted > 0.7f && SkipPressed()) introSkipped = true;
            return;
        }

        if (pulling) return;

        // Turning toward the darkness behind the path drags the player in.
        if (love.FacingDirection < 0f) darkTurnTimer = 1f;
        else darkTurnTimer = 0f;

        if (darkTurnTimer > 0.55f || love.Position.x < startPosition.x - 1.6f)
        {
            StartCoroutine(PullIntoDarkness());
            return;
        }

        Vector3 delta = lightCenter - love.Position;
        if (new Vector2(delta.x, delta.y).magnitude < PlatformSpacing * 2f)
        {
            StartCoroutine(PullIntoLight());
        }
    }

    /// <summary>
    /// The death walk is driven by replay frames instead of live gameplay, but
    /// its platforms are generated at runtime and are not part of the archive.
    /// Keep animating them on replay time so the walkway still rises under the
    /// recorded player; otherwise every platform stays hidden under the void.
    /// </summary>
    private void UpdateReplayWorld()
    {
        if (!ACEReplayIntegration.IsPlaying) return;

        int frame = ACEReplayIntegration.CurrentPlaybackFrameIndex;
        float dt = Time.unscaledDeltaTime * ACEReplayIntegration.PlaybackSpeed;
        float interval = Mathf.Max(0.01f, ACEReplayIntegration.PlaybackSampleInterval);
        int expectedAdvance = Mathf.CeilToInt(dt / interval) + 2;
        bool seeked = lastReplayFrame >= 0 &&
            (frame < lastReplayFrame || frame > lastReplayFrame + expectedAdvance);
        float step = seeked ? 100f : dt;

        AnimatePlatforms(step);
        RevealGallery(step);
        FollowDarkness();
        lastReplayFrame = frame;
    }

    private void AnimatePlatforms(float dt)
    {
        float playerX = love != null ? love.transform.position.x : 0f;
        float riseSeconds = HideDepth / PlatformRiseSpeed;
        float lookAhead = DeathRunMode.WalkSpeed * riseSeconds + PlatformSpacing;
        for (int i = 0; i < platforms.Count; i++)
        {
            PlatformState state = platforms[i];
            if (state.Transform == null) continue;

            float x = state.Transform.position.x;
            bool shouldRise = playerX >= x - lookAhead &&
                playerX <= x + PlatformWidth * 0.5f +
                    (love.ActiveCollider != null ? love.ActiveCollider.bounds.extents.x : 0.5f) + 0.15f;
            float targetTop = shouldRise ? state.BaseTop : -HideDepth;
            state.CurrentTop = Mathf.MoveTowards(state.CurrentTop, targetTop, PlatformRiseSpeed * dt);

            Vector3 position = state.Transform.position;
            position.y = state.CurrentTop - PlatformHeight * 0.5f;
            state.Transform.position = position;
        }
    }

    /// <summary>
    /// Brings the death-painting gallery in as the player advances: every piece
    /// waits under the void until its x is close, then rises and scales in.
    /// </summary>
    private void RevealGallery(float dt)
    {
        if (gallery.Count == 0) return;

        float playerX = love != null ? love.transform.position.x : 0f;
        for (int i = 0; i < gallery.Count; i++)
        {
            GalleryPiece piece = gallery[i];
            if (piece.Transform == null) continue;

            bool show = playerX >= piece.RevealX;
            piece.Reveal = Mathf.MoveTowards(piece.Reveal, show ? 1f : 0f, dt * 1.4f);
            float k = Mathf.SmoothStep(0f, 1f, piece.Reveal);

            piece.Transform.localScale = Vector3.Lerp(Vector3.one * 0.001f, piece.TargetScale, k);
            piece.Transform.position = Vector3.Lerp(
                piece.TargetPosition + Vector3.down * 2.5f, piece.TargetPosition, k);
        }
    }

    private void FollowDarkness()
    {
        if (darkness == null || pulling) return;
        // The camera looks along +Z from z = -15. Keep the wall in front of it
        // and just behind the player in depth; the previous x - 47 offset put
        // the whole quad outside the camera frustum.
        Vector3 player = love != null ? love.transform.position : Vector3.zero;
        darkness.position = new Vector3(player.x - 1.5f, player.y + 2f, player.z + 2f);
    }

    private IEnumerator PullIntoLight()
    {
        if (pulling) yield break;
        pulling = true;
        DeathRunMode.Active = true;
        SetWorldTimeScale(1f);
        GameAudio.SetPitchMultiplier(1f);
        love.frozen = true;
        PlayerAnimator animator = love.GetComponent<PlayerAnimator>();
        if (animator != null) animator.PlayStateNow("Flying");

        Vector3 from = love.Position;
        float t = 0f;
        const float duration = 1.5f;
        while (t < duration)
        {
            t += Time.unscaledDeltaTime;
            float k = Mathf.Clamp01(t / duration);
            love.Teleport(Vector3.Lerp(from, lightCenter, k * k));
            yield return null;
        }

        ScreenEffects.FlashWhite(0.15f, 0.35f, 0.75f);
        yield return new WaitForSecondsRealtime(0.55f);
        DeathFlow.ReturnToLastSave(0.85f);
    }

    private IEnumerator PullIntoDarkness()
    {
        if (pulling) yield break;
        pulling = true;
        DeathRunMode.Active = true;
        SetWorldTimeScale(1f);
        GameAudio.SetPitchMultiplier(1f);
        love.frozen = true;
        PlayerAnimator animator = love.GetComponent<PlayerAnimator>();
        if (animator != null) animator.PlayStateNow("Flying");

        Vector3 from = love.Position;
        Vector3 target = new Vector3((darkness != null ? darkness.position.x : from.x - 12f) + 0.8f,
            from.y, from.z);
        float t = 0f;
        const float duration = 1.35f;
        while (t < duration)
        {
            t += Time.unscaledDeltaTime;
            float k = Mathf.Clamp01(t / duration);
            love.Teleport(Vector3.Lerp(from, target, k * k));
            ScreenEffects.SetDarkness(k);
            yield return null;
        }

        ScreenEffects.SetDarkness(1f);
        yield return new WaitForSecondsRealtime(0.25f);
        DeathFlow.ReturnToMenu(1.0f);
    }

    private static bool SkipPressed()
    {
        return PlayerInput.AnyKeyPressedThisFrame();
    }

    private static GameObject LoadPainting(string cause)
    {
        string name = DeathLog.PaintingNameFor(cause);
        GameObject prefab = Resources.Load<GameObject>("DeathPaintings/" + name);
        if (prefab != null) return prefab;
        return Resources.Load<GameObject>("DeathPaintings/" + DeathLog.PaintingNameFor(DeathLog.Crash));
    }

    private GameObject MakeCube(string name, Vector3 center, Vector3 size, Material material, bool collider)
    {
        GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
        cube.name = name;
        cube.transform.position = center;
        cube.transform.localScale = size;
        Renderer renderer = cube.GetComponent<Renderer>();
        if (renderer != null)
        {
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }
        if (!collider)
        {
            Collider component = cube.GetComponent<Collider>();
            if (component != null) Destroy(component);
        }
        return cube;
    }

    private static Bounds RendererBounds(GameObject root)
    {
        Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
        Bounds bounds = new Bounds(root.transform.position, Vector3.zero);
        bool initialized = false;
        for (int i = 0; i < renderers.Length; i++)
        {
            if (renderers[i] == null) continue;
            if (!initialized) { bounds = renderers[i].bounds; initialized = true; }
            else bounds.Encapsulate(renderers[i].bounds);
        }
        return bounds;
    }

    private GameObject MakeSphere(string name, Vector3 center, float diameter, Material material, bool collider)
    {
        GameObject sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        sphere.name = name;
        sphere.transform.position = center;
        sphere.transform.localScale = Vector3.one * diameter;
        Renderer renderer = sphere.GetComponent<Renderer>();
        if (renderer != null)
        {
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }
        if (!collider)
        {
            Collider component = sphere.GetComponent<Collider>();
            if (component != null) Destroy(component);
        }
        return sphere;
    }

    private Material OwnMaterial(Color color, float smoothness, bool lit = true)
    {
        Shader shader = lit ? Shader.Find("Universal Render Pipeline/Lit")
                            : Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null) shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null) shader = Shader.Find("Standard");

        Material material = new Material(shader) { name = "DeathSceneMaterial" };
        if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
        else material.color = color;
        if (material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness", smoothness);
        if (!lit && material.HasProperty("_Smoothness")) material.SetFloat("_Smoothness", 0f);
        ownedMaterials.Add(material);
        return material;
    }

    private void OnDestroy()
    {
        DeathRunMode.Active = false;
        GameAudio.SetPitchMultiplier(1f);
        if (speedLines != null) speedLines.SetEmitting(false);
        if (follow != null) follow.SetDeathPullback(false, DeathCameraPullbackDistance);

        // Replay owns the world clock while it is active; ACE restores that
        // scale itself when its manager or scene is torn down.
        if (!ReplayManager.IsPlaying)
        {
            // Scene teardown must not release a clock still owned by pause,
            // photo mode, a parry, or a transition. The owning flow restores it.
            if (!GameFlow.Paused && !GameFlow.PhotoMode && !GameFlow.PhotoModePaused &&
                !PlayerShield.WorldFrozen && !PlayerShield.IsParrying &&
                !SceneFade.IsTransitioning)
                Time.timeScale = 1f;
            if (deathPlayerAnimator != null)
                deathPlayerAnimator.speed = deathPlayerAnimatorBaseSpeed;
        }
        if (deathVolume != null) Destroy(deathVolume.gameObject);
        if (deathProfile != null) Destroy(deathProfile);
        for (int i = 0; i < ownedMaterials.Count; i++)
            if (ownedMaterials[i] != null) Destroy(ownedMaterials[i]);
        if (darknessTexture != null) Destroy(darknessTexture);
        if (lightGlowTexture != null) Destroy(lightGlowTexture);
        if (platformPhysicsMaterial != null) Destroy(platformPhysicsMaterial);
    }
}

[DisallowMultipleComponent]
public sealed class DeathDarkness : MonoBehaviour
{
    [SerializeField, Min(2)] private int segmentCount = 8;
    [SerializeField, Min(0.1f)] private float segmentWidth = 6f;
    [SerializeField, Range(0f, 1f)] private float nearestAlpha = 0.08f;
    [SerializeField, Range(0f, 1f)] private float farthestAlpha = 1f;

    private bool built;

    public void Initialize(List<Material> ownedMaterials)
    {
        if (built) return;
        built = true;
        Shader shader = Shader.Find("Phronesis/Death Darkness") ?? Shader.Find("Sprites/Default");
        if (shader == null) shader = Shader.Find("Universal Render Pipeline/Unlit");
        for (int i = 0; i < segmentCount; i++)
        {
            GameObject quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.name = $"DarknessSegment_{i + 1}";
            quad.transform.SetParent(transform, false);
            quad.transform.localPosition = new Vector3(-i * segmentWidth, 0f, 0f);
            quad.transform.localScale = new Vector3(segmentWidth + 0.05f, 100f, 1f);
            Collider collider = quad.GetComponent<Collider>();
            if (collider != null) Destroy(collider);
            float t = segmentCount <= 1 ? 1f : i / (float)(segmentCount - 1);
            Material material = new Material(shader) { name = $"DeathDarknessSegment_{i + 1}" };
            Color color = new Color(0f, 0f, 0f, Mathf.Lerp(nearestAlpha, farthestAlpha, t));
            material.color = color;
            if (material.HasProperty("_Color")) material.SetColor("_Color", color);
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
            material.renderQueue = 3000;
            Renderer renderer = quad.GetComponent<Renderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            ownedMaterials.Add(material);
        }
    }
}
