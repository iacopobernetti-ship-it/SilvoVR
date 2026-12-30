using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Artemis.Vr
{
    /// <summary>
    /// Scrittura nella HUD: serve per il nickname prima di entrare in sessione e per il testo
    /// delle annotazioni.
    ///  - Sul VISORE: tastiera virtuale, da usare col raggio.
    ///  - Sul PC (nessun visore attivo, tastiera collegata: UsePhysical): SOLO la tastiera fisica.
    ///    I tasti virtuali non compaiono: col mouse sono piu' scomodi, e averli insieme a quella
    ///    vera confonde. Restano il titolo, il testo e l'indicazione Enter = OK, Esc = annulla.
    ///
    /// Copre TUTTO il pannello, schede comprese: mentre si scrive non si deve poter cambiare scheda
    /// e lasciare la tastiera aperta dietro. La crea VrHud (Keyboard), che la ricostruisce a ogni
    /// scena come il resto della HUD.
    ///
    /// Uso:  VrHud.Instance.Keyboard.Open("Nickname", attuale, 16, PlayerIdentity.Allowed, ok, annulla)
    /// ok riceve il testo gia' ripulito degli spazi in testa e in coda. Aprirla mentre e' gia'
    /// aperta annulla la scrittura precedente (ne riceve la callback di annullamento).
    ///
    /// Due fasi dei tasti: lettere (con maiuscole) e simboli, che comprende le lettere accentate
    /// italiane. Invio = OK, Esc = annulla, sul PC.
    /// </summary>
    public class VrKeyboard : MonoBehaviour
    {
        /// <summary>Vero mentre una tastiera e' aperta: i comandi da tastiera fisica (movimento WASD
        /// del PC) devono stare fermi.</summary>
        public static bool IsOpen { get; private set; }

        /// <summary>
        /// Fotogramma in cui la tastiera si e' chiusa. Sul PC Esc chiude l'app (EditorMousePointer):
        /// nel fotogramma in cui Esc ha annullato la scrittura quel tasto non deve contare ancora.
        /// </summary>
        public static int ClosedFrame { get; private set; } = -1;

        /// <summary>Vero se i tasti fisici sono della tastiera in questo fotogramma (aperta o
        /// appena chiusa).</summary>
        public static bool OwnsKeys => IsOpen || ClosedFrame == Time.frameCount;

        private static readonly string[] Letters =
            { "1234567890", "qwertyuiop", "asdfghjkl'", "zxcvbnm,.-" };
        private static readonly string[] Symbols =
            { "àèéìòù°%&=", "!?@#()/:;\"", "+*<>[]_~|\\", "€$£^{}`´¨§" };

        private const float RowHeight = 52f;

        private VrHud hud;
        private RectTransform root;
        private TMP_Text promptText, valueText, shiftLabel, symbolsLabel, physicalHint;
        private readonly List<GameObject> keyRows = new List<GameObject>();
        private readonly List<(TMP_Text label, int row, int col)> keys = new List<(TMP_Text, int, int)>();
        private Image shiftImage, symbolsImage;

        private string value = "";
        private string prompt = "";
        private int maxLength;
        private Func<char, bool> allow;
        private Action<string> onOk;
        private Action onCancel;
        private bool shift, symbols;
        private bool hooked;

        public void Init(VrHud owner) => hud = owner;

        /// <summary>Vero sul PC: nessun visore attivo e una tastiera collegata. Allora i tasti
        /// virtuali non si mostrano.</summary>
        public static bool UsePhysical =>
            !UnityEngine.XR.XRSettings.isDeviceActive && UnityEngine.InputSystem.Keyboard.current != null;

        private void OnDestroy()
        {
            // La HUD muore con la scena: una tastiera aperta non deve lasciare fermo il movimento.
            if (root != null && root.gameObject.activeSelf) IsOpen = false;
            Unhook();
        }

        /// <summary>Apre la tastiera. allow = filtro dei caratteri ammessi (null = tutti).</summary>
        public void Open(string promptLabel, string initial, int maxChars, Func<char, bool> allowChar,
                         Action<string> ok, Action cancel)
        {
            if (hud == null) return;
            if (root == null) Build();
            if (IsOpen) Finish(false);      // un'altra scrittura in corso: annullata

            value = Filter(initial ?? "", allowChar, maxChars);
            maxLength = Mathf.Max(1, maxChars);
            allow = allowChar;
            onOk = ok;
            onCancel = cancel;
            shift = symbols = false;
            prompt = promptLabel;

            // Sul PC (nessun visore attivo, tastiera collegata) si scrive SOLO con la tastiera
            // fisica: i tasti virtuali col mouse sono piu' scomodi, e averli entrambi confonde.
            // Il testo allora si prende tutto lo spazio dei tasti.
            bool physical = UsePhysical;
            foreach (var r in keyRows) r.SetActive(!physical);
            physicalHint.gameObject.SetActive(physical);
            SetHeight(valueText, physical ? 360f : 80f);

            root.SetAsLastSibling();
            root.gameObject.SetActive(true);
            IsOpen = true;
            Hook();
            RefreshKeys();
            RefreshValue();
        }

        /// <summary>Chiude senza confermare, come Cancel.</summary>
        public void Cancel() { if (IsOpen) Finish(false); }

        private static string Filter(string s, Func<char, bool> ok, int max)
        {
            var sb = new System.Text.StringBuilder();
            foreach (char c in s)
            {
                if (sb.Length >= max) break;
                if (!char.IsControl(c) && (ok == null || ok(c))) sb.Append(c);
            }
            return sb.ToString();
        }

        // ---------------------------------------------------------------- tasti

        private void Type(char c)
        {
            if (!IsOpen || char.IsControl(c)) return;
            if (allow != null && !allow(c)) return;
            if (value.Length >= maxLength) return;
            value += c;
            // Maiuscola per una lettera sola, come sulle tastiere dei telefoni.
            if (shift && char.IsLetter(c)) { shift = false; RefreshKeys(); }
            RefreshValue();
        }

        private void Backspace()
        {
            if (value.Length == 0) return;
            value = value.Substring(0, value.Length - 1);
            RefreshValue();
        }

        private void Finish(bool ok)
        {
            root.gameObject.SetActive(false);
            IsOpen = false;
            ClosedFrame = Time.frameCount;
            Unhook();
            var okCb = onOk; var cancelCb = onCancel;
            onOk = null; onCancel = null;
            if (ok) okCb?.Invoke(value.Trim());
            else cancelCb?.Invoke();
        }

        // ---------------------------------------------------------------- tastiera fisica (PC)

        private void Hook()
        {
            if (hooked || Keyboard.current == null) return;
            Keyboard.current.onTextInput += OnTextInput;
            hooked = true;
        }

        private void Unhook()
        {
            if (!hooked) return;
            if (Keyboard.current != null) Keyboard.current.onTextInput -= OnTextInput;
            hooked = false;
        }

        // Invio, Esc e Backspace arrivano anche come caratteri di controllo: Type li scarta, e
        // li gestisce Update.
        private void OnTextInput(char c) => Type(c);

        private void Update()
        {
            if (!IsOpen) return;
            var kb = Keyboard.current;
            if (kb == null) return;
            if (kb.escapeKey.wasPressedThisFrame) { Finish(false); return; }
            if (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame) { Finish(true); return; }
            if (kb.backspaceKey.wasPressedThisFrame) Backspace();
        }

        // ---------------------------------------------------------------- costruzione

        private void Build()
        {
            root = hud.CreateOverlay("Keyboard");
            var vlg = root.gameObject.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(10, 10, 10, 10);
            vlg.spacing = 6f;
            vlg.childAlignment = TextAnchor.UpperCenter;
            vlg.childControlWidth = true; vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true; vlg.childForceExpandHeight = false;

            promptText = hud.MakeLabel(root, "", 20);
            SetHeight(promptText, 28f);

            valueText = hud.MakeLabel(root, "", 24, TextAlignmentOptions.TopLeft);
            valueText.richText = false;     // il testo scritto si mostra cosi' com'e'
            valueText.textWrappingMode = TextWrappingModes.Normal;
            valueText.overflowMode = TextOverflowModes.Truncate;
            SetHeight(valueText, 80f);

            // Solo per la tastiera fisica: al posto dei tasti, come si conferma e come si annulla.
            physicalHint = hud.MakeLabel(root, "Type on the keyboard  ·  Enter = OK  ·  Esc = cancel", 18);
            SetHeight(physicalHint, 30f);

            for (int r = 0; r < Letters.Length; r++)
            {
                var row = hud.MakeRow(root, RowHeight);
                keyRows.Add(row.gameObject);
                SetSpacing(row, 4f);
                for (int c = 0; c < Letters[r].Length; c++)
                {
                    int rr = r, cc = c;
                    var b = hud.MakeButton(row, "", () => Type(KeyChar(rr, cc)));
                    keys.Add((b.button.GetComponentInChildren<TMP_Text>(), r, c));
                }
            }

            var bottom = hud.MakeRow(root, RowHeight);
            keyRows.Add(bottom.gameObject);
            SetSpacing(bottom, 4f);
            var sh = hud.MakeButton(bottom, "Shift", () => { shift = !shift; RefreshKeys(); });
            shiftImage = sh.image; shiftLabel = sh.button.GetComponentInChildren<TMP_Text>();
            var sy = hud.MakeButton(bottom, "àè?", () => { symbols = !symbols; RefreshKeys(); });
            symbolsImage = sy.image; symbolsLabel = sy.button.GetComponentInChildren<TMP_Text>();
            Widen(hud.MakeButton(bottom, "Space", () => Type(' ')).button, 3f);
            hud.MakeButton(bottom, "Del", Backspace);

            var actions = hud.MakeRow(root, RowHeight);
            keyRows.Add(actions.gameObject);
            hud.MakeButton(actions, "Cancel", () => Finish(false));
            Widen(hud.MakeButton(actions, "OK", () => Finish(true)).button, 2f);

            foreach (var k in keys) k.label.fontSize = 22;
            root.gameObject.SetActive(false);
        }

        private char KeyChar(int row, int col)
        {
            string set = symbols ? Symbols[row] : Letters[row];
            char c = set[Mathf.Clamp(col, 0, set.Length - 1)];
            return shift ? char.ToUpperInvariant(c) : c;
        }

        private void RefreshKeys()
        {
            foreach (var k in keys) k.label.text = KeyChar(k.row, k.col).ToString();
            shiftImage.color = shift ? hud.ActiveColor : hud.ButtonColor;
            symbolsImage.color = symbols ? hud.ActiveColor : hud.ButtonColor;
            if (shiftLabel != null) shiftLabel.text = "Shift";
            if (symbolsLabel != null) symbolsLabel.text = symbols ? "abc" : "àè?";
        }

        private void RefreshValue()
        {
            // Si mostra la coda: con un testo lungo conta l'ultima parola scritta.
            string shown = value.Length <= 220 ? value : "…" + value.Substring(value.Length - 220);
            valueText.text = shown + "|";
            promptText.text = prompt + "  (" + value.Length + "/" + maxLength + ")";
        }

        private static void SetHeight(TMP_Text t, float h)
        {
            var le = t.GetComponent<LayoutElement>();
            if (le != null) le.preferredHeight = h;
        }

        private static void SetSpacing(RectTransform row, float s)
        {
            var h = row.GetComponent<HorizontalLayoutGroup>();
            if (h != null) h.spacing = s;
        }

        private static void Widen(Button b, float flex)
        {
            var le = b.GetComponent<LayoutElement>();
            if (le != null) le.flexibleWidth = flex;
        }
    }
}
