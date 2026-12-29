using UnityEngine;

/// <summary>
/// Love-only combat controller. Listens for LMB press/hold and asks the equipped weapon to act.
/// Shares the same dialogue/input block as movement and merge.
/// </summary>
[DisallowMultipleComponent]
public class PlayerCombat : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private CharacterBody body;
    [SerializeField] private MergeController merge;
    [SerializeField] private PlayerInventory inventory;
    [SerializeField] private PlayerAnimator playerAnimator;
    [SerializeField] private Camera viewCamera;

    [Header("Side-view plane")]
    [SerializeField] private bool lockAttackPlane = true;

    private const string WeaponLogicName = "WeaponLogic";

    private WeaponBehaviour activeWeapon;
    private WeaponDefinition currentDef;

    public WeaponBehaviour ActiveWeapon => activeWeapon;
    public WeaponDefinition CurrentWeapon => currentDef;

    private void Awake()
    {
        if (body == null) body = GetComponent<CharacterBody>();
        if (merge == null) merge = FindAnyObjectByType<MergeController>();
        if (inventory == null) inventory = FindAnyObjectByType<PlayerInventory>();
        if (playerAnimator == null) playerAnimator = GetComponent<PlayerAnimator>();
        if (viewCamera == null) viewCamera = Camera.main;
    }

    private void Update()
    {
        // ACE owns combat actors and their cooldowns while playback is active.
        // The common freeze also consumes weapon input and stops active charges.
        if (ReplayManager.IsPlaying || EntityAnimationGroup.IsFrozen ||
            GameFlow.Paused || GameFlow.PhotoModePaused) return;

        // Only the merged Love form carries and swings a weapon. Rose and Blu
        // stay weapon-free, even if the inventory still remembers a selection.
        bool canAttack = !DeathRunMode.Active && (merge == null || merge.IsMerged);
        if (canAttack && merge != null && body != null && body != merge.Love)
            canAttack = false;
        if (body != null && body.scriptedMove) canAttack = false;
        // A character held in the crystal frog's mouth has lost control: no
        // attack may start or continue while the tongue owns the body.
        if (body != null && body.tongueFrozen) canAttack = false;
        // Raised shield and its animation own the mouse: no weapon press, hold,
        // release or charge may continue while RMB is held or a shield clip plays.
        bool shieldHeld = PlayerShield.IsShieldHeld || PlayerShield.IsParrying ||
                          PlayerShield.IsAnimationActiveFor(body);
        bool blocked = DialogueUI.IsDialogueBlockingInput ||
                       (inventory != null && inventory.IsOpen) || shieldHeld ||
                       (body != null && body.scriptedMove) ||
                       (body != null && body.tongueFrozen);
        bool pressed = canAttack && !blocked && PlayerInput.AttackPressed();
        bool held = canAttack && !blocked && PlayerInput.AttackHeld();

        if ((shieldHeld || (body != null && body.scriptedMove)) && activeWeapon != null)
            activeWeapon.CancelForShield();

        if (inventory != null && (blocked || !canAttack)) inventory.RefreshSlots();

        if (currentDef != activeWeapon?.Definition)
        {
            currentDef = activeWeapon != null ? activeWeapon.Definition : null;
        }

        // The mounted weapon GameObject stays inactive, so its own Update never runs.
        // Combat drives its cooldown explicitly; animations own all held-weapon visuals.
        if (activeWeapon != null) activeWeapon.Tick(Time.deltaTime);
        if (activeWeapon == null || !canAttack || blocked)
        {
            if (activeWeapon != null && blocked) activeWeapon.CancelCharge();
            return;
        }

        // Sword also reads the cursor, but only up/down/left/right are allowed.
        Vector3 aim = currentDef != null && currentDef.kind == WeaponKind.Sword
            ? CalculateSwordAim()
            : CalculateAim();
        activeWeapon.SetAim(aim, viewCamera != null ? viewCamera.transform.forward : Vector3.forward);

        if (pressed)
        {
            ReplayManager.RecordActorAction(this, "AttackStarted",
                currentDef != null ? currentDef.kind.ToString() : "Unarmed");
            activeWeapon.OnPress();
        }
        if (held) activeWeapon.OnHold(Time.deltaTime);
        if (PlayerInput.AttackReleased())
        {
            ReplayManager.RecordActorAction(this, "AttackReleased",
                currentDef != null ? currentDef.kind.ToString() : "Unarmed");
            activeWeapon.OnRelease();
        }
    }

    public Vector3 CalculateAim()
    {
        Vector3 origin = body != null ? body.transform.position : transform.position;
        Vector2 mouse = PlayerInput.MouseScreenPosition();

        if (viewCamera != null)
        {
            Ray ray = viewCamera.ScreenPointToRay(mouse);
            Plane plane = new Plane(lockAttackPlane ? Vector3.forward : -viewCamera.transform.forward, origin);
            if (plane.Raycast(ray, out float enter))
            {
                Vector3 point = ray.GetPoint(enter);
                Vector3 dir = point - origin;
                dir.z = 0f;
                if (dir.sqrMagnitude > 0.0001f) return dir.normalized;
            }
        }

        return body != null ? body.FacingVector : transform.forward;
    }

    /// <summary>
    /// Cursor direction is snapped to the dominant axis: up/down/left/right only.
    /// There are no diagonal or intermediate sword strikes.
    /// </summary>
    public Vector3 CalculateSwordAim()
    {
        Vector3 aim = CalculateAim();
        if (Mathf.Abs(aim.y) > Mathf.Abs(aim.x) && Mathf.Abs(aim.y) > 0.001f)
            return new Vector3(0f, aim.y > 0f ? 1f : -1f, 0f);
        if (Mathf.Abs(aim.x) > 0.001f)
            return new Vector3(aim.x > 0f ? 1f : -1f, 0f, 0f);
        return body != null ? body.FacingVector : new Vector3(1f, 0f, 0f);
    }

    public void Equip(WeaponDefinition definition)
    {
        // Inventory may equip during Awake before this component resolved its refs.
        if (body == null) body = GetComponent<CharacterBody>();
        if (playerAnimator == null) playerAnimator = GetComponent<PlayerAnimator>();
        if (viewCamera == null) viewCamera = Camera.main;

        if (activeWeapon != null)
        {
            activeWeapon.OnUnequip();
            activeWeapon = null;
        }

        currentDef = definition;
        if (definition == null) return;

        // Combat logic lives on a dedicated host, never on the authored sword or
        // any other held model. AnimationClips still own model visibility and pose.
        activeWeapon = EnsureWeaponLogic();
        activeWeapon.Initialize(definition, this, body, viewCamera, playerAnimator);
        activeWeapon.OnEquip();
    }

    private WeaponBehaviour EnsureWeaponLogic()
    {
        Transform host = transform.Find(WeaponLogicName);
        if (host == null)
        {
            GameObject logicObject = new GameObject(WeaponLogicName);
            logicObject.transform.SetParent(transform, false);
            host = logicObject.transform;
        }

        WeaponBehaviour behaviour = host.GetComponent<WeaponBehaviour>();
        if (behaviour == null) behaviour = host.gameObject.AddComponent<WeaponBehaviour>();
        return behaviour;
    }
}
