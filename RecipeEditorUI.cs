#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Silverpine.ModdingTools;
using Newtonsoft.Json;
using UnityEngine;

namespace SilverpineMods.CustomCraftingRecipes;

internal sealed class RecipeEditorUI : ModToolBehaviour
{
    private const float DesignWidth = 1920f;
    private const float DesignHeight = 1080f;

    private enum PickerTarget
    {
        None,
        Ingredient,
        Result
    }

    private static RecipeEditorUI? instance;
    private static readonly CraftingStation[] Stations = (CraftingStation[])Enum.GetValues(typeof(CraftingStation));

    private readonly List<RecipePackDocument> documents = new();
    private RecipePackDocument? document;
    private int selectedRecipe = -1;
    private int ingredientPickerIndex = -1;
    private PickerTarget pickerTarget;
    private Vector2 packScroll;
    private Vector2 recipeScroll;
    private Vector2 detailsScroll;
    private Vector2 pickerScroll;
    private string itemSearch = "";
    private string workMinutesText = "10";
    private string status = "";
    private bool customItemsOnly;
    private bool open;
    private string savedSnapshot = "";
    private Action? pendingChange;
    private bool frameworkHandlesEscape;
    private List<Item> pickerItems = new();
    private string cachedSearch = "";
    private bool cachedCustomOnly;
    private int cachedCatalogRevision = -1;
    private int validationRevision = -1;
    private string? validationText;
    private readonly HashSet<CraftingStation> selectedStations = new();
    private readonly List<string> unknownStations = new();
    private long ingredientTotal;
    private int distinctIngredients;

    internal static void Open(ModToolSession session)
    {
        if (instance == null)
        {
            GameObject root = new("Custom Recipe Editor IMGUI");
            instance = root.AddComponent<RecipeEditorUI>();
        }
        else
        {
            instance.gameObject.SetActive(true);
        }

        instance.AttachSession(session);
        session.Closed += instance.SessionClosed;
        var escapeProperty = typeof(ModToolSession).GetProperty("EscapeHandler");
        instance.frameworkHandlesEscape = escapeProperty != null;
        escapeProperty?.SetValue(session, (Func<bool>)instance.HandleEscape);
        ItemCatalog.Refresh(force: true);
        instance.open = true;
        instance.RefreshDocuments();
    }

    private RecipeDefinition? CurrentRecipe =>
        document?.Pack.recipes != null &&
        selectedRecipe >= 0 &&
        selectedRecipe < document.Pack.recipes.Count
            ? document.Pack.recipes[selectedRecipe]
            : null;

    private void Update()
    {
        if (!open) return;
        ItemCatalog.Refresh();
        if (!frameworkHandlesEscape && Input.GetKeyDown(KeyCode.Escape)) HandleEscape();
    }

    private bool HandleEscape()
    {
        if (pendingChange != null) pendingChange = null;
        else if (pickerTarget != PickerTarget.None) ClosePicker();
        else RequestChange(Close);
        return true;
    }

    private string Snapshot() => document == null ? "" : JsonConvert.SerializeObject(document.Pack);
    private void RequestChange(Action action)
    {
        if (document != null && (Snapshot() != savedSnapshot ||
            workMinutesText != (CurrentRecipe?.workMinutes.ToString() ?? "10")))
            pendingChange = action;
        else action();
    }

    private void DrawUnsavedPrompt()
    {
        GUILayout.BeginArea(new Rect(560, 390, 800, 260), GUI.skin.box);
        GUILayout.Label("This pack has unsaved changes.");
        GUILayout.Label("Save the pack, discard the changes, or return to editing.");
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Save and continue"))
        {
            Action next = pendingChange!;
            if (SaveCurrentPack()) { pendingChange = null; next(); }
            else pendingChange = null;
            GUIUtility.ExitGUI();
        }
        if (GUILayout.Button("Discard"))
        {
            Action next = pendingChange!;
            if (document != null && savedSnapshot.Length > 0)
            {
                var original = RecipeRegistry.ParsePack(savedSnapshot);
                int index = documents.IndexOf(document);
                if (index >= 0) documents[index] = new RecipePackDocument(document.Path, original, document.SourceText);
            }
            else if (document != null) documents.Remove(document);
            pendingChange = null;
            next();
            GUIUtility.ExitGUI();
        }
        if (GUILayout.Button("Cancel")) { pendingChange = null; GUIUtility.ExitGUI(); }
        GUILayout.EndHorizontal();
        GUILayout.EndArea();
    }

    private void OnGUI()
    {
        if (!open)
            return;

        // Layout and repaint are the frequent read-only events. Rebuild only
        // after input (including button edits), navigation or catalog changes.
        if (Event.current.type is not (EventType.Layout or EventType.Repaint)) validationText = null;
        using ModGuiScope scope = ModGui.BeginScaled(DesignWidth, DesignHeight);
        GUI.enabled = true;
        GUI.color = Color.white;
        GUI.backgroundColor = Color.white;
        GUI.depth = -1000;
        if (pendingChange != null) { DrawUnsavedPrompt(); return; }
        Color old = GUI.color;
        GUI.color = new Color(0.055f, 0.075f, 0.095f, 0.99f);
        GUI.DrawTexture(
            new Rect(0, 0, DesignWidth, DesignHeight),
            Texture2D.whiteTexture);
        GUI.color = old;

        GUILayout.BeginArea(
            new Rect(12, 10, DesignWidth - 24, DesignHeight - 20));
        DrawHeader();
        GUILayout.BeginHorizontal();
        DrawPackPanel();
        DrawRecipePanel();
        if (pickerTarget == PickerTarget.None)
            DrawDetails();
        else
            DrawItemPicker();
        GUILayout.EndHorizontal();
        if (!string.IsNullOrWhiteSpace(status))
            GUILayout.Label(status, GUI.skin.box);
        GUILayout.EndArea();
    }

    private void DrawHeader()
    {
        GUILayout.BeginHorizontal(GUI.skin.box);
        GUILayout.Label("Custom Recipe Editor", GUILayout.Width(260));
        GUILayout.Label(
            $"{documents.Count} pack(s) • " +
            $"{documents.Sum(value => value.Pack.recipes?.Count ?? 0)} " +
            $"recipe(s) • {CountCustomItems()} custom item(s) loaded");
        if (GUILayout.Button("Refresh Packs", GUILayout.Width(130)))
            { RequestChange(RefreshDocuments); GUIUtility.ExitGUI(); }
        GUI.enabled = document != null;
        if (GUILayout.Button("Save Pack", GUILayout.Width(110)))
            { SaveCurrentPack(); GUIUtility.ExitGUI(); }
        GUI.enabled = true;
        if (GUILayout.Button("Close", GUILayout.Width(90)))
            { RequestChange(Close); GUIUtility.ExitGUI(); }
        GUILayout.EndHorizontal();
    }

    private void DrawPackPanel()
    {
        GUILayout.BeginVertical(GUI.skin.box, GUILayout.Width(330));
        GUILayout.Label("Recipe packs");
        if (GUILayout.Button("New Pack"))
            { RequestChange(CreatePack); GUIUtility.ExitGUI(); }

        int packIndex = VirtualItemList.DrawRows(documents.Count, ref packScroll, index =>
        {
            var pack = documents[index].Pack;
            string label = string.IsNullOrWhiteSpace(pack.displayName) ? pack.packId : pack.displayName;
            return pack.enabled ? label : label + " (disabled)";
        }, document == null ? -1 : documents.IndexOf(document));
        if (packIndex >= 0 && documents[packIndex] != document)
        {
            var candidate = documents[packIndex];
            RequestChange(() => SelectDocument(candidate));
            GUIUtility.ExitGUI();
        }

        if (document != null)
        {
            GUILayout.BeginHorizontal();
            GUI.enabled = !document.Pack.enabled;
            if (GUILayout.Button("Enable Pack"))
                { SetPackEnabled(true); GUIUtility.ExitGUI(); }
            GUI.enabled = document.Pack.enabled;
            if (GUILayout.Button("Disable Pack"))
                { SetPackEnabled(false); GUIUtility.ExitGUI(); }
            GUI.enabled = true;
            GUILayout.EndHorizontal();

            GUILayout.Label(document.Pack.enabled
                ? "Enabled — recipes are active."
                : "Disabled — recipes are ignored.");
            GUILayout.Label("Pack ID");
            document.Pack.packId = GUILayout.TextField(
                document.Pack.packId ?? "");
            GUILayout.Label("Saving updates the folder to match Pack ID.");
            GUILayout.Label("Display name");
            document.Pack.displayName = GUILayout.TextField(
                document.Pack.displayName ?? "");
            if (!string.IsNullOrWhiteSpace(document.Path))
            {
                GUILayout.Label(
                    Path.GetFileName(
                        Path.GetDirectoryName(document.Path) ?? ""));
            }
        }
        GUILayout.EndVertical();
    }

    private void DrawRecipePanel()
    {
        GUILayout.BeginVertical(GUI.skin.box, GUILayout.Width(380));
        GUILayout.Label("Recipes");
        GUI.enabled = document != null;
        if (GUILayout.Button("New Recipe"))
            { CreateRecipe(); GUIUtility.ExitGUI(); }

        var rows = document?.Pack.recipes;
        int clicked = VirtualItemList.DrawRows(rows?.Count ?? 0, ref recipeScroll, index =>
        {
            var recipe = rows![index];
            if (recipe == null) return $"Recipe {index + 1} (invalid entry)";
            string name = string.IsNullOrWhiteSpace(recipe.id) ? $"Recipe {index + 1}" : recipe.id;
            if (!recipe.enabled) name += " (disabled)";
            return recipe.stations?.Count > 0 ? name + "\n" + string.Join(", ", recipe.stations) : name;
        }, selectedRecipe);
        if (clicked >= 0) { SelectRecipe(clicked); GUIUtility.ExitGUI(); }

        GUI.enabled = CurrentRecipe != null;
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Duplicate"))
            { DuplicateRecipe(); GUIUtility.ExitGUI(); }
        GUI.enabled = selectedRecipe >= 0 && rows != null && selectedRecipe < rows.Count;
        if (GUILayout.Button("Delete"))
            { DeleteRecipe(); GUIUtility.ExitGUI(); }
        GUILayout.EndHorizontal();
        GUI.enabled = true;
        GUILayout.EndVertical();
    }

    private void DrawDetails()
    {
        GUILayout.BeginVertical(GUI.skin.box);
        RecipeDefinition? recipe = CurrentRecipe;
        if (recipe == null)
        {
            GUILayout.Label("Create or select a recipe.");
            GUILayout.EndVertical();
            return;
        }

        detailsScroll = GUILayout.BeginScrollView(detailsScroll);
        recipe.enabled = GUILayout.Toggle(recipe.enabled, "Recipe enabled");

        GUILayout.Label("Recipe ID");
        recipe.id = GUILayout.TextField(recipe.id ?? "");
        string qualifiedId = string.IsNullOrWhiteSpace(document?.Pack.packId)
            ? recipe.id
            : document.Pack.packId + ":" + recipe.id;
        GUILayout.Label("Qualified ID: " + qualifiedId);

        GUILayout.Space(8);
        DrawSkillRequirements(recipe);
        GUILayout.Label("Crafting stations");
        recipe.stations ??= new List<string>();
        if (validationText == null || validationRevision != ItemCatalog.Revision)
        {
            ingredientTotal = IngredientTotal(recipe);
            distinctIngredients = DistinctIngredientCount(recipe);
            selectedStations.Clear();
            unknownStations.Clear();
            foreach (string value in recipe.stations)
                if (RecipeRules.TryStation(value, out var station)) selectedStations.Add(station);
                else unknownStations.Add(value ?? "");
        }
        if (unknownStations.Count > 0 && GUILayout.Button("Remove unknown stations: " + string.Join(", ", unknownStations)))
        {
            recipe.stations.RemoveAll(value => !RecipeRules.TryStation(value, out _));
            GUIUtility.ExitGUI();
        }
        foreach (CraftingStation station in Stations)
        {
            string stationName = station.ToString();
            bool selected = selectedStations.Contains(station);
            bool fits = distinctIngredients == 0 || (ingredientTotal <= int.MaxValue && station.Fits(distinctIngredients, (int)ingredientTotal));
            GUI.enabled = fits || selected;
            bool next = GUILayout.Toggle(
                selected,
                station.UsesQuantities()
                    ? $"{station.Label()} ({station.Capacity()} quantity slots)"
                    : $"{stationName} ({station.Capacity()} slots)");
            GUI.enabled = true;
            if (next && !selected)
                recipe.stations.Add(stationName);
            else if (!next && selected)
            {
                recipe.stations.RemoveAll(value =>
                    RecipeRules.TryStation(value, out var parsed) && parsed == station);
            }
            if (!fits)
            {
                GUILayout.Label(
                    station.UsesQuantities()
                        ? $"Requires {distinctIngredients} distinct ingredients; " +
                          $"{stationName} has {station.Capacity()} quantity slots."
                        : $"Requires {ingredientTotal} total items; {stationName} " +
                          $"has {station.Capacity()} slots.",
                    GUI.skin.box);
            }
        }

        GUILayout.Space(8);
        GUILayout.Label(
            $"Ingredients ({distinctIngredients}/{CraftingStation.CustomCrafting.Capacity()} types, " +
            $"{ingredientTotal} total items)");
        recipe.ingredients ??= new List<IngredientDefinition>();
        int removeIndex = -1;
        for (int index = 0; index < recipe.ingredients.Count; index++)
        {
            IngredientDefinition ingredient = recipe.ingredients[index] ??= new IngredientDefinition();
            GUILayout.BeginHorizontal(GUI.skin.box);
            GUILayout.Label($"{index + 1}.", GUILayout.Width(28));
            ingredient.item = GUILayout.TextField(
                ingredient.item ?? "",
                GUILayout.MinWidth(230));
            if (GUILayout.Button("Browse", GUILayout.Width(78)))
                OpenPicker(PickerTarget.Ingredient, index);
            GUILayout.Label("Qty", GUILayout.Width(30));
            GUI.enabled = ingredient.amount > 1;
            if (GUILayout.Button("-", GUILayout.Width(30)))
                ingredient.amount = Math.Min(RecipeRules.MaxQuantity, ingredient.amount - 1);
            GUI.enabled = ingredient.amount < RecipeRules.MaxQuantity;
            if (GUILayout.Button("+", GUILayout.Width(30)))
                ingredient.amount = Math.Max(1, ingredient.amount + 1);
            GUI.enabled = true;
            GUILayout.Label(
                ingredient.amount.ToString(),
                GUILayout.MinWidth(30));
            if (GUILayout.Button("Remove", GUILayout.Width(72)))
                removeIndex = index;
            GUILayout.EndHorizontal();
            // Invalid imported quantities stay visible until explicitly corrected.
        }
        if (removeIndex >= 0)
            { recipe.ingredients.RemoveAt(removeIndex); GUIUtility.ExitGUI(); }
        GUI.enabled = recipe.ingredients.Count <
                      CraftingStation.CustomCrafting.Capacity();
        if (GUILayout.Button("Add Ingredient", GUILayout.Width(180)))
            { recipe.ingredients.Add(new IngredientDefinition()); GUIUtility.ExitGUI(); }
        GUI.enabled = true;

        GUILayout.Space(8);
        GUILayout.Label("Result item");
        GUILayout.BeginHorizontal();
        recipe.result = GUILayout.TextField(
            recipe.result ?? "",
            GUILayout.MinWidth(330));
        if (GUILayout.Button("Browse Items", GUILayout.Width(120)))
            OpenPicker(PickerTarget.Result, -1);
        GUILayout.EndHorizontal();
        GUILayout.Label(
            "The browser includes native and live Custom Item Loader items. " +
            "Quality|Item Name may be entered manually.");

        GUILayout.BeginHorizontal();
        GUILayout.Label($"Result quantity: {recipe.resultAmount}", GUILayout.Width(160));
        GUI.enabled = recipe.resultAmount != 1;
        if (GUILayout.Button("−", GUILayout.Width(40))) recipe.resultAmount = (int)Math.Clamp((long)recipe.resultAmount - 1, 1, RecipeRules.MaxYield);
        GUI.enabled = recipe.resultAmount != RecipeRules.MaxYield;
        if (GUILayout.Button("+", GUILayout.Width(40))) recipe.resultAmount = (int)Math.Clamp((long)recipe.resultAmount + 1, 1, RecipeRules.MaxYield);
        GUI.enabled = true;
        GUILayout.EndHorizontal();

        GUILayout.Space(8);
        GUILayout.Label("Work time (in-game minutes, 1–1440)");
        workMinutesText = GUILayout.TextField(
            workMinutesText,
            GUILayout.Width(180));
        if (int.TryParse(workMinutesText, out int minutes))
            recipe.workMinutes = minutes;

        GUILayout.Label("Result text / crafting description");
        recipe.description = GUILayout.TextArea(
            recipe.description ?? "",
            GUILayout.MinHeight(100));

        GUILayout.Space(10);
        if (validationText == null || validationRevision != ItemCatalog.Revision || GUI.changed)
        {
            List<string> problems = ValidateRecipe(recipe);
            if (!int.TryParse(workMinutesText, out _)) problems.Add("Work time must be a whole number.");
            validationText = problems.Count == 0 ? "Recipe is valid." : "Fix before enabling/saving:\n• " + string.Join("\n• ", problems);
            validationRevision = ItemCatalog.Revision;
        }
        GUILayout.Label(validationText, GUI.skin.box);
        // Counts and station toggles above precede the ingredient controls.
        if (GUI.changed || Event.current.type == EventType.Used) validationText = null;
        GUILayout.EndScrollView();
        GUILayout.EndVertical();
    }

    private void DrawItemPicker()
    {
        GUILayout.BeginVertical(GUI.skin.box);
        GUILayout.BeginHorizontal();
        GUILayout.Label(
            pickerTarget == PickerTarget.Result
                ? "Choose result item"
                : "Choose ingredient",
            GUILayout.Width(210));
        GUILayout.Label(
            "Custom Item Loader entries come from the live ItemLibrary.");
        if (GUILayout.Button("Cancel", GUILayout.Width(90)))
            { ClosePicker(); GUIUtility.ExitGUI(); }
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUILayout.Label("Search", GUILayout.Width(60));
        itemSearch = GUILayout.TextField(itemSearch);
        customItemsOnly = GUILayout.Toggle(
            customItemsOnly,
            "Custom only",
            GUILayout.Width(120));
        if (GUILayout.Button("Clear", GUILayout.Width(70)))
            itemSearch = "";
        GUILayout.EndHorizontal();

        if (cachedCatalogRevision != ItemCatalog.Revision || cachedSearch != itemSearch || cachedCustomOnly != customItemsOnly)
        {
            cachedCatalogRevision = ItemCatalog.Revision;
            pickerScroll = Vector2.zero;
            cachedSearch = itemSearch;
            cachedCustomOnly = customItemsOnly;
            pickerItems = ItemCatalog.Items
            .Where(item =>
                (!customItemsOnly || ItemCatalog.IsCustom(item)) &&
                (string.IsNullOrWhiteSpace(itemSearch) ||
                 item.name.IndexOf(
                     itemSearch,
                     StringComparison.OrdinalIgnoreCase) >= 0))
            .ToList();
        }
        List<Item> items = pickerItems;

        GUILayout.Label($"{items.Count} matching item(s)");
        Item? chosen = VirtualItemList.Draw(items, ref pickerScroll,
            item => (ItemCatalog.IsCustom(item) ? "[Custom] " : "[Native] ") + item.name + "  •  " + item.itemCategory);
        if (chosen != null) { ChooseItem(chosen.name); GUIUtility.ExitGUI(); }
        GUILayout.EndVertical();
    }

    private void RefreshDocuments()
    {
        string previousPath = document?.Path ?? "";
        List<RecipePackDocument> loaded;
        try { loaded = RecipeRegistry.LoadEditablePacks(); }
        catch (Exception exception)
        {
            status = "Could not refresh packs: " + exception.Message;
            Plugin.Log.LogError(status);
            return;
        }
        documents.Clear();
        documents.AddRange(loaded);
        ClosePicker();
        RecipePackDocument? restored = documents.FirstOrDefault(value =>
            value.Path.Equals(
                previousPath,
                StringComparison.OrdinalIgnoreCase));
        if (restored != null)
            SelectDocument(restored);
        else if (documents.Count > 0)
            SelectDocument(documents[0]);
        else
        {
            document = null;
            selectedRecipe = -1;
            SyncSelectedFields();
        }
        status = $"Discovered {documents.Count} recipe pack(s).";
    }

    private void SelectDocument(RecipePackDocument value)
    {
        document = value;
        document.Pack.recipes ??= new List<RecipeDefinition>();
        savedSnapshot = Snapshot();
        selectedRecipe = document.Pack.recipes.Count == 0 ? -1 : 0;
        ClosePicker();
        recipeScroll = detailsScroll = Vector2.zero;
        SyncSelectedFields();
        status = "Loaded " + value.Pack.displayName + ".";
    }

    private void CreatePack()
    {
        RecipePackDefinition pack = new()
        {
            packId = NextPackId(),
            displayName = "New Recipe Pack",
            enabled = true,
            recipes = new List<RecipeDefinition>
            {
                NewRecipe("new-recipe-1")
            }
        };
        var created = new RecipePackDocument("", pack);
        documents.Add(created);
        SelectDocument(created);
        packScroll.y = documents.Count * VirtualItemList.EditorRowHeight;
        savedSnapshot = "";
        status = "New pack created. Save it to create its .recipe.pack folder.";
    }

    private bool SaveCurrentPack(bool validateRecipes = true)
    {
        if (document == null)
            return false;

        try
        {
            if (CurrentRecipe != null && !int.TryParse(workMinutesText, out _))
                throw new InvalidDataException("Work time must be a whole number.");
            ValidatePackMetadata(document.Pack);
            if (validateRecipes && document.Pack.enabled)
            {
                List<string> problems = ValidatePack(document.Pack);
                if (problems.Count > 0)
                    throw new InvalidDataException(string.Join(" ", problems));
            }

            bool refreshed = RecipeRegistry.SavePack(document);
            // The store updates Path and SourceText in place. Keep the current draft
            // and selection; re-reading every pack here can discard unrelated edits.
            savedSnapshot = Snapshot();
            SyncSelectedFields();
            status = $"Saved {Path.GetFileName(Path.GetDirectoryName(document.Path))}" +
                (refreshed ? " and reloaded all recipe packs." : ". Reload failed; the previous recipes remain active. Check the log and retry F6.");
            return true;
        }
        catch (Exception exception)
        {
            status = "Save failed: " + exception.Message;
            Plugin.Log.LogError("Recipe pack save failed: " + exception);
            return false;
        }
    }

    private void SetPackEnabled(bool enabled)
    {
        if (document == null || document.Pack.enabled == enabled)
            return;
        bool previous = document.Pack.enabled;
        document.Pack.enabled = enabled;
        if (!SaveCurrentPack(validateRecipes: enabled))
        {
            document.Pack.enabled = previous;
            return;
        }
    }

    private List<string> ValidatePack(RecipePackDefinition pack)
    {
        List<string> problems = new();
        HashSet<string> ids = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> signatures =
            new(StringComparer.OrdinalIgnoreCase);
        foreach (RecipePackDocument other in documents.Where(value => !ReferenceEquals(value, document) && value.Pack.enabled))
            foreach (RecipeDefinition? existing in other.Pack.recipes ?? new List<RecipeDefinition>())
            {
                if (existing == null || !existing.enabled || RecipeRules.Validate(existing).Count != 0) continue;
                string signature = IngredientSignature(existing);
                foreach (string station in existing.stations)
                    if (RecipeRules.TryStation(station, out CraftingStation parsed)) signatures.Add(parsed + ":" + signature);
            }
        for (int index = 0; index < pack.recipes.Count; index++)
        {
            RecipeDefinition? recipe = pack.recipes[index];
            if (recipe == null) { problems.Add($"Recipe {index + 1} is null."); continue; }
            if (!ids.Add(recipe.id?.Trim() ?? ""))
                problems.Add($"Duplicate recipe ID '{recipe.id}'.");
            if (!recipe.enabled)
                continue;
            List<string> recipeProblems = ValidateRecipe(recipe);
            if (recipeProblems.Count > 0)
            {
                problems.Add(
                    $"Recipe {index + 1}: {string.Join("; ", recipeProblems)}");
                continue;
            }
            string ingredientSignature = IngredientSignature(recipe);
            foreach (string station in recipe.stations.Select(value => value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                RecipeRules.TryStation(station, out CraftingStation parsed);
                if (!signatures.Add(parsed + ":" + ingredientSignature))
                {
                    problems.Add(
                        $"Recipe {index + 1} duplicates another {station} " +
                        "ingredient combination in an enabled pack.");
                }
            }
        }
        return problems;
    }

    private void ValidatePackMetadata(RecipePackDefinition pack)
    {
        RecipePackStore.FolderName(pack.packId); // Validate before changing any files.
        RecipePackDocument? duplicate = documents.FirstOrDefault(value =>
            !ReferenceEquals(value, document) &&
            string.Equals(value.Pack.packId?.Trim(), pack.packId.Trim(), StringComparison.OrdinalIgnoreCase));
        if (duplicate != null)
            throw new InvalidDataException(
                $"Pack ID '{pack.packId}' is already in use.");
        if (string.IsNullOrWhiteSpace(pack.displayName))
            pack.displayName = pack.packId.Trim();
        pack.packId = pack.packId.Trim();
        pack.recipes ??= new List<RecipeDefinition>();
    }

    internal static List<string> ValidateRecipe(RecipeDefinition recipe)
    {
        List<string> problems = RecipeRules.Validate(recipe);
        foreach (IngredientDefinition? ingredient in recipe.ingredients ?? new List<IngredientDefinition>())
            if (ingredient != null && !string.IsNullOrWhiteSpace(ingredient.item) && !ItemCatalog.Contains(ingredient.item, false))
                problems.Add($"Ingredient '{ingredient.item}' is not loaded.");
        if (!string.IsNullOrWhiteSpace(recipe.result) && !ItemCatalog.Contains(recipe.result, true))
            problems.Add($"Result '{recipe.result}' is not loaded or its quality prefix is invalid.");
        return problems;
    }

    private static string IngredientSignature(RecipeDefinition recipe) => RecipeRules.Signature(RecipeRules.Counts(recipe));
    private static long IngredientTotal(RecipeDefinition recipe) =>
        recipe.ingredients?.Sum(ingredient => (long)Math.Max(0, ingredient?.amount ?? 0)) ?? 0;
    private static int DistinctIngredientCount(RecipeDefinition recipe) =>
        recipe.ingredients?.Where(ingredient => ingredient != null && !string.IsNullOrWhiteSpace(ingredient.item))
            .Select(ingredient => ingredient.item.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() ?? 0;

    private void CreateRecipe()
    {
        if (document == null || !CanLeaveRecipe())
            return;
        document.Pack.recipes ??= new List<RecipeDefinition>();
        int suffix = 1;
        HashSet<string> ids = document.Pack.recipes
            .Select(recipe => recipe?.id ?? "")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        string id;
        do
        {
            id = "new-recipe-" + suffix++;
        }
        while (ids.Contains(id));
        document.Pack.recipes.Add(NewRecipe(id));
        SelectRecipe(document.Pack.recipes.Count - 1);
        status = "New recipe added to the pack draft.";
    }

    private static RecipeDefinition NewRecipe(string id) => new()
    {
        id = id,
        enabled = true,
        stations = new List<string>
        {
            nameof(CraftingStation.CustomCrafting)
        },
        ingredients = new List<IngredientDefinition>
        {
            new()
        },
        result = "",
        workMinutes = 10,
        description = ""
    };

    private static void DrawSkillRequirements(RecipeDefinition recipe)
    {
        GUILayout.Label("Skill requirements (optional; all must be met)");
        int remove = -1;
        var rows = recipe.skillRequirements;
        for (int i = 0; rows != null && i < rows.Count; i++)
        {
            var row = rows[i] ??= new SkillRequirementDefinition();
            GUILayout.BeginHorizontal(GUI.skin.box);
            GUILayout.Label("Skill ID", GUILayout.Width(60));
            row.skill = GUILayout.TextField(row.skill ?? "", GUILayout.MinWidth(170));
            GUILayout.Label("Min level", GUILayout.Width(75));
            string level = GUILayout.TextField(row.minLevel == 0 ? "" : row.minLevel.ToString(), 10, GUILayout.Width(90));
            row.minLevel = int.TryParse(level, out int parsed) ? parsed : 0;
            if (GUILayout.Button("Remove", GUILayout.Width(72))) remove = i;
            GUILayout.EndHorizontal();
        }
        if (remove >= 0)
        {
            rows!.RemoveAt(remove);
            if (rows.Count == 0) recipe.skillRequirements = null;
            GUIUtility.ExitGUI();
        }
        if (GUILayout.Button("Add Skill Requirement", GUILayout.Width(190)))
            { (recipe.skillRequirements ??= new()).Add(new SkillRequirementDefinition { minLevel = 1 }); GUIUtility.ExitGUI(); }
        if (recipe.skillRequirements?.Count > 0)
            GUILayout.Label("Use the ID supplied by your skills mod. A missing skill provider keeps this recipe locked.");
    }

    private void DuplicateRecipe()
    {
        RecipeDefinition? source = CurrentRecipe;
        if (source == null || document == null || !CanLeaveRecipe())
            return;
        RecipeDefinition copy = new()
        {
            id = (source.id ?? "recipe") + "-copy",
            enabled = source.enabled,
            stations = source.stations?.ToList() ?? new List<string>(),
            skillRequirements = source.skillRequirements?.Select(s => new SkillRequirementDefinition
                { skill = s?.skill ?? "", minLevel = s?.minLevel ?? 0 }).ToList(),
            ingredients = source.ingredients?
                .Where(ingredient => ingredient != null)
                .Select(ingredient => new IngredientDefinition
                {
                    item = ingredient.item,
                    amount = ingredient.amount
                })
                .ToList() ?? new List<IngredientDefinition>(),
            result = source.result,
            resultAmount = source.resultAmount,
            workMinutes = source.workMinutes,
            description = source.description
        };
        document.Pack.recipes.Add(copy);
        SelectRecipe(document.Pack.recipes.Count - 1);
        status = "Recipe duplicated. Change its ID or ingredients.";
    }

    private void DeleteRecipe()
    {
        if (document == null || selectedRecipe < 0 || selectedRecipe >= document.Pack.recipes.Count)
            return;
        ClosePicker();
        detailsScroll = Vector2.zero;
        document.Pack.recipes.RemoveAt(selectedRecipe);
        selectedRecipe = Math.Min(
            selectedRecipe,
            document.Pack.recipes.Count - 1);
        SyncSelectedFields();
        status = "Recipe removed from the draft. Save to apply.";
    }

    private bool CanLeaveRecipe()
    {
        if (CurrentRecipe == null || int.TryParse(workMinutesText, out _)) return true;
        status = "Enter a valid work time before changing recipes.";
        return false;
    }

    private void SelectRecipe(int index)
    {
        if (!CanLeaveRecipe()) return;
        selectedRecipe = index;
        if (index == document!.Pack.recipes.Count - 1) recipeScroll.y = index * VirtualItemList.EditorRowHeight;
        ClosePicker();
        detailsScroll = Vector2.zero;
        SyncSelectedFields();
    }

    private void SyncSelectedFields()
    {
        validationText = null;
        workMinutesText = CurrentRecipe?.workMinutes.ToString() ?? "10";
    }

    private string NextPackId()
    {
        int suffix = 1;
        HashSet<string> ids = documents
            .Select(value => value.Pack.packId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        string id;
        do
        {
            id = "my.recipe.pack" + suffix++;
        }
        while (ids.Contains(id) ||
            Directory.Exists(Path.Combine(RecipeRegistry.DefinitionDirectory, RecipePackStore.FolderName(id))) ||
            File.Exists(Path.Combine(RecipeRegistry.DefinitionDirectory, RecipePackStore.FolderName(id))));
        return id;
    }

    private void OpenPicker(PickerTarget target, int ingredientIndex)
    {
        pickerTarget = target;
        ingredientPickerIndex = ingredientIndex;
        itemSearch = "";
        customItemsOnly = false;
        pickerScroll = Vector2.zero;
        GUIUtility.ExitGUI();
    }

    private void ClosePicker()
    {
        pickerTarget = PickerTarget.None;
        ingredientPickerIndex = -1;
    }

    private void ChooseItem(string name)
    {
        validationText = null;
        RecipeDefinition? recipe = CurrentRecipe;
        if (recipe == null)
            return;
        if (pickerTarget == PickerTarget.Result)
            recipe.result = name;
        else if (ingredientPickerIndex >= 0 &&
                 ingredientPickerIndex < recipe.ingredients.Count)
            recipe.ingredients[ingredientPickerIndex].item = name;
        ClosePicker();
    }

    private static int CountCustomItems() => ItemCatalog.CustomCount;

    private void SessionClosed()
    {
        open = false;
        pendingChange = null;
        ClosePicker();
        document = null;
        documents.Clear();
        pickerItems.Clear();
        unknownStations.Clear();
        validationText = null;
        cachedCatalogRevision = -1;
        savedSnapshot = "";
    }

    private void Close()
    {
        SessionClosed();
        gameObject.SetActive(false);
        ReleaseSession();
    }
}
