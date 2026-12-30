using System;
using UnityEngine;

namespace Artemis.Annotations
{
    /// <summary>
    /// Impostazioni del servizio di annotazione: indirizzo, token, workspace dei luoghi, titoli.
    ///
    /// Sta in un asset (ScriptableObject) e non nei campi del prefab perché i token e gli id dei
    /// workspace cambiano con il server, non con la scena: un solo asset, un solo posto da
    /// aggiornare quando si rigenerano i token o si passa al server ARTEMIS ufficiale.
    ///
    /// Le annotazioni le scrivono tutti con il token composer (guideToken): chi le ha scritte lo dice
    /// la firma nella descrizione (AuthorTag), non il token. Per leggere basta anche un token
    /// viewer qualsiasi: per leggere non serve sapere chi è il partecipante.
    ///
    /// ATTENZIONE: l'asset contiene i token. Se il repository GitHub è pubblico, va escluso dai commit.
    /// </summary>
    [CreateAssetMenu(menuName = "Artemis/Annotation Config", fileName = "AnnotationConfig")]
    public class AnnotationConfig : ScriptableObject
    {
        [Serializable]
        public class Place
        {
            [Tooltip("Nome della scena Unity, identico al nome del file (es. Street01).")]
            public string sceneName = "";
            [Tooltip("Id del workspace stampato da seed_workspaces.py sul server.")]
            public string workspaceId = "";

            // Coordinate dell'origine del rilievo (il punto 0,0,0 della scena) in EPSG:32632.
            // double e non float: un float a 4,75 milioni di metri ha passi di mezzo metro.
            [Tooltip("Est dell'origine della scena in EPSG:32632 (m). Est e Nord a 0 = scena non georeferenziata: niente GeoJSON.")]
            public double originEasting;
            [Tooltip("Nord dell'origine della scena in EPSG:32632 (m).")]
            public double originNorthing;
            [Tooltip("Quota dell'origine della scena (m), nello stesso riferimento altimetrico in cui la vuoi nel GeoJSON.")]
            public double originHeight;

            public bool Georeferenced => originEasting != 0 || originNorthing != 0;
        }

        [Serializable]
        public class EntityType
        {
            [Tooltip("Id salvato sul server (entity.type). Non cambiarlo dopo aver creato entità: quelle vecchie non lo riconoscerebbero più.")]
            public string id = "";
            [Tooltip("Nome mostrato sul pulsante e sull'etichetta.")]
            public string label = "";
            public Color color = Color.white;
        }

        [Header("Servizio")]
        public string baseUrl = "http://77.81.226.242:8020/api/v1/vis";
        [Tooltip("Token 'Guide (composer)' generato da make_tokens.py: con questo scrivono e cancellano TUTTI i visori, guida e visitatori.")]
        [TextArea(2, 4)] public string guideToken = "";
        [Tooltip("Uno dei token viewer generati da make_tokens.py (es. Red): serve ai visitatori per leggere.")]
        [TextArea(2, 4)] public string viewerToken = "";

        [Header("Luoghi")]
        public Place[] places =
        {
            new Place { sceneName = "Piazza" },
            new Place { sceneName = "Street01" }, new Place { sceneName = "Street02" },
            new Place { sceneName = "Street03" }, new Place { sceneName = "Street04" },
            new Place { sceneName = "Street05" }, new Place { sceneName = "Street06" },
        };

        [Header("Georeferenziazione")]
        [Tooltip("0 se mesh e splat sono stati allineati al nord della griglia UTM (cartografia o ortofoto in " +
                 "EPSG:32632). Se sono allineati al nord vero (geografico): la convergenza del meridiano del sito, " +
                 "come la dà PROJ/QGIS. Caldana 1.312, Bibbona 1.093.")]
        public double meridianConvergenceDeg;

        [Header("Note")]
        [Tooltip("Titoli proposti nella scheda Notes, tre per riga. Il testo libero si scrive a parte.")]
        public string[] titlePresets =
        {
            "Decay risk", "Thermal comfort", "Shading", "Follow-up needed", "Other",
        };

        [Tooltip("Lunghezza massima del testo di una nota (caratteri).")]
        [Min(50)] public int maxTextLength = 1000;

        [Tooltip("Quanti caratteri del testo mostra l'etichetta sopra lo spillo; il testo intero si legge nella scheda Notes puntando la nota.")]
        [Min(20)] public int labelTextLength = 160;

        [Tooltip("Colore degli spilli delle note.")]
        public Color markerColor = new Color(1f, 0.85f, 0.2f, 1f);

        [Header("Entità, misure, aree e note del clima")]
        [Tooltip("Tipi di entità che la guida può piazzare: le patologie del tessuto indicate dal Pilot. La testa dello spillo è un cubo del colore del tipo.")]
        public EntityType[] entityTypes =
        {
            new EntityType { id = "superfetation", label = "Superfetation", color = new Color(0.9f, 0.25f, 0.2f, 1f) },
            new EntityType { id = "incongruous_addition", label = "Incongruous addition", color = new Color(0.95f, 0.55f, 0.1f, 1f) },
            new EntityType { id = "water_discharge", label = "Water discharge", color = new Color(0.2f, 0.55f, 1f, 1f) },
        };

        [Tooltip("Colore delle misure (due spilli e la barra fra le teste).")]
        public Color measurementColor = new Color(0.3f, 0.95f, 0.85f, 1f);

        [Tooltip("Colore dei lassi (aree): uno spillo per angolo e il contorno fra le teste.")]
        public Color areaColor = new Color(0.75f, 0.45f, 1f, 1f);

        [Tooltip("Colore delle note con gli indici climatici (scheda Climate → To note): testa a capsula.")]
        public Color climateColor = new Color(0.35f, 0.85f, 0.35f, 1f);

        [Header("Spillo")]
        [Tooltip("Diametro della testa sferica (m). Si applica subito, anche in Play.")]
        [UnityEngine.Range(0.01f, 0.3f)] public float headSize = 0.09f;
        [Tooltip("Spessore dell'asta (m).")]
        [UnityEngine.Range(0.002f, 0.05f)] public float stemWidth = 0.012f;
        [Tooltip("Grandezza del testo dell'etichetta (TextMeshPro 3D: 1 = circa 0,1 m per riga).")]
        [UnityEngine.Range(0.2f, 3f)] public float labelSize = 1.1f;

        [Header("Etichetta")]
        [Tooltip("Materiale dello sfondo dell'etichetta: URP Unlit, Surface Type Transparent, colore nero con alpha circa 150. Vuoto = nessuno sfondo.")]
        public Material labelBackgroundMaterial;
        [Tooltip("Margine dello sfondo attorno al testo (m).")]
        [UnityEngine.Range(0f, 0.2f)] public float labelPadding = 0.04f;

        [Tooltip("Layer delle mesh delle vie (quelle con il Mesh Collider su cui si cammina).")]
        public string surfaceLayer = "PlaceGround";

        [Tooltip("Ogni quanti secondi si rileggono le note dal server (così i visitatori vedono quelle nuove).")]
        [Min(2f)] public float pollSeconds = 5f;

        [Tooltip("Oltre questa distanza (m) gli spilli si nascondono, per non affollare la vista.")]
        [Min(5f)] public float maxVisibleDistance = 40f;

        /// <summary>Il tipo con quell'id, o null se l'id non è (più) nell'elenco.</summary>
        public EntityType EntityFor(string id)
        {
            if (entityTypes == null) return null;
            foreach (var t in entityTypes) if (t != null && t.id == id) return t;
            return null;
        }

        public Place PlaceFor(string sceneName)
        {
            if (places == null) return null;
            foreach (var p in places) if (p != null && p.sceneName == sceneName) return p;
            return null;
        }

        public string WorkspaceFor(string sceneName)
        {
            if (places == null) return null;
            foreach (var p in places)
                if (p != null && p.sceneName == sceneName && !string.IsNullOrWhiteSpace(p.workspaceId))
                    return p.workspaceId.Trim();
            return null;
        }
    }
}
