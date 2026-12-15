# Custom Crafting Recipes

A BepInEx/Harmony plugin for Silverpine 1.7.3 that completes the dormant
`CustomCrafting` workbench with configurable, recipe-based crafting.

## What it does

- Replaces the unfinished `CustomCraftingUIData` behavior and extends the
  existing Alchemy and Cooking UIs with optional configured recipes.
- Gives the CustomCrafting UI ten ingredient-type slots with per-slot `-` and
  `+` quantity controls.
- Matches selected ingredients by item name, in any order.
- Supports repeated ingredients through `amount`; quantities consume one
  CustomCrafting slot per distinct item type.
- Allows recipes in CustomCrafting (ten slots), Alchemy (four slots), and
  Cooking (three slots), while preserving each UI's native recipes.
- Resolves outputs from `ItemLibrary`, including items registered there by
  Custom Item Loader.
- Uses Silverpine's native crafting flow for work time, ingredient removal,
  inventory-capacity checks, result delivery, sounds, and workbench callbacks.
- Reloads recipes with **F6**. Close and reopen a crafting menu afterward so it
  can rebuild its ingredient choices.
- Discovers independent `*.recipe.pack` folders with pack IDs, display names,
  and enabled states.
- Adds **Custom Recipe Editor** to the Modding Tools main menu. It provides
  pack creation, Enable Pack and Disable Pack buttons, recipe editing, and a
  live item browser that includes and labels Custom Item Loader items.

Native Alchemy and Cooking recipes remain available. Repair and
combination-item crafting are not changed.

Requires Modding Tools 1.3.0 or newer. Newer ModTools versions also provide
coordinated Escape handling for the editor's picker and unsaved-change prompt.

## Maintenance update (1.7.1)

The update improves recipe lookup and editor scrolling, preserves station
restrictions when discarding edits, and rechecks inventory and skill access
when recipes change during crafting. Existing packs and API v2 integrations
need no format changes. See the [audit and verification notes](AUDIT.md).

## Recipe level requirements (1.7.0)

In **Custom Recipe Editor → Add Skill Requirement**, enter a skill ID published
by a skills mod and a minimum level. For example, a pickaxe requiring
Blacksmithing 5 is visible but locked at level 4, and craftable at level 5.
Multiple requirements must all be met. The editor saves these packs as schema
3; older packs and recipes without requirements keep their behavior.
Skills mods can also lock individual recipes in existing packs without editing
them. See the [API and examples](CRAFTING-API.md#level-gated-recipes).

## Village Foundry and crafting API (1.6.0)

[Village Foundry guide](Examples/silverpine.village-foundry.recipe.pack/GUIDE.md): a placeable smelting furnace
turns wood into charcoal and the four native ores into ingots. The existing
Metalworking Bench gains a second action, **Blacksmithing**, alongside **Repair**.
Install both Foundry packs for this content. Either station accepts recipes from
any enabled recipe pack, including recipes made in **Mod Tools → Custom Recipe Editor**.

[Crafting API](CRAFTING-API.md) lets other mods roll bonus yield, upgrade native
quality, increase durability/value, and award XP after successful delivery.
No bonuses or progression changes are enabled merely by installing this plugin.

## Optional packs: Village Workshops (1.5.0)

[Village Workshops](Examples/silverpine.village-workshops.recipe.pack/GUIDE.md) adds three placeable
specialist stations, 26 recipes, and a source of the starter bench through
Aldric's restocks. Install both the item pack and the recipe
pack; the furniture uses Custom Item Loader (tested with 3.0.9). Existing
workbenches, including Repair and Mr Bones, keep their original behavior.

## Optional pack: Village Trades (1.4.0)

[Village Trades recipe and price guide](Examples/silverpine.village-trades.recipe.pack/GUIDE.md)
lists 35 native-item recipes: 26 at the CustomCrafting bench, eight at Cooking
and one at Alchemy. Copy the entire example pack folder into
`BepInEx/config/CustomCraftingRecipes/` alongside your existing packs. If
using the combined plugin + pack ZIP, extract it at the game root instead.
Restart the game after updating the DLL.

At the CustomCrafting bench, **Browse recipes** shows recipes from enabled
packs. Search by output, ingredient, or pack ID and choose a recipe to fill
the slots. You can review or change the selection before pressing Craft.

Use `"schemaVersion": 2` for recipes with a batch yield. Set
`"resultAmount": 2`, for example, to get two independent units of the result
for one set of ingredients and one work period. The editor supports 1–12
units and upgrades the pack schema on save when necessary; schema 1 recipes
still yield one by default. Versions through 1.3.1 skip schema 2 packs.
Capacity checks include the whole batch. Items with special pickup/removal
effects, such as currency, are restricted to single outputs.

## Recipe file

On first launch, the plugin creates a starter pack at:

`BepInEx/config/CustomCraftingRecipes/Starter.recipe.pack/recipes.json`

Additional packs use the same layout:

`BepInEx/config/CustomCraftingRecipes/<Name>.recipe.pack/recipes.json`

The included default recipe uses two quantity slots and only verified native
items:

```json
{
  "schemaVersion": 1,
  "packId": "silverpine.starter-recipes",
  "displayName": "Starter Recipes",
  "enabled": true,
  "recipes": [
    {
      "id": "wooden-door",
      "enabled": true,
      "stations": [ "CustomCrafting" ],
      "ingredients": [
        { "item": "Plank", "amount": 4 },
        { "item": "Nails", "amount": 1 }
      ],
      "result": "Wooden Door",
      "workMinutes": 20,
      "description": "Fit the planks together and fasten them with nails."
    }
  ]
}
```

`item` and `result` are case-insensitive display names from `ItemLibrary`.
Quality-prefixed native results such as `Superior|Iron Sword` are supported.
Custom Item Loader outputs should use their unique display names. If two
registered items share a display name, the first `ItemLibrary` match wins.

`packId` must be unique. Runtime/log identities use the qualified form
`packId:recipeId`. Setting the pack-level `enabled` field to `false`, or using
the editor's **Disable Pack** button, unloads every recipe in that pack. The
button saves the state and reloads packs immediately.

If the old single-file `CustomCraftingRecipes/recipes.json` layout is found and
no pack folders exist, it is automatically copied into
`Migrated.recipe.pack/recipes.json`; the legacy file is retained but ignored.

`stations` may contain `CustomCrafting`, `Alchemy`, `Cooking`, `Joinery`,
`Tailoring`, `Baking`, `Blacksmithing`, and/or `Smelting`. Joinery, Tailoring
and Baking use Village Workshops furniture; Blacksmithing uses the native
Metalworking Bench, and Smelting uses the Village Foundry furnace. Each specialist and CustomCrafting accept up to
ten distinct ingredient types and let each type
have its own quantity. Alchemy and Cooking retain one item per UI field, so
their total ingredient amounts may not exceed four and three, respectively.

Recipes with the same ingredient multiset in the same station are ambiguous,
so the editor blocks them and the runtime keeps the first valid definition. A
recipe may use at most ten distinct ingredient types. The editor currently
allows a quantity of 1-999 for each type.

The same quantity and station rules are enforced when loading hand-written
JSON packs. Invalid recipes are skipped with a logged explanation. Every
selected station must fit the recipe; unsupported numeric station values,
invalid quantities and work times are rejected. Ingredient names are plain
display names; quality prefixes apply only to results. Repeated ingredient
rows are combined, with a maximum combined quantity of 999 per item type.

Saving replaces a pack atomically and retains its previous contents in
`recipes.json.bak`. The editor prompts before discarding unsaved changes.

On Save, the folder follows the **Pack ID**, with `.recipe.pack` appended only
if the ID does not already end with it. Changing only the display name changes
the menu label, not the folder. Existing folders left under an old/default name
are corrected the next time that pack is saved; nothing is renamed on startup.
To repair one, select the existing pack, check its Pack ID, then save it.

Pack IDs used by the editor must contain only letters, numbers, dots,
underscores, and hyphens; trailing dots and Windows device names are rejected.
Renaming moves the whole folder, including backups and companion files. It
never merges into or overwrites another folder, and a failed write rolls the
rename back. External JSON edits are detected before saving. Linked folders
and folders containing other JSON documents cannot be renamed automatically;
keep each recipe pack in a dedicated folder.

## Build

```powershell
dotnet build -c Release
```

The DLL is written to `bin/Release/CustomCraftingRecipes.dll`.

## Pack-folder fix: 1.3.1

- Saving a changed Pack ID now renames the existing folder, including
  case-only changes, and refreshes the editor's saved path.
- Saving also repairs old/default folder names without changing recipe
  contents or the pack's existing ID.
- Required `.recipe.pack` suffixes are not duplicated.
- Refuses occupied destinations and external edits; failed saves preserve
  the original files and report a recovery location if rollback is blocked.
- 139 automated regression checks pass, including 42 new rename/save checks.

## Fixes in 1.2.2

Crafting result previews now receive a temporary inventory before the game
formats their names or descriptions. This fixes the "does not have an
inventory assigned" error for outputs such as custom seed bags. Previewing
does not add items to the player's inventory or run pickup callbacks; normal
inventory ownership is assigned when crafting delivers the result. The fix
also covers configured Alchemy/Cooking results and native Cooking previews.

Run the inventory ownership regression checks with:

```powershell
dotnet run --project Tests/RegressionTests.csproj -c Release
```

## Audit update: 1.3.0

- Checked crafting delivery for CustomCrafting, Cooking, and Alchemy: verify
  selected item instances at completion, account for space freed by ingredients,
  and restore ingredients if output insertion fails.
- Result creation failures produce a non-craftable message instead of a null
  preview crash. The 1.2.2 seed-bag preview fix remains included.
- One shared validation implementation for editor and runtime; ten-slot native
  metadata and editor labels now agree with the custom screen.
- Indexed recipe matching, cached previews and inventory counts, and a shared
  item catalog that notices custom-item additions, replacements, and renames.
- Large item browsers render only visible rows. Long result descriptions have
  a dedicated scroll area so the Craft button remains accessible.
- CustomCrafting releases its input block and subscriptions when closed,
  disabled, destroyed, or moved between scenes. Plugin patches and menu
  registration remain active for the process lifetime.

See [AUDIT.md](AUDIT.md) for findings, test coverage, benchmark results, and the
remaining in-game verification steps.

## Credits

Created by **Saelac and ChatGPT**.
