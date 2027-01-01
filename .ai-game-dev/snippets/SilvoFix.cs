using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;

// Editor-side analysis / repair helpers for the Silvo plots (used through csharp-exec, not compiled into the project).
public static class SilvoFix
{
    public class Grid
    {
        public float x0, z0, cell; public int w, h;
        public float[,] low;      // lowest hit (NaN = none)
        public float[,] surf;     // reference ground (filled)
        public bool[,] inside, hole;
        public float X(int i) => x0 + (i + 0.5f) * cell;
        public float Z(int j) => z0 + (j + 0.5f) * cell;
        public float SurfAt(float x, float z)
        {
            int i = Mathf.Clamp(Mathf.FloorToInt((x - x0) / cell), 0, w - 1), j = Mathf.Clamp(Mathf.FloorToInt((z - z0) / cell), 0, h - 1);
            return surf[i, j];
        }
    }

    public static bool InsideQuad(Vector2[] q, Vector2 p, float grow)
    {
        // convex polygon, either winding; grow = outward offset (m)
        int n = q.Length; float sign = 0;
        var c = Vector2.zero; foreach (var v in q) c += v / n;
        for (int k = 0; k < n; k++)
        {
            Vector2 a = q[k], b = q[(k + 1) % n];
            Vector2 e = (b - a).normalized; Vector2 nrm = new Vector2(e.y, -e.x);
            if (Vector2.Dot(nrm, a - c) < 0) nrm = -nrm;          // outward
            if (Vector2.Dot(nrm, p - a) > grow) return false;
        }
        return true;
    }

    static bool Lowest(Collider col, float x, float z, float top, float bottom, out float y)
    {
        y = float.NaN; var o = new Vector3(x, top, z); int guard = 0;
        while (guard++ < 128 && o.y > bottom)
        {
            if (!col.Raycast(new Ray(o, Vector3.down), out var hit, o.y - bottom)) break;
            y = hit.point.y; o = hit.point + Vector3.down * 0.002f;
        }
        return !float.IsNaN(y);
    }

    public static Grid ScanFloor(MeshCollider col, Vector2[] quad, float cell, float margin)
    {
        bool hb = Physics.queriesHitBackfaces; Physics.queriesHitBackfaces = true;
        try
        {
            float minX = quad.Min(p => p.x) - margin, maxX = quad.Max(p => p.x) + margin;
            float minZ = quad.Min(p => p.y) - margin, maxZ = quad.Max(p => p.y) + margin;
            var g = new Grid { x0 = minX, z0 = minZ, cell = cell, w = Mathf.CeilToInt((maxX - minX) / cell), h = Mathf.CeilToInt((maxZ - minZ) / cell) };
            g.low = new float[g.w, g.h]; g.inside = new bool[g.w, g.h]; g.hole = new bool[g.w, g.h]; g.surf = new float[g.w, g.h];
            var b = col.bounds; float top = b.max.y + 1, bottom = b.min.y - 1;
            for (int i = 0; i < g.w; i++) for (int j = 0; j < g.h; j++)
            {
                g.inside[i, j] = InsideQuad(quad, new Vector2(g.X(i), g.Z(j)), margin);
                g.low[i, j] = float.NaN;
                if (!g.inside[i, j]) continue;
                if (Lowest(col, g.X(i), g.Z(j), top, bottom, out var y)) g.low[i, j] = y;
            }
            // robust reference: median of lowest hits in a 2.2 m window
            int r = Mathf.Max(2, Mathf.RoundToInt(1.1f / cell));
            var med = new float[g.w, g.h];
            var buf = new List<float>();
            for (int i = 0; i < g.w; i++) for (int j = 0; j < g.h; j++)
            {
                med[i, j] = float.NaN; if (!g.inside[i, j]) continue;
                buf.Clear();
                for (int a = -r; a <= r; a++) for (int c = -r; c <= r; c++)
                {
                    int ii = i + a, jj = j + c; if (ii < 0 || jj < 0 || ii >= g.w || jj >= g.h) continue;
                    if (!float.IsNaN(g.low[ii, jj])) buf.Add(g.low[ii, jj]);
                }
                if (buf.Count >= 5) { buf.Sort(); med[i, j] = buf[buf.Count / 2]; }
            }
            for (int i = 0; i < g.w; i++) for (int j = 0; j < g.h; j++)
            {
                if (!g.inside[i, j]) continue;
                float l = g.low[i, j], m = med[i, j];
                bool hole = float.IsNaN(l) || (!float.IsNaN(m) && (l < m - 0.5f || l > m + 0.4f));
                g.hole[i, j] = hole;
                g.surf[i, j] = hole ? float.NaN : l;
            }
            // inpaint holes (iterative neighbour average), fall back to median
            for (int pass = 0; pass < 400; pass++)
            {
                bool any = false; var next = (float[,])g.surf.Clone();
                for (int i = 0; i < g.w; i++) for (int j = 0; j < g.h; j++)
                {
                    if (!g.inside[i, j] || !float.IsNaN(g.surf[i, j])) continue;
                    float s = 0; int n = 0;
                    for (int a = -1; a <= 1; a++) for (int c = -1; c <= 1; c++)
                    {
                        int ii = i + a, jj = j + c; if (ii < 0 || jj < 0 || ii >= g.w || jj >= g.h) continue;
                        if (!float.IsNaN(g.surf[ii, jj])) { s += g.surf[ii, jj]; n++; }
                    }
                    if (n > 0) next[i, j] = s / n; else any = true;
                }
                g.surf = next; if (!any) break;
            }
            return g;
        }
        finally { Physics.queriesHitBackfaces = hb; }
    }

    // Patch mesh covering hole cells (dilated by 'dilate' cells), 'drop' m below the reference ground.
    public static void AddFloorPatch(Grid g, int dilate, float drop, List<Vector3> V, List<int> T)
    {
        var use = new bool[g.w, g.h];
        for (int i = 0; i < g.w; i++) for (int j = 0; j < g.h; j++)
        {
            if (!g.hole[i, j]) continue;
            for (int a = -dilate; a <= dilate; a++) for (int c = -dilate; c <= dilate; c++)
            {
                int ii = i + a, jj = j + c; if (ii < 0 || jj < 0 || ii >= g.w || jj >= g.h) continue;
                if (g.inside[ii, jj] && !float.IsNaN(g.surf[ii, jj])) use[ii, jj] = true;
            }
        }
        var idx = new Dictionary<long, int>();
        Func<int, int, int> Vert = (ci, cj) =>
        {
            long k = ci * 100000L + cj;
            if (idx.TryGetValue(k, out var id)) return id;
            float s = 0; int n = 0;
            for (int a = -1; a <= 0; a++) for (int c = -1; c <= 0; c++)
            {
                int ii = ci + a, jj = cj + c; if (ii < 0 || jj < 0 || ii >= g.w || jj >= g.h) continue;
                if (g.inside[ii, jj] && !float.IsNaN(g.surf[ii, jj])) { s += g.surf[ii, jj]; n++; }
            }
            V.Add(new Vector3(g.x0 + ci * g.cell, s / Mathf.Max(1, n) - drop, g.z0 + cj * g.cell));
            idx[k] = V.Count - 1; return V.Count - 1;
        };
        for (int i = 0; i < g.w; i++) for (int j = 0; j < g.h; j++)
        {
            if (!use[i, j]) continue;
            int a = Vert(i, j), b = Vert(i + 1, j), c = Vert(i + 1, j + 1), d = Vert(i, j + 1);
            T.AddRange(new[] { a, d, c, a, c, b }); // upward normals
        }
    }

    public class Trunk { public Vector2 c; public float r, ground, rms; public int pts; public float gapDeg; public bool measOk; public float measDbh; public int hits; public bool bad; public string why; public bool rConsistent, ringLimited; public float inlier; }

    static List<Vector2> Slice(Vector3[] v, int[] t, Grid g, Vector2[] quad, float hAbove, float grow)
    {
        var res = new List<Vector2>();
        for (int k = 0; k < t.Length; k += 3)
        {
            Vector3 a = v[t[k]], b = v[t[k + 1]], c = v[t[k + 2]];
            float miny = Mathf.Min(a.y, Mathf.Min(b.y, c.y)), maxy = Mathf.Max(a.y, Mathf.Max(b.y, c.y));
            var cen = new Vector2((a.x + b.x + c.x) / 3, (a.z + b.z + c.z) / 3);
            if (!InsideQuad(quad, cen, grow)) continue;
            float y = g.SurfAt(cen.x, cen.y) + hAbove;
            if (y < miny || y > maxy) continue;
            var seg = new List<Vector2>();
            Edge(a, b, y, seg); Edge(b, c, y, seg); Edge(c, a, y, seg);
            if (seg.Count >= 2)
            {
                int n = Mathf.Clamp(Mathf.CeilToInt((seg[1] - seg[0]).magnitude / 0.02f), 1, 200);
                for (int s = 0; s <= n; s++) res.Add(Vector2.Lerp(seg[0], seg[1], (float)s / n));
            }
        }
        return res;
    }

    static void Edge(Vector3 a, Vector3 b, float y, List<Vector2> o)
    {
        if ((a.y - y) * (b.y - y) > 0 || a.y == b.y) return;
        float t = (y - a.y) / (b.y - a.y); var p = Vector3.Lerp(a, b, t); o.Add(new Vector2(p.x, p.z));
    }

    public static bool CircleFit(List<Vector2> p, out Vector2 c, out float r, out float rms)
    {
        // Kasa fit with centring
        c = Vector2.zero; r = 0; rms = 0; if (p.Count < 5) return false;
        var m = Vector2.zero; foreach (var q in p) m += q; m /= p.Count;
        double suu = 0, svv = 0, suv = 0, suuu = 0, svvv = 0, suvv = 0, svuu = 0;
        foreach (var q in p)
        {
            double u = q.x - m.x, w = q.y - m.y;
            suu += u * u; svv += w * w; suv += u * w; suuu += u * u * u; svvv += w * w * w; suvv += u * w * w; svuu += w * u * u;
        }
        double det = suu * svv - suv * suv; if (Math.Abs(det) < 1e-12) return false;
        double b1 = 0.5 * (suuu + suvv), b2 = 0.5 * (svvv + svuu);
        double uc = (b1 * svv - b2 * suv) / det, vc = (suu * b2 - suv * b1) / det;
        r = (float)Math.Sqrt(uc * uc + vc * vc + (suu + svv) / p.Count);
        c = new Vector2((float)uc + m.x, (float)vc + m.y);
        double e = 0; foreach (var q in p) { double d = (q - c).magnitude - r; e += d * d; }
        rms = (float)Math.Sqrt(e / p.Count);
        return true;
    }

    static float MaxGapDeg(List<Vector2> p, Vector2 c)
    {
        var ang = p.Select(q => Mathf.Atan2(q.y - c.y, q.x - c.x) * Mathf.Rad2Deg).OrderBy(a => a).ToList();
        if (ang.Count < 2) return 360;
        float gap = 360 - (ang[ang.Count - 1] - ang[0]);
        for (int k = 1; k < ang.Count; k++) gap = Mathf.Max(gap, ang[k] - ang[k - 1]);
        return gap;
    }

    // Same algorithm as Artemis.Inventory.TrunkSampler.MeasureDbh (24 inward rays at 1.30 m, ring 0.75 m)
    public static bool Measure(Vector3 stemBase, int mask, out float dbh, out int hits)
    {
        dbh = 0; hits = 0; float y = stemBase.y + 1.30f; var center = new Vector3(stemBase.x, y, stemBase.z);
        var pts = new List<Vector2>();
        for (int i = 0; i < 24; i++)
        {
            float a = Mathf.PI * 2f * i / 24; var dir = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a));
            if (Physics.Raycast(center + dir * 0.75f, -dir, out var hit, 0.9f, mask))
            {
                var rel = new Vector2(hit.point.x - stemBase.x, hit.point.z - stemBase.z);
                if (rel.magnitude <= 1.5f) pts.Add(rel);
            }
        }
        hits = pts.Count; if (pts.Count < 5) return false;
        if (!CircleFit(pts, out var c, out var r, out var rms)) return false;
        dbh = 2 * r; return dbh >= 0.02f && dbh <= 1.5f;
    }

    // Simulates the real VrSurveyTool flow from 8 directions: aim at the stem base (0.4 m above ground),
    // the hit point on the bark becomes stemBase, then MeasureDbh. A trunk is good if >= 6/8 give a DBH
    // within max(2 cm, 10 %) of the slice reference (2r).
    public static void Evaluate(Trunk tk, int mask)
    {
        int valid = 0, fails = 0; var errs = new List<string>(); var ds = new List<float>();
        for (int k = 0; k < 8; k++)
        {
            float a = Mathf.PI * 2 * k / 8; var dir = new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a));
            // the user stands ~2 m away and aims from ~1.5 m height at the stem base (bark, 0.1 m above ground)
            var target = new Vector3(tk.c.x, tk.ground + 0.1f, tk.c.y) + dir * tk.r;
            var eye = new Vector3(tk.c.x, tk.ground + 1.5f, tk.c.y) + dir * (tk.r + 2.0f);
            var rd = (target - eye).normalized;
            if (!Physics.Raycast(eye, rd, out var hit, (target - eye).magnitude + 1.5f, mask)) { valid++; fails++; errs.Add(k + ":nohit"); continue; }
            if ((new Vector2(hit.point.x, hit.point.z) - tk.c).magnitude > tk.r + 0.15f) { errs.Add(k + ":other"); continue; } // occluded, not a trunk defect
            valid++;
            if (!Measure(hit.point, mask, out var d, out var hits)) { fails++; errs.Add(k + ":fail" + hits); continue; }
            ds.Add(d); errs.Add(k + ":" + d.ToString("F2"));
        }
        ds.Sort();
        float med = ds.Count > 0 ? ds[ds.Count / 2] : 0, spread = ds.Count > 1 ? ds[ds.Count - 1] - ds[0] : 0;
        tk.hits = ds.Count; tk.measDbh = med;
        var why = new List<string>();
        if (valid < 3) why.Add("occluded");
        if (valid > 0 && fails > 0.25f * valid) why.Add("fails=" + fails + "/" + valid);
        if (spread > Mathf.Max(0.04f, 0.12f * med)) why.Add("spread=" + spread.ToString("F2"));
        if (ds.Count > 0 && tk.rConsistent && med < 0.85f * 2 * tk.r) why.Add("inner-surface(med " + med.ToString("F2") + ")");
        tk.measOk = why.Count == 0 || (why.Count == 1 && why[0] == "occluded");
        tk.ringLimited = tk.r > 0.45f;   // stemBase on the bark + ring 0.75 m cannot embrace trunks over ~0.9 m
        tk.bad = !tk.measOk;
        tk.why = string.Join(",", why) + " | " + string.Join(" ", errs);
    }

    // Wall k spans corner k -> k+1; the inner face lies on the edge. Returns (center, rotY, length, yMin, yMax).
    public static void PlaceWalls(Transform[] walls, Vector2[] quad, Grid g, float thickness, float extend, float below, float above, int layer)
    {
        var cen = Vector2.zero; foreach (var p in quad) cen += p / quad.Length;
        for (int k = 0; k < 4; k++)
        {
            Vector2 a = quad[k], b = quad[(k + 1) % 4], e = b - a; float len = e.magnitude; var u = e / len;
            var n = new Vector2(u.y, -u.x); if (Vector2.Dot(n, a - cen) < 0) n = -n;
            float gmin = float.MaxValue, gmax = float.MinValue;
            for (float s = 0; s <= len; s += 0.25f)
            {
                var p = a + u * s - n * 0.3f; float y = g.SurfAt(p.x, p.y);
                if (!float.IsNaN(y)) { gmin = Mathf.Min(gmin, y); gmax = Mathf.Max(gmax, y); }
            }
            float y0 = gmin - below, y1 = gmax + above;
            var c = (a + b) / 2 + n * thickness / 2;
            var w = walls[k];
            w.position = new Vector3(c.x, (y0 + y1) / 2, c.y);
            w.rotation = Quaternion.Euler(0, Mathf.Atan2(-u.y, u.x) * Mathf.Rad2Deg, 0);
            var ls = w.parent.lossyScale;
            w.localScale = new Vector3((len + 2 * extend) / ls.x, (y1 - y0) / ls.y, thickness / ls.z);
            w.gameObject.layer = layer;
        }
    }

    public static List<string> Rejects = new List<string>();
    public static List<Trunk> FindTrunks(Mesh mesh, Transform tr, Grid g, Vector2[] quad, int mask)
    {
        var v = mesh.vertices; for (int i = 0; i < v.Length; i++) v[i] = tr.TransformPoint(v[i]);
        var t = mesh.triangles;
        var s13 = Slice(v, t, g, quad, 1.30f, 0.3f);
        var sLo = Slice(v, t, g, quad, 1.05f, 0.3f);
        var sHi = Slice(v, t, g, quad, 1.55f, 0.3f);
        // cluster s13 with grid-hash flood fill (eps 0.08 m)
        float eps = 0.08f; var hash = new Dictionary<long, List<int>>();
        Func<Vector2, long> K = p => (long)Mathf.FloorToInt(p.x / eps) * 1000003L + Mathf.FloorToInt(p.y / eps);
        for (int i = 0; i < s13.Count; i++) { var k = K(s13[i]); if (!hash.TryGetValue(k, out var l)) hash[k] = l = new List<int>(); l.Add(i); }
        var lab = new int[s13.Count]; for (int i = 0; i < lab.Length; i++) lab[i] = -1;
        var clusters = new List<List<Vector2>>();
        for (int i = 0; i < s13.Count; i++)
        {
            if (lab[i] >= 0) continue;
            var cl = new List<Vector2>(); var st = new Stack<int>(); st.Push(i); lab[i] = clusters.Count;
            while (st.Count > 0)
            {
                int q = st.Pop(); cl.Add(s13[q]);
                int gx = Mathf.FloorToInt(s13[q].x / eps), gz = Mathf.FloorToInt(s13[q].y / eps);
                for (int a = -1; a <= 1; a++) for (int c = -1; c <= 1; c++)
                    if (hash.TryGetValue((long)(gx + a) * 1000003L + (gz + c), out var l))
                        foreach (var o in l) if (lab[o] < 0 && (s13[o] - s13[q]).sqrMagnitude < eps * eps) { lab[o] = clusters.Count; st.Push(o); }
            }
            clusters.Add(cl);
        }
        Rejects.Clear();
        var res = new List<Trunk>();
        foreach (var cl in clusters)
        {
            if (cl.Count < 12) continue;
            if (!CircleFit(cl, out var c, out var r, out var rms)) continue;
            var bb = new Vector2(cl.Max(p => p.x) - cl.Min(p => p.x), cl.Max(p => p.y) - cl.Min(p => p.y));
            string rj = string.Format("({0:F2},{1:F2}) n={2} r={3:F2} rms={4:F3} bbox={5:F2}x{6:F2}", c.x, c.y, cl.Count, r, rms, bb.x, bb.y);
            if (r < 0.03f || r > 0.75f || rms > 0.35f * r + 0.01f) { if (cl.Count > 40) Rejects.Add("shape " + rj); continue; }
            if (!InsideQuad(quad, c, 0f)) continue;
            // vertical consistency: points near the same circle at 1.05 and 1.55 m
            int lo = sLo.Count(p => Mathf.Abs((p - c).magnitude - r) < 0.25f * r + 0.03f);
            int hi = sHi.Count(p => Mathf.Abs((p - c).magnitude - r) < 0.25f * r + 0.03f);
            float tol = 0.1f * r + 0.02f; float inl = (float)cl.Count(p => Mathf.Abs((p - c).magnitude - r) < tol) / cl.Count;
            if (inl < 0.6f) { Rejects.Add("inlier=" + inl.ToString("F2") + " " + rj); continue; }
            if (lo < 6 || hi < 6) { Rejects.Add("vert lo=" + lo + " hi=" + hi + " " + rj); continue; }
            bool cons = CircleFit(sLo.Where(p => Mathf.Abs((p - c).magnitude - r) < 0.25f * r + 0.03f).ToList(), out _, out var rLo, out _)
                     && CircleFit(sHi.Where(p => Mathf.Abs((p - c).magnitude - r) < 0.25f * r + 0.03f).ToList(), out _, out var rHi, out _)
                     && Mathf.Abs(rLo - r) < 0.15f * r && Mathf.Abs(rHi - r) < 0.15f * r;
            var tk = new Trunk { c = c, r = r, rms = rms, pts = cl.Count, ground = g.SurfAt(c.x, c.y), gapDeg = MaxGapDeg(cl, c) };
            tk.rConsistent = cons; tk.inlier = inl;
            Evaluate(tk, mask);
            res.Add(tk);
        }
        // de-duplicate (two clusters on one trunk)
        res = res.OrderByDescending(x => x.pts).ToList();
        var outl = new List<Trunk>();
        foreach (var x in res) if (!outl.Any(o => (o.c - x.c).magnitude < Mathf.Max(o.r, x.r))) outl.Add(x);
        return outl;
    }

    // Robust circle from slices between 1.15 and 1.45 m around a trunk
    public static bool RefitTrunk(Mesh mesh, Transform tr, Grid g, Trunk tk, out Vector2 c, out float r)
    {
        var v = mesh.vertices; var t = mesh.triangles;
        var quad = new[] { tk.c + new Vector2(-1, -1), tk.c + new Vector2(1, -1), tk.c + new Vector2(1, 1), tk.c + new Vector2(-1, 1) };
        for (int i = 0; i < v.Length; i++) v[i] = tr.TransformPoint(v[i]);
        var pts = new List<Vector2>();
        for (float h = 1.15f; h <= 1.451f; h += 0.05f)
            pts.AddRange(Slice(v, t, g, quad, h, 0f).Where(p => Mathf.Abs((p - tk.c).magnitude - tk.r) < 0.3f * tk.r + 0.03f));
        c = tk.c; r = tk.r;
        if (!CircleFit(pts, out var c2, out var r2, out var rms)) return false;
        if (r2 < 0.03f || r2 > 0.75f || (c2 - tk.c).magnitude > tk.r) return false;
        c = c2; r = r2; return true;
    }

    // Closed (capless) cylinder with outward faces, y from ground+y0 to ground+y1
    public static void AddCylinder(Vector2 c, float r, float ground, float y0, float y1, int seg, List<Vector3> V, List<int> T)
    {
        int b = V.Count;
        for (int i = 0; i < seg; i++)
        {
            float a = Mathf.PI * 2 * i / seg; var d = new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * r + c;
            V.Add(new Vector3(d.x, ground + y0, d.y)); V.Add(new Vector3(d.x, ground + y1, d.y));
        }
        for (int i = 0; i < seg; i++)
        {
            int i0 = b + 2 * i, i1 = b + 2 * ((i + 1) % seg);
            // outward winding (Unity: clockwise seen from outside)
            T.AddRange(new[] { i0, i0 + 1, i1 + 1, i0, i1 + 1, i1 });
        }
    }

    public static string Summ(Grid g)
    {
        int n = 0, h = 0, none = 0;
        for (int i = 0; i < g.w; i++) for (int j = 0; j < g.h; j++) { if (!g.inside[i, j]) continue; n++; if (g.hole[i, j]) { h++; if (float.IsNaN(g.low[i, j])) none++; } }
        return $"cells={n} holes={h} ({100f * h / Mathf.Max(1, n):F2}%) noHit={none} areaHoles={h * g.cell * g.cell:F2}m2";
    }
}
