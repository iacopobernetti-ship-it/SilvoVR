using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Artemis.Session;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Artemis.Annotations
{
    /// <summary>
    /// Le annotazioni del luogo corrente: le legge dal servizio, le mostra (AnnotationMarker), ne
    /// crea e cancella. Quattro tipi: note (POI), entità del tessuto (ENTITY), misure (MEASUREMENT)
    /// e aree (LASSO).
    /// Gli altri tipi della D9.2 restano sul server e non si disegnano.
    /// Sta nel prefab VrApp (oggetto App), accanto ad AnnotationPanel.
    ///
    /// CHI SCRIVE: tutti, guida e visitatori, annotazioni di ogni tipo, con il token composer
    /// (l'unico che il server accetta in scrittura). Il server registra quindi lo stesso autore per
    /// tutti: chi ha scritto davvero lo dice la FIRMA in testa alla descrizione (AuthorTag), con il
    /// nickname del player e il colore del suo avatar in quel momento.
    /// CHI CANCELLA: ognuno le proprie (stessa firma); la guida (VrSession.CanCommand, vero anche
    /// da soli fuori sessione) tutte, ed e' l'unica con "Delete all".
    /// Il gruppo del giorno lo crea la guida; i visitatori lo cercano e ci scrivono appena c'e'.
    ///
    /// SINCRONIZZAZIONE: ogni visore rilegge le note dal server ogni pochi secondi, e chi scrive subito
    /// dopo ogni propria scrittura. Il server è l'unica fonte di verità, e Netcode non trasporta nulla.
    /// La soluzione più ovvia sarebbe stata un contatore di revisione in SessionState, ma avrebbe
    /// legato le note alla sessione di rete e aggiunto codice a un file che funziona. Con la lettura
    /// periodica il comportamento è identico da soli, in sessione, su Quest e su PC; il prezzo è
    /// qualche secondo prima che i visitatori vedano una nota nuova.
    ///
    /// COORDINATE: le posizioni si salvano nello spazio LOCALE della mesh della via (il Mesh Collider
    /// sul layer delle superfici), non nello spazio della scena. Così restano valide se la scena
    /// viene risistemata, e coincidono con lo spazio del file della mesh, che un altro client ARTEMIS
    /// può ricaricare.
    /// </summary>
    public class AnnotationLayer : MonoBehaviour
    {
        [SerializeField] private AnnotationConfig config;
        [Tooltip("Materiale URP Unlit (opaco) per gli spilli. Il colore lo mette il codice.")]
        [SerializeField] private Material markerMaterial;

        [Header("Categorie nella scheda Notes")]
        [Tooltip("Quali tipi di annotazione si possono creare dalla HUD: i pulsanti delle categorie " +
                 "spente non compaiono. Riguarda solo la creazione: le annotazioni gia' salvate di " +
                 "ogni tipo restano visibili. Si cambia anche in Play.")]
        [SerializeField] private bool showNote = true;
        [SerializeField] private bool showEntity = true;
        [SerializeField] private bool showMeasure = true;
        [SerializeField] private bool showLasso = true;

        /// <summary>Vero se la categoria (0 Note, 1 Entity, 2 Measure, 3 Lasso) compare nella scheda Notes.</summary>
        public bool KindEnabled(int kind) =>
            kind == 0 ? showNote : kind == 1 ? showEntity : kind == 2 ? showMeasure : kind == 3 && showLasso;

        public bool AnyKindEnabled => showNote || showEntity || showMeasure || showLasso;

        public static AnnotationLayer Instance { get; private set; }
        public AnnotationConfig Config => config;
        public string Status { get; private set; } = "";
        public string WorkspaceId { get; private set; }
        public string GroupTitle { get; private set; } = "";
        public bool HasGroup => !string.IsNullOrEmpty(groupId);
        public bool Ready => config != null && frame != null && !string.IsNullOrEmpty(WorkspaceId);
        public bool Visible { get; set; } = true;
        /// <summary>Cresce a ogni cambio di luogo: chi tiene punti del luogo precedente sa che non valgono più.</summary>
        public int Generation => generation;

        public static bool IsGuide => VrSession.CanCommand;

        // Per leggere basta un token viewer; se manca, va bene anche quello della guida.
        private string ReadToken => IsGuide || string.IsNullOrWhiteSpace(config.viewerToken) ? config.guideToken : config.viewerToken;

        private Transform frame;
        private string groupId;
        private string listSignature;
        private float nextPoll;
        private bool polling;
        private int generation;   // cresce a ogni cambio di luogo: le risposte vecchie vengono scartate
        private readonly Dictionary<string, AnnotationMarker> markers = new Dictionary<string, AnnotationMarker>();
        private AnnotationMarker pending;   // punti di una misura o di un lasso in corso (fuori da markers: non si punta né si cancella)
        private int pendingCount;
        private Vector3 pendingLast;
        private Vector3 pendingLastHead;    // testa dell'ultimo punto preso: da li' parte la barra del cursore
        private AnnotationMarker cursor;    // vedi SetCursor
        private bool cursorShown;

        private void OnEnable()
        {
            Instance = this;
            SceneManager.activeSceneChanged += OnActiveSceneChanged;
        }

        private void OnDisable()
        {
            SceneManager.activeSceneChanged -= OnActiveSceneChanged;
            if (Instance == this) Instance = null;
        }

        private void Start() => Init();

        private void OnActiveSceneChanged(Scene from, Scene to) => Init();

        private void Init()
        {
            generation++;
            StopAllCoroutines();
            ClearMarkers();
            groupId = null;
            listSignature = null;
            polling = false;

            string scene = SceneManager.GetActiveScene().name;
            GroupTitle = DateTime.Now.ToString("yyyy-MM-dd") + " · " + scene;
            WorkspaceId = config != null ? config.WorkspaceFor(scene) : null;
            frame = FindFrame();

            if (config == null) Status = "AnnotationConfig missing on the Annotation Layer component";
            else if (string.IsNullOrEmpty(WorkspaceId)) Status = "No workspace for scene " + scene;
            else if (frame == null) Status = "No mesh on layer " + config.surfaceLayer + " in this scene";
            else { Status = "Loading notes..."; nextPoll = 0f; }

            Debug.Log("[Annotations] scena " + scene + " · workspace " + (WorkspaceId ?? "-") +
                      " · riferimento " + (frame != null ? frame.name : "-"));
        }

        /// <summary>
        /// Il riferimento delle coordinate: il Mesh Collider della scena sul layer delle superfici.
        /// Ogni via ne ha uno solo (la mesh su cui si cammina); se fossero di più si sceglie sempre lo
        /// stesso (il primo in ordine di nome), così tutti i visori usano lo stesso riferimento.
        /// </summary>
        private Transform FindFrame()
        {
            if (config == null) return null;
            int layer = LayerMask.NameToLayer(config.surfaceLayer);
            if (layer < 0) return null;
            Scene active = SceneManager.GetActiveScene();
            Transform found = null;
            int n = 0;
            foreach (var c in FindObjectsByType<MeshCollider>(FindObjectsSortMode.None))
            {
                if (c.gameObject.layer != layer || c.gameObject.scene != active) continue;
                n++;
                if (found == null || string.CompareOrdinal(c.name, found.name) < 0) found = c.transform;
            }
            if (n > 1) Debug.LogWarning("[Annotations] " + n + " mesh sul layer " + config.surfaceLayer + ": uso " + found.name);
            return found;
        }

        private void Update()
        {
            if (Ready && !polling && Time.unscaledTime >= nextPoll) StartCoroutine(Poll(generation));

            if (config == null) return;
            Camera cam = Camera.main;
            foreach (var m in markers.Values)
                if (m != null) m.Tick(cam, config, Visible);
            if (pending != null) pending.Tick(cam, config, true);   // si vede anche con le annotazioni nascoste
            if (cursor != null) cursor.Tick(cam, config, cursorShown);
        }

        /// <summary>
        /// Mostra i punti già cliccati di una misura o di un lasso in corso (spilli e barre
        /// provvisori), o li toglie se la lista è vuota. Il pannello lo chiama a ogni fotogramma con
        /// lo stato corrente, invece di accendere e spegnere nei singoli punti in cui il disegno
        /// comincia o si annulla: così non c'è un caso dimenticato che lo lascia lì. Si ricostruisce
        /// solo quando i punti cambiano.
        /// </summary>
        public void SetPending(List<Vector3> worldPoints, List<Vector3> worldNormals, Color color)
        {
            int n = worldPoints.Count;
            Vector3 last = n > 0 ? worldPoints[n - 1] : Vector3.zero;
            if (n == pendingCount && last == pendingLast) return;
            pendingCount = n;
            pendingLast = last;

            if (pending != null) Destroy(pending.gameObject);
            pending = null;
            if (n == 0 || config == null) return;

            // Stesso distacco dal muro che avrà il segno salvato (vedi OffsetFor).
            Vector3 offset = OffsetFor(worldNormals);
            var heads = new List<Vector3>();
            foreach (var p in worldPoints) heads.Add(p + offset);
            pendingLastHead = heads[n - 1];
            pending = AnnotationMarker.CreatePreview(worldPoints, heads, markerMaterial, color);
        }

        /// <summary>
        /// Il cursore del piazzamento (ogni tipo): uno spillo bianco nel punto della mesh dove punta il
        /// raggio, e per misura e lasso una barra dall'ultimo punto preso. Mostra dove cadra' il prossimo clic prima
        /// di farlo. Il pannello lo chiama a ogni fotogramma, con show falso quando non serve.
        /// Bianco e non del colore del tipo, per distinguerlo dai punti gia' presi.
        /// </summary>
        public void SetCursor(bool show, Vector3 worldPoint, Vector3 worldNormal)
        {
            cursorShown = show && config != null;
            if (!cursorShown)
            {
                if (cursor != null && cursor.gameObject.activeSelf) cursor.gameObject.SetActive(false);
                return;
            }
            if (cursor == null) cursor = AnnotationMarker.CreateCursor(markerMaterial, Color.white);
            if (!cursor.gameObject.activeSelf) cursor.gameObject.SetActive(true);   // subito, non al Tick dopo
            cursor.MoveCursor(worldPoint, worldPoint + worldNormal.normalized * 0.3f,
                              pendingCount > 0 ? pendingLastHead : (Vector3?)null);
        }

        private IEnumerator Poll(int gen)
        {
            polling = true;

            // Il gruppo serve a chi scrive, cioè a tutti; crearlo spetta alla guida, così due visori
            // che lo cercano insieme non ne creano due con lo stesso nome.
            if (!HasGroup) yield return EnsureGroup(gen, IsGuide);
            if (gen != generation) yield break;

            long code = 0; string body = null;
            // Tutti i tipi in una sola richiesta: filtrarli lato server vorrebbe dire tre richieste.
            string url = config.baseUrl.TrimEnd('/') + "/annotations?workspaceId=" + WorkspaceId + "&limit=1000";
            yield return AnnotationApi.Send("GET", url, ReadToken, null, (c, b) => { code = c; body = b; });
            if (gen != generation) yield break;

            if (code == 200)
            {
                var list = Json.Parse<AnnotationListDto>(body);
                if (list != null && list.annotations != null) Apply(list.annotations);
                else Status = "Unreadable response from the server";
            }
            else Status = AnnotationApi.Describe(code, body);

            nextPoll = Time.unscaledTime + config.pollSeconds;
            polling = false;
        }

        /// <summary>
        /// Il gruppo della sessione in questo luogo, chiamato "data · scena": un gruppo al giorno per
        /// luogo, così ogni sessione resta un'unità esportabile. Se esiste già lo si riusa.
        /// </summary>
        private IEnumerator EnsureGroup(int gen, bool create)
        {
            long code = 0; string body = null;
            string url = config.baseUrl.TrimEnd('/') + "/annotation-groups?workspaceId=" + WorkspaceId;
            yield return AnnotationApi.Send("GET", url, config.guideToken, null, (c, b) => { code = c; body = b; });
            if (gen != generation || code != 200) yield break;

            var list = Json.Parse<GroupListDto>(body);
            if (list != null && list.groups != null)
                foreach (var g in list.groups)
                    if (g != null && g.title == GroupTitle) { groupId = g.id; yield break; }
            if (!create) yield break;       // visitatore: si riprova alla prossima lettura

            string json = "{\"workspaceId\":" + Json.Str(WorkspaceId) + ",\"title\":" + Json.Str(GroupTitle) +
                          ",\"description\":" + Json.Str("CecinaVR session") + "}";
            yield return AnnotationApi.Send("POST", config.baseUrl.TrimEnd('/') + "/annotation-groups",
                                            config.guideToken, json, (c, b) => { code = c; body = b; });
            if (gen != generation) yield break;
            if (code == 201)
            {
                var one = Json.Parse<GroupOneDto>(body);
                if (one != null && one.group != null) groupId = one.group.id;
            }
            else Debug.LogWarning("[Annotations] gruppo non creato: " + AnnotationApi.Describe(code, body));
        }

        private void Apply(AnnotationDto[] list)
        {
            var sb = new StringBuilder();
            foreach (var a in list) sb.Append(a._id).Append('|').Append(a.updatedAt).Append(';');
            string sig = sb.ToString();
            if (sig == listSignature) { Status = CountText(); return; }   // niente di nuovo: i segni restano come sono
            listSignature = sig;

            var keep = new HashSet<string>();
            foreach (var a in list)
            {
                if (a == null || string.IsNullOrEmpty(a._id)) continue;
                string s = a._id + "|" + a.updatedAt;
                if (markers.TryGetValue(a._id, out var old))
                {
                    if (old != null && old.Signature == s) { keep.Add(a._id); continue; }
                    if (old != null) Destroy(old.gameObject);
                    markers.Remove(a._id);
                }
                var m = AnnotationMarker.Create(a, frame, markerMaterial, config);
                if (m == null) continue;   // tipo non disegnabile qui: resta sul server
                markers[a._id] = m;
                keep.Add(a._id);
            }

            var gone = new List<string>();
            foreach (var id in markers.Keys) if (!keep.Contains(id)) gone.Add(id);
            foreach (var id in gone)
            {
                if (markers[id] != null) Destroy(markers[id].gameObject);
                markers.Remove(id);
            }

            Status = CountText();
        }

        // Conta i segni disegnati, non le annotazioni ricevute: quelle di tipi non disegnabili
        // qui (es. IMAGE) non si vedono e non devono sembrare sparite.
        private string CountText() => markers.Count + (markers.Count == 1 ? " annotation" : " annotations") + " in this place";

        private void ClearMarkers()
        {
            foreach (var m in markers.Values) if (m != null) Destroy(m.gameObject);
            markers.Clear();
            if (pending != null) Destroy(pending.gameObject);
            pending = null;
            pendingCount = 0;
            if (cursor != null) Destroy(cursor.gameObject);
            cursor = null;
            cursorShown = false;
        }

        /// <summary>
        /// Crea una nota (POI) nel punto colpito sulla mesh, con titolo e testo. Solo la guida.
        /// done(null) se riuscito, altrimenti il messaggio d'errore.
        /// </summary>
        public void CreatePoi(Vector3 worldPoint, Vector3 worldNormal, string title, string text, Action<string> done)
        {
            if (!CanWrite(done)) return;
            string sub = "\"poi\":{\"position\":" + Json.Vec(frame.InverseTransformPoint(worldPoint)) + "}";
            Post("POI", title, text, HeadAt(worldPoint, worldNormal), sub, done);
        }

        /// <summary>
        /// Crea un'entità del tipo indicato (id di AnnotationConfig.entityTypes). La rotazione è
        /// quella di un oggetto che guarda fuori dal muro, nello spazio della mesh: oggi l'app non
        /// la usa, ma la D9.2 la chiede e un altro client potrebbe orientarci un modello.
        /// </summary>
        public void CreateEntity(Vector3 worldPoint, Vector3 worldNormal, string typeId, string title, string text, Action<string> done)
        {
            if (!CanWrite(done)) return;
            Quaternion localRot = Quaternion.Inverse(frame.rotation) * Quaternion.LookRotation(worldNormal.normalized);
            string sub = "\"entity\":{\"type\":" + Json.Str(typeId) +
                         ",\"position\":" + Json.Vec(frame.InverseTransformPoint(worldPoint)) +
                         ",\"rotation\":" + Json.Vec(localRot.eulerAngles) +
                         ",\"scale\":" + Json.Vec(Vector3.one) + "}";
            Post("ENTITY", title, text, HeadAt(worldPoint, worldNormal), sub, done);
        }

        /// <summary>
        /// Crea una misura fra due punti della superficie. La distanza si calcola qui nel mondo,
        /// in metri, perché la mesh della via potrebbe essere scalata e la distanza fra le
        /// coordinate locali non sarebbe in metri. Il segno sta al centro delle due teste, cioè
        /// al centro dei punti spostato di 30 cm lungo la normale media.
        /// </summary>
        public void CreateMeasurement(Vector3 a, Vector3 normalA, Vector3 b, Vector3 normalB, string title, string text, Action<string> done)
        {
            if (!CanWrite(done)) return;
            Vector3 offset = OffsetFor(new List<Vector3> { normalA, normalB });
            string sub = "\"measurement\":{\"points\":[{\"position\":" + Json.Vec(frame.InverseTransformPoint(a)) +
                         "},{\"position\":" + Json.Vec(frame.InverseTransformPoint(b)) +
                         "}],\"distance\":" + Json.Num(Vector3.Distance(a, b)) + ",\"metricUnit\":\"m\"}";
            Post("MEASUREMENT", title, text, frame.InverseTransformPoint((a + b) * 0.5f + offset), sub, done);
        }

        /// <summary>
        /// Crea un lasso (area) dagli angoli cliccati, in ordine lungo il perimetro. Come per la
        /// misura, la posizione del segno è il centro degli angoli spostato di 30 cm lungo la
        /// normale media: AnnotationMarker ne ricava lo stesso distacco per tutti gli angoli.
        /// </summary>
        public void CreateLasso(List<Vector3> worldPoints, List<Vector3> worldNormals, float area, string title, string text, Action<string> done)
        {
            if (!CanWrite(done)) return;
            if (worldPoints.Count < 3) { done("An area needs at least 3 corners"); return; }
            var sb = new StringBuilder("\"lasso\":{\"points\":[");
            Vector3 center = Vector3.zero;
            for (int i = 0; i < worldPoints.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append("{\"position\":").Append(Json.Vec(frame.InverseTransformPoint(worldPoints[i]))).Append('}');
                center += worldPoints[i];
            }
            center /= worldPoints.Count;
            sb.Append("],\"surface\":").Append(Json.Num(area)).Append(",\"metricUnit\":\"m2\"}");
            Post("LASSO", title, text, frame.InverseTransformPoint(center + OffsetFor(worldNormals)), sb.ToString(), done);
        }

        /// <summary>
        /// Area del poligono in m², calcolata nel mondo (la mesh potrebbe essere scalata). È la
        /// formula dell'area vettoriale: esatta per un poligono piano, come una facciata; per angoli
        /// su piani diversi dà l'area proiettata sul piano medio. Gli angoli vanno cliccati in
        /// ordine lungo il perimetro: un poligono che si incrocia dà un'area sbagliata.
        /// </summary>
        public static float PolygonArea(List<Vector3> p)
        {
            Vector3 sum = Vector3.zero;
            for (int i = 0; i < p.Count; i++) sum += Vector3.Cross(p[i], p[(i + 1) % p.Count]);
            return sum.magnitude * 0.5f;
        }

        /// <summary>
        /// Distacco dal muro di un segno con più punti: 30 cm lungo la normale media. Se le normali
        /// si annullano (punti su facce opposte) si va verso l'alto.
        /// </summary>
        private static Vector3 OffsetFor(List<Vector3> worldNormals)
        {
            Vector3 n = Vector3.zero;
            foreach (var v in worldNormals) n += v.normalized;
            if (n.sqrMagnitude < 1e-4f) n = Vector3.up;
            return n.normalized * 0.3f;
        }

        private bool CanWrite(Action<string> done)
        {
            if (!Ready) { done(Status); return false; }
            return true;
        }

        /// <summary>Vero se questo visore puo' cancellare l'annotazione: la guida sempre, gli altri
        /// solo le proprie (stessa firma, senza badare alle maiuscole).</summary>
        public static bool CanDelete(AnnotationMarker m) =>
            m != null && (IsGuide || string.Equals(m.Author, PlayerIdentity.Signature, StringComparison.OrdinalIgnoreCase));

        // La testa sta 30 cm fuori dalla superficie, lungo la normale (vedi AnnotationMarker).
        private Vector3 HeadAt(Vector3 worldPoint, Vector3 worldNormal) =>
            frame.InverseTransformPoint(worldPoint + worldNormal.normalized * 0.3f);

        private void Post(string type, string title, string text, Vector3 headLocal, string subJson, Action<string> done)
        {
            var sb = new StringBuilder("{");
            sb.Append("\"workspaceId\":").Append(Json.Str(WorkspaceId));
            sb.Append(",\"annotationType\":").Append(Json.Str(type));
            sb.Append(",\"title\":").Append(Json.Str(title));
            // La firma si scrive ora: il colore e' quello dell'avatar in questo momento.
            sb.Append(",\"description\":").Append(Json.Str(AuthorTag.Compose(PlayerIdentity.Signature, PlayerIdentity.Colour, text)));
            if (HasGroup) sb.Append(",\"annotationGroupId\":").Append(Json.Str(groupId));
            sb.Append(",\"visualMarkerPosition\":").Append(Json.Vec(headLocal));
            sb.Append(",").Append(subJson);
            sb.Append("}");
            StartCoroutine(Write("POST", config.baseUrl.TrimEnd('/') + "/annotations", sb.ToString(), 201, done));
        }

        /// <summary>Cancella un'annotazione di qualsiasi tipo: la guida tutte, gli altri le proprie (CanDelete).</summary>
        public void Delete(AnnotationMarker m, Action<string> done)
        {
            if (!Ready || m == null) { done("Nothing selected"); return; }
            if (!CanDelete(m)) { done("You can delete only your own annotations"); return; }
            StartCoroutine(Write("DELETE", config.baseUrl.TrimEnd('/') + "/annotations/" + m.Id, null, 200, done));
        }

        /// <summary>
        /// Cancella TUTTE le annotazioni del luogo, di ogni tipo, anche quelle che qui non si
        /// disegnano (es. IMAGE): la lista si rilegge dal server invece di usare i segni a schermo.
        /// Il servizio non ha una cancellazione in blocco, quindi una DELETE per annotazione.
        /// I gruppi restano: vuoti non danno fastidio, e quello di oggi la guida lo riusa.
        /// done(null, n) se riuscito, altrimenti (errore, quante cancellate prima dell'errore).
        /// </summary>
        public void DeleteAll(Action<string, int> done)
        {
            if (!Ready) { done(Status, 0); return; }
            if (!IsGuide) { done("Only the guide can delete annotations", 0); return; }
            StartCoroutine(DeleteAllRoutine(generation, done));
        }

        private IEnumerator DeleteAllRoutine(int gen, Action<string, int> done)
        {
            string api = config.baseUrl.TrimEnd('/');
            long code = 0; string body = null;
            yield return AnnotationApi.Send("GET", api + "/annotations?workspaceId=" + WorkspaceId + "&limit=1000",
                                            config.guideToken, null, (c, b) => { code = c; body = b; });
            if (gen != generation) yield break;
            if (code != 200) { done(AnnotationApi.Describe(code, body), 0); yield break; }
            var list = Json.Parse<AnnotationListDto>(body);
            if (list == null || list.annotations == null) { done("Unreadable response from the server", 0); yield break; }

            int n = 0;
            foreach (var a in list.annotations)
            {
                if (a == null || string.IsNullOrEmpty(a._id)) continue;
                yield return AnnotationApi.Send("DELETE", api + "/annotations/" + a._id, config.guideToken, null,
                                                (c, b) => { code = c; body = b; });
                if (gen != generation) yield break;
                if (code != 200 && code != 404)   // 404: già cancellata da qualcun altro, va bene così
                {
                    nextPoll = 0f;
                    done(AnnotationApi.Describe(code, body), n);
                    yield break;
                }
                n++;
            }
            nextPoll = 0f;   // rilettura immediata: i segni spariscono subito
            done(null, n);
        }

        /// <summary>
        /// Salva in un file JSON tutte le annotazioni del luogo, così come le restituisce
        /// l'export del servizio (D9.2: metadati + annotazioni di ogni tipo, anche quelle che qui
        /// non si disegnano). Il file va in Application.persistentDataPath/AnnotationExports, con
        /// nome "scena_data_ora.json": ogni export è un file nuovo, niente viene sovrascritto.
        ///
        /// Non passa per la rete della sessione: ognuno, guida o visitatore, salva sul proprio
        /// dispositivo quando vuole, con il token che usa per leggere. Il file lo scrive l'app e
        /// non il server perché serve sul dispositivo di chi lo chiede, anche senza accesso al server.
        /// Se il luogo ha l'origine in EPSG:32632 (AnnotationConfig), accanto si scrive anche un
        /// GeoJSON con le coordinate cartografiche (vedi AnnotationGeoJson).
        /// done(null, percorso) se riuscito, altrimenti (errore, null).
        /// </summary>
        public void Export(Action<string, string> done)
        {
            if (!Ready) { done(Status, null); return; }
            StartCoroutine(ExportRoutine(generation, SceneManager.GetActiveScene().name, done));
        }

        private IEnumerator ExportRoutine(int gen, string scene, Action<string, string> done)
        {
            long code = 0; string body = null;
            yield return AnnotationApi.Send("GET", config.baseUrl.TrimEnd('/') + "/annotations/export?workspaceId=" + WorkspaceId,
                                            ReadToken, null, (c, b) => { code = c; body = b; });
            if (gen != generation) yield break;
            if (code != 200) { done(AnnotationApi.Describe(code, body), null); yield break; }
            try
            {
                string dir = Path.Combine(Application.persistentDataPath, "AnnotationExports");
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, scene + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".json");
                File.WriteAllText(path, body, new UTF8Encoding(false));
                Debug.Log("[Annotations] export salvato in " + path);

                // Accanto, la stessa cosa in EPSG:32632 per QGIS, se il luogo ha l'origine georeferenziata.
                var place = config.PlaceFor(scene);
                if (place != null && place.Georeferenced)
                {
                    var list = Json.Parse<AnnotationListDto>(body);
                    string geoPath = Path.ChangeExtension(path, null) + "_EPSG32632.geojson";
                    File.WriteAllText(geoPath, AnnotationGeoJson.Build(list != null ? list.annotations : null, frame,
                                                                       place, config.meridianConvergenceDeg, scene),
                                      new UTF8Encoding(false));
                    Debug.Log("[Annotations] GeoJSON EPSG:32632 salvato in " + geoPath);
                    path += " + " + Path.GetFileName(geoPath);
                }
                done(null, path);
            }
            catch (Exception e)
            {
                done("Cannot write the file: " + e.Message, null);
            }
        }

        private IEnumerator Write(string method, string url, string json, long okCode, Action<string> done)
        {
            int gen = generation;
            long code = 0; string body = null;
            yield return AnnotationApi.Send(method, url, config.guideToken, json, (c, b) => { code = c; body = b; });
            if (gen != generation) yield break;
            if (code == okCode) { nextPoll = 0f; done(null); }   // rilettura immediata
            else done(AnnotationApi.Describe(code, body));
        }

        /// <summary>
        /// L'annotazione la cui testa (o un punto qualsiasi della barra, per una misura) è più vicina al raggio, entro 'radius' metri dalla linea di mira e
        /// davanti a chi punta. Gli spilli non hanno collider apposta (vedi AnnotationMarker): la
        /// distanza punto-retta basta e non interferisce con il cammino.
        /// </summary>
        public AnnotationMarker FindNear(Ray ray, float radius, float maxDistance)
        {
            AnnotationMarker best = null;
            float bestAlong = float.MaxValue;
            foreach (var m in markers.Values)
            {
                if (m == null || !m.gameObject.activeSelf) continue;
                float off = m.DistanceToRay(ray, out float along);
                if (along < 0f || along > maxDistance) continue;
                if (off <= radius && along < bestAlong) { best = m; bestAlong = along; }
            }
            return best;
        }
    }
}
