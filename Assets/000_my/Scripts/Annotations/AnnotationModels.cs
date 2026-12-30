using System;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace Artemis.Annotations
{
    // Classi che rispecchiano le risposte JSON del servizio (D9.2 §3.3.3-3.3.4).
    // Si leggono con JsonUtility, che è già in Unity: niente pacchetti in più. JsonUtility ignora i
    // campi che non conosce, quindi qui ci sono solo quelli che l'app usa davvero.

    [Serializable]
    public class Vec3Dto
    {
        public float x, y, z;
        public Vector3 ToVector3() => new Vector3(x, y, z);
    }

    [Serializable] public class PoiDto { public Vec3Dto position; }

    [Serializable] public class PointDto { public Vec3Dto position; }

    /// <summary>Un elemento del tessuto (superfetazione, aggiunta incongrua, scarico): type è l'id del tipo.</summary>
    [Serializable] public class EntityDto { public string type; public Vec3Dto position, rotation, scale; }

    /// <summary>Area delimitata da almeno 3 punti; surface in metricUnit (qui sempre "m2").</summary>
    [Serializable] public class LassoDto { public PointDto[] points; public float surface; public string metricUnit; }

    /// <summary>Misura fra due punti della superficie; distance in metricUnit (qui sempre "m").</summary>
    [Serializable] public class MeasurementDto { public PointDto[] points; public float distance; public string metricUnit; }

    [Serializable] public class CreatorDto { public string id; public string name; }

    [Serializable]
    public class AnnotationDto
    {
        public string _id;
        public string workspaceId;
        public string annotationType;
        public string title;
        public string description;
        public string annotationGroupId;
        public Vec3Dto visualMarkerPosition;
        // JsonUtility non lascia mai null questi sotto-oggetti: se mancano nel JSON li crea vuoti.
        // Per questo il tipo si riconosce da annotationType, non dal sotto-oggetto presente.
        public PoiDto poi;
        public EntityDto entity;
        public MeasurementDto measurement;
        public LassoDto lasso;
        public CreatorDto creator;
        public string createdAt;
        public string updatedAt;
    }

    [Serializable]
    public class AnnotationListDto
    {
        public bool success;
        public int total;
        public AnnotationDto[] annotations;
    }

    [Serializable] public class GroupDto { public string id; public string title; }

    [Serializable] public class GroupListDto { public bool success; public GroupDto[] groups; }

    [Serializable] public class GroupOneDto { public bool success; public GroupDto group; }

    [Serializable] public class ErrorDto { public bool success; public string message; }

    /// <summary>
    /// La FIRMA dell'autore, nella prima riga della descrizione: "@Nickname #RRGGBB".
    ///
    /// Perché nel testo e non in un campo a parte: tutti scrivono con lo stesso token composer, e
    /// il server registra come autore (creator) quello del token, uguale per tutti. Un campo in più
    /// nel JSON il servizio potrebbe scartarlo; la descrizione la conserva di sicuro, e un altro
    /// client ARTEMIS la mostra comunque leggibile. Il colore si salva perché quello dell'avatar
    /// cambia da una sessione all'altra: la nota ricorda quello che l'autore aveva quando l'ha
    /// scritta. Le annotazioni senza firma (quelle di prima) restano dell'autore del token.
    /// </summary>
    public static class AuthorTag
    {
        private static readonly System.Text.RegularExpressions.Regex Pattern =
            new System.Text.RegularExpressions.Regex(@"^@([^\n#]{1,32}) #([0-9A-Fa-f]{6})[ \t]*(\r?\n|$)");

        public static string Compose(string nickname, Color colour, string text)
        {
            string tag = "@" + nickname + " #" + ColorUtility.ToHtmlStringRGB(colour);
            return string.IsNullOrEmpty(text) ? tag : tag + "\n" + text;
        }

        /// <summary>Separa firma e testo. Falso se la descrizione non ha la firma (text = tutta).</summary>
        public static bool TryParse(string description, out string nickname, out Color colour, out string text)
        {
            nickname = null; colour = Color.white; text = description ?? "";
            var m = Pattern.Match(text);
            if (!m.Success) return false;
            nickname = m.Groups[1].Value.Trim();
            ColorUtility.TryParseHtmlString("#" + m.Groups[2].Value, out colour);
            text = text.Substring(m.Length);
            return nickname.Length > 0;
        }
    }

    /// <summary>
    /// Scrittura del JSON delle richieste. Si compone a mano perché JsonUtility scriverebbe tutti i
    /// campi, anche quelli vuoti (un annotationGroupId "" verrebbe rifiutato dal server), e non sa
    /// omettere un campo. I numeri vanno sempre con il punto decimale: con la cultura italiana
    /// ToString() scriverebbe la virgola e il JSON non sarebbe valido.
    /// </summary>
    public static class Json
    {
        public static string Str(string s)
        {
            if (s == null) return "null";
            var sb = new StringBuilder("\"");
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }

        public static string Num(float f) => f.ToString("R", CultureInfo.InvariantCulture);

        public static string Vec(Vector3 v) => "{\"x\":" + Num(v.x) + ",\"y\":" + Num(v.y) + ",\"z\":" + Num(v.z) + "}";

        /// <summary>Legge un JSON; null se il testo non è valido (es. una pagina HTML di un proxy).</summary>
        public static T Parse<T>(string text) where T : class
        {
            if (string.IsNullOrEmpty(text)) return null;
            try { return JsonUtility.FromJson<T>(text); }
            catch (Exception) { return null; }
        }
    }
}
