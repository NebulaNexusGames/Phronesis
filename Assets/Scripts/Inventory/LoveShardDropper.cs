using UnityEngine;

/// <summary>
/// Crystal death loot. The number of tokens is 5..25 with a descending weight,
/// so small piles are common and 25 is the rarest result. Tougher enemies use a
/// multiplier: an ordinary crystal frog drops twice a roller's pile, and the
/// mother drops four times it.
/// </summary>
public static class LoveShardDropper
{
    public static void Drop(Vector3 origin)
    {
        Drop(origin, 1);
    }

    public static void Drop(Vector3 origin, int multiplier)
    {
        GameObject template = LoveShardPickup.Template;
        if (template == null) return;

        int amount = LoveShardCurrency.RollDropAmount() * Mathf.Max(1, multiplier);
        Vector3 center = origin;

        for (int i = 0; i < amount; i++)
        {
            GameObject shard = Object.Instantiate(template);
            shard.name = "LoveShardDrop";
            shard.transform.SetParent(template.transform.parent, false);
            shard.transform.localScale = template.transform.localScale;
            shard.transform.position = center + new Vector3(
                Random.Range(-0.45f, 0.45f),
                Random.Range(1.1f, 2f),
                0f);
            shard.transform.position = new Vector3(shard.transform.position.x,
                shard.transform.position.y, center.z);
            // The authored template is active, so Awake registered the clone
            // before the rename above. Re-register now so export caches the
            // real "LoveShardDrop" name and playback can recreate it.
            ReplayManager.RegisterCommandReplayActor(shard.transform);

            LoveShardPickup pickup = shard.GetComponent<LoveShardPickup>();
            if (pickup == null) pickup = shard.AddComponent<LoveShardPickup>();

            shard.SetActive(true);
            pickup.Initialize(new Vector3(
                Random.Range(-2.6f, 2.6f),
                Random.Range(3f, 5.5f),
                0f), 1);
        }
    }
}
