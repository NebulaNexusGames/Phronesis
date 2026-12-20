using UnityEngine;

/// <summary>
/// One splash droplet: a soft sprite launched up and sideways from the water
/// surface, pulled down by gravity and faded out. No collider or physics body is
/// used - a splash is a short visual burst and must not affect gameplay.
/// </summary>
[DisallowMultipleComponent]
public sealed class WaterDroplet : MonoBehaviour
{
    private SpriteRenderer spriteRenderer;
    private Vector3 velocity;
    private float gravity;
    private float lifetime;
    private float age;
    private float startScale;
    private Color baseColor = Color.white;

    /// <summary>Call right after AddComponent, in the same frame.</summary>
    public void Launch(Vector3 launchVelocity, float gravityForce, float lifetimeSeconds,
        float scale, Color color)
    {
        if (spriteRenderer == null) spriteRenderer = GetComponent<SpriteRenderer>();

        velocity = launchVelocity;
        gravity = Mathf.Max(0f, gravityForce);
        lifetime = Mathf.Max(0.05f, lifetimeSeconds);
        startScale = Mathf.Max(0.02f, scale);
        baseColor = color;
        age = 0f;

        transform.localScale = new Vector3(startScale, startScale, 1f);
        if (spriteRenderer != null) spriteRenderer.color = color;
    }

    private void Update()
    {
        float dt = Time.deltaTime;
        age += dt;

        velocity.y -= gravity * dt;
        transform.position += velocity * dt;

        float t = Mathf.Clamp01(age / lifetime);
        float scale = startScale * Mathf.Lerp(1f, 0.35f, t);
        transform.localScale = new Vector3(scale, scale, 1f);

        if (spriteRenderer != null)
        {
            Color color = baseColor;
            color.a = baseColor.a * (1f - t * t);
            spriteRenderer.color = color;
        }

        if (age >= lifetime) Destroy(gameObject);
    }
}
