using UnityEngine;

/// <summary>
/// A body of water, authored as any GameObject with a collider (the collider is
/// forced to be a trigger). Scale it freely: the waterline is the top of the
/// collider bounds, and every effect follows that surface.
///
/// While a player character overlaps the volume its <see cref="CharacterBody.inWater"/>
/// flag is set, so footsteps become wet. Entering or leaving the water, and any
/// fast Rigidbody (debris, thrown objects, mobs) breaking the surface, produce a
/// splash sound and a crown of droplets at the waterline.
///
/// Occupancy is sampled from the three party bodies instead of trigger events:
/// split/merge deactivates one body and activates another, so exit events are
/// unreliable and a character could stay "in water" forever.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Collider))]
public sealed class WaterVolume : MonoBehaviour
{
    [Header("Вода")]
    [Tooltip("Цвет брызг и ряби.")]
    [SerializeField] private Color splashColor = new Color(0.60f, 0.88f, 1f, 1f);
    [Tooltip("Минимальная скорость входа, при которой объект даёт всплеск.")]
    [SerializeField, Min(0f)] private float minSplashSpeed = 2.5f;

    [Header("Триггер")]
    [Tooltip("Тег объекта игрока. Пустое значение = принимать любой CharacterBody.")]
    [SerializeField] private string playerTag = "Player";

    private const float CheckInterval = 0.05f;

    private static Sprite dropletSprite;

    private Collider volume;
    private float nextCheck;

    private readonly CharacterBody[] bodies = new CharacterBody[3];
    private readonly bool[] inside = new bool[3];
    private bool resolved;

    /// <summary>World height of the water surface (top of the collider).</summary>
    public float SurfaceY
    {
        get
        {
            Collider c = Volume;
            return c != null ? c.bounds.max.y : transform.position.y;
        }
    }

    private Collider Volume
    {
        get
        {
            if (volume == null) volume = GetComponent<Collider>();
            return volume;
        }
    }

    private void Reset()
    {
        Collider trigger = GetComponent<Collider>();
        if (trigger != null) trigger.isTrigger = true;
    }

    private void Awake()
    {
        Collider trigger = GetComponent<Collider>();
        if (trigger != null) trigger.isTrigger = true;
        resolved = ResolveBodies();
    }

    private void OnDisable()
    {
        ReleaseAll();
        nextCheck = 0f;
    }

    private void OnDestroy()
    {
        ReleaseAll();
    }

    private void Update()
    {
        if (Time.time < nextCheck) return;
        nextCheck = Time.time + CheckInterval;

        if (!resolved || bodies[0] == null || bodies[1] == null || bodies[2] == null)
            resolved = ResolveBodies();
        if (!resolved) return;

        for (int i = 0; i < bodies.Length; i++)
        {
            CharacterBody body = bodies[i];
            bool nowInside = body != null && body.gameObject.activeInHierarchy &&
                             MatchesTag(body) && IsInside(body);

            if (nowInside && !inside[i]) EnterWater(body);
            else if (!nowInside && inside[i]) ExitWater(body);

            inside[i] = nowInside;
        }
    }

    private bool ResolveBodies()
    {
        MergeController merge = MergeController.Instance;
        if (merge == null) return false;

        bodies[0] = merge.Love;
        bodies[1] = merge.Blu;
        bodies[2] = merge.Rose;
        return bodies[0] != null && bodies[1] != null && bodies[2] != null;
    }

    private bool IsInside(CharacterBody body)
    {
        Collider area = Volume;
        if (area == null || !area.enabled) return false;

        Bounds bounds = area.bounds;
        Collider collider = body.ActiveCollider;
        if (collider != null && collider.enabled) return bounds.Intersects(collider.bounds);
        return bounds.Contains(body.Position);
    }

    private bool MatchesTag(CharacterBody body)
    {
        if (string.IsNullOrEmpty(playerTag)) return true;
        return body.gameObject.CompareTag(playerTag) || body.transform.root.CompareTag(playerTag);
    }

    private void EnterWater(CharacterBody body)
    {
        body.waterContacts++;

        Vector3 point = SurfacePoint(body.ActiveCollider != null ? body.ActiveCollider.bounds.center : body.Position);
        float fall = Mathf.Abs(body.Velocity.y);
        float strength = Mathf.Clamp01(0.35f + fall / 22f);
        Splash(point, strength);
    }

    private void ExitWater(CharacterBody body)
    {
        body.waterContacts = Mathf.Max(0, body.waterContacts - 1);

        // A jump out of the water still throws a little water off the body.
        if (body.Velocity.y > 0.5f)
        {
            Vector3 point = SurfacePoint(body.Position);
            Splash(point, 0.22f);
        }
    }

    private void ReleaseAll()
    {
        for (int i = 0; i < inside.Length; i++)
        {
            if (!inside[i]) continue;
            inside[i] = false;
            CharacterBody body = bodies[i];
            if (body != null) body.waterContacts = Mathf.Max(0, body.waterContacts - 1);
        }
    }

    /// <summary>
    /// Anything with a Rigidbody that drops into the water splashes too. Player
    /// bodies are handled by the overlap sampling above, so they are skipped
    /// here to avoid a double splash.
    /// </summary>
    private void OnTriggerEnter(Collider other)
    {
        if (other == null || other.isTrigger) return;
        if (other.transform.IsChildOf(transform)) return;
        if (other.GetComponentInParent<CharacterBody>() != null) return;
        if (other.GetComponentInParent<Corpse>() != null) return;

        Rigidbody body = other.attachedRigidbody;
        if (body == null || body.isKinematic) return;

        float speed = body.linearVelocity.magnitude;
        if (speed < minSplashSpeed) return;

        float strength = Mathf.Clamp01(speed / 18f);
        Splash(SurfacePoint(other.bounds.center), strength);
    }

    private Vector3 SurfacePoint(Vector3 worldPoint)
    {
        Collider area = Volume;
        if (area == null) return worldPoint;

        Bounds bounds = area.bounds;
        return new Vector3(
            Mathf.Clamp(worldPoint.x, bounds.min.x, bounds.max.x),
            bounds.max.y,
            Mathf.Clamp(worldPoint.z, bounds.min.z, bounds.max.z));
    }

    private void Splash(Vector3 position, float strength)
    {
        WaterSfx.PlaySplash(position, strength);
        SpawnSpray(position, strength);
    }

    /// <summary>
    /// Deliberate, oversized splash used by the save point: a full ring of
    /// droplets plus a second, delayed crown so the pool visibly erupts.
    /// </summary>
    public void BigSplash(Vector3 worldPoint)
    {
        Vector3 point = SurfacePoint(worldPoint);
        Splash(point, 1f);
        SpawnSpray(point, 1f);
        SpawnSpray(point, 0.85f);
    }

    /// <summary>
    /// A crown of droplets thrown up from the surface. Sprites are drawn above
    /// the transparent water, so the spray stays visible even though the water
    /// front face is closer to the camera.
    /// </summary>
    private void SpawnSpray(Vector3 position, float strength)
    {
        Sprite sprite = DropletSprite;
        if (sprite == null) return;

        int count = Mathf.RoundToInt(Mathf.Lerp(10f, 24f, strength));
        float launch = Mathf.Lerp(3.5f, 9f, strength);

        for (int i = 0; i < count; i++)
        {
            Vector3 velocity = new Vector3(
                Random.Range(-1f, 1f) * launch * 0.55f,
                launch * Random.Range(0.45f, 1f),
                Random.Range(-0.6f, 0.6f));

            GameObject drop = new GameObject("[WaterDroplet]");
            drop.transform.position = position + new Vector3(
                Random.Range(-0.35f, 0.35f),
                Random.Range(-0.05f, 0.2f),
                -0.28f);

            SpriteRenderer renderer = drop.AddComponent<SpriteRenderer>();
            renderer.sprite = sprite;
            renderer.sortingOrder = 67;

            Color color = splashColor;
            color.a = 0.9f;
            renderer.color = color;

            WaterDroplet effect = drop.AddComponent<WaterDroplet>();
            effect.Launch(
                velocity,
                18f,
                Random.Range(0.45f, 0.9f),
                Mathf.Lerp(0.25f, 0.65f, strength) * Random.Range(0.7f, 1.3f),
                color);
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetDropletSprite()
    {
        if (dropletSprite == null) return;
        Texture2D texture = dropletSprite.texture;
        Object.Destroy(dropletSprite);
        if (texture != null) Object.Destroy(texture);
        dropletSprite = null;
    }

    /// <summary>
    /// A soft round dot generated at runtime. The packaged sprites are effects
    /// (electric sparks, slashes, rings), none of which reads as a water drop,
    /// so the splash uses its own tiny radial texture.
    /// </summary>
    private static Sprite DropletSprite
    {
        get
        {
            if (dropletSprite != null) return dropletSprite;

            const int size = 16;
            Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            texture.name = "WaterDroplet";
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.filterMode = FilterMode.Bilinear;

            Color[] pixels = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x + 0.5f) / size * 2f - 1f;
                    float dy = (y + 0.5f) / size * 2f - 1f;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float alpha = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(1.1f - r));
                    pixels[y * size + x] = new Color(1f, 1f, 1f, alpha);
                }
            }

            texture.SetPixels(pixels);
            texture.Apply(false, true);

            dropletSprite = Sprite.Create(texture, new Rect(0f, 0f, size, size),
                new Vector2(0.5f, 0.5f), size);
            dropletSprite.name = "WaterDroplet";
            return dropletSprite;
        }
    }

    private void OnDrawGizmosSelected()
    {
        Collider area = Volume;
        if (area == null) return;

        Bounds bounds = area.bounds;
        Gizmos.color = new Color(0.35f, 0.85f, 1f, 0.55f);
        Gizmos.DrawWireCube(bounds.center, bounds.size);
    }
}
