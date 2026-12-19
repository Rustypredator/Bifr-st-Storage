using System;
using Jotunn.Managers;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace BifrostStorage
{
    /// <summary>
    /// "How many?" dialog for taking items (Shift+click). Unlike the game's split dialog it stays precise with
    /// thousands of items: a number field, step buttons, mouse wheel and quick picks next to the slider.
    /// The maximum is what fits into the player's inventory, so every choice can actually be taken.
    /// </summary>
    internal class AmountDialog
    {
        private const float W = 480f;
        private const float H = 290f;

        private GameObject _root;
        private Image _icon;
        private Text _name;
        private Text _info;
        private InputField _field;
        private Slider _slider;
        private Text _stackButtonText;

        private NetworkSession.Entry _entry;
        private int _max;
        private int _stack;
        private int _value;

        public bool IsOpen => _root && _root.activeSelf;
        public bool FieldFocused => IsOpen && _field && _field.isFocused;

        public void Show(NetworkSession.Entry entry, int fits)
        {
            if (!_root) Build();
            _entry = entry;
            _stack = Math.Max(1, entry.Sample.m_shared.m_maxStackSize);
            _max = Math.Max(1, Math.Min(entry.Total, fits));

            _icon.sprite = entry.Sample.GetIcon();
            _name.text = Localization.instance.Localize(entry.Sample.m_shared.m_name);
            _info.text = Localization.instance.Localize(
                $"$sn_in_network: {entry.Total:N0}   ·   $sn_fits: {Math.Min(fits, 999999):N0}");
            _stackButtonText.text = Localization.instance.Localize($"1 $sn_stack_one ({_stack})");

            _slider.minValue = 1;
            _slider.maxValue = _max;
            _root.transform.SetAsLastSibling();
            _root.SetActive(true);
            Set(Math.Min(_stack, _max));
            _field.ActivateInputField();
            _field.Select();
        }

        public void Hide()
        {
            if (_root) _root.SetActive(false);
            _entry = null;
        }

        // ------------------------------------------------------------------ build

        private void Build()
        {
            InventoryGui ig = InventoryGui.instance;
            Transform parent = ig.m_inventoryRoot;

            // Dark full-screen blocker: the grid below must not react while choosing.
            _root = new GameObject("BifrostStorageAmount", typeof(RectTransform));
            _root.transform.SetParent(parent, false);
            var rootRT = (RectTransform)_root.transform;
            rootRT.anchorMin = Vector2.zero;
            rootRT.anchorMax = Vector2.one;
            rootRT.sizeDelta = new Vector2(4000f, 4000f);
            var blocker = _root.AddComponent<Image>();
            blocker.color = new Color(0f, 0f, 0f, 0.35f);

            GameObject panel = GUIManager.Instance.CreateWoodpanel(_root.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                Vector2.zero, W, H, false);
            Transform p = panel.transform;

            var iconGo = new GameObject("Icon", typeof(RectTransform));
            iconGo.transform.SetParent(p, false);
            _icon = iconGo.AddComponent<Image>();
            _icon.preserveAspect = true;
            Place(iconGo, new Vector2(20f, -20f), new Vector2(56f, 56f));

            _name = Text(p, "", 22, GUIManager.Instance.ValheimOrange, new Vector2(90f, -20f), new Vector2(W - 110f, 30f));
            _info = Text(p, "", 15, new Color(0.85f, 0.85f, 0.85f), new Vector2(90f, -52f), new Vector2(W - 110f, 24f));

            // Step buttons around the number field
            float y = -96f;
            float bw = 48f, gap = 6f, fieldW = 110f;
            float x = (W - (6 * bw + fieldW + 6 * gap)) / 2f;
            foreach (int step in new[] { -100, -10, -1 })
            {
                int s = step;
                Button(p, step.ToString(), new Vector2(x, y), new Vector2(bw, 32f), 15, () => Set(_value + s));
                x += bw + gap;
            }
            GameObject field = GUIManager.Instance.CreateInputField(p, new Vector2(0f, 1f), new Vector2(0f, 1f), Vector2.zero,
                InputField.ContentType.IntegerNumber, "", 18, fieldW, 32f);
            Place(field, new Vector2(x, y), new Vector2(fieldW, 32f));
            _field = field.GetComponent<InputField>();
            _field.characterLimit = 7;
            _field.textComponent.alignment = TextAnchor.MiddleCenter;
            _field.onValueChanged.AddListener(OnFieldChanged);
            _field.onEndEdit.AddListener(_ => _field.SetTextWithoutNotify(_value.ToString()));
            x += fieldW + gap;
            foreach (int step in new[] { 1, 10, 100 })
            {
                int s = step;
                Button(p, "+" + step, new Vector2(x, y), new Vector2(bw, 32f), 15, () => Set(_value + s));
                x += bw + gap;
            }

            // Slider: a copy of the game's split slider so it looks native. Its listeners are added at runtime
            // by SplitDialog, so the copy has none; persistent ones (if a game update adds any) are switched off.
            Slider src = ig.m_splitDialog.m_splitSlider;
            GameObject sliderGo = UnityEngine.Object.Instantiate(src.gameObject, p, false);
            sliderGo.name = "Slider";
            _slider = sliderGo.GetComponent<Slider>();
            _slider.onValueChanged.RemoveAllListeners();
            for (int i = 0; i < _slider.onValueChanged.GetPersistentEventCount(); i++)
                _slider.onValueChanged.SetPersistentListenerState(i, UnityEventCallState.Off);
            _slider.wholeNumbers = true;
            _slider.onValueChanged.AddListener(v => Set(Mathf.RoundToInt(v), fromSlider: true));
            Place(sliderGo, new Vector2(30f, -146f), new Vector2(W - 60f, 24f));

            // Quick picks
            float qw = 130f;
            float qx = (W - (3 * qw + 2 * 10f)) / 2f;
            GameObject stackBtn = Button(p, "", new Vector2(qx, -184f), new Vector2(qw, 30f), 14, () => Set(_stack));
            _stackButtonText = stackBtn.GetComponentInChildren<Text>();
            Button(p, "$sn_half", new Vector2(qx + qw + 10f, -184f), new Vector2(qw, 30f), 14, () => Set(Mathf.CeilToInt(_max / 2f)));
            Button(p, "$sn_max", new Vector2(qx + 2 * (qw + 10f), -184f), new Vector2(qw, 30f), 14, () => Set(_max));

            Text(p, "$sn_amount_hint", 12, new Color(0.7f, 0.7f, 0.7f), new Vector2(20f, -222f), new Vector2(W - 40f, 18f))
                .alignment = TextAnchor.MiddleCenter;

            Button(p, "$sn_ok", new Vector2(W / 2f - 135f, -244f), new Vector2(130f, 34f), 16, Accept);
            Button(p, "$sn_cancel", new Vector2(W / 2f + 5f, -244f), new Vector2(130f, 34f), 16, Hide);

            _root.SetActive(false);
        }

        private static void Place(GameObject go, Vector2 topLeft, Vector2 size)
        {
            var rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0f, 1f);
            rt.sizeDelta = size;
            rt.anchoredPosition = topLeft;
        }

        private static Text Text(Transform parent, string text, int size, Color color, Vector2 pos, Vector2 dim)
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

        // ------------------------------------------------------------------ value

        private void Set(int v, bool fromSlider = false)
        {
            _value = Mathf.Clamp(v, 1, _max);
            if (!fromSlider) _slider.SetValueWithoutNotify(_value);
            _field.SetTextWithoutNotify(_value.ToString());
            _field.MoveTextEnd(false);
        }

        private void OnFieldChanged(string text)
        {
            if (!int.TryParse(text, out int v)) return;
            _value = Mathf.Clamp(v, 1, _max);
            _slider.SetValueWithoutNotify(_value);
            if (v > _max) _field.SetTextWithoutNotify(_value.ToString()); // typing past the maximum shows the maximum
        }

        private void Accept()
        {
            NetworkSession.Entry entry = _entry;
            if (_field.isFocused && int.TryParse(_field.text, out int typed)) _value = Mathf.Clamp(typed, 1, _max);
            int amount = _value;
            Hide();
            if (entry != null) NetworkSession.TakeToPlayer(entry, amount);
        }

        /// <summary>Keyboard and wheel; called every frame by the terminal window while the dialog is open.</summary>
        public void Update()
        {
            if (!IsOpen) return;
            if (ZInput.GetKeyDown(KeyCode.Escape) || ZInput.GetButtonDown("JoyButtonB"))
            {
                Hide();
                return;
            }
            if (ZInput.GetKeyDown(KeyCode.Return) || ZInput.GetKeyDown(KeyCode.KeypadEnter))
            {
                Accept();
                return;
            }

            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            int step = ctrl ? _stack : shift ? 10 : 1;

            float wheel = Input.mouseScrollDelta.y;
            if (wheel > 0.01f) Set(_value + step);
            else if (wheel < -0.01f) Set(_value - step);

            if (!_field.isFocused)
            {
                if (Input.GetKeyDown(KeyCode.RightArrow) || Input.GetKeyDown(KeyCode.UpArrow)) Set(_value + step);
                if (Input.GetKeyDown(KeyCode.LeftArrow) || Input.GetKeyDown(KeyCode.DownArrow)) Set(_value - step);
            }
        }
    }
}
