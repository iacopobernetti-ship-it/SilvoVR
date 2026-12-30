using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.XR;
using Unity.XR.CoreUtils;
using Artemis.Regeneration;
using Artemis.Session;

namespace Artemis.Benchmark
{
    /// <summary>
    /// Misure locali di un client. La crea BenchmarkRunner: non va aggiunta a mano.
    /// Scrive in persistentDataPath/benchmark/&lt;run&gt;/ i frame e i metadati di QUESTO dispositivo;
    /// gli esiti delle operazioni li raccoglie il docente in events.csv.
    /// </summary>
    public class BenchmarkProbe : MonoBehaviour
    {
        private const float LoadTimeout = 60f;
        private const float StableTimeout = 20f;
        private const int StableFrames = 60;
        private const float LateFactor = 1.5f;      // frame "in ritardo" = oltre 1,5 volte il budget
        private const float FellTimeout = 10f;
        private const float FellWindow = 1f;

        private const string FramesHeader =
            "run_id,client_id,platform,op_id,cycle,target,budget_ms,t_s,dt_ms,cpu_ms,gpu_ms,far_m,yaw_deg";

#if UNITY_ANDROID && !UNITY_EDITOR
        public const string Platform = "quest3";
#else
        public const string Platform = "win_fp";
#endif

        private struct Frame { public float T, Dt, Cpu, Gpu, Far, Yaw; }

        [Serializable]
        private class Meta
        {
            public string run_id, platform, app_version, unity_version, device, os, cpu, gpu, graphics_api, quality;
            public ulong client_id;
            public int ram_mb, vram_mb, view_width, view_height, vsync_count;
            public float refresh_hz, budget_ms;
            public bool development_build;
        }

        private ProfilerRecorder systemMemory, residentMemory;
        private readonly List<Frame> frames = new List<Frame>(8192);
        private readonly FrameTiming[] timing = new FrameTiming[1];

        private int op, cycle, expectedRounds;
        private BenchTest test;
        private string runId = "", target = "", metaWrittenFor = "";
        private ulong clientId;

        private static double Now => Time.realtimeSinceStartupAsDouble;

        private void OnEnable()
        {
            systemMemory   = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "System Used Memory");
            residentMemory = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "App Resident Memory");
        }

        private void OnDisable()
        {
            systemMemory.Dispose();
            residentMemory.Dispose();
        }

        public static string RunFolder(string run)
        {
            string dir = Path.Combine(Application.persistentDataPath, "benchmark", run);
            Directory.CreateDirectory(dir);
            return dir;
        }

        // ---- comandi dal docente ---------------------------------------------------------------

        public void Prepare(int opId, BenchTest t, string run, string where, int cycleNo, int rounds, ulong client)
        {
            StopAllCoroutines();
            op = opId; test = t; runId = run; target = where; cycle = cycleNo;
            expectedRounds = rounds; clientId = client;
            if (metaWrittenFor != run) { WriteMeta(); metaWrittenFor = run; }
        }

        public void Go(int opId, Action<BenchResult> reply)
        {
            if (opId != op) return;
            if (test == BenchTest.Area)
            {
                // Il renderer della scena che si sta lasciando e' ancora vivo e gia' Loaded: lo si
                // ricorda per non scambiarlo per quello nuovo.
                StartCoroutine(AreaOperation(FindFirstObjectByType<LCCRendererVR>(), reply));
            }
            else StartCoroutine(FellingOperation(reply));
        }

        public void Measure(int opId, float seconds)
        {
            if (opId == op) StartCoroutine(MeasureFrames(seconds));
        }

        // ---- cambio area -----------------------------------------------------------------------

        private IEnumerator AreaOperation(LCCRendererVR previous, Action<BenchResult> reply)
        {
            double t0 = Now;
            var r = EmptyResult();
            LCCRendererVR splat = null;

            while (Now - t0 < LoadTimeout)
            {
                yield return null;
                splat = FindFirstObjectByType<LCCRendererVR>();
                if (splat != null && splat != previous && splat.Loaded) break;
                splat = null;
            }

            if (splat == null)
            {
                r.Status = "timeout";
                Finish(ref r);
                reply(r);
                yield break;
            }

            double tLoaded = Now;
            r.LoadMs = (float)((tLoaded - t0) * 1000.0);
            r.SplatConfig = $"lod{splat.startLod}_buf{splat.maxBufferSplat10k}_scr{splat.maxRenderSplats10k}" +
                            $"_det{splat.detailLevel}_env{(splat.renderEnvironment ? 1 : 0)}_{splat.EffectiveSource}";

            // Loaded dice che i dati sono APERTI; i blocchi arrivano dopo. Il segnale osservabile
            // che il grosso e' passato e' una serie di frame consecutivi senza ritardi.
            float limit = BudgetMs() * LateFactor;
            int streak = 0;
            double tStreak = tLoaded;
            while (streak < StableFrames && Now - tLoaded < StableTimeout)
            {
                yield return null;
                if (Time.unscaledDeltaTime * 1000f > limit) streak = 0;
                else if (++streak == 1) tStreak = Now;
            }

            bool stable = streak >= StableFrames;
            r.Status = stable ? "ok" : "unstable";
            if (stable) r.StableMs = (float)((tStreak - t0) * 1000.0);

            Finish(ref r);
            r.TailMs = (float)((Now - (stable ? tStreak : tLoaded)) * 1000.0);
            reply(r);
        }

        // ---- martellata ------------------------------------------------------------------------

        private IEnumerator FellingOperation(Action<BenchResult> reply)
        {
            double t0 = Now;
            var r = EmptyResult();
            var sync = FindFirstObjectByType<SimulationSyncVR>();
            float worst = 0f;
            bool skipFirst = true;      // il primo delta appartiene a un frame precedente al comando

            while (Now - t0 < FellTimeout && (sync == null || sync.AppliedRounds != expectedRounds))
            {
                yield return null;
                if (!skipFirst) worst = Mathf.Max(worst, Time.unscaledDeltaTime * 1000f);
                skipFirst = false;
            }

            bool applied = sync != null && sync.AppliedRounds == expectedRounds;
            double tApplied = Now;

            // Il costo dell'abbattimento cade sul delta dei frame successivi: si guarda ancora un secondo.
            while (Now - tApplied < FellWindow)
            {
                yield return null;
                if (!skipFirst) worst = Mathf.Max(worst, Time.unscaledDeltaTime * 1000f);
                skipFirst = false;
            }

            r.Status = applied ? "ok" : "timeout";
            r.MaxFrameMs = worst;

            var builder = FindFirstObjectByType<StandBuilder>();
            if (builder != null)
            {
                r.Felled = builder.FelledCount;
                r.Young = builder.YoungCount;
                r.YoungCentroid = builder.YoungCentroid;
                if (applied && test == BenchTest.Felling)
                {
                    r.ApplyMs = sync.LastFellMs;
                    r.FisMs = builder.LastFisMs;
                    r.Suitability = builder.LastSuitability;
                }
            }
            r.StateHash = StateHash(r.Felled);

            Finish(ref r);
            r.TailMs = (float)((Now - tApplied) * 1000.0);
            reply(r);
        }

        /// Impronta di cio' che questo client crede vero: inventario, abbattuti per turno, semi,
        /// clima condiviso, e gli alberi effettivamente abbattuti nella sua scena (FNV-1a).
        private static ulong StateHash(int felledLocally)
        {
            ulong h = 14695981039346656037UL;
            void Add(int v) { unchecked { for (int i = 0; i < 4; i++) { h ^= (byte)(v >> (8 * i)); h *= 1099511628211UL; } } }

            var st = SessionState.Instance;
            if (st != null)
            {
                foreach (var s in st.Inventory) Add(s.StemId);
                foreach (var f in st.Felled) { Add(f.Round); Add(f.StemId); }
                foreach (int s in st.RoundSeeds) Add(s);
                foreach (char c in st.Scenario.Value.ToString()) Add(c);
                Add(st.StartYear.Value);
                Add(st.EndYear.Value);
                Add(Mathf.RoundToInt(st.Aridity.Value * 1000f));
            }
            Add(felledLocally);
            return h;
        }

        // ---- frame -------------------------------------------------------------------------------

        /// Un giro completo su se stessi, uguale per tutti. Si ruota l'XR Origin attorno alla
        /// testa: la camera del visore la governa il tracking. yaw_deg nel CSV dice se la rotazione
        /// e' avvenuta davvero.
        private IEnumerator MeasureFrames(float seconds)
        {
            frames.Clear();
            var cam = Camera.main;
            var origin = FindFirstObjectByType<XROrigin>();
            Transform rig = origin != null ? origin.transform : cam != null ? cam.transform.root : null;
            if (cam == null) Debug.LogWarning("[Benchmark] nessuna MainCamera: misuro senza rotazione.");

            yield return null;
            double t0 = Now;
            while (Now - t0 < seconds)
            {
                if (cam != null)
                    rig.RotateAround(cam.transform.position, Vector3.up,
                                     360f / seconds * Time.unscaledDeltaTime);
                FrameTimingManager.CaptureFrameTimings();
                yield return null;

                bool has = FrameTimingManager.GetLatestTimings(1, timing) > 0;
                frames.Add(new Frame
                {
                    T   = (float)(Now - t0),
                    Dt  = Time.unscaledDeltaTime * 1000f,
                    Cpu = has ? (float)timing[0].cpuMainThreadFrameTime : -1f,
                    Gpu = has && timing[0].gpuFrameTime > 0 ? (float)timing[0].gpuFrameTime : -1f,
                    Far = cam != null ? cam.farClipPlane : -1f,
                    Yaw = cam != null ? cam.transform.eulerAngles.y : -1f
                });
            }

            WriteFrames();
        }

        private void WriteFrames()
        {
            string path = Path.Combine(RunFolder(runId), $"frames_{clientId}_{Platform}.csv");
            var sb = new StringBuilder(frames.Count * 96);
            if (!File.Exists(path)) sb.Append(FramesHeader).Append('\n');

            string prefix = $"{runId},{clientId},{Platform},{op},{cycle},{target},{N(BudgetMs())},";
            foreach (var f in frames)
                sb.Append(prefix).Append(N(f.T, "F3")).Append(',').Append(N(f.Dt)).Append(',')
                  .Append(N(f.Cpu)).Append(',').Append(N(f.Gpu)).Append(',')
                  .Append(N(f.Far, "F1")).Append(',').Append(N(f.Yaw, "F1")).Append('\n');
            File.AppendAllText(path, sb.ToString());
        }

        private static string N(double v, string format = "F2") => BenchmarkRunner.Num(v, format);

        // ---- dispositivo ---------------------------------------------------------------------------

        public static BenchResult EmptyResult() => new BenchResult
        {
            LoadMs = -1f, StableMs = -1f, ApplyMs = -1f, FisMs = -1f, MaxFrameMs = -1f,
            Suitability = -1f, Felled = -1, Young = -1, SystemMb = -1f, ResidentMb = -1f, Battery = -1f
        };

        private void Finish(ref BenchResult r)
        {
            r.Platform   = Platform;
            r.SystemMb   = Mb(systemMemory);
            r.ResidentMb = Mb(residentMemory);
            r.Battery    = SystemInfo.batteryLevel;
        }

        private static float Mb(ProfilerRecorder rec) =>
            rec.Valid && rec.LastValue > 0 ? rec.LastValue / 1048576f : -1f;

        /// Visore: la frequenza reale del display. PC: 60 Hz fissi, indipendenti dal monitor.
        private static float BudgetMs() => 1000f / HeadsetHz(60f);

        private static float HeadsetHz(float fallback)
        {
            var displays = new List<XRDisplaySubsystem>();
            SubsystemManager.GetSubsystems(displays);
            foreach (var d in displays)
                if (d.running && d.TryGetDisplayRefreshRate(out float hz) && hz > 1f) return hz;
            return fallback;
        }

        private void WriteMeta()
        {
            bool headset = HeadsetHz(0f) > 1f;
            var m = new Meta
            {
                run_id = runId, client_id = clientId, platform = Platform,
                app_version = Application.version, unity_version = Application.unityVersion,
                device = SystemInfo.deviceModel, os = SystemInfo.operatingSystem,
                cpu = SystemInfo.processorType, gpu = SystemInfo.graphicsDeviceName,
                graphics_api = SystemInfo.graphicsDeviceType.ToString(),
                ram_mb = SystemInfo.systemMemorySize, vram_mb = SystemInfo.graphicsMemorySize,
                view_width  = headset ? XRSettings.eyeTextureWidth  : Screen.width,
                view_height = headset ? XRSettings.eyeTextureHeight : Screen.height,
                quality = QualitySettings.names[QualitySettings.GetQualityLevel()],
                vsync_count = QualitySettings.vSyncCount,
                refresh_hz = headset ? HeadsetHz(0f) : (float)Screen.currentResolution.refreshRateRatio.value,
                budget_ms = BudgetMs(),
                development_build = Debug.isDebugBuild
            };
            File.WriteAllText(Path.Combine(RunFolder(runId), $"meta_{clientId}_{Platform}.json"),
                              JsonUtility.ToJson(m, true));
        }
    }
}
