using UnityEngine;
using UnityEngine.UI;
using TMPro;
using Artemis.Vr;
using Artemis.Session;

namespace Artemis.Regeneration
{
    /// <summary>
    /// Scheda "Climate": scenario SSP e decade che alimentano l'aridita' del FIS, quindi la
    /// quantita' di rinnovazione che compare nelle buche. E' il comando piu' "didattico" della
    /// simulazione — la stessa martellata sotto ssp126 e sotto ssp585 da' esiti diversi, ed e'
    /// esattamente il confronto che si vuole far vedere in aula.
    ///
    /// Si registra solo dove c'e' un FutureClimateClient, quindi nella sola scena Simulation.
    ///
    /// TRE INDICI, non nove. La versione precedente mostrava sei numeri grezzi (P e T annuali,
    /// P e T estive) piu' due De Martonne piu' l'aridita': in visore, su un pannello letto in
    /// piedi in mezzo a una classe, era una tabella che nessuno leggeva. Restano i tre che
    /// raccontano la catena per intero, e sono gli stessi che ClimateSensitivityProbe stampa
    /// quando si deve capire perche' il modello non risponde:
    ///   T estiva      — il segnale climatico che si muove davvero fra scenari a questo sito;
    ///   De Martonne   — l'indice di aridita' classico, quello con un nome che il forestale sa;
    ///   aridita' 0-1  — cio' che ENTRA nel FIS, e quindi l'unico numero che spiega la
    ///                   rinnovazione che si vedra' nelle buche.
    /// I valori grezzi restano nel log di FutureClimateClient, dove servono per la taratura.
    ///
    /// PUBBLICAZIONE PER RICONCILIAZIONE, non per evento. Prima il docente pubblicava solo in
    /// OnClimateUpdated, che parte soltanto se la chiamata all'API riesce: se falliva, o se il
    /// primo fetch finiva prima dell'iscrizione, gli studenti restavano ai valori iniziali di
    /// SessionState (ssp245, 2041) mentre il docente — che legge il proprio client — vedeva
    /// tutto giusto. Ora a ogni Refresh il docente confronta il proprio stato con quello
    /// condiviso e lo riallinea se differisce: la scelta (scenario, decade) arriva subito agli
    /// studenti, gli indici appena ci sono.
    ///
    /// La chiamata all'API e' asincrona: durante l'attesa i valori PRECEDENTI restano a schermo
    /// con un puntino di attesa accanto, invece di lasciare il pannello vuoto.
    /// </summary>
    public class ClimatePanel : MonoBehaviour
    {
        [SerializeField] private string tabTitle = "Climate";
        [Tooltip("Decadi selezionabili (anno iniziale).")]
        [SerializeField] private int[] decades = { 2030, 2050, 2070, 2090 };

        private bool built;
        private float nextRefresh;
        private FutureClimateClient client;

        private readonly System.Collections.Generic.Dictionary<string, Image> sspImages =
            new System.Collections.Generic.Dictionary<string, Image>();
        private readonly System.Collections.Generic.Dictionary<int, Image> decadeImages =
            new System.Collections.Generic.Dictionary<int, Image>();

        // I pulsanti, non solo le loro immagini: agli studenti servono VISIBILI ma inerti, e per
        // renderli inerti serve il Button.
        private readonly System.Collections.Generic.List<Button> pickerButtons =
            new System.Collections.Generic.List<Button>();
        private TMP_Text periodLabel, indicesLabel, aridityLabel, statusLabel;
        private RectTransform sspRow, decRow;
        private TMP_Text sspTitle, decTitle;
        private bool waiting;

        private void Update()
        {
            if (!built) { TryBuild(); return; }
            if (Time.time < nextRefresh) return;
            nextRefresh = Time.time + 0.3f;
            Refresh();
        }

        private void OnDestroy()
        {
            if (client != null) client.OnClimateUpdated -= OnUpdated;
        }

        private void TryBuild()
        {
            var hud = VrHud.Instance;
            if (hud == null) return;

            client = FutureClimateClient.Instance;
            if (client == null) { enabled = false; return; }   // non e' la scena giusta
            if (!VrSession.WorkAllowed) return;                // attende la sessione

            var page = hud.CreateTab(tabTitle);
            sspTitle = hud.MakeLabel(page, "Emission scenario", 16);

            sspRow = hud.MakeRow(page);
            foreach (var ssp in FutureClimateClient.Scenarios)
            {
                string s = ssp;                                  // copia per la closure
                var (btn, img) = hud.MakeButton(sspRow, s.ToUpperInvariant(), () => SelectScenario(s));
                sspImages[s] = img;
                pickerButtons.Add(btn);
            }

            decTitle = hud.MakeLabel(page, "Decade", 16);
            decRow = hud.MakeRow(page);
            foreach (var d in decades)
            {
                int y = d;
                var (btn, img) = hud.MakeButton(decRow, y.ToString(), () => SelectDecade(y));
                decadeImages[y] = img;
                pickerButtons.Add(btn);
            }

            periodLabel  = hud.MakeLabel(page, "", 17);
            indicesLabel = hud.MakeLabel(page, "", 19);
            aridityLabel = hud.MakeLabel(page, "", 22);
            statusLabel  = hud.MakeLabel(page, "", 14);

            client.OnClimateUpdated += OnUpdated;
            built = true;
            Refresh();
        }

        /// Solo chi ha il comando sceglie (docente, o chi lavora da solo).
        private void SelectScenario(string ssp)
        {
            if (client == null || !VrSession.CanCommand) return;
            waiting = true;
            client.SetScenarioOnly(ssp);
        }

        private void SelectDecade(int start)
        {
            if (client == null || !VrSession.CanCommand) return;
            waiting = true;
            client.SetDecade(start);
        }

        /// Arrivo di un dato climatico dal PROPRIO client. La pubblicazione verso gli studenti
        /// non sta piu' qui ma in Refresh (vedi PublishIfChanged).
        private void OnUpdated()
        {
            waiting = false;

            // Se una martellata c'e' gia', il nuovo scenario si applica SUBITO alle buche
            // esistenti. Solo per chi e' FONTE del dato (docente, o chi lavora da solo): lo
            // studente riceve il clima della classe da SetSharedClimate sul suo StandBuilder, e
            // riapplicare qui il clima del PROPRIO client sovrascriverebbe quello condiviso.
            if (VrSession.CanCommand)
            {
                var b = FindFirstObjectByType<StandBuilder>();
                if (b != null && b.FelledCount > 0) b.ReapplyClimate();
            }

            Refresh();
        }

        /// <summary>
        /// Il docente riallinea lo stato condiviso al proprio, se differisce. Scenario e decade
        /// passano sempre — sono cio' che lo studente deve vedere illuminato anche se l'API non
        /// risponde. Senza dati: l'aridita' condivisa resta quella che c'era (uno 0 darebbe la
        /// rinnovazione massima nelle buche degli studenti) e gli indici a zero tengono
        /// HasClimateData falso, cosi' lo studente legge "attesa" e non numeri inventati.
        /// Costo trascurabile: sei confronti ogni 0,3 s, e una scrittura solo quando cambia qualcosa.
        /// </summary>
        private void PublishIfChanged(SessionState st)
        {
            bool has   = client.HasData;
            float arid = has ? Mathf.Clamp01(client.Aridity01) : st.Aridity.Value;
            float tS   = has ? client.SummerMeanTempC  : 0f;
            float dm   = has ? client.DeMartonneSummer : 0f;

            bool same = st.Scenario.Value.ToString() == client.Scenario
                     && st.StartYear.Value == client.StartYear
                     && st.EndYear.Value   == client.EndYear
                     && Mathf.Approximately(st.Aridity.Value, arid)
                     && Mathf.Approximately(st.SummerTempC.Value, tS)
                     && Mathf.Approximately(st.DeMartonneSummer.Value, dm);
            if (same) return;

            st.SetClimate(client.Scenario, client.StartYear, client.EndYear, arid, tS, dm);
        }

        private void Refresh()
        {
            var hud = VrHud.Instance;
            if (hud == null || client == null || !built) return;

            var st = SessionState.Instance;
            bool inSession = st != null && st.IsSpawned;

            // Il docente e' la fonte: prima riallinea lo stato condiviso, poi disegna.
            if (inSession && VrSession.IsTeacher) PublishIfChanged(st);

            // In sessione lo studente mostra lo stato CONDIVISO, non quello del proprio client:
            // il suo FutureClimateClient non segue le scelte del docente.
            bool shared = inSession && !VrSession.IsTeacher;

            // I selettori si VEDONO SEMPRE, anche allo studente: sono l'informazione principale
            // della scheda (il parametro sotto cui si osserva il bosco). Poterli premere no.
            bool canPick = VrSession.CanCommand;
            foreach (var b in pickerButtons) if (b != null) b.interactable = canPick;
            if (sspTitle != null)
                SetLine(sspTitle, canPick ? "Emission scenario" : "Emission scenario (set by the teacher)");
            if (decTitle != null)
                SetLine(decTitle, canPick ? "Decade" : "Decade (set by the teacher)");

            string curScenario = shared ? st.Scenario.Value.ToString() : client.Scenario;
            int curStart = shared ? st.StartYear.Value : client.StartYear;
            int curEnd   = shared ? st.EndYear.Value   : client.EndYear;

            // Il verde marca sempre la scelta in vigore, per tutti. Le altre voci restano piu'
            // spente per chi non puo' sceglierle: si capisce che sono da leggere, non da premere.
            Color idle = canPick ? hud.ButtonColor : new Color(0.16f, 0.16f, 0.16f, 1f);
            foreach (var kv in sspImages)
                kv.Value.color = kv.Key == curScenario ? hud.ActiveColor : idle;
            foreach (var kv in decadeImages)
                kv.Value.color = kv.Key == curStart ? hud.ActiveColor : idle;

            SetLine(periodLabel, $"{curScenario.ToUpperInvariant()}   {curStart}-{curEnd}");

            // --- i tre indici, dalla fonte giusta ---------------------------------------------
            bool hasData = shared ? st.HasClimateData : client.HasData;
            float tSummer = shared ? st.SummerTempC.Value      : client.SummerMeanTempC;
            float dmS     = shared ? st.DeMartonneSummer.Value : client.DeMartonneSummer;
            float aridS   = shared ? st.Aridity.Value          : client.Aridity01;

            if (!hasData)
            {
                SetLine(indicesLabel, "");
                SetLine(aridityLabel, "");
                SetLine(statusLabel, waiting ? "querying the climate service…"
                                             : (shared ? "waiting for the climate data"
                                                       : "no climate data yet"));
                return;
            }

            SetLine(indicesLabel, $"summer T {tSummer:F1} °C     De Martonne {dmS:F1}");
            SetLine(aridityLabel, $"aridity  {aridS:F2}" + Bar(aridS));

            SetLine(statusLabel, waiting ? "updating…"
                               : shared ? "the teacher sets the scenario for the class"
                               : "fell again to apply this scenario to a new gap");
        }

        /// <summary>
        /// Scrive un'etichetta E le da' l'altezza che le serve. VrHud.MakeLabel fissa
        /// preferredHeight a UNA riga, ma quando TMP manda a capo un testo lungo la seconda riga
        /// finisce sopra l'etichetta successiva. Vuota = altezza zero, niente buchi.
        /// </summary>
        private static void SetLine(TMP_Text t, string text)
        {
            if (t == null) return;
            if (t.text != text) t.text = text;

            var le = t.GetComponent<LayoutElement>();
            if (le == null) return;

            if (string.IsNullOrEmpty(text))
            {
                if (le.preferredHeight != 0f) le.preferredHeight = 0f;
                return;
            }

            t.ForceMeshUpdate();
            int lines = Mathf.Max(1, t.textInfo.lineCount);
            float h = (t.fontSize + 6f) * lines + 8f;
            if (!Mathf.Approximately(le.preferredHeight, h)) le.preferredHeight = h;
        }

        /// <summary>
        /// Barretta di dieci tacche accanto all'aridita': in aula la si guarda da lontano, e la
        /// lunghezza si legge in un colpo d'occhio anche senza mettere a fuoco la cifra.
        /// </summary>
        private static string Bar(float v01)
        {
            int n = Mathf.Clamp(Mathf.RoundToInt(Mathf.Clamp01(v01) * 10f), 0, 10);
            return "   [" + new string('#', n) + new string('-', 10 - n) + "]";
        }
    }
}
