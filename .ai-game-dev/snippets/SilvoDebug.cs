using System.Collections.Generic;
using System.Linq;
using UnityEngine;

public static class SilvoDebug
{
    // Top view of slices around (cx,cz): 0.4 m blue, 1.3 m white, 1.8 m green; grid 10 cm; red circle = reference
    public static void SliceImage(Mesh mesh, Transform tr, SilvoFix.Grid g, Vector2 c, float r, float half, string file)
    {
        int S = 360; var tex = new Texture2D(S, S); var px = new Color[S * S];
        for (int i = 0; i < px.Length; i++) px[i] = new Color(0.08f, 0.08f, 0.08f);
        float k = S / (2 * half);
        System.Action<float, float, Color> Put = (x, z, col) =>
        {
            int u = Mathf.RoundToInt((x - c.x + half) * k), w = Mathf.RoundToInt((z - c.y + half) * k);
            if (u >= 0 && w >= 0 && u < S && w < S) px[w * S + u] = col;
        };
        for (float x = -half; x <= half; x += 0.1f) for (float z = -half; z <= half; z += 0.01f) { Put(c.x + x, c.y + z, new Color(0.2f, 0.2f, 0.2f)); Put(c.x + z, c.y + x, new Color(0.2f, 0.2f, 0.2f)); }
        for (int a = 0; a < 720; a++) { float t = a * Mathf.PI / 360; Put(c.x + Mathf.Cos(t) * r, c.y + Mathf.Sin(t) * r, Color.red); }
        var v = mesh.vertices; for (int i = 0; i < v.Length; i++) v[i] = tr.TransformPoint(v[i]);
        var tris = mesh.triangles;
        var hs = new[] { 0.4f, 1.3f, 1.8f }; var cols = new[] { new Color(0.3f, 0.5f, 1f), Color.white, Color.green };
        for (int q = 0; q < tris.Length; q += 3)
        {
            Vector3 A = v[tris[q]], B = v[tris[q + 1]], C = v[tris[q + 2]];
            var cen = new Vector2((A.x + B.x + C.x) / 3, (A.z + B.z + C.z) / 3);
            if (Mathf.Abs(cen.x - c.x) > half + 0.5f || Mathf.Abs(cen.y - c.y) > half + 0.5f) continue;
            float gy = g.SurfAt(cen.x, cen.y);
            for (int h = 0; h < 3; h++)
            {
                float y = gy + hs[h]; var pts = new List<Vector2>();
                Seg(A, B, y, pts); Seg(B, C, y, pts); Seg(C, A, y, pts);
                if (pts.Count >= 2) for (int s = 0; s <= 40; s++) { var p = Vector2.Lerp(pts[0], pts[1], s / 40f); Put(p.x, p.y, cols[h]); }
            }
        }
        tex.SetPixels(px); System.IO.File.WriteAllBytes(file, tex.EncodeToPNG());
    }
    static void Seg(Vector3 a, Vector3 b, float y, List<Vector2> o)
    {
        if ((a.y - y) * (b.y - y) > 0 || a.y == b.y) return;
        var p = Vector3.Lerp(a, b, (y - a.y) / (b.y - a.y)); o.Add(new Vector2(p.x, p.z));
    }
}
