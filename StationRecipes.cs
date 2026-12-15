#nullable enable
using System;
using System.Collections.Generic;

namespace SilverpineMods.CustomCraftingRecipes;

// Built once per reload. The hash only selects candidates; exact names and
// quantities are always checked, including when unrelated recipes collide.
internal sealed class StationRecipes
{
    private readonly Dictionary<int, List<CompiledRecipe>> buckets = new();
    internal readonly HashSet<string> Ingredients = new(StringComparer.OrdinalIgnoreCase);
    internal readonly List<CompiledRecipe> Book = new();

    private static int Key(Dictionary<string, int> counts)
    {
        int hash = 0;
        foreach (var pair in counts)
            hash = unchecked(hash + HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(pair.Key), pair.Value));
        return hash;
    }

    internal void Add(CompiledRecipe recipe)
    {
        int key = Key(recipe.RequiredItems);
        if (!buckets.TryGetValue(key, out var entries)) buckets.Add(key, entries = new());
        entries.Add(recipe);
        Ingredients.UnionWith(recipe.RequiredItems.Keys);
        Book.Add(recipe);
    }

    internal bool TryFind(IReadOnlyDictionary<string, int> selection, out CompiledRecipe? found)
    {
        found = null;
        if (selection.Count == 0 || selection.Count > CraftingStation.CustomCrafting.Capacity()) return false;
        // Game selections already use this comparer. Normalize other callers
        // without merging ambiguous keys such as "Ore" and "ore".
        if (selection is not Dictionary<string,int> counts || !Equals(counts.Comparer, StringComparer.OrdinalIgnoreCase))
        {
            counts = new(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in selection)
                if (pair.Key == null || !counts.TryAdd(pair.Key, pair.Value)) return false;
        }
        if (!buckets.TryGetValue(Key(counts), out var candidates)) return false;
        foreach (var recipe in candidates)
        {
            if (!recipe.MatchesCounts(counts)) continue;
            found = recipe;
            return true;
        }
        return false;
    }

    internal List<CompiledRecipe> Search(string query)
    {
        if (query.Length == 0) return new(Book);
        bool Has(string text) => text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        List<CompiledRecipe> matches = new();
        foreach (var recipe in Book)
        {
            if (Has(recipe.ResultName) || Has(recipe.Id)) { matches.Add(recipe); continue; }
            foreach (string name in recipe.RequiredItems.Keys)
                if (Has(name)) { matches.Add(recipe); break; }
        }
        return matches;
    }
}
