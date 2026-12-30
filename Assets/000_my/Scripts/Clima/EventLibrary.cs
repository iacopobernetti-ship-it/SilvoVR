using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace Artemis.Climate
{
    /// <summary>
    /// Un evento della citta', letto da un file json. Il TIPO non e' scritto nel file: lo si
    /// capisce dai campi presenti.
    ///  A) giorno fisso:     { "name": "...", "date": "15/08" }
    ///  B) piu' giorni:      { "name": "...", "startDate": "10/08", "endDate": "15/08" }
    ///  C) data mobile:      { "name": "...", "dates": ["05/04/2015", "27/03/2016", ...] }
    /// Le date sono gg/mm (A, B) e gg/mm/aaaa (C), come nell'API FutureClimate.
    /// </summary>
    [Serializable]
    public class CityEvent
    {
        public string name;
        public string date;
        public string startDate;
        public string endDate;
        public string[] dates;

        /// <summary>Identificativo che viaggia in rete: dipende dal solo nome del file, quindi e'
        /// lo stesso su ogni visore anche se uno ha qualche evento in piu'.</summary>
        [NonSerialized] public int Id;

        private struct Span { public DateTime Start; public int Days; }
        [NonSerialized] private Dictionary<int, Span> mobile;
        [NonSerialized] private int d1, m1, d2, m2;

        /// <summary>Controlla e prepara le date. Ritorna null se va bene, altrimenti il difetto.</summary>
        public string Prepare()
        {
            if (string.IsNullOrWhiteSpace(name)) return "manca \"name\"";

            if (dates != null && dates.Length > 0)
            {
                mobile = new Dictionary<int, Span>();
                foreach (var s in dates)
                {
                    if (!DateTime.TryParseExact(s, "dd/MM/yyyy", CultureInfo.InvariantCulture,
                                                DateTimeStyles.None, out var d))
                        return $"data non valida \"{s}\" (atteso gg/mm/aaaa)";
                    if (mobile.ContainsKey(d.Year)) return $"due date per l'anno {d.Year}";
                    mobile[d.Year] = new Span { Start = d, Days = 1 };
                }
                return null;
            }

            bool range = !string.IsNullOrEmpty(startDate) || !string.IsNullOrEmpty(endDate);
            string first = range ? startDate : date;
            string last = range ? endDate : date;
            if (!DayMonth(first, out d1, out m1)) return $"data non valida \"{first}\" (atteso gg/mm)";
            if (!DayMonth(last, out d2, out m2)) return $"data non valida \"{last}\" (atteso gg/mm)";
            return null;
        }

        /// Il 2000 e' bisestile: cosi' il 29/02 e' accettato.
        private static bool DayMonth(string s, out int day, out int month)
        {
            bool ok = DateTime.TryParseExact(s + "/2000", "dd/MM/yyyy", CultureInfo.InvariantCulture,
                                             DateTimeStyles.None, out var d);
            day = d.Day; month = d.Month;
            return ok;
        }

        /// <summary>L'evento nell'anno dato: primo giorno e durata. False se quell'anno non c'e'
        /// (anno assente dall'elenco, o 29/02 in un anno non bisestile).</summary>
        public bool TryGetYear(int year, out DateTime start, out int days)
        {
            start = default; days = 0;
            if (mobile != null)
            {
                if (!mobile.TryGetValue(year, out var s)) return false;
                start = s.Start; days = s.Days;
                return true;
            }
            // Fine prima dell'inizio = evento a cavallo di Capodanno.
            int endYear = m2 < m1 || (m2 == m1 && d2 < d1) ? year + 1 : year;
            if (d1 > DateTime.DaysInMonth(year, m1) || d2 > DateTime.DaysInMonth(endYear, m2)) return false;
            start = new DateTime(year, m1, d1);
            days = (new DateTime(endYear, m2, d2) - start).Days + 1;
            return true;
        }
    }

    /// <summary>
    /// Gli eventi disponibili, letti dai json della cartella Events.
    ///
    /// Da dove si leggono, con lo stesso criterio di SplatSourceConfig: sul visore da
    /// persistentDataPath, dove li copia EventInstaller; in Editor e su PC direttamente da
    /// StreamingAssets, che li' e' una cartella vera.
    ///
    /// Per aggiungere un evento basta un json in piu'. L'ordine nella HUD e' quello dei nomi dei
    /// file: per questo iniziano con un numero.
    /// </summary>
    public static class EventLibrary
    {
        public const string Folder = "Events";
        public const string ManifestName = "_files.txt";

        private static readonly List<CityEvent> events = new List<CityEvent>();
        private static bool loaded;

        public static string LocalFolder => Path.Combine(
            Application.isMobilePlatform ? Application.persistentDataPath : Application.streamingAssetsPath, Folder);

        public static IReadOnlyList<CityEvent> Events
        {
            get
            {
                // Durante la copia non si legge: si vedrebbe un elenco a meta'.
                if (!loaded && !EventInstaller.Installing) Load();
                return events;
            }
        }

        /// <summary>Fa rileggere i file alla prossima richiesta (dopo l'installazione).</summary>
        public static void Invalidate() { loaded = false; }

        /// <summary>L'evento con quell'Id. 0 = nessuna scelta ancora: il primo. Null se non c'e'.</summary>
        public static CityEvent Find(int id)
        {
            var list = Events;
            if (id == 0) return list.Count > 0 ? list[0] : null;
            foreach (var e in list) if (e.Id == id) return e;
            return null;
        }

        /// <summary>L'Id dell'evento che sta delta posti piu' in la', girando in tondo.</summary>
        public static int Shift(int id, int delta)
        {
            var list = Events;
            if (list.Count == 0) return 0;
            int at = 0;
            for (int i = 0; i < list.Count; i++) if (list[i].Id == id) at = i;
            return list[((at + delta) % list.Count + list.Count) % list.Count].Id;
        }

        private static void Load()
        {
            loaded = true;
            events.Clear();
            string dir = LocalFolder;
            if (!Directory.Exists(dir))
            {
                Debug.LogWarning($"[EventLibrary] cartella degli eventi non trovata: {dir}");
                return;
            }

            var files = Directory.GetFiles(dir, "*.json");
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (string f in files)
            {
                string file = Path.GetFileName(f);
                // Un file sbagliato non deve togliere gli altri: si scarta e lo si dice.
                try
                {
                    var e = JsonUtility.FromJson<CityEvent>(File.ReadAllText(f));
                    string problem = e == null ? "file vuoto" : e.Prepare();
                    if (problem != null) { Debug.LogError($"[EventLibrary] '{file}' scartato: {problem}."); continue; }
                    e.Id = StableId(file);
                    events.Add(e);
                }
                catch (Exception ex) { Debug.LogError($"[EventLibrary] '{file}' scartato: {ex.Message}"); }
            }
            Debug.Log($"[EventLibrary] {events.Count} eventi da {dir}");
        }

        /// FNV-1a. Non string.GetHashCode: il suo valore puo' cambiare fra un visore e l'altro.
        private static int StableId(string s)
        {
            unchecked
            {
                uint h = 2166136261;
                foreach (char ch in s.ToLowerInvariant()) h = (h ^ ch) * 16777619;
                return h == 0 ? 1 : (int)h;
            }
        }
    }
}
