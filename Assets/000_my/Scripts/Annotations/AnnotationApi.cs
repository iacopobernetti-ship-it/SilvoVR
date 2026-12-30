using System;
using System.Collections;
using System.Text;
using UnityEngine.Networking;

namespace Artemis.Annotations
{
    /// <summary>
    /// Chiamate REST al servizio di annotazione. Una sola funzione generica: ogni endpoint usato in
    /// fase A è una riga in AnnotationLayer, e così gli errori si leggono tutti nello stesso modo.
    /// </summary>
    public static class AnnotationApi
    {
        public const int TimeoutSeconds = 10;

        /// <summary>
        /// Esegue la richiesta e chiama done(codice HTTP, testo della risposta). Codice 0 = il server
        /// non è stato raggiunto (rete, firewall, indirizzo): il testo è allora l'errore di Unity.
        /// </summary>
        public static IEnumerator Send(string method, string url, string token, string jsonBody,
                                       Action<long, string> done)
        {
            using (var req = new UnityWebRequest(url, method))
            {
                if (jsonBody != null)
                {
                    req.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(jsonBody));
                    req.SetRequestHeader("Content-Type", "application/json");
                }
                req.downloadHandler = new DownloadHandlerBuffer();
                if (!string.IsNullOrEmpty(token)) req.SetRequestHeader("Authorization", "Bearer " + token.Trim());
                req.timeout = TimeoutSeconds;

                yield return req.SendWebRequest();

                string text = req.downloadHandler != null ? req.downloadHandler.text : null;
                if (req.responseCode == 0) text = req.error;
                done(req.responseCode, text);
            }
        }

        /// <summary>Messaggio leggibile nel visore per una risposta di errore.</summary>
        public static string Describe(long code, string body)
        {
            if (code == 0) return "Server unreachable (" + body + ")";
            var err = Json.Parse<ErrorDto>(body);
            string msg = err != null && !string.IsNullOrEmpty(err.message) ? err.message : "invalid response";
            switch (code)
            {
                case 401: return "401: invalid token (" + msg + ")";
                case 403: return "403: only the guide can do this";
                case 404: return "404: " + msg;
                default: return code + ": " + msg;
            }
        }
    }
}
