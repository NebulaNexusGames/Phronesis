using UnityEngine;

/// <summary>
/// Autonomous shard token. The one placed in the scene is also kept as the
/// template for drops, so crystals can spawn more without a prefab asset.
/// </summary>
[DisallowMultipleComponent]
public class LoveShardPickup : MonoBehaviour
{
    private static LoveShardPickup template;

    [SerializeField] private int amount = 1;
    [SerializeField] private float pickupRadius = 1.1f;
    [SerializeField] private float groundProbe = 3f;
    [SerializeField, Min(1f)] private float dropLifetime = 22f;

    private Rigidbody body;
    private SphereCollider trigger;
    private bool isDrop;
    private float planeZ;
    private bool collected;
    private float expiresAt;

    /// <summary>Runtime loot spawned by a mob; only the authored scene shard is saved.</summary>
    public bool IsDrop => isDrop;

    public static GameObject Template
    {
        get
        {
            if (template != null) return template.gameObject;
            // Static fields are cleared by Editor script reloads; recover the
            // authored scene token instead of silently dropping all loot.
            template = Object.FindAnyObjectByType<LoveShardPickup>(FindObjectsInactive.Include);
            return template != null ? template.gameObject : null;
        }
    }

    private void Awake()
    {
        ReplayManager.RegisterCommandReplayActor(transform);
        if (template == null) template = this;

        body = GetComponent<Rigidbody>();
        if (body == null) body = gameObject.AddComponent<Rigidbody>();
        body.mass = 0.15f;
        body.linearDamping = 0.5f;
        body.angularDamping = 1f;
        body.constraints = RigidbodyConstraints.FreezeRotation | RigidbodyConstraints.FreezePositionZ;
        body.useGravity = false;
        body.isKinematic = true;

        trigger = GetComponent<SphereCollider>();
        if (trigger == null)
        {
            trigger = gameObject.AddComponent<SphereCollider>();
            trigger.radius = 0.35f;
        }
        trigger.isTrigger = true;
        trigger.enabled = true;

        planeZ = transform.position.z;
    }

    /// <summary>Turn a cloned template into a falling one-shard pickup.</summary>
    public void Initialize(Vector3 velocity, int value)
    {
        if (body == null) Awake();

        isDrop = true;
        amount = Mathf.Max(1, value);
        expiresAt = Time.time + dropLifetime;
        gameObject.SetActive(true);
        body.isKinematic = false;
        body.useGravity = true;
        body.linearVelocity = new Vector3(velocity.x, velocity.y, 0f);
        body.angularVelocity = Vector3.zero;

        planeZ = transform.position.z;
    }

    private void FixedUpdate()
    {
        if (!isDrop || collected || body == null) return;

        Vector3 pos = transform.position;
        pos.z = planeZ;
        transform.position = pos;

        Vector3 velocity = body.linearVelocity;
        velocity.z = 0f;
        velocity.x = Mathf.Clamp(velocity.x, -8f, 8f);
        velocity.y = Mathf.Clamp(velocity.y, -18f, 12f);
        body.linearVelocity = velocity;

        if (velocity.y > 0f) return;

        float radius = trigger != null ? Mathf.Abs(trigger.radius * transform.lossyScale.y) : 0.25f;
        if (Physics.Raycast(transform.position, Vector3.down, out RaycastHit hit,
                groundProbe + radius, ~0, QueryTriggerInteraction.Ignore))
        {
            float floorY = hit.point.y + radius;
            if (pos.y <= floorY + 0.05f)
            {
                transform.position = new Vector3(pos.x, floorY, planeZ);
                body.linearVelocity = new Vector3(velocity.x * 0.75f, 0f, 0f);
            }
        }
    }

    private void Update()
    {
        if (collected) return;
        if (isDrop && expiresAt > 0f && Time.time >= expiresAt)
        {
            collected = true;
            Destroy(gameObject);
            return;
        }

        Transform love = MergeController.Instance != null && MergeController.Instance.Love != null
            ? MergeController.Instance.Love.transform
            : null;
        if (love == null)
        {
            GameObject player = GameObject.FindWithTag("Player");
            if (player != null) love = player.transform;
        }
        if (love == null) return;

        Vector3 playerPos = love.position;
        Vector3 shardPos = transform.position;
        if (Vector3.Distance(playerPos, shardPos) <= pickupRadius) Collect();
    }

    private void OnTriggerEnter(Collider other)
    {
        if (collected || other == null) return;
        if (other.CompareTag("Player") || other.GetComponentInParent<PlayerHealth>() != null) Collect();
    }

    private void Collect()
    {
        if (collected) return;
        collected = true;
        LoveShardCurrency.Add(amount);
        GameSfx.Play("PickupShard", 0.6f, 0.08f);
        GameplayFx.SpawnSpark(transform.position, new Color(0.95f, 0.58f, 1f, 1f), 0.8f);

        // Keep the authored scene shard as an inactive template for future drops.
        if (Template == gameObject) gameObject.SetActive(false);
        else Destroy(gameObject);
    }
}
