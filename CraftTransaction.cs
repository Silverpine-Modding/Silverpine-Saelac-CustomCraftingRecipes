#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace SilverpineMods.CustomCraftingRecipes;

internal static class CraftTransaction
{
    internal static bool CanComplete(Inventory inventory, IReadOnlyList<Item> ingredients, Item result, out string error)
        => CanComplete(inventory, ingredients, new[] { result }, out error);

    internal static bool CanComplete(Inventory inventory, IReadOnlyList<Item> ingredients, IReadOnlyList<Item> results, out string error)
    {
        error = "";
        const string missing = "You no longer have the required ingredients.";
        const string invalid = "The craft does not have a valid, undelivered result.";
        if (ingredients.Count == 0 || ingredients.Count > inventory.items.Count) { error = missing; return false; }
        if (results.Count < 1 || results.Count > RecipeRules.MaxYield + CraftingApi.MaxExtraItems)
        { error = invalid; return false; }

        // Avoid copying an entire bag for a typical small craft. For large
        // batches, one membership index keeps validation linear.
        var owned = ingredients.Count + results.Count > 8 ? new HashSet<Item>(inventory.items) : null;
        var seen = owned == null ? null : new HashSet<Item>();
        double bulk = 0;
        foreach (Item ownedItem in inventory.items)
        {
            if (ownedItem == null || !ValidBulk(ownedItem))
            { error = "Cannot determine inventory capacity: an item has invalid bulk."; return false; }
            bulk += ownedItem.bulk;
        }
        for (int i = 0; i < ingredients.Count; i++)
        {
            Item item = ingredients[i];
            if (item == null || item.inventory != inventory || !(owned?.Contains(item) ?? inventory.ContainsItem(item)) ||
                !Unique(ingredients, i, seen) || !ValidBulk(item))
            { error = missing; return false; }
            bulk -= item.bulk;
        }
        for (int i = 0; i < results.Count; i++)
        {
            Item item = results[i];
            if (item == null || !CraftingResultPreview.Undelivered(item) || (owned?.Contains(item) ?? inventory.ContainsItem(item)) ||
                !Unique(results, i, seen) || !ValidBulk(item))
            { error = invalid; return false; }
            bulk += item.bulk;
        }
        long count = (long)inventory.GetItemCount() - ingredients.Count + results.Count;
        if (double.IsNaN(bulk) || double.IsInfinity(bulk) ||
            (!inventory.allowEncumbered && bulk > inventory.maxBulk + 0.0001) || count > inventory.maxItems)
            error = "Your inventory cannot hold the result after using the ingredients.";
        return error.Length == 0;
    }

    private static bool ValidBulk(Item item) => item.bulk >= 0 && !float.IsInfinity(item.bulk);

    private static bool Unique(IReadOnlyList<Item> list, int index, HashSet<Item>? seen)
    {
        if (seen != null) return seen.Add(list[index]);
        for (int i = 0; i < index; i++)
            if (ReferenceEquals(list[i], list[index])) return false;
        return true;
    }

    internal static bool TryComplete(Inventory inventory, IReadOnlyList<Item> ingredients, Item result,
        out string error, Action<Item>? remove = null, Func<Item, bool>? add = null)
        => TryComplete(inventory, ingredients, new[] { result }, out error, remove, add);

    internal static bool TryComplete(Inventory inventory, IReadOnlyList<Item> ingredients, IReadOnlyList<Item> results,
        out string error, Action<Item>? remove = null, Func<Item, bool>? add = null)
    {
        if (!CanComplete(inventory, ingredients, results, out error)) return false;
        remove ??= inventory.RemoveItem;
        add ??= inventory.TryAddItem;
        int attempted = 0, added = 0;
        int goldBeforeDelivery = inventory.gold;
        try
        {
            foreach (Item item in ingredients)
            {
                // Removing an item fires native inventory listeners synchronously.
                // A listener may have moved the next item before we reach it.
                if (item.inventory != inventory || !inventory.ContainsItem(item))
                    throw new InvalidOperationException("An ingredient moved during crafting.");
                attempted++;
                remove(item);
                if (inventory.ContainsItem(item) || (item.inventory != null && item.inventory != inventory))
                    throw new InvalidOperationException("An ingredient was not consumed.");
            }
            // A subsequent removal callback can also put an earlier input back.
            for (int i = 0; i < ingredients.Count - 1; i++)
                if (inventory.ContainsItem(ingredients[i]))
                    throw new InvalidOperationException("A consumed ingredient returned during crafting.");
            goldBeforeDelivery = inventory.gold;
            foreach (Item unit in results)
            {
                added++;
                if (!add(unit) || CraftingResultPreview.Undelivered(unit))
                    throw new InvalidOperationException("The result could not be added.");
            }
            return true;
        }
        catch (Exception exception)
        {
            Plugin.Log?.LogError("An inventory callback failed during crafting: " + exception);
            // An add listener can throw after the item (or auto-converted
            // currency) has already been delivered. Never refund it twice.
            if (added == results.Count && (results.All(inventory.ContainsItem) ||
                (results.Count == 1 && inventory.gold != goldBeforeDelivery &&
                 results[0].GetItemComponent<ItemComponent_Gold>() != null))) return true;
            error = "Craft cancelled: " + exception.Message;
        }
        for (int i = 0; i < added; i++)
        {
            Item unit = results[i];
            if (inventory.items.Remove(unit) && unit.inventory == inventory) unit.inventory = null;
        }
        // Only restore removals we attempted, never items moved into another bag.
        for (int i = 0; i < attempted; i++)
        {
            Item item = ingredients[i];
            if (inventory.ContainsItem(item) || (item.inventory != null && item.inventory != inventory)) continue;
            inventory.items.Add(item);
            item.inventory = inventory;
            try { item.OnAddedToInventory(); }
            catch (Exception exception) { Plugin.Log?.LogError("Ingredient restoration callback failed: " + exception); }
        }
        try { inventory.UpdateEncumbered(); }
        catch (Exception exception) { Plugin.Log?.LogError("Inventory refresh failed after restoring ingredients: " + exception); }
        return false;
    }

    internal static List<Item> Select(Inventory inventory, IReadOnlyDictionary<string, int> counts)
    {
        if (counts.Count == 0) return new List<Item>();
        var groups = new Dictionary<string, List<Item>>(counts.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var pair in counts)
            if (string.IsNullOrWhiteSpace(pair.Key) || pair.Value < 1 || pair.Value > RecipeRules.MaxQuantity ||
                !groups.TryAdd(pair.Key, new List<Item>())) return new();
        foreach (Item item in inventory.items)
            if (item?.name != null && groups.TryGetValue(item.name, out var group)) group.Add(item);
        List<Item> selected = new();
        foreach (var request in counts)
        {
            var matching = groups[request.Key];
            if (matching.Count < request.Value) return new();
            if (matching.Count == request.Value) selected.AddRange(matching);
            else
                // Stable for ties; prefer ordinary ingredients over higher grades.
                selected.AddRange(matching.OrderBy(i => i.GetItemComponent<IQualityItemComponent>()?.Quality ?? Quality.Normal)
                    .Take(request.Value));
        }
        return selected;
    }
}
