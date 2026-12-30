using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;

namespace Artemis.Climate
{
    /// <summary>
    /// Copia i json degli eventi dall'apk alla cartella scrivibile del visore: come SplatInstaller
    /// per i dati LCC, e con la stessa ragione (dentro l'apk non si puo' scorrere una cartella,
    /// serve un manifesto).
    ///
    /// Due differenze da SplatInstaller:
    ///  - si confronta il CONTENUTO e non la dimensione: "15/08" e "16/08" pesano uguale, e una
    ///    data corretta non arriverebbe mai sul visore. I file sono di pochi KB, rileggerli non
    ///    costa nulla;
    ///  - non dipende dalla sorgente degli splat: gli eventi servono anche con sorgente HttpUrl.
    ///
    /// I file dell'apk vincono sulle copie modificate a mano. Un evento AGGIUNTO a mano nella
    /// cartella del visore, con un nome suo, resta e viene letto.
    ///
    /// Da mettere nella scena BASE, accanto a SplatInstaller. In Editor e su PC non fa nulla.
    /// </summary>
    public class EventInstaller : MonoBehaviour
    {
        public static bool Installing { get; private set; }

        private void Awake()
        {
            if (!Application.isMobilePlatform) { enabled = false; return; }
            Installing = true;      // gia' in Awake: nessuno deve leggere prima della copia
        }

        private IEnumerator Start()
        {
            if (!Installing) yield break;

            string manifest = null;
            yield return Read(EventLibrary.ManifestName, t => manifest = t);

            if (manifest != null)
            {
                Directory.CreateDirectory(EventLibrary.LocalFolder);
                int copied = 0, total = 0;
                foreach (var raw in manifest.Split('\n'))
                {
                    string file = raw.Trim();
                    if (file.Length == 0) continue;
                    total++;

                    string text = null;
                    yield return Read(file, t => text = t);
                    if (text == null) continue;

                    string dst = Path.Combine(EventLibrary.LocalFolder, file);
                    if (File.Exists(dst) && File.ReadAllText(dst) == text) continue;
                    File.WriteAllText(dst, text);
                    copied++;
                }
                Debug.Log($"[EventInstaller] {total} eventi, {copied} copiati in {EventLibrary.LocalFolder}.");
            }
            Finish();
        }

        private static IEnumerator Read(string file, System.Action<string> onDone)
        {
            string url = $"{Application.streamingAssetsPath}/{EventLibrary.Folder}/{file}";
            using (var req = UnityWebRequest.Get(url))
            {
                yield return req.SendWebRequest();
                if (req.result == UnityWebRequest.Result.Success) onDone(req.downloadHandler.text);
                else Debug.LogError($"[EventInstaller] '{file}' non leggibile: {req.error}");
            }
        }

        // Anche se la scena cambia a meta' copia: gli eventi gia' sul disco devono restare leggibili.
        private void OnDestroy() { if (Installing) Finish(); }

        private static void Finish()
        {
            Installing = false;
            EventLibrary.Invalidate();
        }
    }
}
