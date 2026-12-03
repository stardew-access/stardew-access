using stardew_access.Utils;
using StardewValley;
using StardewValley.Locations;
using StardewValley.Menus;
using StardewValley.TokenizableStrings;
using stardew_access.Translation;
using HarmonyLib;

namespace stardew_access.Patches;

internal class JunimoNoteMenuPatch : IPatch
{
    private enum BundleSection
    {
        None,
        Inventory,
        Required,
        Deposit
    }

    internal static bool firstTimeInMenu = true;
    internal static bool isUsingCustomKeyBinds = false;
    private static bool _announcedBundlePage = false;
    private static BundleSection _lastSection = BundleSection.None;

    internal static int currentIngredientListItem = -1,
        currentIngredientInputSlot = -1,
        currentInventorySlot = -1;

    public void Apply(Harmony harmony)
    {
        harmony.Patch(
            original: AccessTools.DeclaredMethod(typeof(JunimoNoteMenu), "draw"),
            postfix: new HarmonyMethod(typeof(JunimoNoteMenuPatch), nameof(JunimoNoteMenuPatch.DrawPatch))
        );

        harmony.Patch(
            original: AccessTools.Method(typeof(JunimoNoteMenu), "setUpBundleSpecificPage"),
            postfix: new HarmonyMethod(typeof(JunimoNoteMenuPatch), nameof(JunimoNoteMenuPatch.SetUpBundleSpecificPagePatch))
        );

        harmony.Patch(
            original: AccessTools.DeclaredMethod(typeof(JunimoNoteMenu), nameof(JunimoNoteMenu.IsAutomaticSnapValid)),
            postfix: new HarmonyMethod(typeof(JunimoNoteMenuPatch), nameof(JunimoNoteMenuPatch.IsAutomaticSnapValidPatch))
        );
    }

    /// <summary>
    /// The required items and the deposit slots are laid out in up to two centered rows, and the
    /// game moves between them with automatic snapping (to the nearest component in that
    /// direction). When the rows are uneven, moving right off the end of the shorter row lands on
    /// the other row, and moving down or up is a tie between two slots that the game breaks by
    /// list order. This narrows automatic snapping inside those two grids so that left and right
    /// stay in the row, and up and down always go to the same slot.
    /// </summary>
    private static void IsAutomaticSnapValidPatch(
        JunimoNoteMenu __instance,
        int direction,
        ClickableComponent a,
        ClickableComponent b,
        ref bool __result
    )
    {
        try
        {
            // While part of a stack is being donated, the game limits where the cursor can go: keep its rules.
            if (!__result || !__instance.specificBundlePage || __instance.currentPartialIngredientDescriptionIndex >= 0)
                return;

            if (!IsInBundleGrid(__instance, a) || !IsInBundleGrid(__instance, b))
                return;

            __result = direction is 1 or 3
                ? a.bounds.Y == b.bounds.Y
                : ReferenceEquals(b, GetVerticalSnapTarget(__instance, a, movingDown: direction == 2));
        }
        catch (Exception e)
        {
            Log.Error($"An error occurred in Junimo Note Menu IsAutomaticSnapValid patch:\n{e.Message}\n{e.StackTrace}");
        }
    }

    private static bool IsInBundleGrid(JunimoNoteMenu menu, ClickableComponent component)
        => component is ClickableTextureComponent textureComponent
           && (menu.ingredientList.Contains(textureComponent) || menu.ingredientSlots.Contains(textureComponent));

    /// <summary>
    /// The slot in the nearest row above or below, closest horizontally. In uneven rows a slot sits
    /// between two slots of the other row; then moving down takes the right one and moving up the
    /// left one, so moving down and back up returns to where you started.
    /// </summary>
    private static ClickableComponent? GetVerticalSnapTarget(JunimoNoteMenu menu, ClickableComponent from, bool movingDown)
    {
        List<ClickableTextureComponent> candidates = menu.ingredientList
            .Concat(menu.ingredientSlots)
            .Where(c => c.visible && (movingDown ? c.bounds.Y > from.bounds.Y : c.bounds.Y < from.bounds.Y))
            .ToList();
        if (candidates.Count == 0)
            return null;

        int rowY = movingDown ? candidates.Min(c => c.bounds.Y) : candidates.Max(c => c.bounds.Y);
        return candidates
            .Where(c => c.bounds.Y == rowY)
            // Distances within a few pixels of each other count as a tie, in case of rounding in the layout.
            .OrderBy(c => Math.Abs(c.bounds.Center.X - from.bounds.Center.X) / 8)
            .ThenBy(c => movingDown ? -c.bounds.X : c.bounds.X)
            .First();
    }

    /// <summary>
    /// Makes keyboard and gamepad navigation on a bundle page predictable. The game leaves these
    /// edges on automatic snapping, which moves the cursor to whatever component is nearest:
    /// down from the bottom of the inventory lands on a deposit slot, and up or left from the
    /// required items lands somewhere in the middle of the inventory.
    /// </summary>
    private static void SetUpBundleSpecificPagePatch(JunimoNoteMenu __instance)
    {
        try
        {
            if (!Game1.options.SnappyMenus || __instance.inventory == null)
                return;

            // -1 is a neighbor that doesn't exist, so the cursor stays where it is.
            foreach (ClickableComponent slot in __instance.inventory.GetBorder(InventoryMenu.BorderSide.Bottom))
            {
                if (slot.downNeighborID == -99998)
                    slot.downNeighborID = -1;
            }

            List<ClickableTextureComponent> ingredients = __instance.ingredientList;
            if (ingredients.Count == 0)
                return;

            // Leaving the required items to the left goes to the inventory's top right slot.
            ClickableComponent? inventoryTopRight = __instance.inventory.inventory
                .Where(slot => slot.visible)
                .OrderBy(slot => slot.bounds.Y)
                .ThenByDescending(slot => slot.bounds.X)
                .FirstOrDefault();

            int topRowY = ingredients.Min(ingredient => ingredient.bounds.Y);
            foreach (ClickableTextureComponent ingredient in ingredients)
            {
                if (ingredient.bounds.Y == topRowY)
                {
                    ingredient.upNeighborID = -1;
                    ingredient.upNeighborImmutable = true;
                }

                bool isLeftmostInRow = ingredients.All(other =>
                    other.bounds.Y != ingredient.bounds.Y || other.bounds.X >= ingredient.bounds.X);
                if (isLeftmostInRow && inventoryTopRight != null)
                {
                    ingredient.leftNeighborID = inventoryTopRight.myID;
                    ingredient.leftNeighborImmutable = true;
                }
            }
        }
        catch (Exception e)
        {
            Log.Error($"An error occurred in Junimo Note Menu setUpBundleSpecificPage patch:\n{e.Message}\n{e.StackTrace}");
        }
    }

    private static void DrawPatch(
        JunimoNoteMenu __instance,
        bool ___specificBundlePage,
        int ___whichArea,
        Bundle ___currentPageBundle
    )
    {
        try
        {
            int x = Game1.getMouseX(true),
                y = Game1.getMouseY(true); // Mouse x and y position

            if (NarrateJunimoArea(__instance, ___specificBundlePage, ___whichArea, x, y))
            {
                return;
            }

            NarrateBundlePage(__instance, ___specificBundlePage, ___currentPageBundle, x, y);
        }
        catch (Exception e)
        {
            Log.Error($"An error occurred in Junimo Note Menu patch:\n{e.Message}\n{e.StackTrace}");
        }
    }

    private static bool NarrateJunimoArea(
        JunimoNoteMenu __instance,
        bool ___specificBundlePage,
        int ___whichArea,
        int x,
        int y
    )
    {
        if (___specificBundlePage)
            return false;

        currentIngredientListItem = -1;
        isUsingCustomKeyBinds = false;
        _announcedBundlePage = false;
        _lastSection = BundleSection.None;

        string areaName = __instance.scrambledText
            ? CommunityCenter.getAreaEnglishDisplayNameFromNumber(___whichArea)
            : CommunityCenter.getAreaDisplayNameFromNumber(___whichArea);
        string reward = __instance.getRewardNameForArea(___whichArea);

        if (__instance.scrambledText)
        {
            MainClass.ScreenReader.TranslateAndSayWithMenuChecker("menu-junimo_note-scrambled_text", true);
            return true;
        }

        if (firstTimeInMenu)
        {
            firstTimeInMenu = false;
            MainClass.ScreenReader.MenuPrefixNoQueryText = Translator.Instance.Translate(
                "menu-junimo_note-current_area_info-prefix",
                new { area_name = areaName, completion_reward = reward },
                TranslationCategory.Menu
            );
        }

        string translationKey = "";
        object? translationToken = null;

        if (__instance.presentButton != null && __instance.presentButton.containsPoint(x, y))
        {
            translationKey = "menu-junimo_note-collect_rewards";
        }
        else if (__instance.fromGameMenu && __instance.areaNextButton.visible
                                         && __instance.areaNextButton.containsPoint(x, y)
                )
        {
            translationKey = "menu-junimo_note-next_area_button";
        }
        else if (__instance.fromGameMenu && __instance.areaBackButton.visible
                                         && __instance.areaBackButton.containsPoint(x, y)
                )
        {
            translationKey = "menu-junimo_note-previous_area_button";
        }
        else
        {
            for (int i = 0; i < __instance.bundles.Count; i++)
            {
                if (!__instance.bundles[i].containsPoint(x, y))
                    continue;

                translationKey = "menu-junimo_note-bundle_open_button";
                // Use localized display name (label), not the internal English name.
                translationToken = new { bundle_name = GetBundleDisplayName(__instance.bundles[i]) };
                break;
            }
        }

        if (string.IsNullOrWhiteSpace(translationKey))
            return false;

        MainClass.ScreenReader.TranslateAndSayWithMenuChecker(translationKey, true, translationToken);
        return true;
    }

    private static void NarrateBundlePage(
        JunimoNoteMenu __instance,
        bool ___specificBundlePage,
        Bundle ___currentPageBundle,
        int x,
        int y
    )
    {
        if (!___specificBundlePage)
            return;

        if (!_announcedBundlePage)
        {
            _announcedBundlePage = true;
            string bundleName = Translator.Instance.Translate(
                "menu-junimo_note-bundle_open_button",
                new { bundle_name = GetBundleDisplayName(___currentPageBundle) },
                TranslationCategory.Menu
            );
            string layoutInfo = Translator.Instance.Translate(
                "menu-junimo_note-bundle_layout_info",
                TranslationCategory.Menu
            );
            MainClass.ScreenReader.MenuPrefixNoQueryText = $"{bundleName}, {layoutInfo}, ";
        }

        // The legacy keys only move the cursor. The element under the cursor is then
        // narrated by NarrateBundlePageHover below, so every element is spoken from one place
        // and is never read twice.
        if (HandleLegacyKeys(__instance, ___currentPageBundle, x, y))
            return;

        NarrateBundlePageHover(__instance, ___currentPageBundle, x, y);
    }

    /// <returns>true if a legacy key moved the cursor this frame.</returns>
    private static bool HandleLegacyKeys(JunimoNoteMenu __instance, Bundle ___currentPageBundle, int x, int y)
    {
        if (isUsingCustomKeyBinds)
            return false;

        bool isLeftShiftPressed =
            Game1.input.GetKeyboardState().IsKeyDown(Microsoft.Xna.Framework.Input.Keys.LeftShift);

        ClickableComponent? target = null;
        BundleSection targetSection = BundleSection.None;

        if (MainClass.Config.BundleMenuIngredientsKey.JustPressed())
        {
            target = CycleThroughIngredientList(__instance, ___currentPageBundle, isLeftShiftPressed);
            targetSection = BundleSection.Required;
        }
        else if (MainClass.Config.BundleMenuIngredientsInputSlotKey.JustPressed())
        {
            target = CycleThroughInputSlots(__instance, isLeftShiftPressed);
            targetSection = BundleSection.Deposit;
        }
        else if (MainClass.Config.BundleMenuInventoryItemsKey.JustPressed())
        {
            target = CycleThroughInventorySlots(__instance, isLeftShiftPressed);
            targetSection = BundleSection.Inventory;
        }
        else if (MainClass.Config.BundleMenuBackButtonKey.JustPressed()
                 && __instance.backButton != null && !__instance.backButton.containsPoint(x, y))
        {
            target = __instance.backButton;
        }
        else if (MainClass.Config.BundleMenuPurchaseButtonKey.JustPressed()
                 && __instance.purchaseButton != null && !__instance.purchaseButton.containsPoint(x, y))
        {
            target = __instance.purchaseButton;
        }

        if (target == null)
            return false;

        isUsingCustomKeyBinds = true;
        Task.Delay(200).ContinueWith(_ => { isUsingCustomKeyBinds = false; });

        // The key already tells the player which section they jumped to, so don't announce it.
        _lastSection = targetSection;
        // Re-read the element even if the cursor was already on it.
        MainClass.ScreenReader.PrevMenuQueryText = "";
        target.snapMouseCursorToCenter();
        return true;
    }

    private static void NarrateBundlePageHover(
        JunimoNoteMenu __instance,
        Bundle ___currentPageBundle,
        int x,
        int y
    )
    {
        if (__instance.backButton != null && __instance.backButton.containsPoint(x, y))
        {
            EnterSection(BundleSection.None);
            MainClass.ScreenReader.TranslateAndSayWithMenuChecker("menu-junimo_note-back_button", true);
            return;
        }

        if (__instance.purchaseButton != null && __instance.purchaseButton.containsPoint(x, y))
        {
            EnterSection(BundleSection.None);
            MainClass.ScreenReader.TranslateAndSayWithMenuChecker("menu-junimo_note-purchase_button", true);
            return;
        }

        for (int i = 0; i < __instance.ingredientList.Count; i++)
        {
            if (!__instance.ingredientList[i].containsPoint(x, y))
                continue;

            EnterSection(BundleSection.Required);
            NarrateRequiredIngredient(___currentPageBundle, __instance.ingredientList[i], i);
            return;
        }

        for (int i = 0; i < __instance.ingredientSlots.Count; i++)
        {
            if (!__instance.ingredientSlots[i].containsPoint(x, y))
                continue;

            EnterSection(BundleSection.Deposit);
            NarrateDepositSlot(__instance.ingredientSlots[i], i);
            return;
        }

        if (__instance.inventory == null
            || ___currentPageBundle.complete
            || ___currentPageBundle.completionTimer > 0
            || !IsHoveringInventorySlot(__instance.inventory, x, y))
            return;

        EnterSection(BundleSection.Inventory);
        // Same narration as the museum and field office: "Donatable" leads for items the bundle accepts.
        string donatablePrefix = Translator.Instance.Translate(
            "menu-donation_common-donatable_item_in_inventory-prefix",
            new { content = "" },
            TranslationCategory.Menu
        );
        InventoryUtils.NarrateHoveredSlot(__instance.inventory, highlightedItemPrefix: donatablePrefix,
            hoverX: x, hoverY: y);
    }

    private static void NarrateRequiredIngredient(
        Bundle currentPageBundle,
        ClickableTextureComponent ingredient,
        int index
    )
    {
        if (index >= currentPageBundle.ingredients.Count)
            return;

        BundleIngredientDescription description = currentPageBundle.ingredients[index];
        string toSpeak;

        if (description.completed)
        {
            string name = ingredient.item?.DisplayName ?? ingredient.hoverText ?? "";
            toSpeak = Translator.Instance.Translate(
                "menu-bundle-completed-prefix",
                new { content = name },
                TranslationCategory.Menu
            );
        }
        else
        {
            Item item = ingredient.item ?? CreateIngredientItem(description);
            toSpeak = $"{InventoryUtils.GetPluralNameOfItem(item)}, {InventoryUtils.GetQualityFromIndex(description.quality)}";
        }

        MainClass.ScreenReader.SayWithMenuChecker(toSpeak, true, $"required:{index}:{toSpeak}");
    }

    private static void NarrateDepositSlot(ClickableTextureComponent slot, int index)
    {
        string toSpeak = slot.item == null
            ? Translator.Instance.Translate(
                "menu-junimo_note-deposit_slot_empty",
                new { index = index + 1 },
                TranslationCategory.Menu
            )
            : Translator.Instance.Translate(
                "menu-junimo_note-deposit_slot_filled",
                new { index = index + 1, item_name = slot.item.DisplayName },
                TranslationCategory.Menu
            );

        MainClass.ScreenReader.SayWithMenuChecker(toSpeak, true, $"deposit:{index}:{toSpeak}");
    }

    private static bool IsHoveringInventorySlot(InventoryMenu inventoryMenu, int x, int y)
        => inventoryMenu.inventory.Any(slot => slot.visible && slot.containsPoint(x, y));

    /// <summary>
    /// Speaks the section's name before the next element when the cursor moves into a
    /// different section (inventory, required items, deposit slots). Within a section,
    /// nothing extra is said.
    /// </summary>
    private static void EnterSection(BundleSection section)
    {
        if (_lastSection == section)
            return;

        _lastSection = section;
        string sectionKey = section switch
        {
            BundleSection.Inventory => "menu-junimo_note-section_inventory",
            BundleSection.Required => "menu-junimo_note-section_required",
            BundleSection.Deposit => "menu-junimo_note-section_deposit",
            _ => ""
        };

        if (string.IsNullOrWhiteSpace(sectionKey))
            return;

        string sectionName = Translator.Instance.Translate(sectionKey, TranslationCategory.Menu);
        // Appended, so the bundle name spoken on opening the page is kept in front of it.
        MainClass.ScreenReader.MenuPrefixNoQueryText += $"{sectionName}, ";
    }

    private static Item CreateIngredientItem(BundleIngredientDescription description)
    {
        string representativeItemId = JunimoNoteMenu.GetRepresentativeItemId(description);
        return description.preservesId == null
            ? ItemRegistry.Create(representativeItemId, description.stack, description.quality)
            : Utility.CreateFlavoredItem(representativeItemId, description.preservesId, description.quality,
                description.stack);
    }

    private static string GetBundleDisplayName(Bundle bundle)
    {
        string displayName = string.IsNullOrWhiteSpace(bundle.label) ? bundle.name : bundle.label;
        return TokenParser.ParseText(displayName) ?? displayName;
    }

    private static int CycleIndex(int current, int count, bool backwards)
    {
        int next = current + (backwards ? -1 : 1);
        if (next >= count) return backwards ? count - 1 : 0;
        if (next < 0) return backwards ? count - 1 : 0;
        return next;
    }

    private static ClickableComponent? CycleThroughIngredientList(
        JunimoNoteMenu __instance,
        Bundle ___currentPageBundle,
        bool isLeftShiftPressed
    )
    {
        int count = Math.Min(___currentPageBundle.ingredients.Count, __instance.ingredientList.Count);
        if (count <= 0)
            return null;

        currentIngredientListItem = CycleIndex(currentIngredientListItem, count, isLeftShiftPressed);
        return __instance.ingredientList[currentIngredientListItem];
    }

    private static ClickableComponent? CycleThroughInputSlots(JunimoNoteMenu __instance, bool isLeftShiftPressed)
    {
        if (__instance.ingredientSlots.Count <= 0)
            return null;

        currentIngredientInputSlot = CycleIndex(currentIngredientInputSlot, __instance.ingredientSlots.Count,
            isLeftShiftPressed);
        return __instance.ingredientSlots[currentIngredientInputSlot];
    }

    private static ClickableComponent? CycleThroughInventorySlots(JunimoNoteMenu __instance, bool isLeftShiftPressed)
    {
        if (__instance.inventory == null || __instance.inventory.actualInventory.Count <= 0)
            return null;

        int count = Math.Min(__instance.inventory.actualInventory.Count, __instance.inventory.inventory.Count);
        currentInventorySlot = CycleIndex(currentInventorySlot, count, isLeftShiftPressed);
        return __instance.inventory.inventory[currentInventorySlot];
    }

    internal static void Cleanup()
    {
        currentIngredientListItem = -1;
        currentIngredientInputSlot = -1;
        currentInventorySlot = -1;
        firstTimeInMenu = true;
        _announcedBundlePage = false;
        _lastSection = BundleSection.None;
    }
}
