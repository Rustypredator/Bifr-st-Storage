using System;
using System.Collections.Generic;
using System.Linq;
using Jotunn.Managers;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace BifrostStorage
{
    /// <summary>
    /// Filter dialog of a network chest (filter key while looking at it): mode off / everything it holds /
    /// selected items, with any number of items picked from the chest's contents or from a search over all items.
    /// Changes are applied with "Apply" (or Enter) and sent to the chest's owner.
    /// </summary>
    internal static class FilterDialog
    {
        private const int Cols = 11;
        private const float Cell = 44f, Gap = 4f;
        private const float W = Cols * (Cell + Gap) - Gap + 40f;
        private const float H = 616f;
        private const int GridRows = 2;
        private const int GridCap = Cols * GridRows;

        private static GameObject _root;
        private static Text _title, _help, _hover, _selectedLabel;
        private static Text[] _modeTexts;
        private static InputField _search;
        private static ItemGrid _selectedGrid, _chestGrid, _searchGrid;

        private static NetworkChest _chest;
        private static int _mode;
        private static readonly List<string> Selected = new List<string>();
        private static Dictionary<string, ItemDrop.ItemData> _allItems;
        private static int _closedFrame = -10;

        public static bool IsOpen => _root && _root.activeSelf;
        /// <summary>True while open and in the frame after closing, so Escape does not also open the game menu.</summary>
        public static bool BlocksMenu => IsOpen || Time.frameCount - _closedFrame <= 1;

        public static void Open(NetworkChest chest)
        {
            if (!_root) Build();
            _chest = chest;
            _mode = chest.RouteMode;
            Selected.Clear();
            Selected.AddRange(chest.RouteItems);
            _title.text = Localization.instance.Localize("$sn_filter_title: " + chest.Container.GetInventory().GetName());
            _search.SetTextWithoutNotify("");
            _hover.text = "";
            _root.SetActive(true);
            _root.transform.SetAsLastSibling();
            GUIManager.BlockInput(true);
            Refresh();
        }

        public static void Close()
        {
            if (!IsOpen) return;
            _root.SetActive(false);
            _chest = null;
            _closedFrame = Time.frameCount;
            GUIManager.BlockInput(false);
        }

        private static void Apply()
        {
            if (_chest)
            {
                _chest.SetRoute(_mode, Selected);
                int mode = _mode == NetworkChest.RouteItem && Selected.Count == 0 ? NetworkChest.RouteOff : _mode;
                string text = NetworkChest.Describe(mode, Selected.Select(Localization.instance.Localize).ToList(), false);
                Player.m_localPlayer?.Message(MessageHud.MessageType.Center, Localization.instance.Localize("$sn_filter: " + text));
            }
            Close();
        }

        // ------------------------------------------------------------------ state

        private static void SetMode(int mode)
        {
            _mode = mode;
            Refresh();
        }

        private static void Add(string name)
        {
            if (!Selected.Contains(name)) Selected.Add(name);
            _mode = NetworkChest.RouteItem; // picking items means "selected items"
            Refresh();
        }

        private static void Remove(string name)
        {
            Selected.Remove(name);
            Refresh();
        }

        private static void Refresh()
        {
            if (!_chest) return;
            for (int i = 0; i < _modeTexts.Length; i++)
                _modeTexts[i].color = i == _mode ? GUIManager.Instance.ValheimOrange : Color.white;
            _help.text = Localization.instance.Localize(_mode == NetworkChest.RouteContents ? "$sn_filter_help_contents"
                : _mode == NetworkChest.RouteItem ? "$sn_filter_help_items" : "$sn_filter_help_off");

            List<ItemDrop.ItemData> selected = Selected.Select(Sample).Where(s => s != null).ToList();
            _selectedLabel.text = Localization.instance.Localize("$sn_filter_selected") +
                (Selected.Count == 0 ? "  –  " + Localization.instance.Localize("$sn_filter_none")
                    : Selected.Count > GridCap ? $"  ({Selected.Count})" : "");
            _selectedGrid.Show(selected, Remove);

            var inChest = new List<ItemDrop.ItemData>();
            foreach (ItemDrop.ItemData it in _chest.Container.GetInventory().GetAllItems())
                if (!Selected.Contains(it.m_shared.m_name) && inChest.All(x => x.m_shared.m_name != it.m_shared.m_name))
                    inChest.Add(it);
            _chestGrid.Show(SortByName(inChest), Add);

            RefreshSearch();
        }

        private static void RefreshSearch()
        {
            string q = _search.text.Trim();
            var results = new List<ItemDrop.ItemData>();
            if (q.Length > 0)
            {
                foreach (var kv in AllItems())
                {
                    if (Selected.Contains(kv.Key)) continue;
                    if (Localization.instance.Localize(kv.Key).IndexOf(q, StringComparison.CurrentCultureIgnoreCase) < 0) continue;
                    results.Add(kv.Value);
                }
            }
            _searchGrid.Show(SortByName(results), Add);
        }

        private static List<ItemDrop.ItemData> SortByName(List<ItemDrop.ItemData> items)
        {
            items.Sort((a, b) => string.Compare(Localization.instance.Localize(a.m_shared.m_name),
                Localization.instance.Localize(b.m_shared.m_name), StringComparison.CurrentCultureIgnoreCase));
            return items;
        }

        private static Dictionary<string, ItemDrop.ItemData> AllItems()
        {
            if (_allItems != null || !ObjectDB.instance) return _allItems ?? new Dictionary<string, ItemDrop.ItemData>();
            _allItems = new Dictionary<string, ItemDrop.ItemData>();
            foreach (GameObject prefab in ObjectDB.instance.m_items)
            {
                ItemDrop drop = prefab ? prefab.GetComponent<ItemDrop>() : null;
                ItemDrop.ItemData data = drop ? drop.m_itemData : null;
                if (data?.m_shared == null || string.IsNullOrEmpty(data.m_shared.m_name)) continue;
                if (data.m_shared.m_icons == null || data.m_shared.m_icons.Length == 0) continue;
                if (!_allItems.ContainsKey(data.m_shared.m_name)) _allItems.Add(data.m_shared.m_name, data);
            }
            return _allItems;
        }

        private static ItemDrop.ItemData Sample(string name)
        {
            if (_chest)
                foreach (ItemDrop.ItemData it in _chest.Container.GetInventory().GetAllItems())
                    if (it.m_shared.m_name == name) return it;
            return AllItems().TryGetValue(name, out ItemDrop.ItemData data) ? data : null;
        }

        /// <summary>Keyboard and closing rules; runs every frame while open.</summary>
        private static void Tick()
        {
            if (!_chest || !_chest.IsUsable() || !Player.m_localPlayer ||
                Vector3.Distance(_chest.transform.position, Player.m_localPlayer.transform.position) > Plugin.CloseDistance.Value)
            {
                Close();
                return;
            }
            if (Input.GetKeyDown(KeyCode.Escape)) { Close(); return; }
            if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) { Apply(); return; }
            if (!_search.isFocused && Plugin.FilterKey.Value.IsDown()) Close();
        }

        private class Ticker : MonoBehaviour
        {
            private void Update() => Tick();
        }

        // ------------------------------------------------------------------ build

        private static void Build()
        {
            _root = new GameObject("BifrostStorageFilter", typeof(RectTransform));
            _root.transform.SetParent(GUIManager.CustomGUIFront.transform, false);
            var rootRT = (RectTransform)_root.transform;
            rootRT.anchorMin = Vector2.zero;
            rootRT.anchorMax = Vector2.one;
            rootRT.sizeDelta = Vector2.zero;
            _root.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0.35f);
            _root.AddComponent<Ticker>();

            GameObject panel = GUIManager.Instance.CreateWoodpanel(_root.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                Vector2.zero, W, H, false);
            Transform p = panel.transform;

            _title = Label(p, "", 22, GUIManager.Instance.ValheimOrange, new Vector2(20f, -14f), new Vector2(W - 40f, 30f));

            string[] modes = { "$sn_filter_mode_off", "$sn_filter_mode_contents", "$sn_filter_mode_items" };
            _modeTexts = new Text[modes.Length];
            float bw = (W - 40f - 2 * 10f) / 3f;
            for (int i = 0; i < modes.Length; i++)
            {
                int mode = i; // RouteOff = 0, RouteContents = 1, RouteItem = 2
                GameObject b = Button(p, modes[i], new Vector2(20f + i * (bw + 10f), -52f), new Vector2(bw, 32f), 15, () => SetMode(mode));
                _modeTexts[i] = b.GetComponentInChildren<Text>();
            }

            _help = Label(p, "", 13, new Color(0.85f, 0.85f, 0.85f), new Vector2(20f, -90f), new Vector2(W - 40f, 36f));

            float gridH = GridRows * (Cell + Gap) - Gap;
            _selectedLabel = Label(p, "", 15, Color.white, new Vector2(20f, -130f), new Vector2(W - 40f, 20f));
            _selectedGrid = new ItemGrid(p, new Vector2(20f, -152f));
            Label(p, "$sn_filter_in_chest", 15, Color.white, new Vector2(20f, -152f - gridH - 8f), new Vector2(W - 40f, 20f));
            _chestGrid = new ItemGrid(p, new Vector2(20f, -152f - gridH - 30f));
            float y = -152f - 2 * (gridH + 30f);
            Label(p, "$sn_filter_search", 15, Color.white, new Vector2(20f, y), new Vector2(W - 40f, 20f));

            GameObject field = GUIManager.Instance.CreateInputField(p, new Vector2(0f, 1f), new Vector2(0f, 1f), Vector2.zero,
                InputField.ContentType.Standard, Localization.instance.Localize("$sn_filter_search_hint"), 16, 260f, 30f);
            Place(field, new Vector2(20f, y - 22f), new Vector2(260f, 30f));
            _search = field.GetComponent<InputField>();
            _search.onValueChanged.AddListener(_ => RefreshSearch());
            _searchGrid = new ItemGrid(p, new Vector2(20f, y - 56f));

            _hover = Label(p, "", 15, GUIManager.Instance.ValheimOrange, new Vector2(20f, y - 56f - gridH - 6f), new Vector2(W - 40f, 22f));
            _hover.alignment = TextAnchor.MiddleCenter;

            Button(p, "$sn_apply", new Vector2(W / 2f - 135f, -H + 40f), new Vector2(130f, 34f), 16, Apply);
            Button(p, "$sn_cancel", new Vector2(W / 2f + 5f, -H + 40f), new Vector2(130f, 34f), 16, Close);

            _root.SetActive(false);
        }

        /// <summary>A fixed grid of clickable item icons; the name shows below the grids on hover.</summary>
        private class ItemGrid
        {
            private readonly List<GameObject> _cells = new List<GameObject>();
            private readonly List<Image> _icons = new List<Image>();
            private readonly List<string> _names = new List<string>();
            private Action<string> _onClick;

            public ItemGrid(Transform parent, Vector2 topLeft)
            {
                for (int i = 0; i < GridCap; i++)
                {
                    int index = i;
                    var cell = new GameObject("Cell", typeof(RectTransform));
                    cell.transform.SetParent(parent, false);
                    Place(cell, topLeft + new Vector2((i % Cols) * (Cell + Gap), -(i / Cols) * (Cell + Gap)), new Vector2(Cell, Cell));
                    var bg = cell.AddComponent<Image>();
                    bg.color = new Color(0f, 0f, 0f, 0.45f);
                    var button = cell.AddComponent<Button>();
                    button.targetGraphic = bg;
                    ColorBlock colors = button.colors;
                    colors.highlightedColor = new Color(1f, 0.8f, 0.4f, 1f);
                    button.colors = colors;
                    button.onClick.AddListener(() => { if (index < _names.Count) _onClick?.Invoke(_names[index]); });

                    var iconGo = new GameObject("Icon", typeof(RectTransform));
                    iconGo.transform.SetParent(cell.transform, false);
                    var irt = (RectTransform)iconGo.transform;
                    irt.anchorMin = Vector2.zero;
                    irt.anchorMax = Vector2.one;
                    irt.offsetMin = new Vector2(4f, 4f);
                    irt.offsetMax = new Vector2(-4f, -4f);
                    var icon = iconGo.AddComponent<Image>();
                    icon.preserveAspect = true;
                    icon.raycastTarget = false;

                    var trigger = cell.AddComponent<EventTrigger>();
                    AddTrigger(trigger, EventTriggerType.PointerEnter, () =>
                    {
                        if (index < _names.Count) _hover.text = Localization.instance.Localize(_names[index]);
                    });
                    AddTrigger(trigger, EventTriggerType.PointerExit, () => _hover.text = "");

                    _cells.Add(cell);
                    _icons.Add(icon);
                }
            }

            public void Show(List<ItemDrop.ItemData> items, Action<string> onClick)
            {
                _onClick = onClick;
                _names.Clear();
                for (int i = 0; i < _cells.Count; i++)
                {
                    bool used = i < items.Count;
                    _icons[i].enabled = used;
                    _cells[i].GetComponent<Button>().interactable = used;
                    if (!used) continue;
                    _icons[i].sprite = items[i].GetIcon();
                    _names.Add(items[i].m_shared.m_name);
                }
            }

            private static void AddTrigger(EventTrigger trigger, EventTriggerType type, Action action)
            {
                var entry = new EventTrigger.Entry { eventID = type };
                entry.callback.AddListener(_ => action());
                trigger.triggers.Add(entry);
            }
        }

        private static void Place(GameObject go, Vector2 topLeft, Vector2 size)
        {
            var rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0f, 1f);
            rt.sizeDelta = size;
            rt.anchoredPosition = topLeft;
        }

        private static Text Label(Transform parent, string text, int size, Color color, Vector2 pos, Vector2 dim)
        {
            GameObject go = GUIManager.Instance.CreateText(Localization.instance.Localize(text), parent, new Vector2(0f, 1f),
                new Vector2(0f, 1f), Vector2.zero, GUIManager.Instance.AveriaSerifBold, size, color, true, Color.black, dim.x, dim.y, false);
            Place(go, pos, dim);
            var t = go.GetComponent<Text>();
            t.alignment = TextAnchor.MiddleLeft;
            return t;
        }

        private static GameObject Button(Transform parent, string text, Vector2 pos, Vector2 dim, int fontSize, UnityAction onClick)
        {
            GameObject go = GUIManager.Instance.CreateButton(Localization.instance.Localize(text), parent, new Vector2(0f, 1f),
                new Vector2(0f, 1f), Vector2.zero, dim.x, dim.y);
            Place(go, pos, dim);
            Text t = go.GetComponentInChildren<Text>();
            if (t) t.fontSize = fontSize;
            go.GetComponent<Button>().onClick.AddListener(onClick);
            return go;
        }
    }
}
