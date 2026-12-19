using System.Linq;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using Jotunn.Configs;
using Jotunn.Entities;
using Jotunn.Managers;
using Jotunn.Utils;
using UnityEngine;

namespace BifrostStorage
{
    [BepInPlugin(Guid, Name, Version)]
    [BepInDependency(Jotunn.Main.ModGuid)]
    [BepInDependency(Eaqs.Guid, BepInDependency.DependencyFlags.SoftDependency)]
    [NetworkCompatibility(CompatibilityLevel.EveryoneMustHaveMod, VersionStrictness.Minor)]
    [SynchronizationMode(AdminOnlyStrictness.IfOnServer)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "info.rusty.bifrost";
        public const string Name = "Bifröst Storage";
        public const string Version = BuildInfo.Version;

        public const string TerminalPrefab = "sn_terminal";
        public const string ChestPrefab = "sn_chest";

        internal static Plugin Instance;
        internal static BepInEx.Logging.ManualLogSource Log;

        // Synced from the server (admin only)
        internal static ConfigEntry<float> Range;
        internal static ConfigEntry<float> CloseDistance;
        internal static ConfigEntry<bool> Routing;

        // Local
        internal static ConfigEntry<int> Columns;
        internal static ConfigEntry<int> VisibleRows;
        internal static ConfigEntry<Vector2> PanelOffset;
        internal static ConfigEntry<KeyboardShortcut> DragKey;
        internal static ConfigEntry<KeyboardShortcut> FilterKey;
        internal static ConfigEntry<Color> RangeColor;
        internal static ConfigEntry<StorageUI.SortMode> Sort;
        internal static ConfigEntry<bool> StoreAllKeepsHotbar;
        internal static ConfigEntry<bool> StackIncludesHotbar;
        internal static ConfigEntry<bool> TimingLog;

        private Harmony _harmony;

        private void Awake()
        {
            Instance = this;
            Log = Logger;
            BindConfig();
            AddLocalization();
            PrefabManager.OnVanillaPrefabsAvailable += AddPieces;
            _harmony = new Harmony(Guid);
            _harmony.PatchAll(typeof(Plugin).Assembly);
        }

        private void OnDestroy()
        {
            _harmony?.UnpatchSelf();
        }

        private void BindConfig()
        {
            ConfigurationManagerAttributes Admin() => new ConfigurationManagerAttributes { IsAdminOnly = true };

            Range = Config.Bind("1 - Network", "Range", 20f,
                new ConfigDescription("Network chests within this radius (metres) of a terminal belong to its network. (Synced from server)",
                    new AcceptableValueRange<float>(4f, 64f), Admin()));
            CloseDistance = Config.Bind("1 - Network", "CloseDistance", 6f,
                new ConfigDescription("The terminal window closes when you walk further than this from the terminal. (Synced from server)",
                    new AcceptableValueRange<float>(2f, 20f), Admin()));
            BindChestTiers(Admin);

            Routing = Config.Bind("5 - Routing", "Enabled", false,
                new ConfigDescription("Optional. Lets network chests get a filter (filter key on the chest): such a chest only receives " +
                    "items from the terminal that it already holds, or the items selected for it, and gets them first. " +
                    "Off: all chests are equal. (Synced from server)",
                    null, Admin()));
            FilterKey = Config.Bind("5 - Routing", "FilterKey", new KeyboardShortcut(KeyCode.BackQuote),
                "Look at a network chest and press this key to open its filter dialog. Default: the key left of 1 " +
                "(^ on German keyboards, ` on US keyboards).");

            Columns = Config.Bind("2 - Display", "Columns", 10,
                new ConfigDescription("Item columns in the terminal window.", new AcceptableValueRange<int>(8, 16)));
            VisibleRows = Config.Bind("2 - Display", "VisibleRows", 6,
                new ConfigDescription("Item rows visible without scrolling.", new AcceptableValueRange<int>(5, 12)));
            PanelOffset = Config.Bind("2 - Display", "Offset", Vector2.zero,
                "Moves the terminal window (x right, y up) from its automatic place right of the inventory. " +
                "Drag the window while holding the drag key to change it in-game.");
            DragKey = Config.Bind("2 - Display", "DragKey", new KeyboardShortcut(KeyCode.LeftAlt),
                "Hold this key and drag the terminal window to move it.");
            RangeColor = Config.Bind("2 - Display", "RangeColor", new Color(0.35f, 0.75f, 1f, 1f),
                "Colour of the terminal's range circle (crafting stations keep their white circle).");
            Sort = Config.Bind("2 - Display", "SortMode", StorageUI.SortMode.Type,
                "Order of the items in the terminal window. The sort button in the window cycles through the modes.");

            StoreAllKeepsHotbar = Config.Bind("3 - Store", "StoreAllKeepsHotbar", true,
                "'Store all' leaves the hotbar (first inventory row) alone.");
            StackIncludesHotbar = Config.Bind("3 - Store", "StackIncludesHotbar", true,
                "'Stack' (and holding the use key on the terminal) also stacks items from the hotbar, like the game's own 'Place stacks'.");

            TimingLog = Config.Bind("9 - Debug", "TimingLog", true,
                "Log how long opening the terminal and rebuilding the item list take (BepInEx/LogOutput.log).");

            Columns.SettingChanged += (_, __) => StorageUI.Instance?.Rebuild();
            VisibleRows.SettingChanged += (_, __) => StorageUI.Instance?.Rebuild();
            PanelOffset.SettingChanged += (_, __) => StorageUI.Instance?.Reposition();
            Sort.SettingChanged += (_, __) => StorageUI.Instance?.OnSortChanged();
        }

        private void BindChestTiers(System.Func<ConfigurationManagerAttributes> admin)
        {
            const string sizeNote = " Applies to chests loaded after the change. Shrinking a chest can hide items outside the new size. (Synced from server)";
            const string costNote = " Item prefab names, e.g. FineWood:10,Iron:2. Takes effect after a restart. (Synced from server)";

            // Tier 1 keeps its original keys and prefab so existing chests and configs stay valid.
            ChestTiers.Add(new ChestTier
            {
                Index = 0, Prefab = ChestPrefab, BasePrefab = "piece_chest", Token = "$sn_chest",
                Columns = Config.Bind("1 - Network", "ChestColumns", 8, new ConfigDescription("Columns of a network chest." + sizeNote,
                    new AcceptableValueRange<int>(3, 8), admin())),
                Rows = Config.Bind("1 - Network", "ChestRows", 4, new ConfigDescription("Rows of a network chest." + sizeNote,
                    new AcceptableValueRange<int>(2, 12), admin())),
                Cost = Config.Bind("4 - Chest tiers", "ChestCost", "FineWood:10,Iron:2,Eitr:1",
                    new ConfigDescription("Build cost of the network chest." + costNote, null, admin())),
            });
            ChestTiers.Add(new ChestTier
            {
                Index = 1, Prefab = "sn_chest_large", BasePrefab = "piece_chest_private", ScaleToMatch = "piece_chest", Token = "$sn_chest_large",
                Enabled = Config.Bind("4 - Chest tiers", "LargeChestEnabled", true, new ConfigDescription(
                    "Large network chest in the hammer menu. Built chests stay when disabled. Takes effect after a restart. (Synced from server)", null, admin())),
                Columns = Config.Bind("4 - Chest tiers", "LargeChestColumns", 8, new ConfigDescription("Columns of the large network chest." + sizeNote,
                    new AcceptableValueRange<int>(3, 8), admin())),
                Rows = Config.Bind("4 - Chest tiers", "LargeChestRows", 6, new ConfigDescription("Rows of the large network chest." + sizeNote,
                    new AcceptableValueRange<int>(2, 12), admin())),
                Cost = Config.Bind("4 - Chest tiers", "LargeChestCost", "FineWood:10,BlackMetal:4,Eitr:2",
                    new ConfigDescription("Build cost of the large network chest." + costNote, null, admin())),
            });
            ChestTiers.Add(new ChestTier
            {
                Index = 2, Prefab = "sn_chest_huge", BasePrefab = "piece_chest_blackmetal", Token = "$sn_chest_huge",
                Enabled = Config.Bind("4 - Chest tiers", "HugeChestEnabled", true, new ConfigDescription(
                    "Huge network chest in the hammer menu. Built chests stay when disabled. Takes effect after a restart. (Synced from server)", null, admin())),
                Columns = Config.Bind("4 - Chest tiers", "HugeChestColumns", 8, new ConfigDescription("Columns of the huge network chest." + sizeNote,
                    new AcceptableValueRange<int>(3, 8), admin())),
                Rows = Config.Bind("4 - Chest tiers", "HugeChestRows", 8, new ConfigDescription("Rows of the huge network chest." + sizeNote,
                    new AcceptableValueRange<int>(2, 12), admin())),
                Cost = Config.Bind("4 - Chest tiers", "HugeChestCost", "YggdrasilWood:10,BlackMetal:6,Eitr:4",
                    new ConfigDescription("Build cost of the huge network chest." + costNote, null, admin())),
            });
        }

        private void AddPieces()
        {
            PrefabManager.OnVanillaPrefabsAvailable -= AddPieces;

            var terminalCfg = new PieceConfig
            {
                Name = "$sn_terminal",
                Description = "$sn_terminal_desc",
                PieceTable = PieceTables.Hammer,
                Category = PieceCategories.Misc,
                CraftingStation = CraftingStations.Workbench,
            };
            terminalCfg.AddRequirement(new RequirementConfig("FineWood", 10, 0, true));
            terminalCfg.AddRequirement(new RequirementConfig("Bronze", 2, 0, true));
            terminalCfg.AddRequirement(new RequirementConfig("GreydwarfEye", 5, 0, true));
            // Rune table model (the Galdr table's extension); its extension behaviour is removed.
            string terminalBase = PrefabManager.Instance.GetPrefab("piece_magetable_ext") ? "piece_magetable_ext" : "piece_table_round";
            if (terminalBase != "piece_magetable_ext") Log.LogWarning("Rune table (piece_magetable_ext) not found; terminal uses the round table.");
            var terminal = new CustomPiece(TerminalPrefab, terminalBase, terminalCfg);
            if (terminal.PiecePrefab)
            {
                foreach (StationExtension ext in terminal.PiecePrefab.GetComponentsInChildren<StationExtension>(true))
                    DestroyImmediate(ext);
                terminal.PiecePrefab.AddComponent<NetworkTerminal>();
                var glow = new GameObject("sn_glow");
                glow.transform.SetParent(terminal.PiecePrefab.transform, false);
                glow.transform.localPosition = new Vector3(0f, 1.1f, 0f);
                var light = glow.AddComponent<Light>();
                light.type = LightType.Point;
                light.color = new Color(0.35f, 0.75f, 1f);
                light.range = 3f;
                light.intensity = 1.4f;
                light.shadows = LightShadows.None;
                RangeMarker.AddTo(terminal.PiecePrefab);
                PieceManager.Instance.AddPiece(terminal);
            }
            else
            {
                Log.LogError($"Could not create the terminal piece (base prefab {terminalBase} missing).");
            }

            foreach (ChestTier tier in ChestTiers)
                AddChest(tier);
        }

        /// <summary>
        /// One network chest tier. All tiers are always registered so chests already built keep loading;
        /// a disabled tier only disappears from the hammer menu. Sizes are applied when a chest loads
        /// (Container.Awake patch), so they follow the server's synced values.
        /// </summary>
        internal class ChestTier
        {
            public int Index;
            public string Prefab;
            public string BasePrefab;
            public string Token;
            /// <summary>Scale the model so its footprint matches this vanilla prefab.</summary>
            public string ScaleToMatch;
            public ConfigEntry<bool> Enabled;
            public ConfigEntry<int> Columns;
            public ConfigEntry<int> Rows;
            public ConfigEntry<string> Cost;
        }

        internal static readonly List<ChestTier> ChestTiers = new List<ChestTier>();

        /// <summary>Filter key as shown in hover texts: the key left of 1 is "^" on German, "`" on US keyboards.</summary>
        internal static string FilterKeyLabel()
        {
            KeyboardShortcut k = FilterKey.Value;
            if (k.MainKey == KeyCode.BackQuote && !k.Modifiers.Any()) return "$sn_key_backquote";
            return k.ToString();
        }

        internal static ChestTier TierOf(int index) => index >= 0 && index < ChestTiers.Count ? ChestTiers[index] : null;

        private static void AddChest(ChestTier tier)
        {
            var cfg = new PieceConfig
            {
                Name = tier.Token,
                Description = tier.Token + "_desc",
                PieceTable = PieceTables.Hammer,
                Category = PieceCategories.Misc,
                CraftingStation = CraftingStations.Workbench,
                Enabled = tier.Enabled == null || tier.Enabled.Value,
            };
            foreach (RequirementConfig req in ParseCost(tier.Cost.Value, tier.Prefab))
                cfg.AddRequirement(req);

            var chest = new CustomPiece(tier.Prefab, tier.BasePrefab, cfg);
            if (!chest.PiecePrefab)
            {
                Log.LogError($"Could not create {tier.Prefab} (base prefab {tier.BasePrefab} missing).");
                return;
            }
            var container = chest.PiecePrefab.GetComponent<Container>();
            container.m_name = tier.Token;
            container.m_width = tier.Columns.Value;
            container.m_height = tier.Rows.Value;
            // The personal chest would only open for its builder; network chests are shared and respect wards.
            container.m_privacy = Container.PrivacySetting.Public;
            container.m_checkGuardStone = true;
            if (!string.IsNullOrEmpty(tier.ScaleToMatch)) ScaleToFootprint(chest.PiecePrefab, tier.ScaleToMatch);
            chest.PiecePrefab.AddComponent<NetworkChest>().Tier = tier.Index;
            PieceManager.Instance.AddPiece(chest);
        }

        /// <summary>Uniformly scales a piece so its widest horizontal side equals that of a reference prefab.</summary>
        private static void ScaleToFootprint(GameObject piece, string referenceName)
        {
            GameObject reference = PrefabManager.Instance.GetPrefab(referenceName);
            float own = Footprint(piece), target = reference ? Footprint(reference) : 0f;
            if (own <= 0.01f || target <= 0.01f)
            {
                Log.LogWarning($"{piece.name}: could not measure the model, not scaled.");
                return;
            }
            float factor = Mathf.Clamp(target / own, 0.5f, 3f);
            piece.transform.localScale = piece.transform.localScale * factor;
            Log.LogInfo($"{piece.name} scaled by {factor:F2} to the size of {referenceName}.");
        }

        /// <summary>Widest horizontal extent of all meshes, in the prefab's own space (works on inactive prefabs).</summary>
        private static float Footprint(GameObject go)
        {
            Matrix4x4 toRoot = go.transform.worldToLocalMatrix;
            bool any = false;
            var b = new Bounds();
            foreach (MeshFilter mf in go.GetComponentsInChildren<MeshFilter>(true))
            {
                if (!mf.sharedMesh || mf.GetComponent<Renderer>() == null) continue;
                Bounds mb = mf.sharedMesh.bounds;
                Matrix4x4 m = toRoot * mf.transform.localToWorldMatrix;
                for (int i = 0; i < 8; i++)
                {
                    var corner = new Vector3(i % 2 == 0 ? mb.min.x : mb.max.x, (i / 2) % 2 == 0 ? mb.min.y : mb.max.y, i < 4 ? mb.min.z : mb.max.z);
                    Vector3 p = m.MultiplyPoint3x4(corner);
                    if (!any) { b = new Bounds(p, Vector3.zero); any = true; }
                    else b.Encapsulate(p);
                }
            }
            return any ? Mathf.Max(b.size.x, b.size.z) : 0f;
        }

        /// <summary>"FineWood:10, Iron:2" -> requirements (item prefab names, refunded when deconstructed).</summary>
        private static IEnumerable<RequirementConfig> ParseCost(string cost, string piece)
        {
            foreach (string part in (cost ?? "").Split(','))
            {
                string[] kv = part.Split(':');
                if (kv.Length == 2 && int.TryParse(kv[1].Trim(), out int amount) && amount > 0 && kv[0].Trim().Length > 0)
                    yield return new RequirementConfig(kv[0].Trim(), amount, 0, true);
                else if (part.Trim().Length > 0)
                    Log.LogWarning($"{piece}: ignoring cost entry '{part.Trim()}' (expected Item:Amount).");
            }
        }

        private static void AddLocalization()
        {
            CustomLocalization loc = LocalizationManager.Instance.GetLocalization();
            loc.AddTranslation("English", new Dictionary<string, string>
            {
                { "sn_terminal", "Bifröst Terminal" },
                { "sn_terminal_desc", "Bridges every Bifröst chest nearby into one window." },
                { "sn_chest", "Bifröst Chest" },
                { "sn_chest_desc", "A chest bound to the Bifröst of nearby terminals." },
                { "sn_chest_large", "Large Bifröst Chest" },
                { "sn_chest_large_desc", "A bigger Bifröst chest." },
                { "sn_chest_huge", "Huge Bifröst Chest" },
                { "sn_chest_huge_desc", "The biggest Bifröst chest, a true treasure chest." },
                { "sn_filter", "Filter" },
                { "sn_filter_off", "off" },
                { "sn_filter_contents", "everything it holds" },
                { "sn_filter_empty", "empty: accepts nothing from the terminal" },
                { "sn_filter_only", "only" },
                { "sn_key_backquote", "`" },
                { "sn_routing_disabled", "Chest filters are switched off on this server" },
                { "sn_filter_title", "Filter" },
                { "sn_filter_mode_off", "Off" },
                { "sn_filter_mode_contents", "Everything it holds" },
                { "sn_filter_mode_items", "Selected items" },
                { "sn_filter_selected", "Selected items (click removes)" },
                { "sn_filter_in_chest", "In this chest (click adds)" },
                { "sn_filter_search", "Search all items (click adds)" },
                { "sn_filter_search_hint", "Item name ..." },
                { "sn_filter_none", "nothing selected" },
                { "sn_filter_help_off", "No filter: the chest is a normal network chest." },
                { "sn_filter_help_contents", "Receives from the terminal only what it already holds, and gets it first." },
                { "sn_filter_help_items", "Receives from the terminal only the selected items, and gets them first. Tidy moves everything else out." },
                { "sn_apply", "Apply" },
                { "sn_slots_filtered", "free in filter chests" },
                { "sn_open", "Open Bifröst" },
                { "sn_hold_stack", "hold: place stacks" },
                { "sn_title", "Bifröst Storage" },
                { "sn_search", "Search..." },
                { "sn_stack", "Stack" },
                { "sn_store_all", "Store all" },
                { "sn_chests", "chests" },
                { "sn_busy", "in use" },
                { "sn_waiting", "waiting for chests" },
                { "sn_items", "items" },
                { "sn_no_chests", "No Bifröst chest in range" },
                { "sn_full", "All Bifröst chests are full" },
                { "sn_inv_full", "Inventory is full" },
                { "sn_stored", "Stored" },
                { "sn_nothing", "Nothing to store" },
                { "sn_chests_busy", "The chests are in use by another player" },
                { "sn_gone", "Already taken" },
                { "sn_slots_free", "slots free" },
                { "sn_slots", "slots" },
                { "sn_linked", "Connected to a terminal" },
                { "sn_unlinked", "No terminal in range" },
                { "sn_chests_linked", "Bifröst chests in range" },
                { "sn_sort", "Sort by" },
                { "sn_tidy", "Tidy chests" },
                { "sn_tidied", "Chests tidied" },
                { "sn_slots_freed", "slots freed" },
                { "sn_sort_type", "Type" },
                { "sn_sort_name", "Name" },
                { "sn_sort_amount", "Amount" },
                { "sn_sort_weight", "Weight" },
                { "sn_cat_all", "All" },
                { "sn_cat_weapons", "Weapons" },
                { "sn_cat_armor", "Armor" },
                { "sn_cat_tools", "Tools" },
                { "sn_cat_food", "Food" },
                { "sn_cat_materials", "Materials" },
                { "sn_cat_misc", "Misc" },
                { "sn_in_network", "In Bifröst" },
                { "sn_fits", "fits in inventory" },
                { "sn_stack_one", "stack" },
                { "sn_half", "Half" },
                { "sn_max", "Max" },
                { "sn_ok", "Take" },
                { "sn_cancel", "Cancel" },
                { "sn_amount_hint", "Wheel/arrows ±1 · Shift ±10 · Ctrl ±1 stack · Enter takes · Esc cancels" },
            });
            loc.AddTranslation("German", new Dictionary<string, string>
            {
                { "sn_terminal", "Bifröst-Terminal" },
                { "sn_terminal_desc", "Verbindet alle Bifröst-Truhen in der Nähe zu einem Fenster." },
                { "sn_chest", "Bifröst-Truhe" },
                { "sn_chest_desc", "Eine Truhe, die über den Bifröst mit Terminals in der Nähe verbunden ist." },
                { "sn_chest_large", "Große Bifröst-Truhe" },
                { "sn_chest_large_desc", "Eine größere Bifröst-Truhe." },
                { "sn_chest_huge", "Riesige Bifröst-Truhe" },
                { "sn_chest_huge_desc", "Die größte Bifröst-Truhe, eine echte Schatztruhe." },
                { "sn_filter", "Filter" },
                { "sn_filter_off", "aus" },
                { "sn_filter_contents", "alles, was drin liegt" },
                { "sn_filter_empty", "leer: nimmt vom Terminal nichts an" },
                { "sn_filter_only", "nur" },
                { "sn_key_backquote", "^" },
                { "sn_routing_disabled", "Truhen-Filter sind auf diesem Server ausgeschaltet" },
                { "sn_filter_title", "Filter" },
                { "sn_filter_mode_off", "Aus" },
                { "sn_filter_mode_contents", "Alles, was drin liegt" },
                { "sn_filter_mode_items", "Ausgewählte Items" },
                { "sn_filter_selected", "Ausgewählt (Klick entfernt)" },
                { "sn_filter_in_chest", "In dieser Truhe (Klick fügt hinzu)" },
                { "sn_filter_search", "Alle Items durchsuchen (Klick fügt hinzu)" },
                { "sn_filter_search_hint", "Item-Name ..." },
                { "sn_filter_none", "nichts ausgewählt" },
                { "sn_filter_help_off", "Kein Filter: eine normale Netzwerk-Truhe." },
                { "sn_filter_help_contents", "Bekommt vom Terminal nur, was schon drin liegt, und zwar zuerst." },
                { "sn_filter_help_items", "Bekommt vom Terminal nur die ausgewählten Items, und zwar zuerst. Aufräumen räumt alles andere aus." },
                { "sn_apply", "Übernehmen" },
                { "sn_slots_filtered", "frei in Filter-Truhen" },
                { "sn_open", "Bifröst öffnen" },
                { "sn_hold_stack", "halten: Stapel einlagern" },
                { "sn_title", "Bifröst Storage" },
                { "sn_search", "Suchen..." },
                { "sn_stack", "Stapeln" },
                { "sn_store_all", "Alles einlagern" },
                { "sn_chests", "Truhen" },
                { "sn_busy", "belegt" },
                { "sn_waiting", "warte auf Truhen" },
                { "sn_items", "Gegenstände" },
                { "sn_no_chests", "Keine Bifröst-Truhe in Reichweite" },
                { "sn_full", "Alle Bifröst-Truhen sind voll" },
                { "sn_inv_full", "Inventar ist voll" },
                { "sn_stored", "Eingelagert" },
                { "sn_nothing", "Nichts zum Einlagern" },
                { "sn_chests_busy", "Die Truhen werden gerade von jemand anderem benutzt" },
                { "sn_gone", "Schon weg" },
                { "sn_slots_free", "Slots frei" },
                { "sn_slots", "Slots" },
                { "sn_linked", "Mit Terminal verbunden" },
                { "sn_unlinked", "Kein Terminal in Reichweite" },
                { "sn_chests_linked", "Bifröst-Truhen in Reichweite" },
                { "sn_sort", "Sortieren nach" },
                { "sn_tidy", "Aufräumen" },
                { "sn_tidied", "Truhen aufgeräumt" },
                { "sn_slots_freed", "Slots frei geworden" },
                { "sn_sort_type", "Typ" },
                { "sn_sort_name", "Name" },
                { "sn_sort_amount", "Menge" },
                { "sn_sort_weight", "Gewicht" },
                { "sn_cat_all", "Alle" },
                { "sn_cat_weapons", "Waffen" },
                { "sn_cat_armor", "Rüstung" },
                { "sn_cat_tools", "Werkzeug" },
                { "sn_cat_food", "Essen" },
                { "sn_cat_materials", "Material" },
                { "sn_cat_misc", "Sonstiges" },
                { "sn_in_network", "Im Bifröst" },
                { "sn_fits", "passt ins Inventar" },
                { "sn_stack_one", "Stapel" },
                { "sn_half", "Hälfte" },
                { "sn_max", "Maximum" },
                { "sn_ok", "Nehmen" },
                { "sn_cancel", "Abbrechen" },
                { "sn_amount_hint", "Mausrad/Pfeile ±1 · Shift ±10 · Strg ±1 Stapel · Enter nimmt · Esc bricht ab" },
            });
        }
    }
}
