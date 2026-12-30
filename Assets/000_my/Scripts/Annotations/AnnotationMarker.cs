using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace Artemis.Annotations
{
    /// <summary>
    /// Il segno visibile di un'annotazione, con un'etichetta (in prima riga il nickname
    /// dell'autore nel suo colore, poi titolo e inizio del testo) sempre rivolta verso chi guarda:
    ///   POI (nota)    uno spillo: asta dalla superficie a una testa sferica, colore delle note;
    ///   ENTITY        uno spillo con la testa a cubo, del colore del tipo (superfetazione...);
    ///   MEASUREMENT   due spilli sui due punti misurati e una barra fra le teste; l'etichetta
    ///                 con la distanza sta a metà barra;
    ///   POI degli indici climatici  come una nota, ma con la testa a capsula e il colore
    ///                 Climate Color: si riconosce dal titolo (ClimateIndicesPanel.NoteTitlePrefix),
    ///                 perché la D9.2 non ha un campo "categoria" per i POI;
    ///   LASSO         uno spillo per angolo e barre fra le teste che chiudono il perimetro;
    ///                 l'etichetta con l'area sta al centro. Solo il contorno, senza riempimento:
    ///                 un'area piena coprirebbe la facciata che si sta indicando.
    /// Il testo intero si legge nella scheda Notes puntando l'annotazione: in VR un'etichetta
    /// lunga nello spazio è difficile da leggere, la HUD no.
    ///
    /// Perché le teste stanno a 30 cm dalla superficie e non sopra: gli splat scrivono profondità
    /// anche con un velo semitrasparente a ridosso dei muri.
    /// Un oggetto staccato dal muro esce dal velo e si vede con il normale test di
    /// profondità, restando però nascosto dagli edifici che gli stanno davanti e dalla HUD. Per la
    /// misura vale lo stesso: una linea disegnata sul muro sparirebbe nel velo, la barra fra le
    /// teste no. La distanza però è quella fra i punti sulla superficie, non fra le teste.
    ///
    /// Per lo stesso motivo il materiale va in coda 4005, lo sfondo dell'etichetta in 4006 e il
    /// testo in 4007: dopo gli splat, e il testo sempre sopra il suo sfondo.
    /// </summary>
    public class AnnotationMarker : MonoBehaviour
    {
        public const int MarkerQueue = 4005;
        public const int BackgroundQueue = 4006;
        public const int LabelQueue = 4007;

        public string Id { get; private set; }
        public string Kind { get; private set; }
        public string Signature { get; private set; }
        public string Title { get; private set; }
        public string Text { get; private set; }
        public string Author { get; private set; }
        /// <summary>Colore dell'autore quando l'ha scritta (bianco per le annotazioni senza firma).</summary>
        public Color AuthorColour { get; private set; } = Color.white;

        /// <summary>Prima riga di etichetta e scheda: il nickname nel suo colore, in grassetto.</summary>
        public string AuthorRich =>
            Author.Length == 0 ? "" : "<color=#" + ColorUtility.ToHtmlStringRGB(AuthorColour) + "><b>" + Escape(Author) + "</b></color>";
        /// <summary>Dove sta l'etichetta: la testa, o il centro delle teste di una misura o di un lasso.</summary>
        public Vector3 HeadWorld { get; private set; }

        // Le teste in ordine. Il puntamento cerca lungo le barre fra teste consecutive (più la
        // chiusura, per il lasso); con una sola testa, la testa. Vedi DistanceToRay.
        private readonly List<Vector3> heads = new List<Vector3>();
        private bool closed;

        private class Pin { public Transform stem, head; public float length; }
        private class Bar { public Transform t; public float length; }

        private readonly List<Pin> pins = new List<Pin>();
        private readonly List<Bar> bars = new List<Bar>();

        private Material material;
        private Material labelMaterial;
        private Material backgroundMaterial;
        private Transform label;
        private Transform background;
        private TextMeshPro tmp;
        private float measuredSize = -1f, measuredPadding = -1f;

        /// <summary>
        /// Crea il segno, o restituisce null se il tipo non è disegnabile qui (per ora IMAGE,
        /// e PRIMITIVE) o se mancano i dati: quelle annotazioni restano sul server e
        /// semplicemente non si vedono.
        /// </summary>
        public static AnnotationMarker Create(AnnotationDto a, Transform frame, Material baseMaterial, AnnotationConfig cfg)
        {
            switch (a.annotationType)
            {
                case "POI": case "ENTITY": break;
                case "MEASUREMENT":
                    if (a.measurement == null || a.measurement.points == null || a.measurement.points.Length < 2) return null;
                    break;
                case "LASSO":
                    if (a.lasso == null || a.lasso.points == null || a.lasso.points.Length < 3) return null;
                    break;
                default: return null;
            }

            var go = new GameObject(a.annotationType + " " + a._id);
            var m = go.AddComponent<AnnotationMarker>();
            m.Build(a, frame, baseMaterial, cfg);
            return m;
        }

        /// <summary>
        /// Segno provvisorio dei punti già cliccati di una misura o di un lasso: spilli e barre
        /// aperte, senza etichetta. Non è un'annotazione e non va sul server. Usa la stessa
        /// costruzione dei segni veri, così ha lo stesso aspetto e si vede attraverso il velo
        /// degli splat allo stesso modo.
        /// </summary>
        public static AnnotationMarker CreatePreview(List<Vector3> surfaces, List<Vector3> headPoints, Material baseMaterial, Color color)
        {
            var go = new GameObject("Annotation in progress");
            var m = go.AddComponent<AnnotationMarker>();
            m.Kind = "PREVIEW";
            m.Title = m.Text = m.Author = "";
            m.MakeMaterial(baseMaterial, color);
            m.BuildChain(surfaces, headPoints, false, PrimitiveType.Sphere);
            return m;
        }

        /// <summary>
        /// Il CURSORE di misura e lasso: uno spillo nel punto della mesh colpito dal raggio, che si
        /// sposta a ogni fotogramma (MoveCursor), e una barra dalla testa dell'ultimo punto preso a
        /// quella del cursore. Si costruisce una volta e si muove, invece di rifarlo a ogni
        /// fotogramma. Stessa costruzione degli spilli veri: si vede attraverso il velo degli splat.
        /// </summary>
        public static AnnotationMarker CreateCursor(Material baseMaterial, Color color)
        {
            var go = new GameObject("Annotation cursor");
            var m = go.AddComponent<AnnotationMarker>();
            m.Kind = "CURSOR";
            m.Title = m.Text = m.Author = "";
            m.MakeMaterial(baseMaterial, color);
            m.AddPin(Vector3.zero, Vector3.up * 0.3f, PrimitiveType.Sphere);
            m.heads.Add(Vector3.up * 0.3f);
            m.cursorBar = new Bar { t = m.MakePart(PrimitiveType.Cylinder, "Bar") };
            m.bars.Add(m.cursorBar);
            return m;
        }

        private Bar cursorBar;

        /// <summary>Sposta il cursore: punto sulla superficie, testa, e testa da cui parte la
        /// barra (null = nessuna barra, cioe' nessun punto ancora preso).</summary>
        public void MoveCursor(Vector3 surface, Vector3 head, Vector3? from)
        {
            if (pins.Count == 0 || cursorBar == null) return;
            var pin = pins[0];
            Vector3 d = head - surface;
            pin.stem.position = surface + d * 0.5f;
            pin.stem.up = d.sqrMagnitude > 1e-6f ? d.normalized : Vector3.up;
            pin.length = d.magnitude;
            pin.head.position = head;
            heads[0] = head;
            HeadWorld = head;

            bool bar = from.HasValue && (head - from.Value).sqrMagnitude > 1e-6f;
            if (cursorBar.t.gameObject.activeSelf != bar) cursorBar.t.gameObject.SetActive(bar);
            if (!bar) return;
            Vector3 b = head - from.Value;
            cursorBar.t.position = (from.Value + head) * 0.5f;
            cursorBar.t.up = b.normalized;
            cursorBar.length = b.magnitude;
        }

        private void MakeMaterial(Material baseMaterial, Color color)
        {
            material = baseMaterial != null ? new Material(baseMaterial) : new Material(Shader.Find("Universal Render Pipeline/Unlit"));
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
            if (material.HasProperty("_Color")) material.SetColor("_Color", color);
            material.renderQueue = MarkerQueue;
        }

        private void Build(AnnotationDto a, Transform frame, Material baseMaterial, AnnotationConfig cfg)
        {
            Id = a._id;
            Kind = a.annotationType;
            Signature = a._id + "|" + a.updatedAt;
            Title = a.title ?? "";
            // La firma del player sta in testa alla descrizione (AuthorTag); senza, vale l'autore del token.
            if (AuthorTag.TryParse(a.description, out string nick, out Color nickColour, out string body))
            {
                Author = nick;
                AuthorColour = nickColour;
                Text = body;
            }
            else
            {
                Author = a.creator != null ? a.creator.name : "";
                AuthorColour = Color.white;
                Text = a.description ?? "";
            }

            Color color = cfg.markerColor;
            PrimitiveType headShape = PrimitiveType.Sphere;
            if (Kind == "ENTITY")
            {
                var t = cfg.EntityFor(a.entity != null ? a.entity.type : null);
                if (t != null) color = t.color;   // un tipo tolto dall'elenco resta visibile, col colore delle note
                headShape = PrimitiveType.Cube;
            }
            else if (Kind == "MEASUREMENT") color = cfg.measurementColor;
            else if (Kind == "LASSO") color = cfg.areaColor;
            else if (Title.StartsWith(Artemis.Climate.ClimateIndicesPanel.NoteTitlePrefix))
            {
                color = cfg.climateColor;
                headShape = PrimitiveType.Capsule;
            }

            MakeMaterial(baseMaterial, color);

            // Le coordinate salvate sono LOCALI alla mesh della via: qui tornano nel mondo.
            bool hasHead = a.visualMarkerPosition != null && a.visualMarkerPosition.ToVector3() != Vector3.zero;
            Vector3 headSaved = hasHead ? frame.TransformPoint(a.visualMarkerPosition.ToVector3()) : Vector3.zero;

            if (Kind == "MEASUREMENT" || Kind == "LASSO")
            {
                PointDto[] pts = Kind == "LASSO" ? a.lasso.points : a.measurement.points;
                var surfaces = new List<Vector3>();
                Vector3 center = Vector3.zero;
                foreach (var pt in pts)
                {
                    Vector3 w = frame.TransformPoint(pt != null && pt.position != null ? pt.position.ToVector3() : Vector3.zero);
                    surfaces.Add(w);
                    center += w;
                }
                center /= surfaces.Count;
                // Misura e lasso hanno una sola posizione del segno (visualMarkerPosition): il centro
                // delle teste. Lo scarto dal centro dei punti dà a tutte le teste lo stesso distacco dal muro.
                Vector3 offset = hasHead ? headSaved - center : Vector3.up * 0.3f;
                var headPoints = new List<Vector3>();
                foreach (var w in surfaces) headPoints.Add(w + offset);
                BuildChain(surfaces, headPoints, Kind == "LASSO", headShape);
            }
            else
            {
                Vec3Dto p = Kind == "ENTITY" ? (a.entity != null ? a.entity.position : null) : (a.poi != null ? a.poi.position : null);
                Vector3 surface = frame.TransformPoint(p != null ? p.ToVector3() : Vector3.zero);
                Vector3 head = hasHead ? headSaved : surface + Vector3.up * 0.3f;
                BuildChain(new List<Vector3> { surface }, new List<Vector3> { head }, false, headShape);
            }

            BuildLabel(cfg);
        }

        /// <summary>
        /// Uno spillo per punto e, se i punti sono più di uno, una barra fra ogni testa e la
        /// successiva (e fra l'ultima e la prima se il contorno è chiuso). L'etichetta va al
        /// centro delle teste.
        /// </summary>
        private void BuildChain(List<Vector3> surfaces, List<Vector3> headPoints, bool close, PrimitiveType headShape)
        {
            Vector3 center = Vector3.zero;
            for (int i = 0; i < surfaces.Count; i++)
            {
                AddPin(surfaces[i], headPoints[i], headShape);
                center += headPoints[i];
            }
            heads.AddRange(headPoints);
            closed = close && heads.Count >= 3;
            int n = heads.Count;
            int segments = closed ? n : n - 1;
            for (int i = 0; i < segments; i++) AddBar(heads[i], heads[(i + 1) % n]);
            HeadWorld = n > 0 ? center / n : Vector3.zero;
        }

        private void AddBar(Vector3 from, Vector3 to)
        {
            var bar = new Bar { t = MakePart(PrimitiveType.Cylinder, "Bar") };
            Vector3 d = to - from;
            bar.t.position = (from + to) * 0.5f;
            bar.t.up = d.sqrMagnitude > 1e-6f ? d.normalized : Vector3.up;
            bar.length = d.magnitude;
            bars.Add(bar);
        }

        /// <summary>
        /// Distanza fra il raggio e il segno: il punto più vicino delle sue barre, o la testa se
        /// è uno spillo solo. Una barra lunga qualche metro si punta dove capita, di solito vicino a
        /// una testa: cercare solo il centro entro 25 cm la rendeva quasi impossibile da colpire.
        /// along = distanza lungo il raggio, per scegliere il segno più vicino a chi punta.
        /// </summary>
        public float DistanceToRay(Ray ray, out float along)
        {
            int n = heads.Count;
            if (n == 0) { along = -1f; return float.MaxValue; }
            if (n == 1) return SegmentToRay(heads[0], heads[0], ray, out along);
            float best = float.MaxValue;
            along = -1f;
            int segments = closed ? n : n - 1;
            for (int i = 0; i < segments; i++)
            {
                float off = SegmentToRay(heads[i], heads[(i + 1) % n], ray, out float al);
                if (off < best) { best = off; along = al; }
            }
            return best;
        }

        private static float SegmentToRay(Vector3 pa, Vector3 pb, Ray ray, out float along)
        {
            Vector3 d = ray.direction.normalized;
            Vector3 u = pb - pa;
            Vector3 w = pa - ray.origin;
            float a = Vector3.Dot(u, u), b = Vector3.Dot(u, d);
            float denom = a - b * b;   // |d| = 1
            // Parametro sulla barra del punto più vicino alla retta del raggio, tenuto dentro la barra.
            float t = denom > 1e-6f ? (b * Vector3.Dot(d, w) - Vector3.Dot(u, w)) / denom : 0f;
            Vector3 p = pa + u * Mathf.Clamp01(t);
            Vector3 v = p - ray.origin;
            along = Vector3.Dot(v, d);
            return (v - d * along).magnitude;
        }

        private void AddPin(Vector3 surface, Vector3 head, PrimitiveType headShape)
        {
            // La lunghezza dell'asta è un dato dell'annotazione (dove sta la testa); spessore e
            // grandezza della testa sono solo aspetto e si leggono dalla configurazione in Tick,
            // così si regolano dall'Inspector anche in Play.
            var pin = new Pin();
            pin.stem = MakePart(PrimitiveType.Cylinder, "Stem");
            Vector3 d = head - surface;
            pin.stem.position = surface + d * 0.5f;
            pin.stem.up = d.sqrMagnitude > 1e-6f ? d.normalized : Vector3.up;
            pin.length = d.magnitude;

            pin.head = MakePart(headShape, "Head");
            pin.head.position = head;
            pins.Add(pin);
        }

        private void BuildLabel(AnnotationConfig cfg)
        {
            // L'oggetto nasce GIA' con un RectTransform. Se nascesse con un Transform normale,
            // AddComponent<TextMeshPro>() lo sostituirebbe con un RectTransform distruggendo il
            // primo: un riferimento preso prima resterebbe a un oggetto distrutto. Era il guasto
            // dell'etichetta che non si girava mai (e si vedeva specchiata dal retro).
            var lgo = new GameObject("Label", typeof(RectTransform));
            label = lgo.transform;
            label.SetParent(transform, false);
            label.position = HeadWorld + Vector3.up * 0.1f;
            tmp = lgo.AddComponent<TextMeshPro>();
            tmp.text = LabelText(cfg.labelTextLength);
            tmp.alignment = TextAlignmentOptions.Bottom;
            tmp.textWrappingMode = TextWrappingModes.Normal;
            tmp.rectTransform.sizeDelta = new Vector2(1.6f, 0.6f);   // il testo va a capo entro 1,6 m
            tmp.rectTransform.pivot = new Vector2(0.5f, 0f);          // e cresce verso l'alto
            tmp.color = Color.white;
            tmp.outlineWidth = 0.2f;                   // bordo scuro: leggibile su cielo e intonaco
            tmp.outlineColor = new Color32(0, 0, 0, 255);
            labelMaterial = tmp.fontMaterial;          // copia propria: la coda non tocca il font condiviso
            labelMaterial.renderQueue = LabelQueue;

            // Sfondo: un quad dietro il testo, con il materiale trasparente creato nell'Editor.
            // Il materiale non si costruisce qui da codice perché nella build Unity toglie le
            // varianti trasparenti che nessun asset usa: lo sfondo uscirebbe nero pieno.
            if (cfg.labelBackgroundMaterial != null)
            {
                backgroundMaterial = new Material(cfg.labelBackgroundMaterial) { renderQueue = BackgroundQueue };
                var bgo = GameObject.CreatePrimitive(PrimitiveType.Quad);   // la faccia visibile guarda -Z, verso la camera
                bgo.name = "Background";
                Destroy(bgo.GetComponent<Collider>());
                var r = bgo.GetComponent<Renderer>();
                r.sharedMaterial = backgroundMaterial;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                r.receiveShadows = false;
                background = bgo.transform;
                background.SetParent(label, false);
            }
        }

        /// <summary>
        /// Adatta lo sfondo al testo. Si rimisura solo quando cambia la grandezza del testo o il
        /// margine, perché ForceMeshUpdate rifà la mesh del testo.
        /// </summary>
        private void FitBackground(float padding)
        {
            if (background == null || (tmp.fontSize == measuredSize && padding == measuredPadding)) return;
            measuredSize = tmp.fontSize;
            measuredPadding = padding;
            tmp.ForceMeshUpdate();
            Bounds b = tmp.textBounds;                       // nello spazio locale dell'etichetta
            background.localPosition = new Vector3(b.center.x, b.center.y, 0.01f);   // 1 cm dietro il testo
            background.localScale = new Vector3(b.size.x + 2f * padding, b.size.y + 2f * padding, 1f);
        }

        private string LabelText(int maxChars)
        {
            // Prima riga: chi l'ha scritta, nel suo colore. Poi titolo e testo.
            string s = Author.Length > 0 ? AuthorRich + "\n" : "";
            s += "<b>" + Escape(Title) + "</b>";
            if (Text.Length > 0)
            {
                string t = Text.Length > maxChars ? Text.Substring(0, maxChars).TrimEnd() + "…" : Text;
                s += "\n<size=80%>" + Escape(t) + "</size>";
            }
            return s;
        }

        // Il testo è scritto da una persona: un "<" non deve diventare un tag di TextMeshPro.
        public static string Escape(string s) => (s ?? "").Replace("<", "<\u200B");

        private Transform MakePart(PrimitiveType type, string name)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            // Il collider della primitiva fermerebbe il cammino e i raggi verso il muro: via subito.
            var col = go.GetComponent<Collider>();
            if (col != null) Destroy(col);
            var r = go.GetComponent<Renderer>();
            r.sharedMaterial = material;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            go.transform.SetParent(transform, false);
            return go.transform;
        }

        /// <summary>
        /// Mostra il segno solo entro la distanza massima, applica le misure della configurazione
        /// e gira l'etichetta verso la camera.
        /// </summary>
        public void Tick(Camera cam, AnnotationConfig cfg, bool layerVisible)
        {
            float maxDistance = cfg.maxVisibleDistance;
            bool show = layerVisible && cam != null && (HeadWorld - cam.transform.position).sqrMagnitude <= maxDistance * maxDistance;
            if (gameObject.activeSelf != show) gameObject.SetActive(show);
            if (!show) return;

            foreach (var p in pins)
            {
                p.stem.localScale = new Vector3(cfg.stemWidth, p.length * 0.5f, cfg.stemWidth); // il cilindro è alto 2 unità
                p.head.localScale = Vector3.one * cfg.headSize;
            }
            foreach (var b in bars) b.t.localScale = new Vector3(cfg.stemWidth, b.length * 0.5f, cfg.stemWidth);
            if (label == null) return;   // segno provvisorio: niente etichetta

            tmp.fontSize = cfg.labelSize;
            label.position = HeadWorld + Vector3.up * (cfg.headSize * 0.5f + 0.05f + cfg.labelPadding);   // poco sopra la testa
            FitBackground(cfg.labelPadding);
            // Il testo di TextMeshPro si legge guardandolo lungo il suo asse avanti: l'asse quindi
            // punta dalla camera verso l'etichetta.
            label.rotation = Quaternion.LookRotation(label.position - cam.transform.position, Vector3.up);
        }

        private void OnDestroy()
        {
            if (material != null) Destroy(material);
            if (labelMaterial != null) Destroy(labelMaterial);
            if (backgroundMaterial != null) Destroy(backgroundMaterial);
        }
    }
}
