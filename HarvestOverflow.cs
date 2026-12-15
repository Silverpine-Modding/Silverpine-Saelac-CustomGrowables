#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;

namespace SilverpineMods.CustomGrowables;

internal static class HarvestOverflow
{
    // LootDropper returns void and ignores TryAddItems' result. A full pile or
    // an inventory callback can leave an arbitrary suffix of the batch undelivered.
    // Keep confirmed entries in order, and never retry a committed insertion.
    internal static void Deliver(List<Item> items, Vector2Int position)
    {
        try { LootDropper.DropLoot(items, position); }
        catch (Exception error) { Plugin.Log.LogWarning("Harvest ground drop interrupted: " + error.Message); }

        int confirmed = 0;
        Inventory? extra = null;
        bool unavailable = false;
        for (int i = 0; i < items.Count; i++)
        {
            Item item = items[i];
            if (Received(item))
            {
                items[confirmed++] = item;
                continue;
            }
            if (!unavailable)
            {
                try
                {
                    if (extra == null || !extra.CanAddItem(item))
                    {
                        var prefab = Resources.Load<GameObject>("Prefabs/prefab_container_drop");
                        if (prefab == null) throw new InvalidOperationException("Missing native ground container.");
                        GameObject pile = UnityEngine.Object.Instantiate(prefab,
                            position.ToVector3(prefab.transform.position.z), prefab.transform.rotation);
                        try
                        {
                            extra = pile.GetComponent<WorldInventory>().inventory;
                            extra.TryAddItem(item);
                        }
                        finally
                        {
                            if (!Received(item)) { UnityEngine.Object.Destroy(pile); extra = null; unavailable = true; }
                        }
                    }
                    else extra.TryAddItem(item);
                }
                catch (Exception error)
                {
                    if (!Received(item)) unavailable = true;
                    Plugin.Log.LogWarning("Harvest overflow recovery failed: " + error.Message);
                }
                if (Received(item)) items[confirmed++] = item;
            }
        }
        if (confirmed < items.Count)
        {
            Plugin.Log.LogError($"Unable to deliver {items.Count - confirmed} harvest item(s) at {position}.");
            items.RemoveRange(confirmed, items.Count - confirmed);
        }
    }

    private static bool Received(Item item) => item.inventory != null && item.inventory.ContainsItem(item);
}
