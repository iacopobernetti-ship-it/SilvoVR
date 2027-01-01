using Unity.XR.CoreUtils;
using UnityEngine;

namespace Artemis.Session
{
    /// <summary>
    /// Impedisce al giocatore di "affondare" nel terreno delle aree di saggio.
    ///
    /// La mesh di collisione delle aree e' un GUSCIO sottile (superficie da scansione, senza
    /// spessore). Il CharacterController la regge finche' si muove con Move(), che fa uno sweep;
    /// ma in diversi casi il capsule viene spostato SENZA sweep e si ritrova con la base sotto la
    /// superficie — da li' la gravita' lo porta giu' attraverso il guscio, e si cade nel vuoto:
    ///  - XRI sposta il centro del capsule sulla posizione della testa a ogni frame (camminando
    ///    nella stanza su un pendio, la base finisce sotto il suolo a monte);
    ///  - spingendo contro le pareti dell'area la risoluzione delle compenetrazioni puo' spingere
    ///    il capsule verso il basso;
    ///  - in Editor, EditorMousePointer muove il rig scrivendo direttamente il transform.
    ///
    /// Qui, dopo la locomozione, si misura quanto la base del capsule e' sotto la superficie
    /// calpestabile sottostante e, se lo e', si solleva il rig di quel tanto. Sotto i buchi della
    /// mesh la superficie la garantisce la rete NCut_SafetyFloor (TerrainCollider).
    ///
    /// Va sull'oggetto SpawnPoint delle aree (accanto a XrRigPlacer). Non si usa in Simulation.
    /// </summary>
    [DefaultExecutionOrder(10000)]   // dopo i provider di locomozione XRI
    public class GroundGuard : MonoBehaviour
    {
        [Tooltip("Layer del terreno dell'area (PlotTerrain).")]
        [SerializeField] private LayerMask groundLayer = 1 << 6;

        [Tooltip("Di quanto al massimo la base puo' essere affondata perche' la si recuperi (m). " +
                 "Poco piu' dello Step Offset: oltre, una superficie sopra la base e' piu' " +
                 "probabilmente un tronco o un ramo che il suolo.")]
        [SerializeField] private float maxSink = 0.6f;

        [Tooltip("Affondamento tollerato prima di intervenire (m).")]
        [SerializeField] private float tolerance = 0.02f;

        [Tooltip("Pendenza minima della superficie per considerarla suolo (componente verticale " +
                 "della normale).")]
        [SerializeField] private float minNormalY = 0.5f;

        [SerializeField] private bool logRecoveries = true;

        [Header("Pareti dell'area")]
        // Le pareti (PlotBounds) fermano il CharacterController quando si muove col joystick, ma
        // NON quando il capsule viene spostato senza sweep: camminando nella stanza col visore,
        // con WASD in Editor o con un teletrasporto oltre il muro. Oltre le pareti la mesh non ha
        // terreno: qui si riporta dentro chi le ha oltrepassate.
        [Tooltip("Distanza minima (m) fra la testa e la faccia interna delle pareti.")]
        [SerializeField] private float wallClearance = 0.15f;

        private Camera head;

        /// Riporta la testa (e il capsule, che la segue) al di qua della faccia interna delle pareti
        /// (PlotBounds: stessa definizione di "dentro" usata per consentire le misure).
        private void KeepInsideWalls()
        {
            if (!PlotBounds.HasBounds) return;
            if (head == null) head = origin.Camera;
            var t = cc.transform;
            for (int k = 0; k < 2; k++)
            {
                // posizione corrente (dopo eventuali correzioni precedenti): testa, poi capsule
                Vector3 p = (k == 0 && head != null) ? head.transform.position : t.TransformPoint(cc.center);
                for (int guard = 0; guard < 4; guard++)   // uno spigolo puo' richiedere due pareti
                {
                    float push = PlotBounds.Penetration(p, wallClearance, out var inward, out var wall);
                    if (push <= 0f) break;
                    cc.enabled = false;
                    origin.transform.position += inward * push;
                    cc.enabled = true;
                    p += inward * push;
                    if (logRecoveries && Time.time >= nextLog)
                    {
                        nextLog = Time.time + 1f;
                        Debug.Log($"[GroundGuard] oltre la parete '{wall.name}' di {push - wallClearance:F2} m: riportato dentro l'area.");
                    }
                }
            }
        }

        private XROrigin origin;
        private CharacterController cc;
        private readonly RaycastHit[] hits = new RaycastHit[16];
        private float nextLog;

        private void LateUpdate()
        {
            if (origin == null)
            {
                origin = FindFirstObjectByType<XROrigin>();
                if (origin == null) return;
                cc = origin.GetComponentInChildren<CharacterController>();
            }
            if (cc == null || !cc.enabled) return;   // congelato da XrRigPlacer: la posa e' sua

            KeepInsideWalls();

            var t = cc.transform;
            Vector3 c = t.TransformPoint(cc.center);
            float bottom = c.y - cc.height * 0.5f * t.lossyScale.y;

            // Dall'alto (base + maxSink) verso il basso: il primo impatto per collider e' la
            // superficie piu' alta sotto l'origine del raggio, cioe' il suolo se la base e' affondata.
            var from = new Vector3(c.x, bottom + maxSink, c.z);
            int n = Physics.RaycastNonAlloc(from, Vector3.down, hits, maxSink + 0.3f, groundLayer,
                                            QueryTriggerInteraction.Ignore);
            float ground = float.NegativeInfinity;
            for (int i = 0; i < n; i++)
            {
                if (Mathf.Abs(hits[i].normal.y) < minNormalY) continue;   // pareti di tronchi ecc.
                if (hits[i].point.y > ground) ground = hits[i].point.y;
            }
            if (float.IsNegativeInfinity(ground)) return;

            float sink = ground - bottom;
            if (sink <= tolerance) return;

            cc.enabled = false;
            origin.transform.position += Vector3.up * (sink + 0.01f);
            cc.enabled = true;

            if (logRecoveries && Time.time >= nextLog)
            {
                nextLog = Time.time + 1f;
                Debug.Log($"[GroundGuard] base del capsule {sink:F2} m sotto il suolo in ({c.x:F1}, {c.z:F1}): rialzato.");
            }
        }
    }
}
