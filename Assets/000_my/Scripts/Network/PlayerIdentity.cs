using UnityEngine;

namespace Artemis.Session
{
    /// <summary>
    /// Chi e' il player di questo visore: il NICKNAME, scelto nella scheda Session prima di creare
    /// o raggiungere la visita, e il COLORE, che e' quello del suo avatar.
    ///
    /// Il nickname si scrive una volta e non cambia finche' si e' in sessione (la scheda Session
    /// nasconde il pulsante). Si ricorda anche fra un avvio e l'altro (PlayerPrefs): al prossimo
    /// avvio e' gia' scritto, e basta confermarlo entrando.
    ///
    /// Non viaggia in rete: serve solo a firmare le annotazioni, e la firma sta dentro
    /// l'annotazione sul server (vedi AuthorTag). Il colore si legge dall'avatar locale, che il
    /// server colora in base all'ordine di arrivo: cambia da una sessione all'altra, per questo si
    /// salva nell'annotazione al momento in cui la si crea.
    /// </summary>
    public static class PlayerIdentity
    {
        public const int MinLength = 2;
        public const int MaxLength = 16;
        private const string PrefsKey = "Artemis.Nickname";

        /// <summary>Colore di chi non ha un avatar: da soli, fuori sessione.</summary>
        public static readonly Color SoloColour = Color.white;

        private static string nickname;

        /// <summary>Il nickname scelto, o "" se non ancora scelto.</summary>
        public static string Nickname
        {
            get
            {
                if (nickname == null) nickname = Clean(PlayerPrefs.GetString(PrefsKey, ""));
                return nickname;
            }
        }

        public static bool IsValid => Nickname.Length >= MinLength;

        /// <summary>Il nome con cui firmare: il nickname, o "Solo" per chi lavora da solo senza averlo scelto.</summary>
        public static string Signature => IsValid ? Nickname : "Solo";

        /// <summary>Colore dell'avatar di questo visore, o SoloColour se non c'e' un avatar.</summary>
        public static Color Colour
        {
            get
            {
                var me = VrPlayerAvatar.Local;
                return me != null ? me.ColourOf(me.ColorIndex.Value) : SoloColour;
            }
        }

        /// <summary>Lettere (anche accentate), cifre, spazio, trattino e trattino basso. Niente '#'
        /// e niente a capo: separano il nickname dal colore nella firma.</summary>
        public static bool Allowed(char c) => char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_';

        /// <summary>Salva il nickname, ripulito. Restituisce falso se troppo corto.</summary>
        public static bool Set(string value)
        {
            string clean = Clean(value);
            if (clean.Length < MinLength) return false;
            nickname = clean;
            PlayerPrefs.SetString(PrefsKey, clean);
            PlayerPrefs.Save();
            return true;
        }

        public static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new System.Text.StringBuilder();
            foreach (char c in s)
            {
                if (!Allowed(c)) continue;
                if (c == ' ' && (sb.Length == 0 || sb[sb.Length - 1] == ' ')) continue;   // niente spazi doppi
                sb.Append(c);
                if (sb.Length >= MaxLength) break;
            }
            return sb.ToString().Trim();
        }
    }
}
