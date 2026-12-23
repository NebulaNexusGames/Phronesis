using UnityEngine;

/// <summary>
/// Collectible weapon pickup. Grants a specific weapon to Love's inventory and
/// disables a specified scene object (usually the pedestal/case holding it).
/// </summary>
[DisallowMultipleComponent]
public class WeaponPickup : MonoBehaviour, IInteractionPromptSource
{
    [Header("Pickup")]
    [SerializeField] private WeaponDefinition weapon;
    [SerializeField] private int targetQuickSlot = -1;
    [SerializeField] private KeyCode interactKey = KeyCode.E;
    [SerializeField] private float pickupRadius = 1.4f;
    [SerializeField] private bool disableThisObjectOnPickup = true;

    [Header("Object to disable")]
    [SerializeField] private GameObject objectToDisable;

    private PlayerInventory inventory;
    private Transform player;
    private bool collected;

    /// <summary>True after the player has taken this weapon.</summary>
    public bool Collected => collected;

    /// <summary>Pedestal/case object that is switched off together with the pickup.</summary>
    public GameObject DisableTarget => objectToDisable;

    private void Start()
    {
        inventory = FindAnyObjectByType<PlayerInventory>();
        var merge = FindAnyObjectByType<MergeController>();
        if (merge != null && merge.Love != null) player = merge.Love.transform;
    }

    private void OnEnable()
    {
        ReplayManager.RegisterCommandReplayActor(transform);
        InteractionPromptManager.Register(this);
    }

    private void OnDisable()
    {
        InteractionPromptManager.Unregister(this);
    }

    public bool IsPromptBodyInRange(CharacterBody body)
    {
        if (body == null || collected) return false;
        return Vector3.Distance(body.Position, transform.position) <= pickupRadius;
    }

    public bool TryGetPrompt(CharacterBody body, out string action, out Vector3 anchor)
    {
        action = null;
        anchor = transform.position;

        if (body == null || collected || inventory == null) return false;
        if (inventory.IsOpen || DialogueUI.IsDialogueBlockingInput) return false;
        if (MergeController.Instance != null && MergeController.Instance.AnyScripted()) return false;

        MergeController merge = MergeController.Instance;
        if (merge != null && body != merge.Love) return false;
        if (Vector3.Distance(body.Position, transform.position) > pickupRadius) return false;

        action = "Подобрать";
        return true;
    }

    private void Update()
    {
        if (collected || inventory == null || player == null) return;
        if (PlayerInput.GameplayInputBlocked(ControlLayout.Player1Standard)) return;
        if (DialogueUI.IsDialogueBlockingInput || inventory.IsOpen) return;
        if (MergeController.Instance != null && MergeController.Instance.AnyScripted()) return;

        float dist = Vector3.Distance(transform.position, player.position);
        if (dist > pickupRadius) return;

        if (InteractPressed()) Collect();
    }

    private bool InteractPressed()
    {
        KeyCode bound = GameSettings.GetKey(ControlLayout.Player1Standard, PlayerAction.Interact);
        if (bound != KeyCode.None)
            return PlayerInput.InteractPressed(ControlLayout.Player1Standard);

        // Legacy fallback for a scene whose old interactKey should still work if
        // the Interact action has no binding at all.
        return PlayerInput.KeyPressedRaw(interactKey);
    }

    private void Collect()
    {
        collected = true;
        inventory.AddWeapon(weapon, targetQuickSlot);
        GameSfx.Play("PickupWeapon", 0.7f);

        if (objectToDisable != null) objectToDisable.SetActive(false);
        if (disableThisObjectOnPickup) gameObject.SetActive(false);
    }

}
