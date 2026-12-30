using System.Collections.Generic;
using UnityEngine;
using Artemis.Inventory;
using Artemis.Regeneration;
using Artemis.Vr;

namespace Artemis.Session
{
    /// <summary>
    /// Allinea la scena Simulation allo stato condiviso, cosi' ogni visore mostra lo STESSO
    /// bosco, le stesse proposte e la stessa rinnovazione.
    ///
    ///  - soprassuolo: lo pubblica il docente entrando (il suo inventario dell'area di
    ///    provenienza) e ogni studente lo ricostruisce dal contenuto ricevuto — mai dai propri
    ///    file, che contengono i SUOI rilievi e darebbero a ciascuno un bosco diverso;
    ///  - abbattimenti: ogni turno si riapplica localmente con il SEME condiviso, quindi le
    ///    piantine nascono negli stessi punti ovunque, anche per chi si collega a lezione
    ///    iniziata: gli basta riapplicare i turni in ordine;
    ///  - clima: lo sceglie il docente, gli altri lo subiscono — ed e' giusto cosi', e' il
    ///    parametro della lezione.
    ///
    /// Fuori sessione non fa nulla, quindi la scena resta perfettamente usabile da soli.
    /// Va sull'oggetto SimTools della scena Simulation, accanto a StandBuilder.
    /// </summary>
    public class SimulationSyncVR : MonoBehaviour
    {
        [SerializeField] private StandBuilder builder;

        [Tooltip("Secondi di attesa prima di segnalare che il docente non ha alberi da " +
                 "condividere. Serve una tolleranza: nei primi istanti StandBuilder puo' non " +
                 "aver ancora costruito, e un allarme immediato sarebbe un falso allarme a ogni " +
                 "ingresso in simulazione.")]
        [SerializeField] private float waitBeforeComplaining = 3f;

        private int builtInventoryVersion = -1;
        private bool published;
        private int appliedRounds;
        private string lastClimate = "";
        private float startedAt;
        private bool complained;

        /// <summary>Diagnostica leggibile in visore: la mostra SimulationPanel.</summary>
        public string Diagnostics { get; private set; } = "";

        /// <summary>Turni gia' applicati su QUESTO client. Letto dal benchmark.</summary>
        public int AppliedRounds => appliedRounds;

        /// <summary>Durata (ms) dell'ultimo FellMany: abbattimento, FIS e rinnovazione insieme.</summary>
        public float LastFellMs { get; private set; }

        private void Start()
        {
            if (builder == null) builder = FindFirstObjectByType<StandBuilder>();
            startedAt = Time.time;
        }

        private void Update()
        {
            var st = SessionState.Instance;
            if (st == null || !st.IsSpawned || builder == null) return;

            // Il clima PRIMA dei turni: chi si collega a lezione iniziata li riapplica tutti in
            // questo stesso frame, e senza il clima condiviso li valuterebbe con quello di ripiego.
            SyncClimate(st);
            if (SyncInventory(st)) SyncFelling(st);

            Diagnostics =
                $"{(VrSession.IsTeacher ? "teacher" : "student")} · shared {st.Inventory.Count} stems · " +
                $"local {(builder.OriginalStems != null ? builder.OriginalStems.Count : 0)} · " +
                $"published {published} · rounds {appliedRounds}/{st.RoundCount} · area '{st.PlotId.Value}'";
        }

        // ---- soprassuolo ---------------------------------------------------------------------

        /// Vero quando il soprassuolo locale corrisponde a quello condiviso: solo allora ha senso
        /// applicarvi i turni di abbattimento.
        private bool SyncInventory(SessionState st)
        {
            if (st.Inventory == null) return false;

            // Il docente pubblica UNA volta a ogni ingresso, prima di qualunque altra cosa. Finche'
            // non l'ha fatto, cio' che sta nello stato condiviso puo' essere il bosco dell'area
            // visitata prima, e non va ne' costruito ne' martellato.
            if (VrSession.IsTeacher && !published) return PublishOnEntry(st);

            int version = SharedVersion(st);
            if (version == builtInventoryVersion) return st.Inventory.Count > 0;

            // Lista vuota: se qui non si e' ancora costruito nulla di condiviso si aspetta; se
            // invece un bosco c'era, il docente l'ha ritirato e resta il solo piano.
            if (st.Inventory.Count == 0 && builtInventoryVersion == -1) return false;

            builder.SetPlotArea(st.PlotAreaM2.Value);
            builder.BuildShared(st.ReadInventory(), st.PlotId.Value.ToString());

            builtInventoryVersion = version;
            appliedRounds = 0;          // un nuovo bosco riparte intatto
            return st.Inventory.Count > 0;
        }

        /// <summary>
        /// Il docente condivide il proprio soprassuolo appena entra: la classe comincia gia'
        /// allineata, senza che nessuno debba premere nulla.
        ///
        /// Si pubblica se l'inventario condiviso e' DIVERSO dal proprio, non solo se e' vuoto:
        /// SessionState sopravvive ai cambi di scena, quindi entrando in Simulation da Silvo02 dopo
        /// una lezione su Silvo01 la lista e' piena, ma e' il bosco sbagliato. Se invece e' lo
        /// stesso, non si tocca nulla e la martellata in corso si riapplica com'era.
        /// </summary>
        private bool PublishOnEntry(SessionState st)
        {
            var stems = builder.OriginalStems;
            if (stems == null || stems.Count == 0)
            {
                // Il docente non ha ancora un soprassuolo da condividere. Puo' essere questione
                // di un frame (StandBuilder deve ancora costruire) oppure di un inventario vuoto
                // per quell'area — che e' un errore d'uso, non un guasto, e va detto invece di
                // lasciare una classe davanti a un prato.
                if (Time.time - startedAt > waitBeforeComplaining && !complained)
                {
                    complained = true;
                    Debug.LogWarning($"[SimulationSyncVR] il docente non ha alberi da condividere " +
                                     $"per l'area '{builder.CurrentAreaId}': rileva qualche pianta " +
                                     "prima di aprire la simulazione.");
                    if (st.Inventory.Count > 0) st.PublishInventory(null);   // via il bosco dell'area precedente
                }
                return false;
            }

            float area = AreaM2Of(builder.CurrentAreaId);
            builder.SetPlotArea(area);          // stessi indici per ettaro degli studenti

            if (!SameStand(st, stems, builder.CurrentAreaId))
            {
                st.SetPlot(builder.CurrentAreaId, area);
                st.PublishInventory(new List<StemRecord>(stems));
                Debug.Log($"[SimulationSyncVR] condiviso il soprassuolo di '{builder.CurrentAreaId}' " +
                          $"({stems.Count} alberi, {area:F0} m²).");
            }
            published = true;

            // Il soprassuolo pubblicato E' quello che il docente ha GIA' costruito in locale
            // (StandBuilder.Start l'ha caricato dal suo file un attimo fa): si marca la versione
            // come gia' costruita, altrimenti al frame successivo verrebbe rifatto identico —
            // doppio build, doppio riposizionamento del rig, doppio OnRebuilt.
            builtInventoryVersion = SharedVersion(st);
            appliedRounds = 0;
            return true;
        }

        /// Impronta del CONTENUTO condiviso. Conteggio, primo e ultimo id non bastano: due aree con
        /// lo stesso numero di alberi, numerati allo stesso modo, risulterebbero lo stesso bosco.
        private static int SharedVersion(SessionState st)
        {
            int h = st.PlotId.Value.ToString().GetHashCode();
            for (int i = 0; i < st.Inventory.Count; i++) h = Fold(h, st.Inventory[i]);
            return h == -1 ? 0 : h;     // -1 e' riservato a "nulla di costruito"
        }

        private static bool SameStand(SessionState st, IReadOnlyList<StemRecord> stems, string areaId)
        {
            if (st.PlotId.Value.ToString() != areaId || st.Inventory.Count != stems.Count) return false;
            for (int i = 0; i < stems.Count; i++)
                if (Fold(17, st.Inventory[i]) != Fold(17, stems[i])) return false;
            return true;
        }

        private static int Fold(int h, StemRecord s)
        {
            unchecked
            {
                h = h * 31 + s.StemId;
                h = h * 31 + s.Base.GetHashCode();
                h = h * 31 + s.Dbh.GetHashCode();
                return h * 31 + s.Height.GetHashCode();
            }
        }

        private static float AreaM2Of(string plotId)
        {
            var flow = AreaFlow.Instance;
            if (flow == null || string.IsNullOrEmpty(plotId)) return 400f;
            foreach (var a in flow.Areas)
                if (string.Equals(a.sceneName, plotId, System.StringComparison.OrdinalIgnoreCase))
                    return a.areaM2;
            return 400f;
        }

        // ---- abbattimenti ------------------------------------------------------------------------

        private void SyncFelling(SessionState st)
        {
            int total = st.RoundCount;

            // REGRESSIONE dei turni = il docente ha premuto "Reset stand".
            //
            // Un abbattimento non si annulla da se': gli alberi sono stati distrutti e la
            // rinnovazione e' nata. Si RIPRISTINA il solo popolamento — gli abbattuti tornano in
            // piedi dai record dell'inventario, che non se ne sono mai andati, e le piantine
            // spariscono — lasciando intatti suolo, muri e luce.
            //
            // Non si usa BuildShared, che ricostruirebbe tutto: il quadrato di suolo nasce dallo
            // stesso inventario e verrebbe rifatto identico, ma nel frattempo il suo collider
            // sparirebbe per un frame — e in quel frame la gravita' lavora indisturbata. Era
            // esattamente la caduta nel vuoto che gli studenti prendevano dopo il reset.
            if (total < appliedRounds)
            {
                Debug.Log($"[SimulationSyncVR] turni tornati da {appliedRounds} a {total}: " +
                          "ripristino il popolamento (il suolo resta dov'e').");
                builder.RestoreStand();
                appliedRounds = 0;

                // Restano da riapplicare i turni superstiti: dopo un reset completo sono zero,
                // ma il ciclo qui sotto copre gratis anche un eventuale annullamento parziale.
            }

            if (appliedRounds >= total) return;

            for (int round = appliedRounds; round < total; round++)
            {
                var ids = st.StemsOfRound(round);
                if (ids.Count == 0) continue;

                double t0 = Time.realtimeSinceStartupAsDouble;
                builder.FellMany(ids, st.SeedOfRound(round));
                LastFellMs = (float)((Time.realtimeSinceStartupAsDouble - t0) * 1000.0);
            }
            appliedRounds = total;
        }

        // ---- clima ---------------------------------------------------------------------------------

        /// Il docente interroga l'API e ne pubblica l'esito; gli studenti NON chiamano il servizio
        /// (dieci visori sullo stesso endpoint sono dieci richieste identiche) ma applicano il
        /// valore ricevuto, cosi' il FIS lavora ovunque sullo stesso numero.
        private void SyncClimate(SessionState st)
        {
            string sig = $"{st.Scenario.Value}|{st.StartYear.Value}|{st.EndYear.Value}|{st.Aridity.Value:F3}";
            if (sig == lastClimate) return;
            lastClimate = sig;

            if (VrSession.IsTeacher) return;    // il docente e' la fonte, non il destinatario

            builder.SetSharedClimate(st.Scenario.Value.ToString(), st.StartYear.Value,
                                     st.EndYear.Value, st.Aridity.Value);
        }
    }
}
