using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif
using Artemis.Session;
using Artemis.Vr;

namespace Artemis.Benchmark
{
    public enum BenchTest { Area = 0, Felling = 1, Reset = 2 }

    /// <summary>Esito di un'operazione su un client, spedito al docente. Tempi in ms, -1 = assente.</summary>
    public struct BenchResult : INetworkSerializable
    {
        public FixedString32Bytes Platform;
        public FixedString32Bytes Status;       // ok | unstable | timeout
        public FixedString128Bytes SplatConfig;
        public float LoadMs;                    // orologio del client: comando -> LCCRendererVR.Loaded
        public float StableMs;                  // orologio del client: comando -> primo frame stabile
        public float TailMs;                    // attesa fra l'istante "pronto" e l'invio: il docente la sottrae
        public float ApplyMs;                   // durata di FellMany (FIS compreso)
        public float FisMs;                     // sole valutazioni del FIS
        public float MaxFrameMs;
        public float Suitability;
        public int Felled;
        public int Young;
        public Vector2 YoungCentroid;
        public ulong StateHash;
        public float SystemMb;
        public float ResidentMb;
        public float Battery;

        public void NetworkSerialize<T>(BufferSerializer<T> s) where T : IReaderWriter
        {
            s.SerializeValue(ref Platform);
            s.SerializeValue(ref Status);
            s.SerializeValue(ref SplatConfig);
            s.SerializeValue(ref LoadMs);
            s.SerializeValue(ref StableMs);
            s.SerializeValue(ref TailMs);
            s.SerializeValue(ref ApplyMs);
            s.SerializeValue(ref FisMs);
            s.SerializeValue(ref MaxFrameMs);
            s.SerializeValue(ref Suitability);
            s.SerializeValue(ref Felled);
            s.SerializeValue(ref Young);
            s.SerializeValue(ref YoungCentroid);
            s.SerializeValue(ref StateHash);
            s.SerializeValue(ref SystemMb);
            s.SerializeValue(ref ResidentMb);
            s.SerializeValue(ref Battery);
        }
    }

    /// <summary>
    /// Benchmark tecnico della sessione mista. Lo guida il docente (host); ogni client misura se
    /// stesso con BenchmarkProbe e rimanda l'esito.
    ///
    /// DOVE VA: sullo STESSO GameObject di SessionState, che ha gia' un NetworkObject e sopravvive
    /// ai cambi di scena. Deve esserci in ENTRAMBE le build (Windows e Quest), altrimenti gli RPC
    /// non trovano il destinatario. Se nessuno lo avvia non fa nulla.
    ///
    /// AVVIO (solo docente):
    ///   F10 = prova aree      (da una qualunque area)
    ///   F11 = prova martellata (dalla scena Simulation; AZZERA la martellata in corso). Va lasciata
    ///         finire: uscendo a meta', StandBuilder salva come martellata dell'area quella di prova.
    /// Con il Quest come docente, senza tastiera: creare via adb un file "start_areas" oppure
    /// "start_felling" in persistentDataPath.
    ///
    /// Tutti i tempi di rete sono letti sull'orologio del docente: nessuna sincronizzazione fra
    /// dispositivi da cui dipendere.
    /// </summary>
    public class BenchmarkRunner : NetworkBehaviour
    {
        [Header("Prova aree")]
        [Min(1)] [SerializeField] private int cycles = 3;
        [Min(5f)] [SerializeField] private float measureSeconds = 30f;

        [Header("Prova martellata")]
        [Min(1)] [SerializeField] private int repetitions = 3;
        [Min(1)] [SerializeField] private int roundsPerRepetition = 10;
        [SerializeField] private int seed = 20270228;

        private const float AckTimeout = 5f;
        private const float ResultTimeout = 95f;    // oltre i timeout interni della sonda (60 + 20 s)

        private const string EventsHeader =
            "run_id,test,op_id,cycle,target,n_clients,client_id,platform,status,ack_ms,ready_ms," +
            "load_ms,stable_ms,apply_ms,fis_ms,max_frame_ms,felled,young,young_x,young_z," +
            "suitability,aridity,state_hash," +
            "system_mb,resident_mb,battery,splat_config";

        private BenchmarkProbe probe;
        private bool running;
        private string runId = "";

        // operazione in corso (solo docente)
        private int op;
        private BenchTest test;
        private string target = "";
        private int cycle;
        private double tCommand, tGo;
        private List<ulong> expected = new List<ulong>();
        private readonly Dictionary<ulong, double> acks = new Dictionary<ulong, double>();
        private readonly Dictionary<ulong, BenchResult> results = new Dictionary<ulong, BenchResult>();
        private readonly Dictionary<ulong, double> readyMs = new Dictionary<ulong, double>();

        // avvio da file
        private float nextFileCheck;
        private bool sawAreasFile, sawFellingFile;

        private static double Now => Time.realtimeSinceStartupAsDouble;

        public override void OnNetworkSpawn()
        {
            probe = GetComponent<BenchmarkProbe>();
            if (probe == null) probe = gameObject.AddComponent<BenchmarkProbe>();

            // Un file rimasto da una prova precedente non deve far ripartire il benchmark da solo.
            sawAreasFile = TriggerExists("start_areas");
            sawFellingFile = TriggerExists("start_felling");
        }

        public override void OnNetworkDespawn()
        {
            StopAllCoroutines();
            running = false;
        }

        private void Update()
        {
            if (!IsSpawned || !IsServer || running) return;

            bool areas = KeyDown(true), felling = KeyDown(false);
            if (Time.unscaledTime >= nextFileCheck)
            {
                nextFileCheck = Time.unscaledTime + 1f;
                areas   |= Appeared("start_areas", ref sawAreasFile);
                felling |= Appeared("start_felling", ref sawFellingFile);
            }

            if (areas) StartCoroutine(RunAreas());
            else if (felling) StartCoroutine(RunFelling());
        }

        private static bool KeyDown(bool areas)
        {
#if ENABLE_INPUT_SYSTEM
            var k = Keyboard.current;
            return k != null && (areas ? k.f10Key : k.f11Key).wasPressedThisFrame;
#else
            return Input.GetKeyDown(areas ? KeyCode.F10 : KeyCode.F11);
#endif
        }

        private static bool TriggerExists(string name) =>
            File.Exists(Path.Combine(Application.persistentDataPath, name));

        private static bool Appeared(string name, ref bool seen)
        {
            bool now = TriggerExists(name);
            bool fire = now && !seen;
            seen = now;
            return fire;
        }

        // ---- prova 1: cambio area ------------------------------------------------------------

        private IEnumerator RunAreas()
        {
            var scenes = new List<string>();
            var flow = AreaFlow.Instance;
            if (flow != null) foreach (var a in flow.Areas) scenes.Add(a.sceneName);
            if (scenes.Count < 2)
            {
                Debug.LogError($"[Benchmark] servono almeno 2 aree in AreaFlow, trovate {scenes.Count}.");
                yield break;
            }

            Begin("areas");

            // Si parte dall'area SUCCESSIVA a quella attiva: cosi' ogni passo e' un cambio vero.
            string active = SceneManager.GetActiveScene().name;
            int first = scenes.FindIndex(s => string.Equals(s, active, StringComparison.OrdinalIgnoreCase)) + 1;

            for (int c = 1; c <= cycles; c++)
                for (int i = 0; i < scenes.Count; i++)
                {
                    string scene = scenes[(first + i) % scenes.Count];
                    yield return Announce(BenchTest.Area, scene, c, 0);

                    tGo = Now;
                    GoRpc(op);
                    // Lo stesso metodo dei pulsanti della HUD. L'istanza si rilegge ogni volta:
                    // AreaFlow si ricostruisce a ogni scena.
                    AreaFlow.Instance.GoToArea(scene);

                    yield return Collect();

                    if (!string.Equals(SceneManager.GetActiveScene().name, scene, StringComparison.OrdinalIgnoreCase))
                    {
                        Debug.LogError($"[Benchmark] il docente non e' arrivato in '{scene}'. Prova interrotta.");
                        End();
                        yield break;
                    }

                    MeasureRpc(op, measureSeconds);
                    yield return new WaitForSecondsRealtime(measureSeconds + 2f);
                }

            End();
        }

        // ---- prova 2: martellata -------------------------------------------------------------

        private IEnumerator RunFelling()
        {
            var st = SessionState.Instance;
            if (st == null || FindFirstObjectByType<SimulationSyncVR>() == null || st.Inventory.Count < 2)
            {
                Debug.LogError("[Benchmark] la prova martellata si avvia dalla scena Simulation, con " +
                               "un inventario condiviso di almeno 2 alberi.");
                yield break;
            }

            // Stessi alberi, nello stesso ordine, a ogni esecuzione sullo stesso inventario.
            var ids = new List<int>();
            foreach (var s in st.ReadInventory()) ids.Add(s.StemId);
            ids.Sort();
            var rng = new System.Random(seed);
            for (int i = ids.Count - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                int tmp = ids[i]; ids[i] = ids[j]; ids[j] = tmp;
            }
            int rounds = Mathf.Min(roundsPerRepetition, ids.Count / 2);     // meta' del bosco resta in piedi

            Begin("felling");
            string plot = st.PlotId.Value.ToString();

            for (int rep = 1; rep <= repetitions; rep++)
            {
                yield return Announce(BenchTest.Reset, plot, rep, 0);
                tGo = Now;
                GoRpc(op);
                st.ResetStand();
                yield return Collect();

                for (int r = 0; r < rounds; r++)
                {
                    yield return Announce(BenchTest.Felling, plot, rep, r + 1);
                    tGo = Now;
                    GoRpc(op);

                    // CommitMarking estrae il seme della rinnovazione da UnityEngine.Random: lo si
                    // fissa qui, cosi' le ripetizioni sono confrontabili, e si ripristina subito.
                    var saved = UnityEngine.Random.state;
                    UnityEngine.Random.InitState(seed + r);
                    st.ToggleTeacherMark(ids[r]);
                    st.CommitMarking();
                    UnityEngine.Random.state = saved;

                    yield return Collect();
                }
            }

            st.ResetStand();
            End();
        }

        // ---- passi comuni --------------------------------------------------------------------

        private void Begin(string name)
        {
            running = true;
            op = 0;
            runId = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + "_" + name;
            string dir = BenchmarkProbe.RunFolder(runId);
            File.WriteAllText(Path.Combine(dir, "events.csv"), EventsHeader + "\n");
            Debug.Log($"[Benchmark] INIZIO {runId} → {dir}");
        }

        private void End()
        {
            running = false;
            Debug.Log($"[Benchmark] FINE {runId}");
        }

        /// Annuncia l'operazione e aspetta la conferma di tutti: e' la misura di latenza, ed evita
        /// che un client lento entri nel cambio di scena senza essersi preparato.
        private IEnumerator Announce(BenchTest t, string where, int cycleNo, int expectedRounds)
        {
            op++;
            test = t; target = where; cycle = cycleNo;
            acks.Clear(); results.Clear(); readyMs.Clear();
            expected = new List<ulong>(NetworkManager.ConnectedClientsIds);

            tCommand = Now;
            AnnounceRpc(op, t, runId, where, cycleNo, expectedRounds);

            double limit = Now + AckTimeout;
            while (acks.Count < expected.Count && Now < limit) yield return null;
        }

        private IEnumerator Collect()
        {
            double limit = Now + ResultTimeout;
            while (results.Count < expected.Count && Now < limit) yield return null;

            float aridity = SessionState.Instance != null ? SessionState.Instance.Aridity.Value : -1f;
            var sb = new StringBuilder();
            bool aligned = true, any = false;
            ulong reference = 0;

            foreach (ulong id in expected)
            {
                bool has = results.TryGetValue(id, out var r);
                if (!has) { r = BenchmarkProbe.EmptyResult(); r.Status = "no_reply"; }

                if (has && !any) { reference = r.StateHash; any = true; }
                aligned &= has && r.StateHash == reference;

                double ack   = acks.TryGetValue(id, out var a) ? a : -1;
                double ready = has && r.Status != "timeout" && readyMs.TryGetValue(id, out var m) ? m : -1;

                sb.Append(string.Join(",",
                    runId, test.ToString(), op.ToString(), cycle.ToString(), target,
                    expected.Count.ToString(), id.ToString(), r.Platform.ToString(), r.Status.ToString(),
                    Num(ack), Num(ready), Num(r.LoadMs), Num(r.StableMs), Num(r.ApplyMs), Num(r.FisMs, "F4"),
                    Num(r.MaxFrameMs), Num(r.Felled, "F0"), Num(r.Young, "F0"),
                    r.Young > 0 ? r.YoungCentroid.x.ToString("F4", CultureInfo.InvariantCulture) : "",
                    r.Young > 0 ? r.YoungCentroid.y.ToString("F4", CultureInfo.InvariantCulture) : "",
                    Num(r.Suitability, "F6"), Num(aridity, "F4"),
                    test == BenchTest.Area ? "" : r.StateHash.ToString("X16"),
                    Num(r.SystemMb), Num(r.ResidentMb), Num(r.Battery, "F2"), r.SplatConfig.ToString()));
                sb.Append('\n');
            }

            File.AppendAllText(Path.Combine(BenchmarkProbe.RunFolder(runId), "events.csv"), sb.ToString());

            string outcome = test == BenchTest.Area ? "" : aligned ? " · stato allineato" : " · STATO DIVERSO FRA I CLIENT";
            Debug.Log($"[Benchmark] op {op} {test} '{target}' ciclo {cycle}: " +
                      $"{results.Count}/{expected.Count} risposte{outcome}");
        }

        /// Valore assente (negativo) = cella vuota, che R legge come NA.
        internal static string Num(double v, string format = "F2") =>
            v < 0 || double.IsNaN(v) ? "" : v.ToString(format, CultureInfo.InvariantCulture);

        // ---- rete ------------------------------------------------------------------------------

        [Rpc(SendTo.Everyone)]
        private void AnnounceRpc(int opId, BenchTest t, FixedString64Bytes run, FixedString64Bytes where,
                                 int cycleNo, int expectedRounds)
        {
            probe.Prepare(opId, t, run.ToString(), where.ToString(), cycleNo, expectedRounds,
                          NetworkManager.LocalClientId);
            AckRpc(opId);
        }

        [Rpc(SendTo.Server)]
        private void AckRpc(int opId, RpcParams rpcParams = default)
        {
            if (opId == op) acks[rpcParams.Receive.SenderClientId] = (Now - tCommand) * 1000.0;
        }

        [Rpc(SendTo.Everyone)]
        private void GoRpc(int opId) => probe.Go(opId, r => ResultRpc(opId, r));

        [Rpc(SendTo.Server)]
        private void ResultRpc(int opId, BenchResult r, RpcParams rpcParams = default)
        {
            if (opId != op) return;
            ulong id = rpcParams.Receive.SenderClientId;
            readyMs[id] = Math.Max(0.0, (Now - tGo) * 1000.0 - r.TailMs);
            results[id] = r;
        }

        [Rpc(SendTo.Everyone)]
        private void MeasureRpc(int opId, float seconds) => probe.Measure(opId, seconds);
    }
}
