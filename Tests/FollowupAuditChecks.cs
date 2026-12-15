using System.Reflection;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;
using SilverpineMods.CustomCraftingRecipes;

internal static class FollowupAuditChecks
{
    internal static void CheckInstalledPacks(string directory, Action<bool,string> check)
    {
        // The registry can create starter files. Run against copies only.
        var root = Directory.CreateTempSubdirectory("silverpine-installed-packs-");
        try
        {
            int copied = 0;
            foreach (var pack in Directory.EnumerateDirectories(directory, "*.recipe.pack"))
            {
                string source = Path.Combine(pack, "recipes.json");
                if (!File.Exists(source)) continue;
                string target = root.CreateSubdirectory(Path.GetFileName(pack)).FullName;
                File.Copy(source, Path.Combine(target, "recipes.json"));
                copied++;
            }
            check(copied != 0, "found installed recipe packs to verify in isolation");
            RecipeRegistry.Initialize(root.FullName);
            var documents = RecipeRegistry.LoadEditablePacks();
            check(copied == documents.Count, $"parsed all {copied} installed recipe pack copies");
            int enabled = 0, combinations = 0;
            foreach (var doc in documents.Where(d => d.Pack.enabled))
            {
                foreach (var recipe in doc.Pack.recipes.Where(r => r.enabled))
                {
                    enabled++;
                    foreach (string name in recipe.stations)
                    {
                        if (!RecipeRules.TryStation(name, out var station) ||
                            !RecipeRegistry.TryFindRecipe(station, RecipeRules.Counts(recipe), out var found) ||
                            found?.Id != doc.Pack.packId + ":" + recipe.id.Trim() || found.ResultAmount != recipe.resultAmount)
                            throw new Exception($"Installed recipe failed: {doc.Pack.packId}:{recipe.id} at {name}");
                        combinations++;
                    }
                }
            }
            check(RecipeRegistry.Count == enabled, $"resolved {enabled} enabled recipes across {combinations} installed station combinations");
        }
        finally { root.Delete(true); }
    }

    internal static void Run(Action<bool,string> check)
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        check(typeof(Player).GetMethod("Update", flags, Type.EmptyTypes) != null,
            "installed player exposes the reload hotkey patch target");
        check(typeof(CraftingUIData).GetField("workbench", flags)?.FieldType == typeof(Workbench),
            "installed cooking UI exposes its workbench for fire checks");
        check(!RecipeRules.TryStation("Cooking,Alchemy", out _) && RecipeRules.TryStation(" cooking ", out var station)
            && station == CraftingStation.Cooking, "comma lists are not silently converted to a different station");
        check(!RecipeRules.TryResult("Quality,Superior|Ore", out _, out _) &&
            !RecipeRules.TryResult("Quality| ", out _, out _) && !RecipeRules.TryResult("Normal|Ore|Ore", out _, out _) &&
            RecipeRules.TryResult(" superior | Ore ", out var name, out var value) && name == "Ore" && value == "Superior|Ore",
            "editor, loader and factory share unambiguous result syntax");
        check(RecipeRegistry.ParsePack("{}").packId.Length == 0, "missing IDs cannot claim a fallback pack identity");
        PackChecks(check);
        TransactionChecks(check);
        ResultChecks(check);
    }

    private static void ResultChecks(Action<bool,string> check)
    {
        var template = new Item { name = "Flour" };
        var catalog = new[] { template };
        var recipe = new CompiledRecipe("test:mill", new() { ["Wheat"]=1 }, new() { CraftingStation.CustomCrafting },
            template.name, 5, "Mill.", 2);
        int next = 0;
        var mixed = RecipeResultFactory.Build(recipe, catalog, _ =>
            ++next == 1 ? new Item { name="Flour" } : new ObservedItem { name="Flour" }, null, _ => {});
        check(mixed.resultItem == null && mixed.resultText.Contains("inventory callbacks"),
            "special pickup effects are rejected on later batch units too");
        var reused = new Item { name="Flour" };
        var shared = RecipeResultFactory.Build(recipe, catalog, _ => reused, null, _ => {});
        check(shared.resultItem == null, "an item factory cannot reuse the same item for a batch");
        var playerBag = new Inventory();
        var live = new Item { name="Flour" };
        playerBag.TryAddItem(live);
        var owned = RecipeResultFactory.Build(recipe, catalog, _ => live, null, _ => {});
        check(owned.resultItem == null && live.inventory == playerBag && playerBag.items.Single() == live,
            "owned items are never reassigned to a result preview");
    }

    private static void TransactionChecks(Action<bool,string> check)
    {
        var bag = new Inventory();
        var other = new Inventory();
        var input = new Item { name = "A" };
        var second = new Item { name = "B" };
        var output = new Item { name = "C" };
        bag.TryAddItem(input);
        bag.TryAddItem(second);
        var pair = new[] { input, second };
        foreach (float bulk in new[] { float.NaN, float.PositiveInfinity, -1f })
        {
            output.bulk = bulk;
            check(!CraftTransaction.CanComplete(bag, pair, output, out _), "reject invalid output bulk: " + bulk);
        }
        output.bulk = 1;
        var foreign = new Item { name = "Already delivered" };
        var stash = new Inventory();
        stash.TryAddItem(foreign);
        check(!CraftTransaction.CanComplete(bag, pair, foreign, out _) && foreign.inventory == stash,
            "a live item in another inventory cannot be delivered as a reward");
        check(!CraftTransaction.TryComplete(bag, pair, output, out _, _ => {}) && bag.items.SequenceEqual(pair),
            "suppressed removal cannot produce a free item");
        void RestoreFirst(Item item)
        {
            bag.items.Remove(item);
            if (item == second) bag.TryAddItem(input);
        }
        check(!CraftTransaction.TryComplete(bag, pair, output, out _, RestoreFirst) && bag.items.SequenceEqual(pair),
            "a callback returning a previously consumed item stops the craft");
        check(!CraftTransaction.TryComplete(bag, pair, output, out _, i => bag.items.Remove(i), _ => true) &&
            bag.items.SequenceEqual(pair), "an insertion that reported success without accepting the output is rolled back");
        void MoveSecond(Item item)
        {
            bag.items.Remove(item);
            bag.items.Remove(second);
            other.TryAddItem(second);
        }
        check(!CraftTransaction.TryComplete(bag, pair, output, out _, MoveSecond) &&
            bag.items.Single() == input && other.items.Single() == second && second.inventory == other,
            "listener transfer neither steals nor duplicates the next ingredient");
        check(CraftTransaction.Select(bag, new Dictionary<string,int> { ["A"]=1, ["a"]=1 }).Count == 0,
            "ambiguous selection fails without throwing");
    }

    private static void PackChecks(Action<bool,string> check)
    {
        var root = Directory.CreateTempSubdirectory("silverpine-recipe-audit-");
        try
        {
            var recipe = new RecipeDefinition
            {
                id = "bread", stations = new() { "Cooking" }, result = "Bread", resultAmount = 2,
                ingredients = new() { new() { item = "Salt" }, new() { item = "Flour", amount = 2 } },
                skillRequirements = new() { new() { skill = "test.baking", minLevel = 3 } }
            };
            var malformed = new RecipeDefinition { id = "BREAD", stations = recipe.stations,
                ingredients = recipe.ingredients, result = "bad|Bread" };
            string legacy = Path.Combine(root.FullName, "recipes.json");
            string json = JsonConvert.SerializeObject(new LegacyRecipeFile { recipes = new() { malformed, recipe } });
            File.WriteAllText(legacy, json);
            RecipeRegistry.Initialize(root.FullName);
            var doc = RecipeRegistry.LoadEditablePacks().Single();
            check(doc.Pack.schemaVersion == 3 && File.ReadAllText(legacy) == json,
                "migration upgrades extended legacy recipes without changing the source file");
            var restored = RecipeRegistry.ParsePack(JsonConvert.SerializeObject(doc.Pack));
            check(restored.recipes.All(r => r.stations.SequenceEqual(new[] { "Cooking" })) &&
                restored.recipes.Last().skillRequirements!.Single().minLevel == 3,
                "discard snapshot restores exactly the original station list and requirements");
            var selection = new Dictionary<string,int> { ["flour"] = 2, ["SALT"] = 1 };
            const CraftingStation cooking = CraftingStation.Cooking;
            check(RecipeRegistry.Count == 1 && RecipeRegistry.TryFindRecipe(cooking, selection, out var match) &&
                match?.Id == "migrated.recipes:bread" && match.ResultAmount == 2,
                "invalid entries cannot shadow valid recipes; reversed and mixed-case keys match");
            check(!RecipeRegistry.TryFindRecipe(CraftingStation.CustomCrafting, selection, out _) &&
                !RecipeRegistry.TryFindRecipe((CraftingStation)999, selection, out _),
                "station-specific indexes do not leak or accept unknown stations");
            selection["flour"] = 1;
            check(!RecipeRegistry.TryFindRecipe(cooking, selection, out _), "index always verifies exact quantities");
            selection.Remove("SALT");
            selection.Add("FLOUR", 2);
            check(!RecipeRegistry.TryFindRecipe(cooking, selection, out _), "case-colliding input keys cannot match two ingredients");
            var book = RecipeRegistry.BrowseBenchRecipes(" flour ", cooking);
            book.Clear();
            check(RecipeRegistry.BrowseBenchRecipes("SALT", cooking).Count == 1,
                "changing returned book entries cannot drop recipes from the station index");

            var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
            var bag = new Inventory();
            var items = new[] { new Item { name="Flour" }, new Item { name="Salt" }, new Item { name="Flour" } };
            foreach (var item in items) bag.TryAddItem(item);
            var native = new ResultData("Old native preview", new Item { name="Bread" }, 3);
            check(!CraftExecution.CanStart(player, cooking, native, bag, items, out var message) &&
                message.Contains("changed") && !CraftingApi.TryDeliver(player, cooking, native, bag, items, out _, out _) &&
                bag.items.SequenceEqual(items), "a newly configured recipe supersedes pending native previews and timed crafts");
            var compiled = RecipeRegistry.BrowseBenchRecipes("",cooking).Single();
            var batch = new BatchResult("Preview", new[] { new Item {name="Bread"}, new Item {name="Bread"} }, 10, compiled);
            int level = 3;
            using var skill = CraftingApi.RegisterSkill("test.baking", "Baking", _ => level);
            items[0].name = "Sand";
            check(!CraftExecution.CanStart(player, cooking, batch, bag, items, out _) &&
                !CraftingApi.TryDeliver(player, cooking, batch, bag, items, out _, out _),
                "renaming a captured ingredient invalidates the craft without spending it");
            items[0].name = "Flour";
            int xp = 0;
            using var hook = CraftingApi.Register("test.level-loss", _ => { level = 2; return default; }, _ => xp++);
            check(!CraftingApi.TryDeliver(player, cooking, batch, bag, items, out _, out message) &&
                message.Contains("level 3") && xp == 0 && bag.items.SequenceEqual(items),
                "loss of recipe access during a modifier prevents consumption, delivery and XP");
        }
        finally { root.Delete(true); }
    }
}
