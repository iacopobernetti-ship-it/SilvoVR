using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class SilvoProcess
{
    public static string Run(string n, Vector2[] quad, bool apply)
    {
        var sb = new StringBuilder();
        var sc = EditorSceneManager.OpenScene($"Assets/000_my/Scenes/Silvo{n}.unity", OpenSceneMode.Single);
        var roots = sc.GetRootGameObjects();
        var def = roots.First(r => r.name == $"Silvo{n}NCut").transform.Find("default");
        var mc = def.GetComponent<MeshCollider>();
        var mesh = def.GetComponent<MeshFilter>().sharedMesh;
        int plot = LayerMask.NameToLayer("PlotTerrain"); int mask = 1 << plot;

        var old = def.Find("NCut_Fix"); if (old) Object.DestroyImmediate(old.gameObject);   // created by this tool

        // 1. floor
        var g = SilvoFix.ScanFloor(mc, quad, 0.2f, 0.6f);
        sb.AppendLine($"[Silvo{n}] floor: {SilvoFix.Summ(g)}");

        // 2. walls (inner face on the quad edges, layer Default)
        var col = roots.First(r => r.name == "Colliders").transform;
        var walls = col.Cast<Transform>().ToArray();
        var order = new Transform[4]; var free = walls.ToList();
        for (int k = 0; k < 4; k++)
        {
            var mid = (quad[k] + quad[(k + 1) % 4]) / 2;
            var w = free.OrderBy(t => (new Vector2(t.position.x, t.position.z) - mid).sqrMagnitude).First();
            order[k] = w; free.Remove(w);
        }
        SilvoFix.PlaceWalls(order, quad, g, 1f, 1f, 3f, 6f, 0);
        foreach (var w in order) sb.AppendLine($"  wall {w.name}: pos{w.position.ToString("F2")} rotY={w.eulerAngles.y:F2} scale{w.localScale.ToString("F2")}");

        // 3. survey tool mask -> PlotTerrain only (walls no longer intercept the DBH rays)
        var app = roots.First(r => r.name == "VrApp").transform.Find("App");
        var vst = app.GetComponents<MonoBehaviour>().First(m => m.GetType().Name == "VrSurveyTool");
        var so = new SerializedObject(vst); so.FindProperty("meshLayer").intValue = mask; so.ApplyModifiedPropertiesWithoutUndo();

        // 4. fix object with the floor patch
        var V = new List<Vector3>(); var T = new List<int>();
        SilvoFix.AddFloorPatch(g, 1, 0.02f, V, T);
        int floorTris = T.Count / 3;
        var fm = new Mesh { name = $"Silvo{n}NCut_fix", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
        fm.SetVertices(V); fm.SetTriangles(T, 0); fm.RecalculateNormals(); fm.RecalculateBounds();
        var fix = new GameObject("NCut_Fix") { layer = plot };
        fix.transform.SetParent(def, false);
        var fmc = fix.AddComponent<MeshCollider>(); fmc.sharedMesh = fm;
        Physics.SyncTransforms();

        // 5. trunks, evaluated as the user would measure them (floor patch in place)
        var trunks = SilvoFix.FindTrunks(mesh, def, g, quad, mask);
        sb.AppendLine($"  trunks={trunks.Count} bad={trunks.Count(t => t.bad)}");
        foreach (var t in trunks.Where(t => t.bad)) sb.AppendLine($"    BAD{(t.ringLimited ? "(ring-limited, not repaired)" : "")} ({t.c.x:F2},{t.c.y:F2}) d={2 * t.r:F3} {t.why}");
        var rep = trunks.Where(t => t.bad && !t.ringLimited).ToList();
        foreach (var t in rep)
        {
            if (SilvoFix.RefitTrunk(mesh, def, g, t, out var c, out var r)) { t.c = c; t.r = r; }
            SilvoFix.AddCylinder(t.c, t.r - 0.002f, t.ground, -0.1f, 1.9f, 32, V, T);
        }
        fm.Clear(); fm.SetVertices(V); fm.SetTriangles(T, 0); fm.RecalculateNormals(); fm.RecalculateBounds();
        fmc.sharedMesh = null; fmc.sharedMesh = fm;
        Physics.SyncTransforms();
        sb.AppendLine($"  fix mesh: floorTris={floorTris} cylinders={rep.Count} verts={V.Count}");

        // 6. verification
        int holesLeft = 0, holes = 0;
        for (int i = 0; i < g.w; i++) for (int j = 0; j < g.h; j++)
        {
            if (!g.inside[i, j] || !g.hole[i, j]) continue; holes++;
            if (!SilvoFix.InsideQuad(quad, new Vector2(g.X(i), g.Z(j)), 0f)) continue;   // beyond the walls: not walkable
            if (!fmc.Raycast(new Ray(new Vector3(g.X(i), g.surf[i, j] + 0.5f, g.Z(j)), Vector3.down), out _, 1.5f)) holesLeft++;
        }
        sb.AppendLine($"  verify floor: uncovered hole cells inside walls = {holesLeft} (of {holes})");
        foreach (var t in trunks) SilvoFix.Evaluate(t, mask);
        // keep only the cylinders that actually fixed a measurement
        var keep = rep.Where(t => !t.bad).ToList();
        if (keep.Count != rep.Count)
        {
            V.Clear(); T.Clear(); SilvoFix.AddFloorPatch(g, 1, 0.02f, V, T);
            foreach (var t in keep) SilvoFix.AddCylinder(t.c, t.r - 0.002f, t.ground, -0.1f, 1.9f, 32, V, T);
            fm.Clear(); fm.SetVertices(V); fm.SetTriangles(T, 0); fm.RecalculateNormals(); fm.RecalculateBounds();
            fmc.sharedMesh = null; fmc.sharedMesh = fm; Physics.SyncTransforms();
            foreach (var t in trunks) SilvoFix.Evaluate(t, mask);
        }
        sb.AppendLine($"  cylinders kept={keep.Count}: " + string.Join(" ", keep.Select(t => $"({t.c.x:F2},{t.c.y:F2}) d={2 * t.r:F3}")));
        int good = 0;
        foreach (var t in trunks) { if (!t.bad) good++; else sb.AppendLine($"    STILL BAD{(t.ringLimited ? "(ring-limited)" : "")} ({t.c.x:F2},{t.c.y:F2}) d={2 * t.r:F3} {t.why}"); }
        sb.AppendLine($"  verify trunks: {good}/{trunks.Count} measure consistently");
        var sp = roots.First(r => r.name == "SpawnPoint").transform.position;
        sb.AppendLine($"  spawn inside={SilvoFix.InsideQuad(quad, new Vector2(sp.x, sp.z), -0.5f)}");

        if (!apply) { sb.AppendLine("  (dry run, scene not saved)"); return sb.ToString(); }
        if (!AssetDatabase.IsValidFolder("Assets/000_my/Collider/Fix")) AssetDatabase.CreateFolder("Assets/000_my/Collider", "Fix");
        string path = $"Assets/000_my/Collider/Fix/Silvo{n}NCut_fix.asset";
        if (AssetDatabase.LoadAssetAtPath<Mesh>(path) != null) AssetDatabase.DeleteAsset(path);   // our own previous output
        AssetDatabase.CreateAsset(fm, path); AssetDatabase.SaveAssets();
        fmc.sharedMesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        EditorSceneManager.MarkSceneDirty(sc); EditorSceneManager.SaveScene(sc);
        sb.AppendLine($"  saved ({path})");
        return sb.ToString();
    }
}
