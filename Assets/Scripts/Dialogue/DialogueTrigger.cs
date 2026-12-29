using System.Collections.Generic;
using UnityEngine;

public class DialogueTrigger : MonoBehaviour, IInteractionPromptSource
{
    public enum DialogueSpeaker
    {
        Love,
        Blu,
        Rose
    }

    [Header("Dialogue")]
    [SerializeField] private DialogueAsset dialogue;
    [SerializeField] private string playerTag = "Player";
    [SerializeField] private bool triggerOnce;

    [Header("Who can start")]
    [SerializeField] private DialogueSpeaker allowedSpeaker = DialogueSpeaker.Love;
    [SerializeField] private InteractionSettings settings;

    [Header("Dialogue staging")]
    [SerializeField] private Transform standPoint;
    [SerializeField] private Transform cameraPoint;
    [SerializeField] private Transform seePoint;
    [SerializeField] private float arrivalDistance = 0.08f;
    [SerializeField] private float approachSpeed = 4f;
    [SerializeField] private Vector3 pairOffset = new Vector3(0.6f, 0f, 0f);

    private bool playerInside;
    private bool used;
    private CharacterBody insideBody;

    private bool approachActive;
    private bool dialogueActive;
    private CharacterBody initiator;
    private CharacterBody partner;

    private ShopStock shopStock;
    private ShopSellerAnimator sellerAnimator;

    private static readonly HashSet<DialogueTrigger> ActiveApproaches = new HashSet<DialogueTrigger>();

    public static bool IsAnyApproachActive => ActiveApproaches.Count > 0;

    /// <summary>Called when gameplay UI boots so a stale play-session flag cannot block input.</summary>
    public static void ResetApproaches()
    {
        ActiveApproaches.Clear();
    }

    private static bool InteractPressed()
    {
        return PlayerInput.InteractPressed(ControlLayout.Player1Standard) ||
               PlayerInput.InteractPressed(ControlLayout.Player2Arrows);
    }

    private void Awake()
    {
        if (dialogue == null || !dialogue.isShop) return;

        // The trigger object owns the random three-weapon offer.
        shopStock = GetComponent<ShopStock>();
        if (shopStock == null) shopStock = gameObject.AddComponent<ShopStock>();

        ShopSellerAnimationSettings settings = dialogue.sellerAnimations;
        string sellerName = settings != null && !string.IsNullOrEmpty(settings.sellerObjectName)
            ? settings.sellerObjectName
            : "ShopKeeper";
        GameObject seller = GameObject.Find(sellerName);
        if (seller == null) return;

        sellerAnimator = seller.GetComponent<ShopSellerAnimator>();
        if (sellerAnimator == null) sellerAnimator = seller.AddComponent<ShopSellerAnimator>();
        sellerAnimator.Configure(settings);
    }

    private void OnEnable()
    {
        InteractionPromptManager.Register(this);
    }

    private void OnDisable()
    {
        InteractionPromptManager.Unregister(this);
        CancelApproach(true);
        if (dialogueActive && DialogueUI.Instance != null)
            DialogueUI.Instance.onDialogueEnded.RemoveListener(HandleDialogueEnded);
        dialogueActive = false;
    }

    public bool IsPromptBodyInRange(CharacterBody body)
    {
        if (body == null) return false;
        Collider volume = GetComponent<Collider>();
        if (volume == null) return false;

        Collider bodyCollider = body.ActiveCollider;
        return bodyCollider != null
            ? volume.bounds.Intersects(bodyCollider.bounds)
            : volume.bounds.Contains(body.Position);
    }

    public bool TryGetPrompt(CharacterBody body, out string action, out Vector3 anchor)
    {
        action = null;
        anchor = transform.position;

        if (dialogue == null || used) return false;
        if (DialogueUI.Instance == null || DialogueUI.Instance.IsOpen || IsAnyApproachActive) return false;
        if (!CanSpeakerStart(body)) return false;

        MergeController merge = MergeController.Instance;
        if (merge == null) return false;
        if (settings != null && !settings.Allows(body, merge)) return false;

        action = dialogue.isShop ? "Торговать" : "Говорить";
        return true;
    }

    private void Update()
    {
        // Dialogue approach/ending is entity-owned motion and input. Keep it
        // suspended with the rest of the scene instead of consuming raw input.
        if (ReplayManager.IsPlaying || EntityAnimationGroup.IsFrozen ||
            GameFlow.Paused || GameFlow.PhotoModePaused) return;

        if (dialogueActive)
        {
            FaceSeePoint();
            if (DialogueUI.Instance == null || !DialogueUI.Instance.IsOpen)
                HandleDialogueEnded();
            return;
        }

        if (approachActive)
        {
            UpdateApproach();
            return;
        }

        if (!playerInside || used) return;
        if (dialogue == null || DialogueUI.Instance == null) return;
        if (DialogueUI.Instance.IsOpen || IsAnyApproachActive) return;
        // Building transitions own the party; do not start a dialogue mid-walk.
        if (MergeController.Instance != null && MergeController.Instance.AnyScripted()) return;
        if (!InteractPressed()) return;
        if (insideBody == null) return;
        if (!CanSpeakerStart(insideBody)) return;
        if (settings != null && !settings.Allows(insideBody, MergeController.Instance)) return;

        BeginApproach(insideBody);
    }

    private bool CanSpeakerStart(CharacterBody body)
    {
        MergeController merge = MergeController.Instance;
        if (merge == null || body == null) return false;

        switch (allowedSpeaker)
        {
            case DialogueSpeaker.Love:
                return merge.IsMerged && body == merge.Love && body.gameObject.activeInHierarchy;
            case DialogueSpeaker.Blu:
                return !merge.IsMerged && body == merge.Blu && body.gameObject.activeInHierarchy;
            case DialogueSpeaker.Rose:
                return !merge.IsMerged && body == merge.Rose && body.gameObject.activeInHierarchy;
            default:
                return false;
        }
    }

    private void BeginApproach(CharacterBody starter)
    {
        initiator = starter;
        partner = GetPartner(starter);
        approachActive = true;
        ActiveApproaches.Add(this);

        SetDialogueControl(initiator, true);
        SetDialogueControl(partner, true);

        if (cameraPoint != null) FollowCamera.SetSharedFocus(cameraPoint);

        // If no stand point, start immediately.
        if (standPoint == null)
        {
            CompleteApproach();
        }
    }

    private CharacterBody GetPartner(CharacterBody starter)
    {
        MergeController merge = MergeController.Instance;
        if (merge == null || merge.IsMerged) return null;
        if (starter == merge.Blu) return merge.Rose;
        if (starter == merge.Rose) return merge.Blu;
        return null;
    }

    private void UpdateApproach()
    {
        if (initiator == null || !initiator.gameObject.activeInHierarchy)
        {
            CancelApproach(true);
            return;
        }

        if (DialogueUI.Instance != null && DialogueUI.Instance.IsOpen)
        {
            CancelApproach(true);
            return;
        }

        if (PlayerTookControl(initiator) || PlayerTookControl(partner))
        {
            CancelApproach(true);
            return;
        }

        Vector3 standPos = standPoint != null ? standPoint.position : initiator.Position;
        Vector3 partnerTarget = GetPartnerTarget(standPos);

        bool initiatorArrived = MoveBodyTo(initiator, standPos);
        bool partnerArrived = partner == null || MoveBodyTo(partner, partnerTarget);

        if (initiatorArrived && partnerArrived)
            CompleteApproach();
    }

    private Vector3 GetPartnerTarget(Vector3 standPos)
    {
        if (partner == null) return standPos;
        MergeController merge = MergeController.Instance;
        if (merge != null && initiator == merge.Blu) return standPos + pairOffset;
        if (merge != null && initiator == merge.Rose) return standPos - pairOffset;
        return standPos + pairOffset;
    }

    private bool MoveBodyTo(CharacterBody body, Vector3 target)
    {
        if (body == null) return true;

        Vector3 pos = body.Position;
        float dx = target.x - pos.x;
        if (Mathf.Abs(dx) <= arrivalDistance)
        {
            body.dialogueAxis = 0f;
            body.FacingDirection = Mathf.Sign(dx == 0f ? body.FacingDirection : dx);
            SnapBodyX(body, target.x);
            return true;
        }

        float dir = Mathf.Sign(dx);
        body.dialogueAxis = dir;
        body.FacingDirection = dir;

        // Prevent overshoot in case of low fixed timestep variance.
        float maxStep = Mathf.Max(approachSpeed, 0.1f) * Time.deltaTime;
        if (Mathf.Abs(dx) <= maxStep)
        {
            SnapBodyX(body, target.x);
            body.dialogueAxis = 0f;
            return true;
        }

        return false;
    }

    private static void SnapBodyX(CharacterBody body, float x)
    {
        Vector3 p = body.Body.position;
        body.Body.position = new Vector3(x, p.y, p.z);
        if (!body.Body.isKinematic)
            body.Body.linearVelocity = new Vector3(0f, body.Body.linearVelocity.y, 0f);
    }

    private bool PlayerTookControl(CharacterBody body)
    {
        if (body == null) return false;
        ControlLayout layout = GetLayout(body);
        if (layout == ControlLayout.None) return false;

        // Any intentional movement/action input cancels the auto-approach.
        if (Mathf.Abs(PlayerInput.Horizontal(layout)) > 0.1f) return true;
        if (PlayerInput.JumpPressed(layout) || PlayerInput.JumpHeld(layout)) return true;
        if (PlayerInput.DashPressed(layout)) return true;
        if (PlayerInput.CrouchHeld(layout)) return true;
        if (PlayerInput.RunHeld(layout)) return true;
        return false;
    }

    private ControlLayout GetLayout(CharacterBody body)
    {
        MergeController merge = MergeController.Instance;
        if (merge == null) return ControlLayout.None;
        PlayerController pc = merge.GetComponent<PlayerController>();
        if (pc != null) return pc.GetLayoutFor(body);
        return GuessLayout(body, merge);
    }

    private ControlLayout GuessLayout(CharacterBody body, MergeController merge)
    {
        if (body == merge.Love) return ControlLayout.Player1Standard;
        if (body == merge.Blu) return ControlLayout.Player1Standard;
        if (body == merge.Rose) return ControlLayout.Player2Arrows;
        return ControlLayout.None;
    }

    private void CompleteApproach()
    {
        if (!approachActive) return;
        approachActive = false;
        ActiveApproaches.Remove(this);

        SetDialogueControl(initiator, false);
        SetDialogueControl(partner, false);
        FaceSeePoint();

        if (DialogueUI.Instance == null || dialogue == null)
        {
            CleanupFocus();
            return;
        }

        dialogueActive = true;
        DialogueUI.Instance.onDialogueEnded.AddListener(HandleDialogueEnded);
        DialogueUI.Instance.StartDialogue(dialogue, shopStock, sellerAnimator, (int)allowedSpeaker);
        if (triggerOnce) used = true;

        PlayerAnimator pa = initiator != null ? initiator.GetComponent<PlayerAnimator>() : null;
        if (pa != null && !pa.IsDialogueHideActive)
            pa.BeginDialogueHide();
    }


    /// <summary>Starts this dialogue immediately, without the walk-to-stand-point phase.</summary>
    public void BeginDialogueNow(CharacterBody starter)
    {
        if (!Application.isPlaying || triggerOnce && used) return;
        if (dialogue == null || DialogueUI.Instance == null) return;
        if (dialogueActive || DialogueUI.Instance.IsOpen || IsAnyApproachActive) return;
        if (starter == null || !CanSpeakerStart(starter)) return;
        if (settings != null && !settings.Allows(starter, MergeController.Instance)) return;

        initiator = starter;
        partner = GetPartner(starter);
        approachActive = true;
        ActiveApproaches.Add(this);
        CompleteApproach();
    }

    private void FaceSeePoint()
    {
        if (seePoint == null) return;
        FaceBodyToward(initiator, seePoint.position.x);
        FaceBodyToward(partner, seePoint.position.x);
    }

    private static void FaceBodyToward(CharacterBody body, float targetX)
    {
        if (body == null) return;
        float dx = targetX - body.Position.x;
        if (Mathf.Abs(dx) < 0.001f) return;
        body.FacingDirection = Mathf.Sign(dx);
        body.ApplyFacing();
    }
    private void HandleDialogueEnded()
    {
        if (!dialogueActive) return;
        dialogueActive = false;
        if (DialogueUI.Instance != null)
            DialogueUI.Instance.onDialogueEnded.RemoveListener(HandleDialogueEnded);

        PlayerAnimator pa = initiator != null ? initiator.GetComponent<PlayerAnimator>() : null;
        if (pa != null) pa.EndDialogueHide();

        CleanupFocus();
        ClearParticipants();
    }

    private void CancelApproach(bool clearFocus)
    {
        if (!approachActive && !dialogueActive) return;

        if (approachActive)
        {
            approachActive = false;
            ActiveApproaches.Remove(this);
        }

        SetDialogueControl(initiator, false);
        SetDialogueControl(partner, false);

        if (dialogueActive && DialogueUI.Instance != null)
        {
            DialogueUI.Instance.onDialogueEnded.RemoveListener(HandleDialogueEnded);
            dialogueActive = false;
        }

        if (clearFocus) CleanupFocus();
        ClearParticipants();
    }

    private void CleanupFocus()
    {
        if (cameraPoint != null) FollowCamera.ClearSharedFocus(cameraPoint);
    }

    private void ClearParticipants()
    {
        initiator = null;
        partner = null;
    }

    private static void SetDialogueControl(CharacterBody body, bool enabled)
    {
        if (body == null) return;
        body.dialogueControl = enabled;
        body.dialogueAxis = 0f;
        if (enabled)
        {
            body.jumpQueued = false;
            body.dashQueued = false;
            body.interactPressed = false;
            body.jumpHeld = false;
            body.crouchHeld = false;
            body.runHeld = false;
            body.interactHeld = false;
            body.dashing = false;
            body.dashTimer = 0f;
            if (!body.Body.isKinematic)
                body.Body.linearVelocity = new Vector3(0f, body.Body.linearVelocity.y, 0f);
        }
    }

    private void OnTriggerEnter(Collider other) { HandleEnter(other); }
    private void OnTriggerEnter2D(Collider2D other) { HandleEnter(other); }
    private void OnTriggerExit(Collider other) { HandleExit(other); }
    private void OnTriggerExit2D(Collider2D other) { HandleExit(other); }

    private void HandleEnter(Component other)
    {
        if (other == null || !other.CompareTag(playerTag)) return;
        CharacterBody cb = other.GetComponent<CharacterBody>();
        if (cb == null) cb = other.GetComponentInParent<CharacterBody>();
        if (cb != null) insideBody = cb;
        playerInside = insideBody != null;
    }

    private void HandleExit(Component other)
    {
        if (other == null || !other.CompareTag(playerTag)) return;
        CharacterBody cb = other.GetComponent<CharacterBody>();
        if (cb == null) cb = other.GetComponentInParent<CharacterBody>();
        if (cb != null && cb == insideBody)
        {
            insideBody = null;
            playerInside = false;
        }
    }
}
