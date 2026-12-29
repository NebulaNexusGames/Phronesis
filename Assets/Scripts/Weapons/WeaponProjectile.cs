using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Thrown/flight behaviour for the real weapon projectile prefabs.
/// Every projectile is kept in the side-view Z plane. Contact is detected with
/// explicit non-trigger overlap queries, so the weapon never reacts to trigger
/// colliders (dialogue zones, enemy vision, damage mouths, and so on).
/// </summary>
[DisallowMultipleComponent]
public class WeaponProjectile : ParryableProjectile
{
    private static int activeScythes;

    // Keep the live set instead of allocating a scene-wide array every time the
    // boss checks for nearby threats. The list is pruned by activeInHierarchy,
    // matching FindObjectsByType's default GameObject filtering; a disabled
    // component on an active GameObject remains visible to the old query too.
    private static readonly List<WeaponProjectile> ActiveProjectiles =
        new List<WeaponProjectile>(16);

    private Vector3 velocity;
    private GameObject owner;
    private WeaponKind kind;
    private int damage = 1;
    private float impulse;
    private bool bounce;
    private float lifetime = 3f;
    private Vector3 spinAxis = Vector3.forward;
    private float spinSpeed = 720f;
    private float arcGravity;

    private float age;
    private float travelled;
    private float boomerangDistance = 12f;
    private bool allowReturn;
    private bool returning;
    private Vector3 lastPos;
    private float initialSpeed;
    private float hitRadius = 0.6f;
    // Depth captured when the weapon is spawned. It stays constant for this
    // projectile, so flying into/out of a building cannot shift it.
    private float planeZ;

    private GameObject acidCloudPrefab;
    private int acidCloudCount = 18;
    private AudioSource flightSource;
    private TrailEmitter flightTrail;
    private float parrySpeed;
    private bool parryPending;
    private bool contactConsumed;

    // One actor can own several colliders (body + mouth trigger). Keying the
    // cooldown by collider let a single scythe pass apply its damage twice in
    // the same frame and delete a small mob instantly.
    private readonly Dictionary<GameObject, float> lastHitTimes = new Dictionary<GameObject, float>();
    private readonly List<MonoBehaviour> behaviours = new List<MonoBehaviour>(16);
    private static readonly List<MonoBehaviour> solidBehaviours = new List<MonoBehaviour>(16);
    private static Collider[] solidOverlapBuffer;
    private Collider[] overlapBuffer;

    /// <summary>Only one scythe may be in flight at a time.</summary>
    public static bool TryRegisterScythe()
    {
        if (activeScythes > 0) return false;
        activeScythes++;
        return true;
    }

    public static void ReleaseScythe()
    {
        activeScythes = Mathf.Max(0, activeScythes - 1);
    }

    public static bool HasActiveScythe => activeScythes > 0;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        ActiveProjectiles.Clear();
        activeScythes = 0;
    }

    private void RegisterActive()
    {
        if (!gameObject.activeInHierarchy) return;
        for (int i = 0; i < ActiveProjectiles.Count; i++)
            if (ActiveProjectiles[i] == this) return;
        ActiveProjectiles.Add(this);
    }

    private void UnregisterActive()
    {
        ActiveProjectiles.Remove(this);
    }

    /// <summary>
    /// Non-allocating equivalent of the boss's old scene query. Only active
    /// GameObjects participate; projectile behaviour, physics and AI are untouched.
    /// </summary>
    public static bool AnyThreatNear(Vector3 position, float radius, Transform source)
    {
        float radiusSqr = radius * radius;
        for (int i = ActiveProjectiles.Count - 1; i >= 0; i--)
        {
            WeaponProjectile shot = ActiveProjectiles[i];
            if (shot == null || !shot.gameObject.activeInHierarchy)
            {
                ActiveProjectiles.RemoveAt(i);
                continue;
            }
            if (shot.Source == source || shot.IsParried) continue;

            Vector3 delta = shot.transform.position - position;
            delta.z = 0f;
            if (delta.sqrMagnitude <= radiusSqr) return true;
        }
        return false;
    }

    protected override void OnEnable()
    {
        base.OnEnable();
        RegisterActive();
    }

    public void Initialize(Vector3 initialVelocity, GameObject ownerObject, WeaponDefinition def,
        ParryType mode = ParryType.NoParry, Vector3 memorizedTarget = default,
        bool forceReturn = false)
    {
        velocity = initialVelocity;
        velocity.z = 0f;
        initialSpeed = Mathf.Max(0.1f, velocity.magnitude);
        owner = ownerObject;
        kind = def != null ? def.kind : WeaponKind.Frisbee;
        damage = def != null ? def.damage : 1;
        impulse = def != null ? def.hitImpulse : 0f;
        bounce = def != null && def.allowBounce;
        lifetime = def == null ? 3f : (kind == WeaponKind.Frisbee && def.cooldown > 0f
            ? Mathf.Min(def.lifetime, def.cooldown)
            : def.lifetime);
        spinAxis = def == null || def.spinAxis.sqrMagnitude < 0.001f ? Vector3.forward : def.spinAxis.normalized;
        spinSpeed = def != null ? def.spinSpeed : 720f;
        arcGravity = def != null ? def.arcGravity : 0f;
        boomerangDistance = def != null && def.boomerangDistance > 0f ? def.boomerangDistance : initialSpeed * 1.2f;
        // The scythe is still a boomerang; it only returns after it has covered the
        // configured (increased) distance, not immediately after a mob hit.
        allowReturn = forceReturn || (def != null && def.returnToOwner);
        parryPending = false;
        contactConsumed = false;
        acidCloudPrefab = def != null ? def.acidCloudPrefab : null;
        acidCloudCount = def != null ? Mathf.Max(1, def.acidCloudCount) : 18;
        ApplyFlightOrientation();
        DisableTriggerContact();

        age = 0f;
        travelled = 0f;
        returning = false;
        lastHitTimes.Clear();

        Vector3 start = transform.position;
        planeZ = start.z;
        lastPos = start;
        StartFlightSound();
        StartFlightTrail();

        parryType = mode;
        if (memorizedTarget.sqrMagnitude < 0.0001f)
            memorizedTarget = start + velocity.normalized * Mathf.Max(8f, initialSpeed * 1.2f);
        BeginParry(owner != null ? owner.transform : null, memorizedTarget);
        RegisterActive();
    }

    /// <summary>Compatibility overload used by simple dummy shots.</summary>
    public void Initialize(Vector3 initialVelocity, GameObject ownerObject, int dmg = 1,
        float hitImpulse = 0f, bool allowBounce = false, bool returns = false, float life = 3f,
        Vector3 axis = default, float spin = 720f, float gravity = 0f,
        ParryType mode = ParryType.NoParry, Vector3 memorizedTarget = default)
    {
        velocity = initialVelocity;
        velocity.z = 0f;
        initialSpeed = Mathf.Max(0.1f, velocity.magnitude);
        owner = ownerObject;
        kind = WeaponKind.Frisbee;
        damage = dmg;
        impulse = hitImpulse;
        bounce = allowBounce;
        lifetime = returns ? Mathf.Max(life, 10f) : life;
        spinAxis = axis.sqrMagnitude < 0.001f ? Vector3.forward : axis.normalized;
        spinSpeed = spin;
        arcGravity = gravity;
        boomerangDistance = initialSpeed * 1.2f;
        allowReturn = returns;
        parryPending = false;
        contactConsumed = false;
        acidCloudPrefab = null;
        ApplyFlightOrientation();
        DisableTriggerContact();

        age = 0f;
        travelled = 0f;
        returning = false;
        lastHitTimes.Clear();

        Vector3 start = transform.position;
        planeZ = start.z;
        lastPos = start;
        StartFlightSound();
        StartFlightTrail();

        parryType = mode;
        if (memorizedTarget.sqrMagnitude < 0.0001f)
            memorizedTarget = start + velocity.normalized * Mathf.Max(8f, initialSpeed * 1.2f);
        BeginParry(owner != null ? owner.transform : null, memorizedTarget);
        RegisterActive();
    }

    /// <summary>
    /// The prefab collider is only used to remember the authored hit size. It is
    /// disabled afterwards; all contact checks below ignore trigger colliders.
    /// </summary>
    private void DisableTriggerContact()
    {
        Collider existing = GetComponent<Collider>();
        if (existing != null)
        {
            hitRadius = Mathf.Max(0.35f, existing.bounds.extents.x, existing.bounds.extents.y);
            existing.enabled = false;
        }
        else
        {
            hitRadius = 0.6f;
        }

        Rigidbody body = GetComponent<Rigidbody>();
        if (body != null)
        {
            body.useGravity = false;
            body.isKinematic = true;
        }
    }

    private void StartFlightSound()
    {
        flightSource = GameplayFx.AttachLoop(gameObject, "ProjectileFlight",
            kind == WeaponKind.Acid ? 0.42f : 0.55f);
    }

    /// <summary>A continuous non-circular streak behind flying weapons.</summary>
    private void StartFlightTrail()
    {
        // Every thrown weapon leaves the same clean white square streak.
        Color trailColor = Color.white;

        flightTrail = gameObject.GetComponent<TrailEmitter>();
        if (flightTrail == null) flightTrail = gameObject.AddComponent<TrailEmitter>();
        flightTrail.Initialize(trailColor, 0.022f, 0.85f, 0.42f, Vector3.zero, -1f, "Debris");
    }

    /// <summary>
    /// The flight models are authored edge-on. Scythe needs its broad side in the
    /// side-view plane with the blade down; frisbee needs its thin edge facing the camera.
    /// Spin then happens around the model's own normal, so that profile is preserved.
    /// </summary>
    private void ApplyFlightOrientation()
    {
        if (kind == WeaponKind.Scythe)
            transform.rotation = Quaternion.Euler(0f, 90f, 0f);
        else if (kind == WeaponKind.Frisbee)
            transform.rotation = Quaternion.Euler(90f, 0f, 0f);
    }

    private void Update()
    {
        // PlayerShield applies the reflection only after its freeze. Keep the
        // weapon completely stationary and do not age or expire it meanwhile.
        if (parryPending || GameplaySuspended) return;

        float dt = Time.deltaTime;
        age += dt;
        TickParry(dt);

        if (IsParried && owner == null && parrySpeed > 0f)
        {
            Vector3 direction = DirectionToSource(-velocity.normalized);
            velocity = Vector3.Lerp(velocity, direction * parrySpeed, dt * 8f);
            velocity.z = 0f;
            returning = false;
        }
        else if (allowReturn && !returning && owner != null)
        {
            travelled += velocity.magnitude * dt;
            if (travelled >= boomerangDistance) returning = true;
        }

        if (returning && owner != null)
        {
            Vector3 toOwner = owner.transform.position - transform.position;
            toOwner.z = 0f;
            if (toOwner.sqrMagnitude < 0.16f)
            {
                Destroy(gameObject);
                return;
            }
            velocity = Vector3.Lerp(velocity, toOwner.normalized * Mathf.Max(initialSpeed, 8f), dt * 8f);
            velocity.z = 0f;
        }

        if (arcGravity != 0f && !returning) velocity.y -= arcGravity * dt;
        velocity.z = 0f;

        lastPos = transform.position;
        Vector3 pos = lastPos + velocity * dt;
        pos.z = planeZ;
        transform.position = pos;
        transform.Rotate(spinAxis, spinSpeed * dt, Space.Self);

        // During the parry freeze dt is zero, but Update still runs. Skip contact
        // queries so the pending reflection cannot immediately hit the player again.
        if (!parryPending) CheckContacts();

        // A parry near the end of lifetime still has to survive the freeze so
        // the reflected weapon can reach its original thrower.
        if (age > lifetime && !parryPending) Destroy(gameObject);
    }

    private void CheckContacts()
    {
        if (GameplaySuspended) return;
        // Trigger colliders are queried too, but only damageable ones are accepted.
        // This keeps the weapon from reacting to dialogue/vision zones while still
        // letting it hit targets whose hitbox is authored as a trigger.
        // contactConsumed stops the remaining overlaps in this frame only. A
        // boss-parried weapon must survive to hit its original thrower later.
        contactConsumed = false;
        int overlapCount = DamageQueryFilter.OverlapSideView(transform.position, hitRadius, ref overlapBuffer);
        for (int i = 0; i < overlapCount; i++)
        {
            // The projectile may have been destroyed by an earlier overlap.
            if (this == null || contactConsumed) return;
            HandleContact(overlapBuffer[i]);
        }
    }

    private void HandleContact(Collider other)
    {
        if (parryPending || GameplaySuspended || contactConsumed || DamageQueryFilter.IsIgnored(other)) return;

        // Mecha Love can catch a live player weapon before it reaches BossHealth.
        // This is deliberately before the ordinary damage/contact routing.
        if (!IsParried)
        {
            BossController incomingBoss = other.GetComponentInParent<BossController>();
            if (incomingBoss != null && incomingBoss.transform != Source)
            {
                if (incomingBoss.TryParryProjectile(this))
                {
                    contactConsumed = true;
                    return;
                }

                // Mecha Love deflects player weapons rather than taking ordinary
                // weapon damage. If he is currently unable to parry (for example
                // while stunned), consume this contact without damaging him.
                contactConsumed = true;
                return;
            }
        }

        // An unparried returning scythe is caught by its owner instead of being
        // ignored forever by the normal owner filter.
        if (!IsParried && owner != null &&
            (other.gameObject == owner || other.transform.IsChildOf(owner.transform)))
        {
            if (returning)
            {
                contactConsumed = true;
                Destroy(gameObject);
            }
            return;
        }

        bool behavioursReady = false;
        if (IsParried)
        {
            DamageQueryFilter.GetBehaviours(other, behaviours);
            behavioursReady = true;

            // The original thrower is the valid target of a reflection. For a
            // player-parried boss shot this is the contact that damages/stuns the
            // boss; for a boss-parried player shot it is the player/thrower.
            if (IsSourceCollider(other))
            {
                contactConsumed = true;
                BossController sourceBoss = !ParriedByBoss
                    ? other.GetComponentInParent<BossController>()
                    : null;
                if (sourceBoss != null && sourceBoss.transform == Source)
                    sourceBoss.OnReflectedProjectileHit(this);
                else
                    ApplyDamage(behaviours, damage, velocity.normalized);
                Destroy(gameObject);
                return;
            }

            // Never let a boss-parried weapon damage the boss that caught it.
            if (ParriedByBoss && other.GetComponentInParent<BossController>() != null) return;

            // Once reflected, it passes through the player unless that player is
            // the original thrower handled above.
            if (IsPlayerBehaviours(behaviours)) return;
        }

        GameObject hitActor = other.transform.root != null ? other.transform.root.gameObject : other.gameObject;
        // A large frog stays inside the overlap for several frames. The scythe
        // is a boomerang, not a saw: one pass must deal its damage once.
        float repeatDelay = kind == WeaponKind.Scythe ? 1.5f : 0.25f;
        if (lastHitTimes.TryGetValue(hitActor, out float last) && Time.time - last < repeatDelay) return;

        if (!behavioursReady) DamageQueryFilter.GetBehaviours(other, behaviours);
        PlayerHealth contactPlayer = null;
        bool hasMobOrDamageable = false;
        for (int i = 0; i < behaviours.Count; i++)
        {
            MonoBehaviour behaviour = behaviours[i];
            if (contactPlayer == null && behaviour is PlayerHealth player)
                contactPlayer = player;
            if (behaviour is MobHealth || behaviour is IDamageable)
                hasMobOrDamageable = true;
        }

        if (contactPlayer != null)
        {
            Vector3 source = owner != null ? owner.transform.position
                : transform.position - velocity.normalized;
            // NoParry disables only the fresh-press parry. A held shield still
            // absorbs the hit, and an unguarded NoParry shot still damages Love.
            if (parryType != ParryType.NoParry && PlayerShield.Instance != null &&
                PlayerShield.Instance.TryParry(this, transform.position, source))
            {
                parryPending = true;
                contactConsumed = true;
                return;
            }

            // RMB held long before contact is only a guard: it eats the hit and
            // destroys this shot. It must never bounce it back or count as parry.
            if (PlayerShield.Instance != null && PlayerShield.Instance.BlocksFrontal(source))
            {
                contactConsumed = true;
                Destroy(gameObject);
                return;
            }
        }

        bool damageable = hasMobOrDamageable || contactPlayer != null;
        // Non-damageable triggers are ignored; damageable trigger hitboxes count as hits.
        if (other.isTrigger && !damageable) return;

        // Unity defers Destroy to the end of the frame. Consume the rest of this
        // overlap list explicitly so one solid/damageable contact cannot damage
        // several actors in the same frame. The next CheckContacts call resets it.
        contactConsumed = true;
        lastHitTimes[hitActor] = Time.time;

        // Solid scenery/walls get a collision sound. Damageable targets keep their
        // own hit sound; ordinary dummies remain silent by design.
        if (!damageable && kind != WeaponKind.Acid)
        {
            bool metal = kind == WeaponKind.Frisbee || kind == WeaponKind.Scythe;
            GameplayFx.Play(metal ? "ProjectileMetalImpact" : "ProjectileImpact", 0.42f);
            Vector3 point = other.ClosestPoint(transform.position);
            GameplayFx.SpawnSpark(point, new Color(0.75f, 0.9f, 1f, 1f), 0.5f);
        }

        switch (kind)
        {
            case WeaponKind.Frisbee:
                if (damageable)
                {
                    ApplyDamage(behaviours, damage, velocity.normalized);
                    // Enemy bounces make the frisbee hurt more.
                    damage++;
                }
                else
                {
                    // Wall and other solid bounces weaken it, never below one.
                    damage = Mathf.Max(1, damage - 1);
                }
                Bounce(other);
                break;

            case WeaponKind.Scythe:
                if (damageable)
                {
                    // A mob hit does not interrupt the boomerang flight.
                    ApplyDamage(behaviours, damage, velocity.normalized);
                }
                else
                {
                    // Solid scenery is real: the scythe bounces instead of passing
                    // through walls, then continues its outward/return flight.
                    Bounce(other);
                }
                break;

            case WeaponKind.Acid:
                SpawnClouds(other);
                Destroy(gameObject);
                break;

            default:
                if (damageable) ApplyDamage(behaviours, damage, velocity.normalized);
                if (bounce) Bounce(other);
                else Destroy(gameObject);
                break;
        }
    }

    private void Bounce(Collider other)
    {
        float speed = Mathf.Max(4f, velocity.magnitude * 0.92f);
        Vector3 normal = ContactNormal(other);
        if (normal.sqrMagnitude < 0.01f) normal = -velocity.normalized;
        normal.z = 0f;
        if (normal.sqrMagnitude < 0.01f) normal = Vector3.up;

        Vector3 reflected = Vector3.Reflect(velocity, normal);
        reflected.z = 0f;
        if (reflected.sqrMagnitude < 0.01f) reflected = -velocity;
        reflected.z = 0f;
        velocity = reflected.normalized * speed;
    }

    private Vector3 ContactNormal(Collider other)
    {
        Vector3 point = other.ClosestPoint(lastPos);
        Vector3 normal = lastPos - point;
        normal.z = 0f;
        if (normal.sqrMagnitude < 0.0001f)
        {
            normal = lastPos - other.bounds.center;
            normal.z = 0f;
        }
        return normal.normalized;
    }

    private void SpawnClouds(Collider hit)
    {
        // Broken bottle + splash on landing, both from real CC0 plinkfx files.
        GameplayFx.Play("AcidGlass", 0.65f);
        GameplayFx.Play("AcidSplash", 0.5f);

        // The cloud is centred on the exact bottle break point, lifted just enough
        // to clear the touched collider. A small probe keeps the floor from being
        // treated as an obstacle for every candidate position.
        Vector3 away = hit != null ? ContactNormal(hit) : Vector3.up;
        away.y = Mathf.Max(away.y, 0.35f);
        away.z = 0f;
        if (away.sqrMagnitude < 0.001f) away = Vector3.up;
        away.Normalize();

        Vector3 surface = hit != null ? hit.ClosestPoint(transform.position) : transform.position;
        Vector3 center = surface + away * 0.45f;
        center.z = planeZ;

        GameplayFx.SpawnDebris(center,
            new Color(0.35f, 0.65f, 1f, 1f), new Color(1f, 0.45f, 0.85f, 1f),
            16, 4.2f, 0.34f);
        GameplayFx.SpawnSpark(center, new Color(0.7f, 1f, 0.45f, 1f), 0.8f);

        if (acidCloudPrefab == null) return;

        // Dense round cloud. The golden angle fills a disk evenly, so the clouds
        // never collapse into two clusters. Every cloud is spawned even when its
        // first candidate touches scenery: it is moved to a clear part of the disk.
        int count = Mathf.Max(1, acidCloudCount);
        float phase = Random.value * Mathf.PI * 2f;
        const float goldenAngle = 2.39996323f;

        for (int i = 0; i < count; i++)
        {
            float angle = i * goldenAngle + phase;
            float distance = 2.1f * Mathf.Sqrt((i + 0.5f) / count);
            Vector3 point = PointOnCloud(center, angle, distance);
            point = FindClearCloudPoint(point, center, hit);

            GameObject cloud = Instantiate(acidCloudPrefab, point, Quaternion.identity);
            AcidCloud cloudBehaviour = cloud.GetComponent<AcidCloud>();
            if (cloudBehaviour != null) cloudBehaviour.SetAmbientSound(i == 0);
        }
    }

    private static Vector3 PointOnCloud(Vector3 center, float angle, float distance)
    {
        Vector3 point = center + new Vector3(Mathf.Cos(angle) * distance,
            Mathf.Sin(angle) * distance * 0.75f, 0f);
        point.z = center.z;
        return point;
    }

    /// <summary>
    /// If a candidate touches scenery, rotate it around the break point until it
    /// finds clear air inside the same circular cloud. Mobs and the player are
    /// intentionally ignored so the cloud can still damage them.
    /// </summary>
    private static Vector3 FindClearCloudPoint(Vector3 preferred, Vector3 center, Collider hit)
    {
        if (!IsInsideSolid(preferred, hit)) return preferred;

        Vector2 radial = preferred - center;
        float angle = Mathf.Atan2(radial.y * 1.3333f, radial.x);
        float distance = Mathf.Max(0.35f, radial.magnitude);

        for (int step = 1; step <= 16; step++)
        {
            float alternate = angle + step * 2.39996323f;
            Vector3 candidate = PointOnCloud(center, alternate, distance);
            if (!IsInsideSolid(candidate, hit)) return candidate;
        }

        for (int step = 1; step <= 8; step++)
        {
            float alternate = angle + step * 0.9f;
            float alternateDistance = Mathf.Lerp(distance, 2.1f, step / 8f);
            Vector3 candidate = PointOnCloud(center, alternate, alternateDistance);
            if (!IsInsideSolid(candidate, hit)) return candidate;
        }

        return preferred;
    }

    private static bool IsInsideSolid(Vector3 point, Collider ignore)
    {
        int overlapCount = DamageQueryFilter.OverlapSphereNonAlloc(point, 0.18f, ~0,
            QueryTriggerInteraction.Ignore, ref solidOverlapBuffer);
        for (int i = 0; i < overlapCount; i++)
        {
            Collider c = solidOverlapBuffer[i];
            if (c == null || c == ignore || c.isTrigger) continue;
            DamageQueryFilter.GetBehaviours(c, solidBehaviours);
            if (IsPlayerBehaviours(solidBehaviours) || IsMobBehaviours(solidBehaviours)) continue;
            return true;
        }
        return false;
    }

    private bool ApplyDamage(List<MonoBehaviour> targetBehaviours, int amount, Vector3 direction)
    {
        for (int i = 0; i < targetBehaviours.Count; i++)
        {
            if (targetBehaviours[i] is MobHealth mob)
            {
                mob.TakeDamage(amount, kind == WeaponKind.Acid ? "AcidSplash" : "ThrowHit");
                return true;
            }
        }
        for (int i = 0; i < targetBehaviours.Count; i++)
        {
            if (targetBehaviours[i] is IDamageable damageable)
            {
                damageable.TakeDamage(amount, direction);
                return true;
            }
        }
        for (int i = 0; i < targetBehaviours.Count; i++)
        {
            if (targetBehaviours[i] is PlayerHealth player)
            {
                Vector3 source = owner != null ? owner.transform.position
                    : transform.position - direction;
                player.TakeDamage(amount, source);
                return true;
            }
        }
        return false;
    }

    protected override void OnParryCancelled()
    {
        parryPending = false;
        contactConsumed = false;
    }

    protected override void OnParry(bool perfect)
    {
        parryPending = false;
        contactConsumed = false;
        age = 0f;
        damage = Mathf.Max(1, Mathf.RoundToInt(damage * ParryDamageMultiplier(perfect)));
        parrySpeed = Mathf.Max(5f, velocity.magnitude * ParrySpeedMultiplier(perfect));
        velocity = DirectionToSource(-velocity.normalized) * parrySpeed;
        velocity.z = 0f;

        // The reflected weapon now belongs to the player's side and homes to the
        // original shooter instead of being ignored as its own owner.
        owner = null;
        returning = false;
        allowReturn = false;
        bounce = false;
        arcGravity = 0f;
        lastHitTimes.Clear();
        ApplyFlightOrientation();

        if (flightTrail != null)
        {
            flightTrail.Initialize(perfect ? new Color(0.25f, 1f, 0.5f, 1f) : new Color(0.25f, 0.62f, 1f, 1f),
                0.022f, 0.85f, 0.42f, Vector3.zero, -1f, "Debris");
        }
    }

    private static bool IsMobBehaviours(List<MonoBehaviour> behaviours)
    {
        for (int i = 0; i < behaviours.Count; i++)
            if (behaviours[i] is MobHealth || behaviours[i] is IDamageable) return true;
        return false;
    }

    private static bool IsPlayerBehaviours(List<MonoBehaviour> behaviours)
    {
        for (int i = 0; i < behaviours.Count; i++)
            if (behaviours[i] is BossHealth) return false;
        for (int i = 0; i < behaviours.Count; i++)
            if (behaviours[i] is PlayerHealth || behaviours[i] is CharacterBody) return true;
        return false;
    }

    private bool IsSourceCollider(Collider other)
    {
        Transform shooter = Source;
        if (shooter == null || other == null) return false;
        return other.gameObject == shooter.gameObject || other.transform.IsChildOf(shooter) ||
               shooter.IsChildOf(other.transform);
    }

    protected override void OnDisable()
    {
        // A disabled component on an active GameObject was returned by the old
        // query too. Only remove it when the whole GameObject becomes inactive.
        if (!gameObject.activeInHierarchy) UnregisterActive();
        base.OnDisable();
    }

    protected override void OnDestroy()
    {
        UnregisterActive();
        base.OnDestroy();
        if (flightSource != null) flightSource.Stop();
        if (kind == WeaponKind.Scythe) ReleaseScythe();
    }
}
