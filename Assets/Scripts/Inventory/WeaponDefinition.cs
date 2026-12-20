using UnityEngine;

public enum WeaponKind
{
    Sword,
    Hammer,
    Frisbee,
    Acid,
    Scythe,
    Knife
}

/// <summary>
/// ScriptableObject asset describing one of the six weapons.
/// Create assets via Assets > Create > Phronesis > Weapon.
/// </summary>
[CreateAssetMenu(fileName = "NewWeapon", menuName = "Phronesis/Weapon", order = 0)]
public class WeaponDefinition : ScriptableObject
{
    [Header("Identity")]
    public string weaponName = "Weapon";
    public WeaponKind kind;
    public Sprite icon;

    [Header("Attack feel")]
    [Min(0.01f)] public float cooldown = 0.35f;
    [Min(0.05f)] public float swingDuration = 0.25f;
    [Range(0f, 360f)] public float swingArcDegrees = 160f;
    [Min(0f)] public float swingReach = 0.4f;
    public bool faceMovementDirection = true;

    [Header("Hammer")]
    public bool hammerJump = true;
    [Min(0f)] public float hammerJumpVelocity = 8f;

    [Header("Thrown weapons")]
    public GameObject projectilePrefab;
    /// <summary>
    /// Fallback delay for releasing the flight model. The runtime also watches the
    /// held model and releases as soon as the attack clip hides it, so the flight
    /// model never overlaps the held one. Animation clips themselves are untouched.
    /// </summary>
    [Min(0f)] public float projectileReleaseDelay;
    [Min(0f)] public float projectileSpeed = 10f;
    /// <summary>Runtime scale of a spawned projectile. The prefab asset itself is never resized.</summary>
    [Min(0.01f)] public float projectileScale = 1f;
    [Min(0f)] public float minThrowSpeed = 6f;
    [Min(0f)] public float maxThrowSpeed = 16f;
    [Min(0f)] public float maxHoldTime = 1f;
    public bool allowBounce;
    public bool returnToOwner;
    [Min(0.1f)] public float lifetime = 3f;
    public Vector3 spinAxis = Vector3.forward;
    public float spinSpeed = 720f;
    [Min(0f)] public float arcGravity;
    public int damage = 1;
    public float hitImpulse;

    [Header("Animation timing (synced from the current clips)")]
    [Min(0f)] public float attackAnimationDuration = 0.35f;
    /// <summary>Length of SwordUp.anim; used for its cooldown and animation lock.</summary>
    [Min(0f)] public float swordUpAnimationDuration = 0.5f;
    /// <summary>Length of SwordDown.anim; used for its cooldown and animation lock.</summary>
    [Min(0f)] public float swordDownAnimationDuration = 1f;
    [Min(0f)] public float hammerStartDuration = 0.5f;
    [Min(0f)] public float hammerFallingDuration = 0.58f;
    [Min(0f)] public float hammerAttackDuration = 0.33f;
    [Min(0f)] public float shockwaveDelayAfterAnimation = 1.5f;

    [Header("Weapon effects")]
    public GameObject shockwavePrefab;
    public GameObject acidCloudPrefab;
    [Min(1)] public int acidCloudCount = 18;
    [Min(1f)] public float boomerangDistance = 12f;
    [Min(1)] public int maxSlamDamage = 8;
    [Min(0f)] public float slamDamagePerSecond = 8f;

    [Header("Visuals / animation")]
    public GameObject weaponPrefab;
    public string mountPoint = "WeaponMount";
    public Vector3 localPosition = Vector3.zero;
    public Vector3 localEulerAngles = Vector3.zero;
    public Vector3 localScale = Vector3.one;
    public string animatorTrigger = "Sword";

    [System.Serializable]
    public struct VisualSettings
    {
        public bool SetMaterialColor;
        public string tintProperty;
        public Color tintColor;

        public VisualSettings(bool setColor, string property, Color color)
        {
            SetMaterialColor = setColor;
            tintProperty = property;
            tintColor = color;
        }

        public static VisualSettings Default => new VisualSettings(false, "_Color", Color.white);
    }

    public VisualSettings visual;
}
