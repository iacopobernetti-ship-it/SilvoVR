using System.Collections.Generic;
using System.Globalization;
using Artemis.Climate;
using Artemis.Session;
using Artemis.Vr;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using UnityEngine.XR;

namespace Artemis.Annotations
{
    /// <summary>
    /// Scheda "Notes" della VrHud: TUTTI, guida e visitatori, creano annotazioni di ogni tipo e le
    /// leggono. Ognuno cancella le proprie; la guida anche quelle degli altri, e solo lei ha
    /// "Delete all". Ogni annotazione porta la firma di chi l'ha scritta (nickname e colore
    /// dell'avatar, vedi AuthorTag), che compare nella prima riga dell'etichetta.
    ///
    /// Chi annota (sul visore o sulla build PC non immersiva) sceglie il tipo:
    ///   Note     una nota con un titolo dall'elenco;
    ///   Entity   un elemento del tessuto (superfetazione, aggiunta incongrua, scarico d'acqua);
    ///   Measure  una distanza fra due punti, cliccati uno dopo l'altro;
    ///   Lasso    un'area: si cliccano gli angoli in ordine lungo il perimetro (almeno 3), poi
    ///            "Finish" la chiude; "Undo point" toglie l'ultimo angolo.
    /// Mentre si cliccano i punti di una misura o di un lasso, spilli e barre provvisori mostrano
    /// quelli già presi. Per ogni tipo, in modalità Place, uno spillo bianco (il cursore) segue il raggio sulla mesh e mostra dove
    /// cadrà il prossimo punto, con una barra dall'ultimo punto preso e, per la misura, la
    /// distanza in tempo reale.
    /// Poi, se vuole, preme "Write text" e scrive sulla tastiera della HUD (VrKeyboard: col raggio
    /// sul visore, col mouse o con la tastiera fisica sul PC) e conferma con OK: il clic
    /// successivo su un muro piazza l'annotazione. "Place" piazza senza testo.
    ///
    /// NOTA DEGLI INDICI CLIMATICI. Dalla scheda Climate chiunque preme "To note"
    /// (ClimateIndicesPanel.NoteRequested): qui si entra in modalità Place con quel titolo e quel
    /// testo già pronti, e il clic successivo su un muro piazza la nota. Il messaggio di dove
    /// cliccare e del risultato torna alla scheda Climate, dove si sta guardando.
    ///
    /// LETTURA: puntando la testa di uno spillo, la scheda mostra autore, titolo e testo intero.
    /// In VR un'etichetta lunga nello spazio si legge male; il testo nella HUD sì.
    ///
    /// Mentre la tastiera è aperta il movimento da tastiera del PC (EditorMousePointer) sta fermo
    /// da sé: guarda VrKeyboard.OwnsKeys.
    /// </summary>
    [RequireComponent(typeof(AnnotationLayer))]
    public class AnnotationPanel : MonoBehaviour
    {
        [SerializeField] private string tabTitle = "Notes";
        [Tooltip("Controller destro (XR Origin > Camera Offset > Right Controller). Se vuoto si usa lo sguardo.")]
        [SerializeField] private Transform rayOrigin;
        [Tooltip("Distanza massima (m) a cui si può piazzare, cancellare o leggere una nota.")]
        [SerializeField] private float maxRayDistance = 60f;

        private enum Mode { None, Place, Delete }
        private enum Kind { Note, Entity, Measure, Lasso }

        private AnnotationLayer layer;
        private RectTransform page;
        private TMP_Text roleText, draftText, pointedText, statusText;
        private readonly List<Image> kindImages = new List<Image>();
        private readonly List<GameObject> kindButtons = new List<GameObject>();   // nell'ordine di Kind
        private GameObject kindsRow, writeButton, placeButton;
        private readonly List<Image> presetImages = new List<Image>();
        private readonly List<Image> entityImages = new List<Image>();
        private readonly List<GameObject> guideOnly = new List<GameObject>();
        private List<GameObject> noteRows, entityRows;   // visibili solo con il tipo giusto
        private GameObject lassoRow;
        private Image writeImage, placeImage, deleteImage, showImage, resetImage;
        private TMP_Text showLabel, resetLabel;

        // "Delete all": il primo clic arma la conferma, il secondo entro ConfirmSeconds cancella.
        // Una conferma a tempo e non una finestra di dialogo perché la HUD non ne ha, e un
        // pulsante che cambia scritta e colore si vede anche nel visore.
        private const float ConfirmSeconds = 5f;
        private static readonly Color DangerColor = new Color(0.75f, 0.15f, 0.15f, 1f);
        private float confirmUntil = -1f;
        private bool ResetArmed => Time.unscaledTime < confirmUntil;

        private int presetIndex, entityIndex;
        private Kind kind = Kind.Note;
        private Mode mode = Mode.None;
        // Punti già cliccati di una misura o di un lasso in corso, con le normali del muro.
        private readonly List<Vector3> points = new List<Vector3>();
        private readonly List<Vector3> normals = new List<Vector3>();
        private int pointsGeneration;                // luogo in cui sono stati presi

        // Nota degli indici climatici in attesa del clic sul muro (null = nessuna).
        private string climateTitle, climateText;
        private System.Action<string> climateReport;
        private bool waitRelease, wasHeld, busy;
        private string message = "";

        private float cursorDistance = -1f;   // misura in corso: distanza fino al cursore (-1 = nessuna)
        private bool typing;            // la tastiera della HUD e' aperta per il testo di un'annotazione
        private string draft = "";

        private void Awake() => layer = GetComponent<AnnotationLayer>();

        private void OnEnable() => ClimateIndicesPanel.NoteRequested += OnClimateNote;

        private void OnDisable()
        {
            ClimateIndicesPanel.NoteRequested -= OnClimateNote;
            CancelTyping();
            CancelClimate(null);
            ClearPoints();
            if (layer != null) layer.SetPending(points, normals, Color.white);
            if (layer != null) layer.SetCursor(false, Vector3.zero, Vector3.up);
        }

        private void Update()
        {
            // Come gli altri pannelli: la scheda si crea appena la HUD esiste.
            if (page == null && VrHud.Instance != null && layer.Config != null) Build(VrHud.Instance);
            if (page == null) return;

            // Tipi e azioni sono di tutti; solo "Delete all" e' della guida.
            bool guide = AnnotationLayer.IsGuide;
            foreach (var go in guideOnly) Show(go, guide);
            ApplyEnabledKinds();
            bool any = layer.AnyKindEnabled;
            foreach (var go in noteRows) Show(go, any && kind == Kind.Note);
            foreach (var go in entityRows) Show(go, any && kind == Kind.Entity);
            Show(lassoRow, any && kind == Kind.Lasso);
            if (!guide) confirmUntil = -1f;
            if (climateText != null && mode != Mode.Place) CancelClimate("Climate note cancelled");

            // I punti valgono solo nel luogo in cui sono stati presi.
            if (points.Count > 0 && pointsGeneration != layer.Generation) ClearPoints();

            // Con la tastiera aperta il grilletto preme i tasti, non piazza annotazioni.
            if (!VrKeyboard.IsOpen) HandlePointer();
            else { cursorDistance = -1f; layer.SetCursor(false, Vector3.zero, Vector3.up); }

            // Si mostrano anche mentre si scrive il testo (mode None): i punti restano validi.
            layer.SetPending(points, normals, kind == Kind.Lasso ? layer.Config.areaColor : layer.Config.measurementColor);

            RefreshTexts(guide);
        }

        private static void Show(GameObject go, bool on) { if (go != null && go.activeSelf != on) go.SetActive(on); }

        /// <summary>
        /// Categorie scelte nell'Inspector di AnnotationLayer: i pulsanti delle categorie spente
        /// spariscono. Se e' spenta quella in uso si passa alla prima accesa; se sono spente tutte
        /// spariscono anche la riga dei tipi, "Write text" e "Place" (la nota degli indici
        /// climatici, che arriva dalla scheda Climate, resta possibile). Controllato a ogni
        /// fotogramma perche' le caselle si cambiano anche in Play.
        /// </summary>
        private void ApplyEnabledKinds()
        {
            for (int i = 0; i < kindButtons.Count; i++) Show(kindButtons[i], layer.KindEnabled(i));
            bool any = layer.AnyKindEnabled;
            Show(kindsRow, any);
            Show(writeButton, any);
            Show(placeButton, any);

            if (!any)
            {
                if (mode == Mode.Place && climateText == null) mode = Mode.None;
                CancelTyping();
                ClearPoints();
                return;
            }
            if (layer.KindEnabled((int)kind)) return;
            for (int i = 0; i < 4; i++)
                if (layer.KindEnabled(i)) { SetKind((Kind)i); mode = Mode.None; return; }
        }

        // ---------------------------------------------------------------- interfaccia

        private void Build(VrHud hud)
        {
            page = hud.CreateTab(tabTitle);
            var cfg = layer.Config;

            roleText = hud.MakeLabel(page, "", 17);

            // Tipo di annotazione.
            var kinds = hud.MakeRow(page);
            kindsRow = kinds.gameObject;
            // Stesso ordine dell'enum Kind: l'indice e' quello di AnnotationLayer.KindEnabled.
            foreach (var (label, k) in new[] { ("Note", Kind.Note), ("Entity", Kind.Entity), ("Measure", Kind.Measure), ("Lasso", Kind.Lasso) })
            {
                var kk = k;
                var b = hud.MakeButton(kinds, label, () => SetKind(kk));
                kindImages.Add(b.image);
                kindButtons.Add(b.button.gameObject);
            }

            // Sotto il tipo, le sue scelte: i titoli per le note, i tipi per le entità.
            noteRows = ChoiceRows(hud, cfg.titlePresets, i => presetIndex = i, presetImages);
            var labels = new string[cfg.entityTypes.Length];
            for (int i = 0; i < labels.Length; i++) labels[i] = cfg.entityTypes[i] != null ? cfg.entityTypes[i].label : "";
            entityRows = ChoiceRows(hud, labels, i => entityIndex = i, entityImages);
            var lasso = hud.MakeRow(page);
            lassoRow = lasso.gameObject;
            hud.MakeButton(lasso, "Undo point", UndoPoint);
            hud.MakeButton(lasso, "Finish", FinishLasso);

            var actions = hud.MakeRow(page);
            var write = hud.MakeButton(actions, "Write text", BeginTyping);
            writeImage = write.image;
            writeButton = write.button.gameObject;
            var place = hud.MakeButton(actions, "Place", () => Arm(Mode.Place));
            placeImage = place.image;
            placeButton = place.button.gameObject;
            var del = hud.MakeButton(actions, "Delete", () => Arm(Mode.Delete));
            deleteImage = del.image;
            var show = hud.MakeButton(actions, "Hide", () => layer.Visible = !layer.Visible);
            showImage = show.image;
            showLabel = show.button.GetComponentInChildren<TMP_Text>();

            // Riga a parte, così "Delete all" non si preme per sbaglio al posto di Delete.
            // Export lo vedono tutti: ognuno salva sul proprio dispositivo, senza passare per la guida.
            var fileRow = hud.MakeRow(page);
            hud.MakeButton(fileRow, "Export", ExportPressed);
            var reset = hud.MakeButton(fileRow, "Delete all", ResetPressed);
            guideOnly.Add(reset.button.gameObject);
            resetImage = reset.image;
            resetLabel = reset.button.GetComponentInChildren<TMP_Text>();

            draftText = hud.MakeLabel(page, "", 16, TextAlignmentOptions.Left);
            draftText.textWrappingMode = TextWrappingModes.Normal;
            draftText.richText = false;   // il testo digitato si mostra così com'è

            pointedText = hud.MakeLabel(page, "", 16, TextAlignmentOptions.Left);
            pointedText.textWrappingMode = TextWrappingModes.Normal;

            statusText = hud.MakeLabel(page, "", 15);
            statusText.textWrappingMode = TextWrappingModes.Normal;
        }

        /// <summary>Pulsanti di scelta, tre per riga; restituisce le righe per poterle nascondere insieme.</summary>
        private List<GameObject> ChoiceRows(VrHud hud, string[] labels, System.Action<int> pick, List<Image> images)
        {
            var rows = new List<GameObject>();
            Transform row = null;
            for (int i = 0; i < labels.Length; i++)
            {
                if (i % 3 == 0) { row = hud.MakeRow(page); rows.Add(row.gameObject); }
                int idx = i;
                images.Add(hud.MakeButton(row, labels[i], () => pick(idx)).image);
            }
            return rows;
        }

        private void SetKind(Kind k)
        {
            kind = k;
            ClearPoints();   // i punti presi non valgono per il tipo nuovo
            CancelClimate("Climate note cancelled");
            waitRelease = true;
            message = "";
        }

        private void RefreshTexts(bool guide)
        {
            var hud = VrHud.Instance;
            // Chi firma le annotazioni scritte da qui, nel colore con cui compariranno.
            string me = "<color=#" + ColorUtility.ToHtmlStringRGB(PlayerIdentity.Colour) + "><b>" +
                        AnnotationMarker.Escape(PlayerIdentity.Signature) + "</b></color>";
            roleText.text = me + (guide ? " (guide)" : "") + " · group " + layer.GroupTitle +
                            (layer.HasGroup ? "" : guide ? " (creating...)" : " (waiting for the guide)");

            Highlight(kindImages, (int)kind);
            Highlight(presetImages, presetIndex);
            Highlight(entityImages, entityIndex);
            // Pulsanti d'azione: acceso quello della modalità in corso.
            if (writeImage != null) writeImage.color = typing ? hud.ActiveColor : hud.ButtonColor;
            if (placeImage != null) placeImage.color = mode == Mode.Place ? hud.ActiveColor : hud.ButtonColor;
            if (deleteImage != null) deleteImage.color = mode == Mode.Delete ? hud.ActiveColor : hud.ButtonColor;
            if (showImage != null) showImage.color = layer.Visible ? hud.ButtonColor : hud.ActiveColor;
            if (resetImage != null) resetImage.color = ResetArmed ? DangerColor : hud.ButtonColor;
            if (resetLabel != null)
                resetLabel.text = ResetArmed ? "Confirm: delete all (" + Mathf.CeilToInt(confirmUntil - Time.unscaledTime) + ")" : "Delete all";
            if (showLabel != null) showLabel.text = layer.Visible ? "Hide" : "Show";

            draftText.text = draft.Length > 0 ? "Text ready: " + Tail(draft, 200) : "";

            string hint = ResetArmed ? "Press again to delete EVERY annotation in this place. It cannot be undone."
                        : climateText != null ? ClimateHint
                        : mode == Mode.Delete ? (guide ? "Aim at a marker head and click (or pull the trigger) to delete it"
                                                       : "Aim at one of YOUR markers and click (or pull the trigger) to delete it")
                        : mode != Mode.Place ? ""
                        : kind == Kind.Note ? "Click a wall (or pull the trigger) to place the note"
                        : kind == Kind.Entity ? "Click a wall (or pull the trigger) to place: " + EntityLabel
                        : kind == Kind.Measure ? (points.Count == 0 ? "Click the first point of the measurement"
                                                 : "Click the second point" + (cursorDistance >= 0f
                                                     ? " (" + cursorDistance.ToString("F2", CultureInfo.InvariantCulture) + " m)" : ""))
                        : points.Count == 0 ? "Click the first corner of the area"
                        : points.Count < 3 ? "Click the next corner (at least 3)"
                        : "Click the next corner, or Finish to close the area (" + points.Count + " corners)";
            statusText.text = layer.Status + (hint != "" ? "\n" + hint : "") + (message != "" ? "\n" + message : "");
        }

        private void ExportPressed()
        {
            if (busy) return;
            busy = true;
            message = "Exporting...";
            layer.Export((err, path) =>
            {
                busy = false;
                message = err == null ? "Exported to " + path : "Error: " + err;
            });
        }

        private void ResetPressed()
        {
            if (typing || busy) return;
            if (!ResetArmed)
            {
                confirmUntil = Time.unscaledTime + ConfirmSeconds;
                mode = Mode.None;
                message = "";
                return;
            }
            confirmUntil = -1f;
            busy = true;
            message = "Deleting all...";
            layer.DeleteAll((err, n) =>
            {
                busy = false;
                message = err == null ? "Deleted " + n + (n == 1 ? " annotation" : " annotations")
                                      : "Error: " + err + " (" + n + " deleted)";
            });
        }

        private void Highlight(List<Image> images, int active)
        {
            var hud = VrHud.Instance;
            for (int i = 0; i < images.Count; i++)
                if (images[i] != null) images[i].color = i == active ? hud.ActiveColor : hud.ButtonColor;
        }

        private AnnotationConfig.EntityType EntityChoice
        {
            get
            {
                var types = layer.Config.entityTypes;
                return types == null || types.Length == 0 ? null : types[Mathf.Clamp(entityIndex, 0, types.Length - 1)];
            }
        }

        private string EntityLabel => EntityChoice != null ? EntityChoice.label : "";

        private static string Tail(string s, int n) => s.Length <= n ? s : "…" + s.Substring(s.Length - n);

        private void Arm(Mode m)
        {
            if (typing) return;
            mode = mode == m ? Mode.None : m;   // secondo clic sullo stesso pulsante = annulla
            ClearPoints();
            CancelClimate("Climate note cancelled");
            waitRelease = true;
            message = "";
        }

        // ---------------------------------------------------------------- scrittura

        /// <summary>Apre la tastiera della HUD col testo gia' scritto: si puo' correggere invece di
        /// riscrivere. OK = testo pronto e modalita' Place; Cancel = testo buttato.</summary>
        private void BeginTyping()
        {
            var kb = VrHud.Instance != null ? VrHud.Instance.Keyboard : null;
            if (typing || busy || kb == null) return;
            typing = true;
            mode = Mode.None;
            message = "";
            kb.Open("Annotation text", draft, layer.Config.maxTextLength, null,
                    text =>
                    {
                        typing = false;
                        draft = text;
                        // Testo pronto: il prossimo clic su un muro piazza l'annotazione. Il
                        // grilletto che ha premuto OK non deve contare come quel clic.
                        mode = Mode.Place;
                        waitRelease = true;
                    },
                    () =>
                    {
                        typing = false;
                        draft = "";
                        message = "Text cancelled";
                        waitRelease = true;
                    });
        }

        private void CancelTyping()
        {
            if (!typing) return;
            var kb = VrHud.Instance != null ? VrHud.Instance.Keyboard : null;
            if (kb != null) kb.Cancel();
            typing = false;
        }

        // ---------------------------------------------------------------- puntamento

        private void HandlePointer()
        {
            bool held = TriggerHeld();
            bool pressed = held && !wasHeld;
            wasHeld = held;

            Ray ray = PointerRay();
            float hudDistance = float.MaxValue;
            if (VrHud.Instance != null && VrHud.Instance.RayHitsPanel(ray, out float d)) hudDistance = d;

            // Lettura: la nota puntata (per tutti), anche fuori dalle modalità.
            var pointed = layer.FindNear(ray, 0.25f, Mathf.Min(maxRayDistance, hudDistance));
            pointedText.text = pointed == null ? ""
                : (pointed.Author.Length > 0 ? pointed.AuthorRich + " · " : "") +
                  "<b>" + AnnotationMarker.Escape(pointed.Title) + "</b>" +
                  (pointed.Text.Length > 0 ? "\n" + AnnotationMarker.Escape(pointed.Text) : "");

            UpdateCursor(ray, hudDistance);

            if (mode == Mode.None || busy) return;
            if (waitRelease) { if (!held) waitRelease = false; return; }
            if (!pressed) return;

            if (mode == Mode.Place) Place(ray, hudDistance);
            else Remove(pointed, hudDistance);
        }

        /// <summary>
        /// Cursore del piazzamento (ogni tipo): dove il raggio colpisce la mesh delle superfici, con lo
        /// stesso raycast che usera' il clic (Place), cosi' il punto mostrato e' quello che verra'
        /// preso. Sparisce se il raggio punta la HUD o il vuoto. Per la misura, con il primo punto
        /// gia' preso, cursorDistance e' la distanza che si otterrebbe cliccando ora.
        /// </summary>
        private void UpdateCursor(Ray ray, float hudDistance)
        {
            cursorDistance = -1f;
            // Per tutti i tipi, e anche per la nota degli indici climatici: ognuno si piazza con
            // un clic sulla mesh. Per nota ed entita' non c'e' barra (nessun punto gia' preso), e
            // lo spillo del cursore coincide con quello che verra' salvato (testa a 30 cm, HeadAt).
            bool wanted = mode == Mode.Place && !busy;
            RaycastHit hit = default;
            if (wanted)
            {
                int mask = LayerMask.GetMask(layer.Config.surfaceLayer);
                wanted = Physics.Raycast(ray, out hit, maxRayDistance, mask, QueryTriggerInteraction.Ignore) &&
                         hit.distance < hudDistance;
            }
            layer.SetCursor(wanted, hit.point, hit.normal);
            if (wanted && kind == Kind.Measure && points.Count == 1) cursorDistance = Vector3.Distance(points[0], hit.point);
        }

        private void Place(Ray ray, float hudDistance)
        {
            int mask = LayerMask.GetMask(layer.Config.surfaceLayer);
            if (!Physics.Raycast(ray, out RaycastHit hit, maxRayDistance, mask, QueryTriggerInteraction.Ignore))
            {
                if (hudDistance == float.MaxValue) message = "No surface under the pointer";
                return;
            }
            if (hudDistance < hit.distance) return;   // il clic era su un pulsante della HUD

            if (climateText != null)
            {
                string ct = climateTitle, cx = climateText;
                var report = climateReport;
                climateTitle = climateText = null;
                climateReport = null;
                Vector3 cp = hit.point, cn = hit.normal;
                busy = true;
                mode = Mode.None;
                message = "Saving...";
                report?.Invoke("Saving...");
                layer.CreatePoi(cp, cn, ct, cx, err =>
                {
                    busy = false;
                    message = err == null ? "Note saved: " + ct : "Error: " + err;
                    report?.Invoke(message);
                });
                return;
            }

            if (kind == Kind.Lasso || (kind == Kind.Measure && points.Count == 0))
            {
                if (points.Count == 0) pointsGeneration = layer.Generation;
                points.Add(hit.point);
                normals.Add(hit.normal);
                message = "";
                return;
            }

            string text = draft;
            string title, what;
            System.Action<System.Action<string>> send;

            if (kind == Kind.Measure)
            {
                Vector3 a = points[0], na = normals[0], b = hit.point, nb = hit.normal;
                ClearPoints();
                title = "Distance " + Vector3.Distance(a, b).ToString("F2", CultureInfo.InvariantCulture) + " m";
                what = "Measurement";
                send = done => layer.CreateMeasurement(a, na, b, nb, title, text, done);
            }
            else
            {
                Vector3 p = hit.point, n = hit.normal;
                if (kind == Kind.Entity)
                {
                    var t = EntityChoice;
                    if (t == null) { message = "No entity types in the AnnotationConfig"; return; }
                    title = t.label;
                    what = "Entity";
                    send = done => layer.CreateEntity(p, n, t.id, title, text, done);
                }
                else
                {
                    var presets = layer.Config.titlePresets;
                    title = presets[Mathf.Clamp(presetIndex, 0, presets.Length - 1)];
                    what = "Note";
                    send = done => layer.CreatePoi(p, n, title, text, done);
                }
            }

            Save(what, title, send);
        }

        private void Save(string what, string title, System.Action<System.Action<string>> send)
        {
            busy = true;
            mode = Mode.None;
            message = "Saving...";
            send(err =>
            {
                busy = false;
                if (err == null) { draft = ""; message = what + " saved: " + title; }
                else message = "Error: " + err;   // il testo resta, si può riprovare
            });
        }

        private const string ClimateHint = "Click a wall (or pull the trigger) to place the climate note";

        /// <summary>Richiesta dalla scheda Climate: titolo e testo pronti, manca solo il punto.</summary>
        private void OnClimateNote(string title, string text, System.Action<string> report)
        {
            if (!layer.Ready) { report(layer.Status); return; }
            if (busy) { report("Wait: another annotation is being saved"); return; }
            CancelTyping();
            CancelClimate(null);
            ClearPoints();
            climateTitle = title;
            climateText = text;
            climateReport = report;
            mode = Mode.Place;
            waitRelease = true;   // il clic sul pulsante della HUD non deve contare come clic sul muro
            message = "";
            report(ClimateHint);
        }

        /// <summary>Lascia cadere la nota degli indici in attesa, dicendolo alla scheda Climate.</summary>
        private void CancelClimate(string why)
        {
            if (climateText == null) return;
            var report = climateReport;
            climateTitle = climateText = null;
            climateReport = null;
            if (why != null) report?.Invoke(why);
        }

        private void ClearPoints()
        {
            points.Clear();
            normals.Clear();
        }

        private void UndoPoint()
        {
            if (busy || points.Count == 0) return;
            points.RemoveAt(points.Count - 1);
            normals.RemoveAt(normals.Count - 1);
            waitRelease = true;
        }

        /// <summary>
        /// Chiude il lasso e lo salva. L'area si calcola qui (vedi AnnotationLayer.CreateLasso).
        /// </summary>
        private void FinishLasso()
        {
            waitRelease = true;
            if (busy) return;
            if (points.Count < 3) { message = "An area needs at least 3 corners"; return; }
            var pts = new List<Vector3>(points);
            var nrm = new List<Vector3>(normals);
            ClearPoints();
            float area = AnnotationLayer.PolygonArea(pts);
            string title = "Area " + area.ToString("F1", CultureInfo.InvariantCulture) + " m²";
            string text = draft;
            Save("Area", title, done => layer.CreateLasso(pts, nrm, area, title, text, done));
        }

        private void Remove(AnnotationMarker target, float hudDistance)
        {
            if (target == null)
            {
                if (hudDistance == float.MaxValue) message = "No annotation under the pointer";
                return;
            }
            // Si resta in modalita' Delete: chi ha puntato quella di un altro riprova sulla propria.
            if (!AnnotationLayer.CanDelete(target)) { message = "Not yours: you can delete only your own annotations"; return; }
            busy = true;
            mode = Mode.None;
            message = "Deleting...";
            string title = target.Title;
            layer.Delete(target, err =>
            {
                busy = false;
                message = err == null ? "Deleted: " + title : "Error: " + err;
            });
        }

        // In VR (visore attivo) il grilletto destro e il raggio del controller; su PC e in Editor
        // senza visore il tasto sinistro e il raggio dal mouse, come nella build non immersiva.
        private bool TriggerHeld()
        {
            if (XRSettings.isDeviceActive)
            {
                var dev = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
                return dev.isValid && dev.TryGetFeatureValue(UnityEngine.XR.CommonUsages.triggerButton, out bool v) && v;
            }
            return Mouse.current != null && Mouse.current.leftButton.isPressed;
        }

        private Ray PointerRay()
        {
            Camera cam = Camera.main;
            if (!XRSettings.isDeviceActive && cam != null && Mouse.current != null)
                return cam.ScreenPointToRay(Mouse.current.position.ReadValue());
            Transform t = rayOrigin != null ? rayOrigin : (cam != null ? cam.transform : transform);
            return new Ray(t.position, t.forward);
        }
    }
}
