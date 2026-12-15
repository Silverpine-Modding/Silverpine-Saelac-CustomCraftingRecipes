#nullable enable
using System;
using System.Collections.Generic;
using System.IO;

namespace SilverpineMods.CustomCraftingRecipes;

// ResultData is the native UI contract. Keep its first item for rendering and
// carry independently-created additional units only for configured batches.
internal sealed class BatchResult : ResultData
{
    private readonly Item[] units;
    internal CompiledRecipe Recipe { get; }
    internal int Revision { get; } = RecipeRegistry.Revision;
    internal string RecipeId => Recipe.Id;
    internal BatchResult(string text, Item[] items, int minutes, CompiledRecipe recipe) : base(text, items[0], minutes)
    { units = items; Recipe = recipe; }
    internal static IReadOnlyList<Item> Units(ResultData data) => data is BatchResult batch ? batch.units :
        data.resultItem == null ? Array.Empty<Item>() : new[] { data.resultItem };
}

internal static class RecipeResultFactory
{
    private static readonly Dictionary<Type, bool> passiveComponents = new();

    internal static bool CanDuplicate(Item item)
    {
        if (item.GetType() != typeof(Item)) return false;
        foreach (var component in item.GetItemComponents<ItemComponent>())
        {
            if (component == null) return false;
            var type = component.GetType();
            if (!passiveComponents.TryGetValue(type, out bool passive))
            {
                passive = type.GetMethod(nameof(ItemComponent.OnAddedToInventory), Type.EmptyTypes)?.DeclaringType == typeof(ItemComponent) &&
                    type.GetMethod(nameof(ItemComponent.OnRemovedFromInventory), Type.EmptyTypes)?.DeclaringType == typeof(ItemComponent);
                passiveComponents.Add(type, passive);
            }
            if (!passive) return false;
        }
        return true;
    }

    private static string Resolve(string name, IReadOnlyList<Item> catalog)
    {
        if (!RecipeRules.TryResult(name, out string baseName, out string factoryName))
            throw new InvalidDataException("Invalid result quality prefix or item name.");
        for (int i = 0; i < catalog.Count; i++)
            if (string.Equals(catalog[i]?.name, baseName, StringComparison.OrdinalIgnoreCase)) return factoryName;
        throw new InvalidDataException($"Result item '{baseName}' is not loaded.");
    }

    internal static Item CreatePreview(string name, IReadOnlyList<Item> catalog, Func<string, Item> create, Inventory? destination) =>
        CreateUnit(Resolve(name, catalog), create, destination);

    private static Item CreateUnit(string name, Func<string, Item> create, Inventory? destination)
    {
        Item item = create(name) ?? throw new InvalidDataException("The item factory returned no result.");
        if (item.inventory != null) throw new InvalidDataException("The item factory returned an already owned item.");
        return CraftingResultPreview.Prepare(item, destination);
    }

    internal static ResultData Build(CompiledRecipe recipe, IReadOnlyList<Item> catalog,
        Func<string, Item> create, Inventory? destination, Action<Exception> report)
    {
        try
        {
            string factoryName = Resolve(recipe.ResultName, catalog);
            Item result = CreateUnit(factoryName, create, destination);
            string text = string.IsNullOrWhiteSpace(recipe.Description)
                ? $"Creates <color=\"yellow\">{result.GetFinalName()}</color>." : recipe.Description;
            if (recipe.ResultAmount > 1)
            {
                // Pickup effects (e.g. gold converting itself to currency) cannot
                // be undone if a later unit fails. Keep such outputs single-only.
                var units = new Item[recipe.ResultAmount];
                for (int i = 0; i < units.Length; i++)
                {
                    units[i] = i == 0 ? result : CreateUnit(factoryName, create, destination);
                    if (!CanDuplicate(units[i]))
                        throw new InvalidDataException("Items with special inventory callbacks must use a result quantity of one.");
                }
                return new BatchResult($"Yield: {units.Length} × {result.name}\n{text}", units, recipe.WorkMinutes, recipe);
            }
            return new BatchResult(text, new[] { result }, recipe.WorkMinutes, recipe);
        }
        catch (Exception exception)
        {
            report(exception);
            return new ResultData($"Could not create output '{recipe.ResultName}': {exception.Message}", null, 0);
        }
    }
}
