using System;
using System.Collections.Generic;
using Jotunn.Managers;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace BifrostStorage
{
    /// <summary>
    /// The terminal window: a wide panel right of the player inventory, built once and reused.
    /// The item grid is the game's own InventoryGrid (same slots, icons, tooltips), showing a display-only
    /// inventory with one slot per item type. It lives in the inventory UI below the game's dialogs
    /// (split stack, variants ...) so it can never cover them.
    /// </summary>
    internal class StorageUI
    {
        public static StorageUI Instance { get; private set; }

        private const float Pad = 14f;
        private const float Header = 46f;
        private const float Footer = 22f;
        private const float Gap = 12f;
        private const float SideW = 112f;

        internal enum SortMode { Type, Name, Amount, Weight }
        private enum Category { All, Weapons, Armor, Tools, Food, Materials, Misc }

        private static readonly string[] CategoryTokens =
            { "$sn_cat_all", "$sn_cat_weapons", "$sn_cat_armor", "$sn_cat_tools", "$sn_cat_food", "$sn_cat_materials", "$sn_cat_misc" };
        private static readonly string[] SortTokens = { "$sn_sort_type", "$sn_sort_name", "$sn_sort_amount", "$sn_sort_weight" };

        private GameObject _panel;
        private RectTransform _panelRT;
        private InventoryGrid _grid;
        private RectTransform _gridRT;
        private InputField _search;
        private Text _status;
        private readonly List<Text> _tabTexts = new List<Text>();
        private Text _sortText;
        private readonly AmountDialog _amount = new AmountDialog();
        private Category _category = Category.All;
        private NetworkSession.Slots _slots;

        private Inventory _display;
        private readonly Dictionary<ItemDrop.ItemData, NetworkSession.Entry> _map = new Dictionary<ItemDrop.ItemData, NetworkSession.Entry>();
        private string _filter = "";
        private bool _open;
        private bool _craftingWasActive;
        private bool _holdActive;
        private float _holdTime;
        private int _holdState;
        private int _totalItems;
        private int _shownVersion = -1;

        /// <summary>True while a text field of the window has the keyboard (search, amount): game hotkeys must not fire.</summary>
        public static bool TypingOrDialog => Instance != null && Instance._open &&
            ((Instance._search && Instance._search.isFocused) || Instance._amount.IsOpen);
        public bool IsOpen => _open;

        public static StorageUI Ensure()
        {
            if (Instance == null) Instance = new StorageUI();
            if (!Instance._panel) Instance.Build();
            return Instance;
        }

        // ------------------------------------------------------------------ build

        private void Build()
        {
            InventoryGui ig = InventoryGui.instance;
            Transform parent = ig.m_inventoryRoot;
            float space = ig.m_playerGrid.m_elementSpace;
            int cols = Plugin.Columns.Value;
            int rows = Plugin.VisibleRows.Value;
            float gridW = cols * space;
            float gridH = rows * space;
            float w = Pad + SideW + Gap + gridW + Pad;
            float h = Header + gridH + Footer + Pad * 2f;

            _panel = GUIManager.Instance.CreateWoodpanel(parent, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, w, h, false);
            _panel.name = "BifrostStoragePanel";
            _panelRT = (RectTransform)_panel.transform;
            _panelRT.pivot = new Vector2(0f, 1f);
            _panel.transform.SetSiblingIndex(SiblingIndexBelowDialogs(ig, parent));
            _panel.AddComponent<PanelDrag>();

            // Header: title, search, buttons
            var title = GUIManager.Instance.CreateText(Localization.instance.Localize("$sn_title"), _panel.transform,
                new Vector2(0f, 1f), new Vector2(0f, 1f), Vector2.zero, GUIManager.Instance.AveriaSerifBold, 22,
                GUIManager.Instance.ValheimOrange, true, Color.black, 220f, 32f, false);
            Place(title, new Vector2(0f, 1f), new Vector2(Pad, -Pad), new Vector2(200f, 32f));

            // Search fills the room between the title and the two buttons on the right.
            float searchX = Pad + 200f + 8f;
            float searchW = Mathf.Max(120f, w - Pad - 160f - 10f - 120f - 10f - searchX);
            var search = GUIManager.Instance.CreateInputField(_panel.transform, new Vector2(0f, 1f), new Vector2(0f, 1f), Vector2.zero,
                InputField.ContentType.Standard, Localization.instance.Localize("$sn_search"), 16, searchW, 30f);
            Place(search, new Vector2(0f, 1f), new Vector2(searchX, -Pad - 1f), new Vector2(searchW, 30f));
            _search = search.GetComponent<InputField>();
            _search.onValueChanged.AddListener(v => { _filter = v ?? ""; RebuildDisplay(); });

            var storeAll = GUIManager.Instance.CreateButton(Localization.instance.Localize("$sn_store_all"), _panel.transform,
                new Vector2(1f, 1f), new Vector2(1f, 1f), Vector2.zero, 160f, 32f);
            Place(storeAll, new Vector2(1f, 1f), new Vector2(-Pad, -Pad), new Vector2(160f, 32f));
            storeAll.GetComponent<Button>().onClick.AddListener(() => NetworkSession.StoreBulk(onlyKnown: false));

            var stack = GUIManager.Instance.CreateButton(Localization.instance.Localize("$sn_stack"), _panel.transform,
                new Vector2(1f, 1f), new Vector2(1f, 1f), Vector2.zero, 120f, 32f);
            Place(stack, new Vector2(1f, 1f), new Vector2(-Pad - 170f, -Pad), new Vector2(120f, 32f));
            stack.GetComponent<Button>().onClick.AddListener(() => NetworkSession.StoreBulk(onlyKnown: true));

            // Footer: status line
            var status = GUIManager.Instance.CreateText("", _panel.transform, new Vector2(0f, 0f), new Vector2(0f, 0f), Vector2.zero,
                GUIManager.Instance.AveriaSerifBold, 14, new Color(0.85f, 0.85f, 0.85f), true, Color.black, w - Pad * 2f, Footer, false);
            Place(status, new Vector2(0f, 0f), new Vector2(Pad, Pad - 4f), new Vector2(w - Pad * 2f, Footer));
            _status = status.GetComponent<Text>();
            _status.supportRichText = true;

            BuildSidebar(gridH);
            BuildGrid(ig, gridW, gridH);
        }

        /// <summary>Left column: category tabs from the top, sort button at the bottom (uses width, not height).</summary>
        private void BuildSidebar(float gridH)
        {
            _tabTexts.Clear();
            float top = -(Pad + Header);
            for (int i = 0; i < CategoryTokens.Length; i++)
            {
                var cat = (Category)i;
                var tab = GUIManager.Instance.CreateButton(Localization.instance.Localize(CategoryTokens[i]), _panel.transform,
                    new Vector2(0f, 1f), new Vector2(0f, 1f), Vector2.zero, SideW, 30f);
                Place(tab, new Vector2(0f, 1f), new Vector2(Pad, top - i * 34f), new Vector2(SideW, 30f));
                tab.GetComponent<Button>().onClick.AddListener(() => { _category = cat; UpdateTabs(); RebuildDisplay(); });
                Text t = tab.GetComponentInChildren<Text>();
                t.fontSize = 14;
                _tabTexts.Add(t);
            }

            float bottom = Pad + Footer;
            var sort = GUIManager.Instance.CreateButton("", _panel.transform, new Vector2(0f, 0f), new Vector2(0f, 0f), Vector2.zero, SideW, 30f);
            Place(sort, new Vector2(0f, 0f), new Vector2(Pad, bottom), new Vector2(SideW, 30f));
            sort.GetComponent<Button>().onClick.AddListener(() =>
            {
                Plugin.Sort.Value = (SortMode)(((int)Plugin.Sort.Value + 1) % SortTokens.Length);
            });
            _sortText = sort.GetComponentInChildren<Text>();
            _sortText.fontSize = 14;

            var label = GUIManager.Instance.CreateText(Localization.instance.Localize("$sn_sort"), _panel.transform, new Vector2(0f, 0f),
                new Vector2(0f, 0f), Vector2.zero, GUIManager.Instance.AveriaSerifBold, 13, new Color(0.8f, 0.8f, 0.8f), true, Color.black,
                SideW, 18f, false);
            Place(label, new Vector2(0f, 0f), new Vector2(Pad, bottom + 32f), new Vector2(SideW, 18f));
            label.GetComponent<Text>().alignment = TextAnchor.MiddleCenter;

            var tidy = GUIManager.Instance.CreateButton(Localization.instance.Localize("$sn_tidy"), _panel.transform,
                new Vector2(0f, 0f), new Vector2(0f, 0f), Vector2.zero, SideW, 30f);
            Place(tidy, new Vector2(0f, 0f), new Vector2(Pad, bottom + 62f), new Vector2(SideW, 30f));
            tidy.GetComponent<Button>().onClick.AddListener(NetworkSession.Tidy);
            tidy.GetComponentInChildren<Text>().fontSize = 14;

            UpdateTabs();
            UpdateSortLabel();
        }

        private void UpdateTabs()
        {
            for (int i = 0; i < _tabTexts.Count; i++)
            {
                bool active = i == (int)_category;
                _tabTexts[i].color = active ? GUIManager.Instance.ValheimOrange : new Color(0.85f, 0.85f, 0.85f);
                _tabTexts[i].fontStyle = active ? FontStyle.Bold : FontStyle.Normal;
            }
        }

        private void UpdateSortLabel()
        {
            if (_sortText) _sortText.text = Localization.instance.Localize(SortTokens[(int)Plugin.Sort.Value]);
        }

        /// <summary>Sort mode changed (button or config).</summary>
        public void OnSortChanged()
        {
            UpdateSortLabel();
            RebuildDisplay();
        }

        private void BuildGrid(InventoryGui ig, float gridW, float gridH)
        {
            var gridGo = new GameObject("BifrostStorageGrid", typeof(RectTransform));
            gridGo.SetActive(false);
            gridGo.transform.SetParent(_panel.transform, false);
            _gridRT = (RectTransform)gridGo.transform;
            _gridRT.anchorMin = _gridRT.anchorMax = new Vector2(0f, 1f);
            _gridRT.pivot = new Vector2(0f, 1f);
            _gridRT.anchoredPosition = new Vector2(Pad + SideW + Gap, -(Pad + Header));
            _gridRT.sizeDelta = new Vector2(gridW, gridH);
            var bg = gridGo.AddComponent<Image>(); // receives scroll wheel events between slots
            bg.color = new Color(0f, 0f, 0f, 0.25f);
            gridGo.AddComponent<RectMask2D>();

            // Content root: same anchoring as the game's container grid so element placement matches.
            var rootGo = new GameObject("Root", typeof(RectTransform));
            rootGo.transform.SetParent(gridGo.transform, false);
            var root = (RectTransform)rootGo.transform;
            RectTransform src = ig.ContainerGrid.m_gridRoot;
            root.anchorMin = src.anchorMin;
            root.anchorMax = src.anchorMax;
            root.pivot = new Vector2(src.pivot.x, 1f);
            root.sizeDelta = new Vector2(Mathf.Approximately(src.anchorMin.x, src.anchorMax.x) ? gridW : 0f, gridH);
            root.anchoredPosition = Vector2.zero;
            // Keep the top of the content at the top of the viewport regardless of the copied vertical anchors.
            root.anchorMin = new Vector2(root.anchorMin.x, 1f);
            root.anchorMax = new Vector2(root.anchorMax.x, 1f);

            var scroll = gridGo.AddComponent<ScrollRect>();
            scroll.content = root;
            scroll.viewport = _gridRT;
            scroll.horizontal = false;
            scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.inertia = false;
            scroll.scrollSensitivity = ig.m_playerGrid.m_elementSpace;

            _grid = gridGo.AddComponent<InventoryGrid>();
            _grid.m_elementPrefab = ig.m_playerGrid.m_elementPrefab;
            _grid.m_gridRoot = root;
            _grid.m_elementSpace = ig.m_playerGrid.m_elementSpace;
            _grid.m_uiGroup = ig.ContainerGrid.m_uiGroup;
            _grid.m_tooltipAnchor = _gridRT;
            _grid.CanDropDragOntoItem = _ => false;
            _grid.m_onSelected = OnSelected;
            _grid.m_onRightClick = OnRightClick;
            _grid.m_onReleased = (g, i, p) => { };
            _grid.m_onEnter = (g, p) => { };
            gridGo.SetActive(true);
        }

        private static int SiblingIndexBelowDialogs(InventoryGui ig, Transform parent)
        {
            int index = ig.m_crafting.parent == parent ? ig.m_crafting.GetSiblingIndex() : parent.childCount;
            Component[] dialogs = { ig.m_splitDialog, ig.m_variantDialog, ig.m_skillsDialog, ig.m_textsDialog, ig.m_achievementsPanel };
            foreach (Component d in dialogs)
                if (d && d.transform.parent == parent) index = Math.Min(index, d.transform.GetSiblingIndex());
            if (ig.m_trophiesPanel && ig.m_trophiesPanel.transform.parent == parent)
                index = Math.Min(index, ig.m_trophiesPanel.transform.GetSiblingIndex());
            return index;
        }

        private static void Place(GameObject go, Vector2 anchorAndPivot, Vector2 pos, Vector2 size)
        {
            var rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = rt.pivot = anchorAndPivot;
            rt.sizeDelta = size;
            rt.anchoredPosition = pos;
        }

        /// <summary>Recreates the window (after Columns/VisibleRows changed).</summary>
        public void Rebuild()
        {
            if (!_panel) return;
            bool wasOpen = _open;
            UnityEngine.Object.Destroy(_panel);
            _panel = null;
            _display = null;
            _open = false;
            Build();
            if (wasOpen) Open();
        }

        // ------------------------------------------------------------------ open / close / position

        public void Open()
        {
            InventoryGui ig = InventoryGui.instance;
            _open = true;
            _filter = "";
            _search.SetTextWithoutNotify("");
            _craftingWasActive = ig.m_crafting.gameObject.activeSelf;
            ig.m_crafting.gameObject.SetActive(false);
            _panel.SetActive(true);
            Reposition();
            _holdActive = ZInput.GetButton("Use") || ZInput.GetButton("JoyUse");
            _holdTime = 0f;
            _holdState = 0;
            RebuildDisplay();
            ((RectTransform)_grid.m_gridRoot).anchoredPosition = Vector2.zero;
        }

        public void Close()
        {
            if (!_open) return;
            _open = false;
            _amount.Hide();
            if (_panel) _panel.SetActive(false);
            if (InventoryGui.instance && _craftingWasActive) InventoryGui.instance.m_crafting.gameObject.SetActive(true);
            if (_search) _search.DeactivateInputField();
        }

        /// <summary>Right of the player inventory, top aligned, measured live so extra rows/panels of other mods are respected.</summary>
        public void Reposition()
        {
            if (!_panel) return;
            InventoryGui ig = InventoryGui.instance;
            var parent = (RectTransform)_panelRT.parent;
            var corners = new Vector3[4];

            ig.m_player.GetWorldCorners(corners);
            Vector3 right = parent.InverseTransformPoint(corners[2]); // top-right of the inventory
            float x = right.x;
            float top = right.y;

            // Panels other mods hang next to the inventory (e.g. the EAQS equipment panel).
            foreach (RectTransform rt in CandidatesRightOfInventory(ig, parent))
            {
                rt.GetWorldCorners(corners);
                Vector3 tl = parent.InverseTransformPoint(corners[1]);
                Vector3 br = parent.InverseTransformPoint(corners[3]);
                bool overlapsVertically = tl.y > top - _panelRT.rect.height && br.y < top;
                if (overlapsVertically && br.x > x && tl.x < x + 40f) x = br.x;
            }

            _panelRT.localPosition = new Vector3(x + Gap, top, 0f);
            _panelRT.anchoredPosition += Plugin.PanelOffset.Value;
            KeepOnScreen();
        }

        private IEnumerable<RectTransform> CandidatesRightOfInventory(InventoryGui ig, RectTransform parent)
        {
            var skip = new HashSet<Transform> { _panelRT, ig.m_player, ig.m_crafting, ig.m_container, ig.m_info };
            foreach (Transform t in parent)
            {
                if (skip.Contains(t) || !t.gameObject.activeInHierarchy) continue;
                if (t is RectTransform rt && IsModPanel(t.name)) yield return rt;
            }
            foreach (Transform t in ig.m_player)
                if (t.gameObject.activeInHierarchy && t is RectTransform rt && IsModPanel(t.name)) yield return rt;
        }

        private static bool IsModPanel(string name)
        {
            return name.IndexOf("Equipment", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("QuickSlot", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void KeepOnScreen()
        {
            Canvas canvas = _panel.GetComponentInParent<Canvas>();
            if (!canvas) return;
            var canvasRT = (RectTransform)canvas.rootCanvas.transform;
            var p = new Vector3[4];
            var c = new Vector3[4];
            _panelRT.GetWorldCorners(p);
            canvasRT.GetWorldCorners(c);
            Vector3 shift = Vector3.zero;
            if (p[2].x > c[2].x) shift.x = c[2].x - p[2].x;
            if (p[0].x + shift.x < c[0].x) shift.x = c[0].x - p[0].x;
            if (p[0].y < c[0].y) shift.y = c[0].y - p[0].y;
            if (p[1].y + shift.y > c[1].y) shift.y = c[1].y - p[1].y;
            _panelRT.position += shift;
        }

        internal void SaveDragOffset(Vector2 delta)
        {
            Plugin.PanelOffset.Value += delta; // SettingChanged -> Reposition
        }

        // ------------------------------------------------------------------ per frame

        public void Update()
        {
            if (!_open || !_panel) return;
            InventoryGui ig = InventoryGui.instance;
            Player player = Player.m_localPlayer;
            NetworkTerminal terminal = NetworkSession.Terminal;
            if (!player || !terminal ||
                Vector3.Distance(terminal.transform.position, player.transform.position) > Plugin.CloseDistance.Value)
            {
                ig.Hide();
                return;
            }

            NetworkSession.Validate();
            _amount.Update();
            UpdateHoldToStack(ig);
            if (!_open) return;

            IReadOnlyList<NetworkSession.Entry> _ = NetworkSession.AllEntries; // recomputes if any chest changed
            if (NetworkSession.Version != _shownVersion) RebuildDisplay();
            if (ig.m_crafting.gameObject.activeSelf) ig.m_crafting.gameObject.SetActive(false);

            _grid.UpdateInventory(_display, null, ig.m_dragItem);
            FixAmounts();
            _status.text = StatusText();
        }

        /// <summary>Like a chest: keep holding the use key after opening to place stacks, keep holding to close.</summary>
        private void UpdateHoldToStack(InventoryGui ig)
        {
            if (!_holdActive) return;
            if (!(ZInput.GetButton("Use") || ZInput.GetButton("JoyUse")))
            {
                _holdActive = false;
                return;
            }
            _holdTime += Time.deltaTime;
            if (_holdState == 0 && _holdTime > 0.5f && NetworkSession.PendingCount == 0)
            {
                NetworkSession.StoreBulk(onlyKnown: true);
                _holdState = 1;
            }
            else if (_holdState == 1 && _holdTime > 1.0f)
            {
                _holdActive = false;
                ig.Hide();
            }
            else if (_holdTime > 3f)
            {
                _holdActive = false; // chests never answered; give up quietly
            }
        }

        private string StatusText()
        {
            string s = $"{NetworkSession.LockedCount} $sn_chests";
            if (NetworkSession.PendingCount > 0) s += $"  ·  {NetworkSession.PendingCount} $sn_waiting";
            if (NetworkSession.BusyCount > 0) s += $"  ·  <color=#ff9070>{NetworkSession.BusyCount} $sn_busy</color>";
            if (_slots.Total > 0)
            {
                // Colour by the room that takes anything; filtered room is listed apart.
                float freeShare = _slots.Free / (float)_slots.Total;
                string color = freeShare < 0.1f ? "#ff7060" : freeShare < 0.25f ? "#ffd060" : "#a8e090";
                s += $"  ·  <color={color}>{_slots.Free}/{_slots.Total} $sn_slots_free</color>";
            }
            if (_slots.FilteredChests > 0)
                s += $"  ·  <color=#ffd060>{_slots.FilteredFree}/{_slots.FilteredTotal} $sn_slots_filtered</color>";
            s += $"  ·  {FormatCount(_totalItems)} $sn_items";
            return Localization.instance.Localize(s);
        }

        // ------------------------------------------------------------------ display inventory

        private void RebuildDisplay()
        {
            if (!_open) return;
            IReadOnlyList<NetworkSession.Entry> entries = NetworkSession.AllEntries;
            _shownVersion = NetworkSession.Version;
            int cols = Plugin.Columns.Value;
            int visible = Plugin.VisibleRows.Value;

            var shown = new List<NetworkSession.Entry>(entries.Count);
            _totalItems = 0;
            string f = _filter.Trim();
            var names = new Dictionary<NetworkSession.Entry, string>(entries.Count);
            foreach (NetworkSession.Entry e in entries)
            {
                _totalItems += e.Total;
                if (_category != Category.All && CategoryOf(e.Sample) != _category) continue;
                string name = Localization.instance.Localize(e.Sample.m_shared.m_name);
                if (f.Length > 0 && name.IndexOf(f, StringComparison.CurrentCultureIgnoreCase) < 0) continue;
                names[e] = name;
                shown.Add(e);
            }
            SortShown(shown, names);
            _slots = NetworkSession.SlotStats();

            // Grow in whole pages so the grid (which recreates its slots when its size changes) rarely rebuilds.
            int needed = Mathf.Max(1, Mathf.CeilToInt(shown.Count / (float)cols));
            int rows = Mathf.CeilToInt(needed / (float)visible) * visible;

            if (_display == null || _display.GetWidth() != cols)
                _display = new Inventory("sn_display", null, cols, rows);
            else if (_display.GetHeight() != rows)
                _display.SetHeight(rows);

            List<ItemDrop.ItemData> items = _display.m_inventory;
            items.Clear();
            _map.Clear();
            for (int i = 0; i < shown.Count; i++)
            {
                ItemDrop.ItemData clone = shown[i].Sample.Clone();
                clone.m_stack = shown[i].Total;
                clone.m_equipped = false;
                clone.m_gridPos = new Vector2i(i % cols, i / cols);
                items.Add(clone);
                _map[clone] = shown[i];
            }
        }

        /// <summary>The session list is already in type order; other modes re-sort the shown entries.</summary>
        private static void SortShown(List<NetworkSession.Entry> shown, Dictionary<NetworkSession.Entry, string> names)
        {
            int ByName(NetworkSession.Entry a, NetworkSession.Entry b)
            {
                int n = string.Compare(names[a], names[b], StringComparison.CurrentCultureIgnoreCase);
                return n != 0 ? n : b.Sample.m_quality.CompareTo(a.Sample.m_quality);
            }

            Comparison<NetworkSession.Entry> cmp;
            switch (Plugin.Sort.Value)
            {
                case SortMode.Name:
                    cmp = ByName;
                    break;
                case SortMode.Amount:
                    cmp = (a, b) => { int c = b.Total.CompareTo(a.Total); return c != 0 ? c : ByName(a, b); };
                    break;
                case SortMode.Weight:
                    cmp = (a, b) =>
                    {
                        int c = (b.Sample.m_shared.m_weight * b.Total).CompareTo(a.Sample.m_shared.m_weight * a.Total);
                        return c != 0 ? c : ByName(a, b);
                    };
                    break;
                default:
                    return;
            }
            // List.Sort is not stable; the index tiebreak keeps equal entries in their type order.
            var index = new Dictionary<NetworkSession.Entry, int>(shown.Count);
            for (int i = 0; i < shown.Count; i++) index[shown[i]] = i;
            shown.Sort((a, b) => { int c = cmp(a, b); return c != 0 ? c : index[a].CompareTo(index[b]); });
        }

        private static Category CategoryOf(ItemDrop.ItemData item)
        {
            switch (item.m_shared.m_itemType)
            {
                case ItemDrop.ItemData.ItemType.OneHandedWeapon:
                case ItemDrop.ItemData.ItemType.TwoHandedWeapon:
                case ItemDrop.ItemData.ItemType.TwoHandedWeaponLeft:
                case ItemDrop.ItemData.ItemType.Bow:
                case ItemDrop.ItemData.ItemType.Shield:
                case ItemDrop.ItemData.ItemType.Ammo:
                case ItemDrop.ItemData.ItemType.AmmoNonEquipable:
                    return Category.Weapons;
                case ItemDrop.ItemData.ItemType.Helmet:
                case ItemDrop.ItemData.ItemType.Chest:
                case ItemDrop.ItemData.ItemType.Legs:
                case ItemDrop.ItemData.ItemType.Shoulder:
                case ItemDrop.ItemData.ItemType.Utility:
                case ItemDrop.ItemData.ItemType.Trinket:
                    return Category.Armor;
                case ItemDrop.ItemData.ItemType.Tool:
                case ItemDrop.ItemData.ItemType.Torch:
                    return Category.Tools;
                case ItemDrop.ItemData.ItemType.Consumable:
                    return Category.Food;
                case ItemDrop.ItemData.ItemType.Material:
                    return Category.Materials;
                default:
                    return Category.Misc;
            }
        }

        private void FixAmounts()
        {
            int width = _display.GetWidth();
            foreach (ItemDrop.ItemData item in _display.m_inventory)
            {
                InventoryElement el = _grid.GetElement(item.m_gridPos.x, item.m_gridPos.y, width);
                if (el == null) continue;
                bool show = item.m_shared.m_maxStackSize > 1;
                el.m_amount.enabled = show;
                if (show) el.m_amount.text = FormatCount(item.m_stack);
            }
        }

        private static string FormatCount(int n)
        {
            if (n < 10000) return n.ToString();
            if (n < 1000000) return (n / 1000f).ToString("0.#") + "k";
            return (n / 1000000f).ToString("0.#") + "M";
        }

        // ------------------------------------------------------------------ input

        private void OnSelected(InventoryGrid grid, ItemDrop.ItemData item, Vector2i pos, InventoryGrid.Modifier mod)
        {
            InventoryGui ig = InventoryGui.instance;
            Player player = Player.m_localPlayer;
            if (!player || player.IsTeleporting()) return;

            // Dropping an item held on the cursor onto the window stores it.
            if (ig.m_dragGo)
            {
                if (ig.m_dragInventory == player.GetInventory() && ig.m_dragItem != null)
                {
                    int stored = NetworkSession.StoreFromPlayer(ig.m_dragItem, ig.m_dragAmount, unequip: true);
                    if (stored > 0) ig.m_moveItemEffects.Create(player.transform.position, Quaternion.identity);
                    else player.Message(MessageHud.MessageType.Center, NetworkSession.PendingCount > 0 ? "$sn_waiting..." : "$sn_full");
                }
                ig.SetupDragItem(null, null, 1);
                return;
            }

            if (item == null || !_map.TryGetValue(item, out NetworkSession.Entry entry)) return;
            switch (mod)
            {
                case InventoryGrid.Modifier.Select: // click: one stack
                case InventoryGrid.Modifier.Move:   // ctrl+click: one stack too (larger amounts: shift+click)
                    NetworkSession.TakeToPlayer(entry, entry.Sample.m_shared.m_maxStackSize);
                    break;
                case InventoryGrid.Modifier.Split: // shift+click: choose amount
                    if (entry.Total > 1) ShowAmountDialog(player, entry);
                    else NetworkSession.TakeToPlayer(entry, 1);
                    break;
            }
        }

        private void OnRightClick(InventoryGrid grid, ItemDrop.ItemData item, Vector2i pos)
        {
            if (item == null || !_map.TryGetValue(item, out NetworkSession.Entry entry)) return;
            NetworkSession.TakeToPlayer(entry, 1);
        }

        private void ShowAmountDialog(Player player, NetworkSession.Entry entry)
        {
            int fits = InventoryRules.SpaceFor(player.GetInventory(), entry.Sample);
            if (fits <= 0)
            {
                player.Message(MessageHud.MessageType.Center, "$sn_inv_full");
                return;
            }
            _amount.Show(entry, fits);
        }
    }

    /// <summary>Moves the terminal window while the drag key is held; the result is saved as the Offset setting.</summary>
    internal class PanelDrag : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
    {
        private bool _dragging;
        private Vector2 _total;

        public void OnBeginDrag(PointerEventData eventData)
        {
            _dragging = Plugin.DragKey.Value.IsPressed();
            _total = Vector2.zero;
        }

        public void OnDrag(PointerEventData eventData)
        {
            if (!_dragging) return;
            Canvas canvas = GetComponentInParent<Canvas>();
            float scale = canvas ? canvas.rootCanvas.scaleFactor : 1f;
            Vector2 d = eventData.delta / scale;
            ((RectTransform)transform).anchoredPosition += d;
            _total += d;
        }

        public void OnEndDrag(PointerEventData eventData)
        {
            if (!_dragging) return;
            _dragging = false;
            StorageUI.Instance?.SaveDragOffset(_total);
        }
    }
}
