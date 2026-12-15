#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace SilverpineMods.CustomCraftingRecipes;

// Use the same checked delivery for the stations whose result rules we extend.
// Capture the selected item instances before closing the native fields.
[HarmonyPatch(typeof(CraftingUI), "PollFields")]
internal static class NativeCraftingPatch
{
    private static bool Prefix(CraftingUI __instance, CraftingUIData ___currentCraftingUIData,
        TextMeshProUGUI ___resultTextMesh, UnityEngine.GameObject ___resultField, Button ___craftButton)
    {
        var access = __instance.GetComponent<NativeRecipeAccess>();
        access?.ClearPreview();
        CraftingUIData data = ___currentCraftingUIData;
        if (data is not CookingCraftingUIData && data is not AlchemyCraftingUIData &&
            data?.GetType().FullName != "SilverpineMods.CustomItemLoader.CustomItemCookingCraftingUIData") return true;
        var items = data.itemSelectionFieldInfos.Select(field => field.itemSelectionField.selectedItem).ToList();
        ResultData result = data.GetResultData(items);
        ___resultTextMesh.text = result.resultText;
        var label = ___resultField.GetComponentInChildren<TextMeshProUGUI>();
        var images = ___resultField.GetComponentsInChildren<Image>();
        ___craftButton.ClearListenersAndResubscribe();
        ___craftButton.interactable = false;
        label.text = "";
        for (int i = 0; i < Math.Min(2, images.Length); i++) images[i].enabled = result.resultItem != null;
        if (result.resultItem == null) return false;
        Player player = Player.Instance;
        CraftingResultPreview.Prepare(result.resultItem, player.worldInventory.inventory);
        label.text = result.resultItem.GetFinalName();
        var sprite = result.resultItem.Sprite;
        for (int i = 0; i < Math.Min(2, images.Length); i++) images[i].sprite = sprite;
        items.RemoveAll(item => item == null);
        var station = data is AlchemyCraftingUIData ? CraftingStation.Alchemy : CraftingStation.Cooking;
        if (access == null) access = __instance.gameObject.AddComponent<NativeRecipeAccess>();
        access.SetPreview(player,station,data,items,result,___craftButton,___resultTextMesh);
        ___craftButton.onClick.AddListener(() => CraftExecution.Start(player, data, station, items, result, __instance.Close));
        return false;
    }
}

// The native UI polls only when a selection changes. Refresh just the displayed
// lock, not GetResultData (which could roll a new potion or replace listeners).
internal sealed class NativeRecipeAccess : MonoBehaviour
{
    private Player? player;
    private CraftingStation station;
    private ResultData? result;
    private Button? button;
    private TextMeshProUGUI? text;
    private Inventory? inventory;
    private CraftingUIData? data;
    private List<Item>? items;
    private bool dirty, allowEncumbered;
    private int maxItems, maxBulk;
    private string capacityError = "", selectionError = "";
    private string? previousLock;
    private int accessRevision, packRevision;
    private float nextPoll;

    internal void SetPreview(Player owner, CraftingStation at, CraftingUIData source, List<Item> inputs,
        ResultData preview, Button craft, TextMeshProUGUI label)
    {
        player = owner; station = at; result = preview; button = craft; text = label;
        data = source; items = inputs;
        inventory = owner.worldInventory.inventory;
        inventory.OnInventoryChanged += InventoryChanged;
        RefreshLock(true);
    }

    private void InventoryChanged() => dirty = true;

    private void Update()
    {
        if (result == null || inventory == null) return;
        if (player == null || player != Player.Instance || player.worldInventory == null || player.worldInventory.inventory != inventory)
        {
            button!.interactable = false;
            ClearPreview();
            return;
        }
        if (dirty || inventory.maxItems != maxItems || inventory.maxBulk != maxBulk || inventory.allowEncumbered != allowEncumbered)
            RefreshLock(true);
        else if (CraftingApi.AccessRevision != accessRevision || RecipeRegistry.Revision != packRevision ||
            Time.unscaledTime >= nextPoll) RefreshLock(false);
    }

    private void RefreshLock(bool force)
    {
        if (force)
        {
            dirty = false;
            maxItems = inventory!.maxItems; maxBulk = inventory.maxBulk; allowEncumbered = inventory.allowEncumbered;
            CraftTransaction.CanComplete(inventory, items!, BatchResult.Units(result!), out capacityError);
        }
        if (force || RecipeRegistry.Revision != packRevision)
            selectionError = CraftExecution.SelectionError(station, result!, items!) ?? "";
        accessRevision = CraftingApi.AccessRevision; packRevision = RecipeRegistry.Revision; nextPoll = Time.unscaledTime + 0.5f;
        string? reason = selectionError.Length != 0 ? selectionError : CookingResultPatch.NeedsFire(data!) ? "No fire." :
            CraftingApi.LockReason(player!,station,result!);
        if (!force && reason == previousLock) return;
        previousLock = reason;
        button!.interactable = capacityError.Length == 0 && reason == null;
        text!.text = result!.resultText + (reason != null ? "\nLocked: " + reason : capacityError.Length == 0 ? "" : "\n" + capacityError);
    }

    internal void ClearPreview()
    {
        if (inventory != null) inventory.OnInventoryChanged -= InventoryChanged;
        inventory = null; data = null; items = null;
        result = null; player = null; button = null; text = null; previousLock = null;
    }
    private void OnDisable() => ClearPreview();
}
