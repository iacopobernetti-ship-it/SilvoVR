using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Solid safety floor: a TerrainCollider (heightfield, everything below is solid) a few cm under
// the scanned ground, so the CharacterController can never tunnel through the thin NCut shell.
public static class SilvoSafety
{
    public static string Run(string n, Vector2[] quad, float drop, bool apply)
    {
        var sb = new StringBuilder();
        var sc = EditorSceneManager.OpenScene($"Assets/000_my/Scenes/Silvo{n}.unity", OpenSceneMode.Single);
        var roots = sc.GetRootGameObjects();
        var def = roots.First(r => r.name == $"Silvo{n}NCut").transform.Find("default");
        var mc = def.GetComponent<MeshCollider>();
        int plot = LayerMask.NameToLayer("PlotTerrain");
        var old = def.Find("NCut_SafetyFloor"); if (old) Object.DestroyImmediate(old.gameObject);

        float margin = 6f;                                     // reaches under and beyond the walls
        var g = SilvoFix.ScanFloor(mc, quad, 0.2f, margin);
        // inpaint over the whole rectangle (cells outside quad+margin too)
        for (int i = 0; i < g.w; i++) for (int j = 0; j < g.h; j++) if (!g.inside[i, j]) g.surf[i, j] = float.NaN;
        for (int pass = 0; pass < 2000; pass++)
        {
            bool any = false; var next = (float[,])g.surf.Clone();
            for (int i = 0; i < g.w; i++) for (int j = 0; j < g.h; j++)
            {
                if (!float.IsNaN(g.surf[i, j])) continue;
                float s = 0; int c = 0;
                for (int a = -1; a <= 1; a++) for (int b = -1; b <= 1; b++)
                {
                    int ii = i + a, jj = j + b; if (ii < 0 || jj < 0 || ii >= g.w || jj >= g.h) continue;
                    if (!float.IsNaN(g.surf[ii, jj])) { s += g.surf[ii, jj]; c++; }
                }
                if (c > 0) next[i, j] = s / c; else any = true;
            }
            g.surf = next; if (!any) break;
        }
        float minY = float.MaxValue, maxY = float.MinValue;
        for (int i = 0; i < g.w; i++) for (int j = 0; j < g.h; j++) { minY = Mathf.Min(minY, g.surf[i, j]); maxY = Mathf.Max(maxY, g.surf[i, j]); }
        float sizeX = g.w * g.cell, sizeZ = g.h * g.cell;
        float baseY = minY - drop - 1f, range = (maxY - minY) + 2f;
        int res = 513;
        var h = new float[res, res];
        for (int zi = 0; zi < res; zi++) for (int xi = 0; xi < res; xi++)
        {
            float x = g.x0 + sizeX * xi / (res - 1), z = g.z0 + sizeZ * zi / (res - 1);
            // bilinear on cell centres
            float fx = Mathf.Clamp((x - g.x0) / g.cell - 0.5f, 0, g.w - 1.001f), fz = Mathf.Clamp((z - g.z0) / g.cell - 0.5f, 0, g.h - 1.001f);
            int i0 = (int)fx, j0 = (int)fz; float tx = fx - i0, tz = fz - j0;
            float y = Mathf.Lerp(Mathf.Lerp(g.surf[i0, j0], g.surf[i0 + 1, j0], tx), Mathf.Lerp(g.surf[i0, j0 + 1], g.surf[i0 + 1, j0 + 1], tx), tz);
            h[zi, xi] = Mathf.Clamp01((y - drop - baseY) / range);
        }
        var td = new TerrainData { heightmapResolution = res };
        td.size = new Vector3(sizeX, range, sizeZ);
        td.SetHeights(0, 0, h);

        var go = new GameObject("NCut_SafetyFloor") { layer = plot };
        go.transform.SetParent(def, false);
        go.transform.position = new Vector3(g.x0, baseY, g.z0);
        var tc = go.AddComponent<TerrainCollider>(); tc.terrainData = td;
        Physics.SyncTransforms();

        // check: safety floor must stay below the walkable mesh surface inside the walls
        int n0 = 0, above = 0; float worst = 0;
        for (int i = 0; i < g.w; i++) for (int j = 0; j < g.h; j++)
        {
            if (!SilvoFix.InsideQuad(quad, new Vector2(g.X(i), g.Z(j)), 0f) || g.hole[i, j] || float.IsNaN(g.low[i, j])) continue;
            n0++;
            float ty = td.GetInterpolatedHeight((g.X(i) - g.x0) / sizeX, (g.Z(j) - g.z0) / sizeZ) + baseY;
            float d = ty - g.low[i, j]; if (d > 0) { above++; worst = Mathf.Max(worst, d); }
        }
        sb.AppendLine($"[Silvo{n}] safety floor {sizeX:F1}x{sizeZ:F1} m, res {res} ({sizeX / (res - 1) * 100:F1} cm), {drop * 100:F0} cm below ground; cells where it pokes above the mesh: {above}/{n0} (max {worst * 100:F1} cm)");

        if (!apply) { sb.AppendLine("  (dry run)"); return sb.ToString(); }
        string path = $"Assets/000_my/Collider/Fix/Silvo{n}SafetyFloor.asset";
        if (AssetDatabase.LoadAssetAtPath<TerrainData>(path) != null) AssetDatabase.DeleteAsset(path);
        AssetDatabase.CreateAsset(td, path); AssetDatabase.SaveAssets();
        tc.terrainData = AssetDatabase.LoadAssetAtPath<TerrainData>(path);
        EditorSceneManager.MarkSceneDirty(sc); EditorSceneManager.SaveScene(sc);
        sb.AppendLine($"  saved ({path})");
        return sb.ToString();
    }
}
