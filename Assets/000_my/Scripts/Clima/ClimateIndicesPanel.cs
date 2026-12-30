using System;
using System.Collections;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Artemis.Vr;

namespace Artemis.Climate
{
    /// <summary>
    /// Regola di rischio per un indice: match sul nome (parole intere) e due soglie.
    /// higherIsWorse = true: valore alto = rischio. false: valore basso = rischio (es. giorni di comfort).
    /// </summary>
    [Serializable]
    public class IndexRiskRule
    {
        [Tooltip("Match sul nome indice, per PAROLE INTERE e senza maiuscole. Es. 'tropical nights'.")]
        public string keyContains = "";
        [Tooltip("true: valori alti = peggio; false: valori bassi = peggio.")]
        public bool higherIsWorse = true;
        [Tooltip("Soglia ARANCIONE (allarme).")]
        public float warn = 0f;
        [Tooltip("Soglia ROSSA (rischio).")]
        public float risk = 0f;
    }

    /// <summary>
    /// Scheda "Climate" della HUD: indici turistici dell'API FutureClimate, con la
    /// colorazione per rischio. Fase 1 del documento CaldanaMR (§5).
    ///
    /// Da dove viene: e' il ClimateIndicesPanel di CaldanaMR con la stessa LOGICA (richiesta,
    /// regole di rischio, match per parole intere, colorazione) e una VISTA diversa. Quello si
    /// appoggiava a un canvas costruito a mano in scena e collegato campo per campo in
    /// Inspector; qui la vista la costruisce VrHud a runtime, come PlacePanel. Con il cambio
    /// scena tradizionale una UI cablata in Inspector andrebbe ricostruita e ricollegata in
    /// ogni luogo: cinque copie dello stesso cablaggio, cinque posti dove un riferimento resta
    /// vuoto senza che nulla lo dica.
    ///
    /// Due viste nella stessa pagina, come in CaldanaMR: PARAMETRI (profilo, finestra e
    /// Apply) e RISULTATI (testo colorato, Back).
    ///
    /// SCENARIO E DATA NON SI SCELGONO QUI: si scelgono nella scheda Scenario (ScenarioPanel),
    /// insieme alle ore della simulazione termica. Qui si leggono e si mostrano nel riepilogo.
    ///
    /// I risultati si sfogliano A PAGINE e non con uno scroll: VrHud non ha una vista
    /// scorrevole, e trascinare una barra col raggio del controller e' scomodo. TextMeshPro sa
    /// gia' impaginare da se' (overflow Page): due pulsanti e nessun componente in piu'.
    ///
    /// Le scelte (finestra, modo, profilo, e data e scenario della scheda Scenario) stanno
    /// in ClimateContext:
    /// sopravvivono al cambio di luogo e, in sessione, sono quelle della GUIDA.
    ///
    /// MULTIPLAYER. Questa scheda e' tutta di CIASCUNO: profilo, finestra, Apply, pagine.
    /// Della guida sono solo data e scenario (scheda Scenario), che ognuno usa quando preme il
    /// proprio Apply. Nessuna richiesta viaggia in rete.
    ///
    /// NOTA DEGLI INDICI. Nei risultati chiunque ha "To note": trasforma l'ultimo risultato in una
    /// nota (scheda Notes) con parametri, valori e livello di rischio scritto per esteso, perche' i
    /// colori nel testo della nota non si conservano. La nota si piazza come le altre, con un clic
    /// su un muro. Questa scheda non conosce le annotazioni: lancia NoteRequested e chi gestisce
    /// le note (AnnotationPanel) risponde con report. Cosi' il codice del clima non dipende da
    /// quello delle annotazioni, e la scheda funziona anche in un'app senza note (il pulsante
    /// allora dice che le note non ci sono).
    ///
    /// Tutta la messaggistica e' in inglese, come in CaldanaMR e come i messaggi dell'API.
    ///
    /// Da mettere sull'oggetto App del prefab VrApp, insieme a FutureClimateClient.
    /// </summary>
    public class ClimateIndicesPanel : MonoBehaviour
    {
        [SerializeField] private string tabTitle = "Climate";

        [Tooltip("Vuoto = lo cerca sullo stesso oggetto, poi nella scena.")]
        [SerializeField] private FutureClimateClient client;

        [Header("Parametri")]
        [SerializeField] private int windowDaysStep = 5;
        [Tooltip("ID API dei profili turistici, nell'ordine del pulsante che li fa scorrere. " +
                 "historic_garden escluso per Caldana: e' un borgo, non una villa con giardino " +
                 "(documento CaldanaMR, §4.2).")]
        [SerializeField] private string[] tourismProfileIds = { "urban_cultural", "walking_outdoor" };
        [SerializeField] private string[] tourismProfileLabels = { "Urban", "Walking" };

        [Header("Colorazione rischio indici")]
        [SerializeField] private Color neutralColor = new Color(0.85f, 0.88f, 0.92f);
        [SerializeField] private Color greenColor = new Color(0.35f, 0.80f, 0.45f);
        [SerializeField] private Color orangeColor = new Color(0.96f, 0.62f, 0.20f);
        [SerializeField] private Color redColor = new Color(0.92f, 0.32f, 0.28f);

        [Tooltip("Regole di soglia per indice. Un indice senza regola resta neutro. Il match e' " +
                 "per PAROLE INTERE ('comfort days' NON matcha 'discomfort days'). Le soglie sono " +
                 "SEGNAPOSTO: vanno calibrate sul sito.")]
        [SerializeField] private IndexRiskRule[] riskRules =
        {
            // Conteggi di giorni/notti avversi: valore alto = peggio, 0 = verde.
            new IndexRiskRule { keyContains = "discomfort days",       higherIsWorse = true,  warn = 5,  risk = 15 },
            new IndexRiskRule { keyContains = "heat stress days",      higherIsWorse = true,  warn = 5,  risk = 15 },
            new IndexRiskRule { keyContains = "danger days",           higherIsWorse = true,  warn = 1,  risk = 5  },
            new IndexRiskRule { keyContains = "warning days",          higherIsWorse = true,  warn = 3,  risk = 10 },
            new IndexRiskRule { keyContains = "tropical nights",       higherIsWorse = true,  warn = 20, risk = 40 },
            new IndexRiskRule { keyContains = "very warm nights",      higherIsWorse = true,  warn = 15, risk = 30 },
            new IndexRiskRule { keyContains = "heavy rain days",       higherIsWorse = true,  warn = 5,  risk = 15 },
            new IndexRiskRule { keyContains = "high dtr days",         higherIsWorse = true,  warn = 10, risk = 20 },
            // Positivi: valore alto = meglio.
            new IndexRiskRule { keyContains = "comfort days",          higherIsWorse = false, warn = 20, risk = 10 },
        };

        private static readonly string[] WindowModeLabels = { "Centered", "Backward", "Forward" };

        /// <summary>
        /// Richiesta di una nota con gli indici: (titolo, testo, report). Chi la riceve usa report
        /// per i messaggi da mostrare qui (dove cliccare, salvata, errore).
        /// </summary>
        public static event Action<string, string, Action<string>> NoteRequested;

        /// <summary>Inizio del titolo delle note degli indici: le annotazioni lo usano per dar loro uno spillo diverso.</summary>
        public const string NoteTitlePrefix = "Climate indices";

        // Righe da 52 px invece dei 96 di default, e Apply sulla stessa riga della finestra.
        private const float RowHeight = 52f;

        // Ultima richiesta eseguita. Statica: tornando in un luogo non si rifa' la stessa
        // richiesta, ma chi entra in ritardo esegue subito quella della guida. Si confronta la
        // richiesta INTERA e non solo il numero: chi ha lavorato da solo prima di unirsi puo'
        // avere lo stesso numero della guida con scelte diverse.
        private static ClimateRequest lastFetched;

        private bool built, busy;
        private float nextRefresh;
        private RectTransform paramsView, resultsView;
        private TMP_Text summary, title, status, body;
        private Button profileButton;
        private GameObject noteButton;
        // L'ultimo risultato riuscito, gia' in forma di nota. Si compone quando arriva, con i
        // parametri di QUELLA richiesta: se poi si cambia finestra o profilo, la nota resta fedele
        // a cio' che si vede sullo schermo.
        private string noteTitle, noteText;
        private TMP_Text profileText, modeText;
        private VrHud hud;

        private void Update()
        {
            if (!built) { TryBuild(); return; }

            // Un Apply nuovo di questo visore: lo si esegue.
            var req = ClimateContext.IndicesRequest;
            if (req.Serial != 0 && !req.Equals(lastFetched) && !busy)
            {
                lastFetched = req;
                Fetch(req.Choice);
            }

            // Il ruolo cambia quando ci si collega: i pulsanti della guida vanno riaccesi/spenti.
            if (Time.unscaledTime >= nextRefresh)
            {
                nextRefresh = Time.unscaledTime + 0.5f;
                Refresh();
            }
        }

        private void OnDestroy() { ClimateContext.OnChanged -= Refresh; }

        // ---------------------------------------------------------------- costruzione

        /// Si costruisce appena c'e' la HUD, senza pretese sul primo frame: l'ordine di Awake
        /// fra componenti non e' garantito.
        private void TryBuild()
        {
            hud = VrHud.Instance;
            if (hud == null) return;

            if (client == null) client = GetComponent<FutureClimateClient>();
            if (client == null) client = FindFirstObjectByType<FutureClimateClient>();

            var page = hud.CreateTab(tabTitle);
            paramsView = MakeView(page, "ClimateParams");
            resultsView = MakeView(page, "ClimateResults");

            // ---- parametri ----
            summary = hud.MakeLabel(paramsView, "", 18);
            SetHeight(summary, 44f);

            // Il profilo e' UN pulsante che fa scorrere le scelte, non uno per profilo.
            var rowProfile = hud.MakeRow(paramsView, RowHeight);
            profileButton = hud.MakeButton(rowProfile, "",
                () => ClimateContext.CycleProfile(tourismProfileIds.Length)).button;
            profileText = profileButton.GetComponentInChildren<TMP_Text>();

            var rowWindow = hud.MakeRow(paramsView, RowHeight);
            hud.MakeButton(rowWindow, "- 5 d", () => ClimateContext.ShiftWindow(-windowDaysStep));
            hud.MakeButton(rowWindow, "+ 5 d", () => ClimateContext.ShiftWindow(+windowDaysStep));
            var bm = hud.MakeButton(rowWindow, "", ClimateContext.CycleWindowMode);
            modeText = bm.button.GetComponentInChildren<TMP_Text>();
            // Apply non esegue: registra la richiesta. La esegue Update, su questo visore come
            // su quelli dei visitatori: un solo percorso per tutti.
            hud.MakeButton(rowWindow, "Apply", ClimateContext.RequestIndices);

            // ---- risultati ----
            title = hud.MakeLabel(resultsView, "", 19);
            status = hud.MakeLabel(resultsView, "", 15);

            body = hud.MakeLabel(resultsView, "", 17, TextAlignmentOptions.TopLeft);
            var le = body.GetComponent<LayoutElement>();
            le.preferredHeight = 140f; le.flexibleHeight = 1f;   // cresce quando la diagnostica e' spenta
            body.richText = true;                                // per i tag <color>
            body.overflowMode = TextOverflowModes.Page;           // impaginazione al posto dello scroll

            var rowNav = hud.MakeRow(resultsView, RowHeight);
            hud.MakeButton(rowNav, "< Prev", () => TurnPage(-1));
            hud.MakeButton(rowNav, "Back", ShowParams);
            hud.MakeButton(rowNav, "Next >", () => TurnPage(+1));
            noteButton = hud.MakeButton(rowNav, "To note", RequestNote).button.gameObject;

            ClimateContext.OnChanged += Refresh;
            built = true;
            ShowParams();
            Refresh();
        }

        /// Una colonna dentro la pagina: le due viste sono sorelle, e se ne accende una sola.
        private static RectTransform MakeView(Transform page, string name)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(LayoutElement));
            go.transform.SetParent(page, false);
            var v = go.GetComponent<VerticalLayoutGroup>();
            v.childAlignment = TextAnchor.UpperCenter; v.spacing = 10f;
            v.childControlWidth = true; v.childControlHeight = true;
            v.childForceExpandWidth = true; v.childForceExpandHeight = false;
            var le = go.GetComponent<LayoutElement>();
            le.flexibleWidth = 1f; le.flexibleHeight = 1f;
            return go.GetComponent<RectTransform>();
        }

        private static void SetHeight(TMP_Text t, float h)
        {
            var le = t.GetComponent<LayoutElement>();
            if (le != null) le.preferredHeight = h;
        }

        // ---------------------------------------------------------------- viste

        private void ShowParams()
        {
            paramsView.gameObject.SetActive(true);
            resultsView.gameObject.SetActive(false);
        }

        private void ShowResults()
        {
            paramsView.gameObject.SetActive(false);
            resultsView.gameObject.SetActive(true);
        }

        private void Refresh()
        {
            if (!built) return;

            bool canEdit = ClimateContext.CanEdit;
            // Le note le scrive chiunque (scheda Notes): "To note" c'e' per tutti.
            if (!noteButton.activeSelf) noteButton.SetActive(true);
            // Data e scenario vengono dalla scheda Scenario: lo si dice, perche' qui non c'e'
            // modo di cambiarli. "by guide" sulla prima riga, che e' corta.
            summary.text = ClimateContext.Describe(ClimateContext.Snapshot()) +
                           (canEdit ? "  (Scenario tab)" : "  ·  by guide") + "\n" +
                           $"window {ClimateContext.WindowDays} days, {ClimateContext.WindowModes[ClimateContext.WindowMode]}";

            profileText.text = "Profile: " + ProfileLabel(ClimateContext.Profile);
            modeText.text = WindowModeLabels[ClimateContext.WindowMode];
        }

        private string ProfileLabel(int profile)
        {
            if (tourismProfileLabels != null && profile < tourismProfileLabels.Length &&
                !string.IsNullOrEmpty(tourismProfileLabels[profile]))
                return tourismProfileLabels[profile];
            return ProfileId(profile);
        }

        private string ProfileId(int profile)
        {
            if (tourismProfileIds == null || tourismProfileIds.Length == 0) return "urban_cultural";
            string id = tourismProfileIds[Mathf.Clamp(profile, 0, tourismProfileIds.Length - 1)];
            return string.IsNullOrEmpty(id) ? "urban_cultural" : id;
        }

        // ---------------------------------------------------------------- richiesta

        private void Fetch(ClimateChoice ch)
        {
            if (busy) return;

            ShowResults();
            title.text = "Tourism";
            body.text = "";
            noteTitle = noteText = null;   // il risultato vecchio non e' piu' quello sullo schermo
            body.pageToDisplay = 1;

            if (client == null)
            {
                // Lo si dice in HUD e non solo nel log: in visore il log non si legge.
                status.text = "Climate client not found on the app object.";
                return;
            }

            status.text = "Loading...";
            StartCoroutine(FetchRoutine(ch));
        }

        /// Data e scenario vengono dalla RICHIESTA della guida, non dalle scelte correnti: se la
        /// guida ha gia' spostato l'anno dopo Apply, si interroga comunque quello che ha applicato.
        /// Finestra e profilo sono invece quelli di QUESTO visore.
        private IEnumerator FetchRoutine(ClimateChoice ch)
        {
            busy = true;
            FutureClimateClient.WindowResult res = null;

            string scenario = ClimateContext.ScenarioId(ch.Scenario);
            string mode = ClimateContext.WindowModes[Mathf.Clamp(ClimateContext.WindowMode, 0, ClimateContext.WindowModes.Length - 1)];
            int windowDays = ClimateContext.WindowDays;

            yield return client.FetchTourismWindow(scenario, ch.Year, ch.Month,
                                                   ch.Day, windowDays, mode, ProfileId(ClimateContext.Profile),
                                                   r => res = r);

            busy = false;

            if (res == null || !res.ok)
            {
                // Il messaggio dell'API (in inglese) arriva com'e': una data fuori periodo deve
                // spiegarsi da sola, senza rompere nulla.
                status.text = res != null ? res.error : "No response from the climate API.";
                body.text = "";
                yield break;
            }

            title.text = res.headerLine;
            body.text = BuildColoredBody(res);
            noteTitle = NoteTitlePrefix + " · " + "Tourism (" + ProfileLabel(ClimateContext.Profile) + ")";
            noteText = BuildNoteText(res, ch, mode, windowDays);
            body.pageToDisplay = 1;

            // Il numero di pagine si conosce solo dopo che il layout ha dato al testo la sua
            // altezza vera, cioe' al frame dopo: chiederlo subito darebbe il conto sbagliato.
            yield return null;
            UpdatePageStatus();
        }

        // ---------------------------------------------------------------- nota

        private void RequestNote()
        {
            if (noteText == null) { status.text = "No results to save yet: press Apply first."; return; }
            if (NoteRequested == null) { status.text = "Notes are not available in this app."; return; }
            NoteRequested(noteTitle, noteText, msg => { if (status != null) status.text = msg; });
        }

        /// <summary>
        /// Il testo della nota: parametri della richiesta, intestazione e periodo dell'API, un indice
        /// per riga con il livello di rischio fra parentesi (RISK, ALERT, OK; niente per gli indici
        /// senza regola), poi le note dell'API.
        /// </summary>
        private string BuildNoteText(FutureClimateClient.WindowResult res, ClimateChoice ch, string mode, int windowDays)
        {
            var sb = new StringBuilder();
            sb.Append(ClimateContext.Describe(ch)).Append(" · window ").Append(windowDays).Append(" days, ").Append(mode).Append('\n');
            if (!string.IsNullOrEmpty(res.headerLine)) sb.Append(res.headerLine).Append('\n');
            if (!string.IsNullOrEmpty(res.periodText)) sb.Append(res.periodText).Append('\n');
            if (res.indices != null)
                foreach (var e in res.indices)
                {
                    if (e == null) continue;
                    sb.Append("- ").Append(e.name).Append(": ").Append(e.valueText);
                    string level = !e.hasValue ? "" : RiskWord(Classify(e.name, e.value));
                    if (level != "") sb.Append(" [").Append(level).Append(']');
                    sb.Append('\n');
                }
            if (res.notes != null && res.notes.Count > 0)
            {
                sb.Append("Notes:\n");
                foreach (var n in res.notes) sb.Append("- ").Append(n).Append('\n');
            }
            return sb.ToString().TrimEnd();
        }

        private static string RiskWord(Risk r) =>
            r == Risk.Red ? "RISK" : r == Risk.Orange ? "ALERT" : r == Risk.Green ? "OK" : "";

        // ---------------------------------------------------------------- pagine

        private void TurnPage(int delta)
        {
            body.ForceMeshUpdate();
            int pages = Mathf.Max(1, body.textInfo.pageCount);
            body.pageToDisplay = Mathf.Clamp(body.pageToDisplay + delta, 1, pages);
            UpdatePageStatus();
        }

        private void UpdatePageStatus()
        {
            body.ForceMeshUpdate();
            int pages = Mathf.Max(1, body.textInfo.pageCount);
            status.text = pages > 1 ? $"page {body.pageToDisplay} / {pages}" : "";
        }

        // ---------------------------------------------------------------- colorazione

        private enum Risk { Neutral, Green, Orange, Red }

        private string BuildColoredBody(FutureClimateClient.WindowResult res)
        {
            var sb = new StringBuilder();

            if (!string.IsNullOrEmpty(res.periodText))
                sb.Append(Wrap(res.periodText, neutralColor)).Append("\n\n");

            if (res.indices != null && res.indices.Count > 0)
            {
                foreach (var e in res.indices)
                    sb.Append(Wrap("- " + e.name + ": " + e.valueText, ColorFor(e))).Append('\n');
            }
            else
            {
                sb.Append(Wrap("No indices returned for this window.", neutralColor)).Append('\n');
            }

            if (res.notes != null && res.notes.Count > 0)
            {
                sb.Append('\n').Append(Wrap("Notes", neutralColor)).Append('\n');
                foreach (var n in res.notes)
                    sb.Append(Wrap("- " + n, neutralColor)).Append('\n');
            }

            return sb.ToString();
        }

        private Color ColorFor(FutureClimateClient.IndexEntry e)
        {
            if (e == null || !e.hasValue) return neutralColor;
            switch (Classify(e.name, e.value))
            {
                case Risk.Green:  return greenColor;
                case Risk.Orange: return orangeColor;
                case Risk.Red:    return redColor;
                default:          return neutralColor;
            }
        }

        private Risk Classify(string name, float value)
        {
            if (riskRules == null || string.IsNullOrEmpty(name)) return Risk.Neutral;
            string lname = name.ToLowerInvariant();
            foreach (var r in riskRules)
            {
                if (r == null || string.IsNullOrEmpty(r.keyContains)) continue;
                if (!TokenMatch(lname, r.keyContains.ToLowerInvariant())) continue;

                if (r.higherIsWorse)
                {
                    if (value >= r.risk) return Risk.Red;
                    if (value >= r.warn) return Risk.Orange;
                    return Risk.Green;
                }
                if (value <= r.risk) return Risk.Red;
                if (value <= r.warn) return Risk.Orange;
                return Risk.Green;
            }
            return Risk.Neutral;
        }

        /// Match per PAROLE INTERE contigue: "comfort days" NON matcha "discomfort days".
        /// Con una semplice ricerca di sottostringa i giorni di disagio si colorerebbero con la
        /// regola dei giorni di comfort, cioe' al contrario.
        private static bool TokenMatch(string nameLower, string keyLower)
        {
            char[] sep = { ' ', '\t' };
            string[] nameTok = nameLower.Split(sep, StringSplitOptions.RemoveEmptyEntries);
            string[] keyTok = keyLower.Split(sep, StringSplitOptions.RemoveEmptyEntries);
            if (keyTok.Length == 0 || keyTok.Length > nameTok.Length) return false;

            for (int i = 0; i + keyTok.Length <= nameTok.Length; i++)
            {
                bool all = true;
                for (int j = 0; j < keyTok.Length; j++)
                    if (nameTok[i + j] != keyTok[j]) { all = false; break; }
                if (all) return true;
            }
            return false;
        }

        private static string Wrap(string text, Color c) =>
            "<color=#" + ColorUtility.ToHtmlStringRGB(c) + ">" + text + "</color>";
    }
}
