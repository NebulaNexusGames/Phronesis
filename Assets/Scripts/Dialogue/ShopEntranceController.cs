using UnityEngine;

/// <summary>
/// Shop-open trigger behaviour: only the door retraction. The dialogue itself is
/// started by the DialogueTrigger on the same trigger object.
/// </summary>
[DisallowMultipleComponent]
public class ShopEntranceController : MonoBehaviour
{
    [SerializeField] private Transform door;
    [SerializeField, Min(0f)] private float doorOpenSpeed = 0.8f;

    private Vector3 doorBasePosition;
    private Vector3 doorBaseScale;
    private float doorTop;
    private CharacterBody player;
    private float openAmount;

    private void Awake()
    {
        if (door == null) return;
        doorBasePosition = door.localPosition;
        doorBaseScale = door.localScale;
        // Cubes are centre-pivoted: keep the upper edge fixed while the bottom rises.
        doorTop = doorBasePosition.y + doorBaseScale.y * 0.5f;
    }

    private void Update()
    {
        if (EntityAnimationGroup.IsFrozen) return;
        float target = player != null ? 1f : 0f;
        openAmount = Mathf.MoveTowards(openAmount, target, doorOpenSpeed * Time.deltaTime);
        ApplyDoor();
    }

    private void ApplyDoor()
    {
        if (door == null || doorBaseScale.y <= 0f) return;
        float height = Mathf.Max(0.001f, doorBaseScale.y * (1f - openAmount));
        door.localScale = new Vector3(doorBaseScale.x, height, doorBaseScale.z);
        door.localPosition = new Vector3(doorBasePosition.x, doorTop - height * 0.5f, doorBasePosition.z);
    }

    private void OnTriggerEnter(Collider other) { HandleEnter(other); }
    private void OnTriggerExit(Collider other) { HandleExit(other); }
    private void OnTriggerEnter2D(Collider2D other) { HandleEnter(other); }
    private void OnTriggerExit2D(Collider2D other) { HandleExit(other); }

    private void HandleEnter(Component other)
    {
        if (other == null || !other.CompareTag("Player")) return;
        CharacterBody body = other.GetComponent<CharacterBody>();
        if (body == null) body = other.GetComponentInParent<CharacterBody>();
        if (body != null) player = body;
    }

    private void HandleExit(Component other)
    {
        if (other == null || !other.CompareTag("Player")) return;
        CharacterBody body = other.GetComponent<CharacterBody>();
        if (body == null) body = other.GetComponentInParent<CharacterBody>();
        if (body != null && body == player) player = null;
    }
}
