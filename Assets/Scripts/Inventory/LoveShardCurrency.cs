using System;
using UnityEngine;

/// <summary>
/// Shared LoveShard wallet. Shards are collected by the shard pickups and later
/// spent in the shop, so the count lives outside any single scene object.
/// </summary>
public static class LoveShardCurrency
{
    public static int Count { get; private set; }

    public static event Action<int> Changed;

    /// <summary>Rendered shard icon used by the HUD and by shop price rows.</summary>
    public static Texture IconTexture => LoveShardCurrencyUI.ResolveIconTexture();

    public static void Add(int amount)
    {
        if (amount <= 0) return;
        Set(Count + amount);
    }

    public static void Set(int amount)
    {
        int value = Mathf.Max(0, amount);
        if (value == Count) return;
        Count = value;
        Changed?.Invoke(Count);
    }

    /// <summary>
    /// Shard drops are 5..25. Every larger pile is less likely: the weight falls
    /// linearly from 21 at five shards to 1 at twenty-five.
    /// </summary>
    public static int RollDropAmount()
    {
        const int min = 5;
        const int max = 25;

        float total = 0f;
        for (int amount = min; amount <= max; amount++)
            total += max - amount + 1;

        float roll = UnityEngine.Random.Range(0f, total);
        for (int amount = min; amount <= max; amount++)
        {
            float weight = max - amount + 1;
            if (roll < weight) return amount;
            roll -= weight;
        }
        return min;
    }
}
