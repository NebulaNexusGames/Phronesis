using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Pool save point. On interact the party walks to <see cref="approachPoint"/>,
/// a large splash breaks the surface, progress is written to the active save
/// and a short toast confirms it.
///
/// <see cref="startSave"/> marks the trigger that a brand new save uses as its
/// starting place. A new save spawns the player here and the flag is cleared
/// after the first interaction so later saves cannot reset it.
/// </summary>
[DisallowMultipleComponent]
public sealed class SavePointTrigger : MonoBehaviour, IInteractionPromptSource
{
    [Header("Точки")]
    [Tooltip("Куда персонаж подходит перед сохранением. Пусто = центр триггера.")]
    [SerializeField] private Transform approachPoint;
    [Tooltip("Где игрок появится после загрузки/смерти. Пусто = этот объект.")]
    [SerializeField] private Transform respawnPoint;
    [SerializeField, Min(0f)] private float moveSpeed = 3.6f;
    [SerializeField, Min(0.5f)] private float moveTimeout = 6f;

    [Header("Сохранение")]
    [Tooltip("Стартовое место для нового сохранения.")]
    [SerializeField] private bool startSave;
    [Tooltip("Направление взгляда в точке респавна (-1 влево, 1 вправо).")]
    [SerializeField] private float facing = 1f;
    [SerializeField, Min(0.5f)] private float interactRadius = 2.4f;
    [SerializeField, Min(0f)] private float verticalInteractTolerance = 1.5f;
    [SerializeField] private string toastText = "Прогресс сохранён";

    private PlayerInventory inventory;
    private WaterVolume water;
    private bool running;
    private readonly HashSet<CharacterBody> bodiesInTrigger = new HashSet<CharacterBody>();

    public bool startSaveFlag => startSave;
    public bool StartSave => startSave;
    public float Facing => facing >= 0f ? 1f : -1f;

    public Vector3 RespawnPosition => respawnPoint != null ? respawnPoint.position : transform.position;
    public Vector3 ApproachPosition => approachPoint != null ? approachPoint.position : transform.position;

    private void Awake()
    {
        Collider trigger = GetComponent<Collider>();
        if (trigger != null) trigger.isTrigger = true;
    }

    private void OnEnable()
    {
        InteractionPromptManager.Register(this);
    }

    private void OnDisable()
    {
        InteractionPromptManager.Unregister(this);
        bodiesInTrigger.Clear();
    }

    private void OnTriggerEnter(Collider other)
    {
        CharacterBody body = other.GetComponentInParent<CharacterBody>();
        if (body != null) bodiesInTrigger.Add(body);
    }

    private void OnTriggerExit(Collider other)
    {
        CharacterBody body = other.GetComponentInParent<CharacterBody>();
        if (body != null) bodiesInTrigger.Remove(body);
    }

    private void Start()
    {
        inventory = FindAnyObjectByType<PlayerInventory>();
        water = FindAnyObjectByType<WaterVolume>();
    }

    public bool IsPromptBodyInRange(CharacterBody body)
    {
        if (body == null || running) return false;
        return CanInteractFrom(body.Position);
    }

    public bool TryGetPrompt(CharacterBody body, out string action, out Vector3 anchor)
    {
        action = null;
        anchor = transform.position;

        if (body == null || running) return false;
        if (inventory != null && inventory.IsOpen) return false;
        if (DialogueUI.IsDialogueBlockingInput) return false;
        if (MergeController.Instance != null && MergeController.Instance.AnyScripted()) return false;

        if (!CanInteractFrom(body.Position)) return false;

        action = "Сохранить";
        return true;
    }

    private void Update()
    {
        if (running || inventory == null) return;
        if (DialogueUI.IsDialogueBlockingInput || inventory.IsOpen) return;
        if (MergeController.Instance != null && MergeController.Instance.AnyScripted()) return;

        CharacterBody lead = MergeController.Instance != null ? MergeController.Instance.Love : null;
        if (lead == null) return;
        if (!CanInteractFrom(lead.Position)) return;
        if (PlayerInput.GameplayInputBlocked(ControlLayout.Player1Standard)) return;

        if (PlayerInput.InteractPressed(ControlLayout.Player1Standard))
            StartCoroutine(SaveRoutine());
    }

    private bool CanInteractFrom(Vector3 position)
    {
        // The trigger itself defines the interaction area. Keep a small stale
        // event fallback for scene loads where the body starts inside the zone.
        foreach (CharacterBody body in bodiesInTrigger)
            if (body != null && Vector3.Distance(body.Position, position) < 0.05f) return true;
        Collider trigger = GetComponent<Collider>();
        if (trigger != null && trigger.bounds.Contains(position)) return true;
        return false;
    }

    /// <summary>Called when a new save spawns here: the start flag is spent.</summary>
    public void MarkStartConsumed()
    {
        startSave = false;
    }

    private IEnumerator SaveRoutine()
    {
        running = true;
        GameSfx.Play("UIClick", 0.6f);

        // Capture the world exactly when the interaction begins, not after the
        // party has walked to the pool: mobs keep moving while that walk plays.
        SaveSystem.CaptureWorldSnapshot();

        List<CharacterBody> party = CollectParty(out CharacterBody lead);
        if (lead == null)
        {
            running = false;
            yield break;
        }

        Vector3 target = ApproachPosition;
        float timeout = moveTimeout;
        float[] offsets = BuildOffsets(party, lead);

        for (int i = 0; i < party.Count; i++)
        {
            CharacterBody body = party[i];
            body.scriptedMove = true;
            body.scriptedMoveSpeed = moveSpeed;
            body.axisInput = 0f;
            body.runHeld = false;
            body.crouchHeld = false;
            body.jumpHeld = false;
            body.interactHeld = false;
            body.interactPressed = false;
            body.jumpQueued = false;
            body.dashQueued = false;
            body.attackMoveLock = 0f;
            body.attackFacingLock = 0f;

            PlayerAnimator animator = body.GetComponent<PlayerAnimator>();
            if (animator != null) animator.PlayStateNow("Walk");
        }

        while (timeout > 0f)
        {
            timeout -= Time.deltaTime;

            bool arrived = true;
            for (int i = 0; i < party.Count; i++)
            {
                CharacterBody body = party[i];
                Vector3 goal = target + new Vector3(offsets[i], 0f, 0f);
                float deltaX = goal.x - body.Position.x;

                if (Mathf.Abs(deltaX) > 0.08f)
                {
                    arrived = false;
                    body.scriptedMoveDirection = new Vector3(Mathf.Sign(deltaX), 0f, 0f);
                    body.FacingDirection = Mathf.Sign(deltaX);
                    body.ApplyFacing();
                }
                else
                {
                    body.scriptedMoveDirection = Vector3.zero;
                }
            }

            if (arrived) break;
            yield return null;
        }

        // Stop and settle on the point, facing the camera so the splash reads.
        for (int i = 0; i < party.Count; i++)
        {
            CharacterBody body = party[i];
            body.scriptedMove = false;
            body.scriptedMoveDirection = Vector3.zero;
            body.scriptedMoveSpeed = -1f;
            Vector3 velocity = body.Body.linearVelocity;
            if (!body.Body.isKinematic)
                body.Body.linearVelocity = new Vector3(0f, velocity.y, 0f);
            body.FacingDirection = facing >= 0f ? 1f : -1f;
            body.ApplyFacing();

            PlayerAnimator animator = body.GetComponent<PlayerAnimator>();
            if (animator != null) animator.PlayStateNow("Idle");
        }

        if (water == null) water = FindAnyObjectByType<WaterVolume>();
        if (water != null) water.BigSplash(target);

        Vector3 respawn = RespawnPosition;
        SaveSystem.SaveProgress(respawn, Facing);
        SaveToast.Show(Localization.T(toastText));

        if (startSave) startSave = false;
        running = false;
    }

    private List<CharacterBody> CollectParty(out CharacterBody lead)
    {
        lead = null;
        List<CharacterBody> party = new List<CharacterBody>(3);

        MergeController merge = MergeController.Instance;
        if (merge == null)
        {
            lead = FindAnyObjectByType<CharacterBody>();
            if (lead != null) party.Add(lead);
            return party;
        }

        if (merge.IsMerged)
        {
            if (merge.Love != null)
            {
                lead = merge.Love;
                party.Add(merge.Love);
            }
        }
        else
        {
            if (merge.Blu != null && merge.Blu.gameObject.activeInHierarchy) party.Add(merge.Blu);
            if (merge.Rose != null && merge.Rose.gameObject.activeInHierarchy) party.Add(merge.Rose);
            if (party.Count > 0) lead = party[0];
        }

        if (lead == null && merge.Love != null)
        {
            lead = merge.Love;
            party.Clear();
            party.Add(merge.Love);
        }
        return party;
    }

    private static float[] BuildOffsets(List<CharacterBody> party, CharacterBody lead)
    {
        float[] offsets = new float[party.Count];
        if (party.Count < 2) return offsets;

        for (int i = 0; i < party.Count; i++)
            offsets[i] = party[i] == lead ? -0.3f : 0.3f;
        return offsets;
    }
}
