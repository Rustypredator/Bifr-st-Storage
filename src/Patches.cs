using HarmonyLib;

namespace BifrostStorage
{
    [HarmonyPatch]
    internal static class Patches
    {
        // Answers to our chest claims are consumed here instead of opening the chest window.
        [HarmonyPrefix, HarmonyPatch(typeof(Container), nameof(Container.RPC_OpenResponse))]
        private static bool Container_RPC_OpenResponse(Container __instance, bool granted)
        {
            return !NetworkSession.HandleOpenResponse(__instance, granted);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(InventoryGui), nameof(InventoryGui.Update))]
        private static void InventoryGui_Update()
        {
            if (NetworkSession.Active) StorageUI.Instance?.Update();
        }

        [HarmonyPostfix, HarmonyPatch(typeof(InventoryGui), nameof(InventoryGui.Hide))]
        private static void InventoryGui_Hide()
        {
            NetworkSession.Close();
        }

        // Opening a normal chest while the terminal is open closes the terminal.
        // Opening the plain inventory hides the chest panel at once: the game only hides it in its next update, and
        // Hide() leaves it active, so for a few frames the last opened chest would flash up (a game quirk).
        [HarmonyPostfix, HarmonyPatch(typeof(InventoryGui), nameof(InventoryGui.Show))]
        private static void InventoryGui_Show(InventoryGui __instance, Container container)
        {
            if (container != null) NetworkSession.Close();
            else if (__instance.m_container) __instance.m_container.gameObject.SetActive(false);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(InventoryGui), nameof(InventoryGui.OnDestroy))]
        private static void InventoryGui_OnDestroy()
        {
            NetworkSession.Close();
        }

        // Ctrl+click in the inventory stores the stack instead of dropping it on the ground (no chest is open).
        [HarmonyPrefix, HarmonyPatch(typeof(InventoryGui), nameof(InventoryGui.OnSelectedItem))]
        private static bool InventoryGui_OnSelectedItem(InventoryGui __instance, InventoryGrid grid, ItemDrop.ItemData item, InventoryGrid.Modifier mod)
        {
            if (!NetworkSession.Active || __instance.m_currentContainer != null) return true;
            if (grid != __instance.m_playerGrid || __instance.m_dragGo || item == null) return true;
            if (mod != InventoryGrid.Modifier.Move) return true;

            Player player = Player.m_localPlayer;
            if (player == null || player.IsTeleporting() || item.m_shared.m_questItem) return false;
            NetworkSession.StoreFromPlayer(item, item.m_stack, unequip: true);
            return false;
        }

        // Chest sizes follow the (server-synced) tier config when a chest loads, not the values at game start.
        [HarmonyPrefix, HarmonyPatch(typeof(Container), nameof(Container.Awake))]
        private static void Container_Awake(Container __instance)
        {
            NetworkChest chest = __instance.GetComponent<NetworkChest>();
            Plugin.ChestTier tier = chest ? Plugin.TierOf(chest.Tier) : null;
            if (tier == null) return;
            __instance.m_width = tier.Columns.Value;
            __instance.m_height = tier.Rows.Value;
        }

        // The filter key while looking at a network chest opens its filter dialog.
        [HarmonyPostfix, HarmonyPatch(typeof(Player), nameof(Player.Update))]
        private static void Player_Update(Player __instance)
        {
            if (__instance != Player.m_localPlayer || FilterDialog.IsOpen || !__instance.TakeInput()) return;
            if (!Plugin.FilterKey.Value.IsDown()) return;
            UnityEngine.GameObject hover = __instance.GetHoverObject();
            NetworkChest chest = hover ? hover.GetComponentInParent<NetworkChest>() : null;
            if (!chest) return;
            if (!Plugin.Routing.Value)
                __instance.Message(MessageHud.MessageType.Center, "$sn_routing_disabled");
            else if (!chest.CanEditFilter())
                __instance.Message(MessageHud.MessageType.Center, "$piece_noaccess");
            else
                FilterDialog.Open(chest);
        }

        // Escape closes the filter dialog, not the dialog and then the game menu.
        [HarmonyPrefix, HarmonyPatch(typeof(Menu), nameof(Menu.Update))]
        private static bool Menu_Update() => !FilterDialog.BlocksMenu;

        // Network chests and terminals tell in their hover text whether (and how) they are connected.
        [HarmonyPostfix, HarmonyPatch(typeof(Container), nameof(Container.GetHoverText))]
        private static void Container_GetHoverText(Container __instance, ref string __result)
        {
            NetworkChest chest = __instance.GetComponent<NetworkChest>();
            if (chest) __result += "\n" + chest.HoverInfo();
        }

        // Placing a terminal shows its future range; placing a terminal or network chest shows the ranges of
        // terminals nearby, like crafting stations show theirs while building.
        [HarmonyPostfix, HarmonyPatch(typeof(Player), nameof(Player.UpdatePlacementGhost))]
        private static void Player_UpdatePlacementGhost(Player __instance)
        {
            UnityEngine.GameObject ghost = __instance.m_placementGhost;
            if (!ghost || !ghost.activeSelf || __instance != Player.m_localPlayer) return;
            NetworkTerminal terminal = ghost.GetComponent<NetworkTerminal>();
            if (terminal) terminal.ShowMarker();
            if (terminal || ghost.GetComponent<NetworkChest>())
                NetworkTerminal.ShowMarkersNear(ghost.transform.position, Plugin.Range.Value * 2.5f);
        }

        // While typing in the search field or choosing an amount, game hotkeys (E, Tab, Esc, 1-8 ...) must not fire;
        // the inventory's own Esc/E handling is skipped too, so the amount dialog handles those keys itself.
        [HarmonyPostfix, HarmonyPatch(typeof(Chat), nameof(Chat.HasFocus))]
        private static void Chat_HasFocus(ref bool __result)
        {
            if (StorageUI.TypingOrDialog || FilterDialog.IsOpen) __result = true;
        }
    }
}
