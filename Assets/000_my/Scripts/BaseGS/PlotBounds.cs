using UnityEngine;
using UnityEngine.SceneManagement;

namespace Artemis.Session
{
    /// <summary>
    /// Il perimetro dell'area di saggio, definito dalle pareti (BoxCollider figli dell'oggetto
    /// "Colliders"). Le pareti sono state tracciate dove la qualita' di mesh e gaussian splatting
    /// e' accettabile: fuori da li' il rilievo non e' affidabile (la mesh dei fusti e' ricostruita
    /// da pochi punti e da' diametri e posizioni sbagliati), quindi non si deve ne' camminare ne'
    /// misurare.
    ///
    /// Un punto e' DENTRO se sta dal lato interno della faccia interna di ogni parete (le pareti
    /// formano un quadrilatero convesso). Scene senza "Colliders" (Base, Simulation): nessun limite.
    /// </summary>
    public static class PlotBounds
    {
        public const string WallsRootName = "Colliders";

        private static Scene cachedScene;
        private static BoxCollider[] walls;
        private static Vector3 centre;

        public static bool HasBounds { get { Refresh(); return walls.Length > 0; } }

        /// <summary>true se il punto sta dentro l'area (margin > 0 = almeno tanto dalle pareti).</summary>
        public static bool Contains(Vector3 p, float margin = 0f)
        {
            return Penetration(p, margin, out _, out _) <= 0f;
        }

        /// <summary>
        /// Di quanto (m) il punto oltrepassa la faccia interna della parete peggiore, piu' il margine.
        /// &lt;= 0 = dentro. 'inward' = direzione orizzontale per rientrare.
        /// </summary>
        public static float Penetration(Vector3 p, float margin, out Vector3 inward, out Transform wall)
        {
            Refresh();
            float worst = float.NegativeInfinity; inward = Vector3.zero; wall = null;
            foreach (var w in walls)
            {
                if (w == null || !w.enabled || !w.gameObject.activeInHierarchy) continue;
                var wt = w.transform;
                // L'area e' un quadrilatero convesso: dentro = dal lato interno di TUTTE le facce
                // interne, prese come piani infiniti (cosi' anche oltre gli spigoli si e' fuori).
                Vector3 lp = wt.InverseTransformPoint(p) - w.center;
                Vector3 lc = wt.InverseTransformPoint(centre) - w.center;
                float inSign = Mathf.Sign(lc.z);
                float innerFace = inSign * w.size.z * 0.5f;
                float depth = (innerFace - lp.z) * inSign * wt.lossyScale.z + margin;
                if (depth > worst)
                {
                    worst = depth; wall = wt;
                    inward = Vector3.ProjectOnPlane(wt.forward * inSign, Vector3.up).normalized;
                }
            }
            return walls.Length == 0 ? float.NegativeInfinity : worst;
        }

        private static void Refresh()
        {
            var active = SceneManager.GetActiveScene();
            if (walls != null && active == cachedScene && !AnyDestroyed()) return;
            cachedScene = active;
            walls = new BoxCollider[0];
            foreach (var root in active.GetRootGameObjects())
            {
                if (root.name != WallsRootName) continue;
                walls = root.GetComponentsInChildren<BoxCollider>();
                break;
            }
            centre = Vector3.zero;
            foreach (var w in walls) centre += w.transform.position / walls.Length;
        }

        private static bool AnyDestroyed()
        {
            foreach (var w in walls) if (w == null) return true;
            return false;
        }
    }
}
