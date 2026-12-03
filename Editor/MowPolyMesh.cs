// Mow Poly - the simplifier. Plain geometry, no scene or asset access.
//
// Vertices are only ever REMOVED, never moved: a vertex is pulled into one of its neighbours, so every
// vertex that is left is an original one with its exact position, normal, UVs and colour.
// Locked vertices (outer edges, seams, sub-mesh borders, paint borders) are never removed.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace ChickenAndRibs.MowPoly
{
    public class MowResult
    {
        public int[][] triangles;          // per sub-mesh, indices into the ORIGINAL vertex list
        public int trianglesBefore, trianglesAfter, lockedVertices, paintLocked, flipped;
        public float worstError;           // metres: farthest any removed vertex is from the new surface (upper bound)
        public bool cancelled, hitLimit;   // hitLimit: stopped before the target, nothing else could go safely
    }

    // The built-in hashes put neighbouring grid vertices in the same bucket, which makes lookups crawl on terrain.
    public class EdgeHash : IEqualityComparer<long>
    {
        public static readonly EdgeHash It = new EdgeHash();
        public bool Equals(long a, long b) { return a == b; }
        public int GetHashCode(long k) { unchecked { ulong x = (ulong)k * 0x9E3779B97F4A7C15UL; return (int)(x >> 32) ^ (int)x; } }
    }
    class PointHash : IEqualityComparer<Vector3>
    {
        public bool Equals(Vector3 a, Vector3 b) { return a.x == b.x && a.y == b.y && a.z == b.z; }
        public int GetHashCode(Vector3 v) { unchecked { uint h = (uint)v.x.GetHashCode() * 0x9E3779B1u; h = (h ^ (h >> 15)) + (uint)v.y.GetHashCode() * 0x85EBCA77u; h = (h ^ (h >> 13)) + (uint)v.z.GetHashCode() * 0xC2B2AE3Du; return (int)(h ^ (h >> 16)); } }
    }

    public class MowPolyMesh
    {
        struct Quadric
        {
            public double xx, xy, xz, xw, yy, yz, yw, zz, zw, ww;
            public void AddPlane(double a, double b, double c, double d, double w)
            {
                xx += w * a * a; xy += w * a * b; xz += w * a * c; xw += w * a * d; yy += w * b * b;
                yz += w * b * c; yw += w * b * d; zz += w * c * c; zw += w * c * d; ww += w * d * d;
            }
            public void Add(ref Quadric q)
            {
                xx += q.xx; xy += q.xy; xz += q.xz; xw += q.xw; yy += q.yy;
                yz += q.yz; yw += q.yw; zz += q.zz; zw += q.zw; ww += q.ww;
            }
            public double At(Vector3 p)
            {
                double x = p.x, y = p.y, z = p.z;
                return xx * x * x + 2 * xy * x * y + 2 * xz * x * z + 2 * xw * x + yy * y * y + 2 * yz * y * z + 2 * yw * y + zz * z * z + 2 * zw * z + ww;
            }
        }

        struct HeapItem { public double cost; public int vertex, stamp; }

        Vector3[] p, normal, faceNormal;   // in metres, centred so floats stay precise
        int[] tri, subOf, stamp;
        bool[] locked, dead;
        List<int>[] facesOf, covered;      // covered[f]: removed vertices that lie on triangle f
        Quadric[] quad;
        float[] distSqr;
        float maxErrorSqr;
        readonly List<HeapItem> heap = new List<HeapItem>();
        readonly List<int> ringA = new List<int>(), ringB = new List<int>(), moved = new List<int>(), points = new List<int>(), pointFace = new List<int>();
        readonly List<float> pointDist = new List<float>();
        readonly List<KeyValuePair<double, int>> options = new List<KeyValuePair<double, int>>();

        /// <param name="vertices">positions in metres (world scale)</param>
        /// <param name="normals">vertex normals in the same space, or null</param>
        /// <param name="paintStep">lock a vertex when a neighbour's colour differs by more than this (0-255); negative = ignore paint</param>
        /// <param name="ratio">share of the triangles to aim for</param>
        /// <param name="maxError">no removed vertex may end up farther than this from the new surface</param>
        /// <param name="progress">called with 0..1; return true to cancel</param>
        public static MowResult Simplify(Vector3[] vertices, Vector3[] normals, Color32[] colours, int[][] subMeshes, float ratio, float maxError, int paintStep, Func<float, bool> progress)
        {
            return new MowPolyMesh().Run(vertices, normals, colours, subMeshes, ratio, maxError, paintStep, progress);
        }

        MowResult Run(Vector3[] vertices, Vector3[] normals, Color32[] colours, int[][] subMeshes, float ratio, float maxError, int paintStep, Func<float, bool> progress)
        {
            var res = new MowResult();
            int n = vertices.Length, total = 0;
            foreach (var s in subMeshes) total += s.Length / 3;
            tri = new int[total * 3]; subOf = new int[total];
            int f = 0;
            for (int s = 0; s < subMeshes.Length; s++)
                for (int i = 0; i + 2 < subMeshes[s].Length; i += 3, f++) { for (int k = 0; k < 3; k++) tri[f * 3 + k] = subMeshes[s][i + k]; subOf[f] = s; }

            var box = new Bounds(n > 0 ? vertices[0] : Vector3.zero, Vector3.zero);
            foreach (var v in vertices) box.Encapsulate(v);
            p = new Vector3[n];
            for (int i = 0; i < n; i++) p[i] = vertices[i] - box.center;
            maxErrorSqr = maxError * maxError;
            locked = new bool[n]; dead = new bool[total]; facesOf = new List<int>[n]; covered = new List<int>[total];
            quad = new Quadric[n]; stamp = new int[n]; distSqr = new float[n]; faceNormal = new Vector3[total];
            for (int i = 0; i < n; i++) facesOf[i] = new List<int>(6);

            // a mirrored object turns its triangles inside out; point the normals the way the triangles face
            normal = normals != null && normals.Length == n ? normals : null;
            if (normal != null)
            {
                double vote = 0;
                for (f = 0; f < total; f++) vote += Vector3.Dot(Cross(tri[f * 3], tri[f * 3 + 1], tri[f * 3 + 2]), normal[tri[f * 3]]);
                if (vote < 0) { normal = (Vector3[])normal.Clone(); for (int i = 0; i < n; i++) normal[i] = -normal[i]; }
            }

            for (f = 0; f < total; f++)
            {
                int a = tri[f * 3], b = tri[f * 3 + 1], c = tri[f * 3 + 2];
                if (a == b || b == c || a == c) { dead[f] = true; continue; }
                res.trianglesBefore++;
                facesOf[a].Add(f); facesOf[b].Add(f); facesOf[c].Add(f);
                var cr = Cross(a, b, c); float area2 = cr.magnitude;
                if (area2 < 1e-12f) { locked[a] = locked[b] = locked[c] = true; continue; }   // no area: leave its corners alone
                var u = cr / area2; faceNormal[f] = u;
                double d = -((double)u.x * p[a].x + (double)u.y * p[a].y + (double)u.z * p[a].z);
                quad[a].AddPlane(u.x, u.y, u.z, d, area2 * 0.5); quad[b].AddPlane(u.x, u.y, u.z, d, area2 * 0.5); quad[c].AddPlane(u.x, u.y, u.z, d, area2 * 0.5);
            }
            LockEdges(total);
            LockDoubles(vertices);
            if (paintStep >= 0 && colours != null && colours.Length == n) res.paintLocked = LockPaint(colours, paintStep);
            for (int i = 0; i < n; i++) if (locked[i]) res.lockedVertices++;

            for (int i = 0; i < n; i++) if (!locked[i] && facesOf[i].Count > 0) Push(i);
            int target = Mathf.Max(1, Mathf.RoundToInt(res.trianglesBefore * ratio)), left = res.trianglesBefore, steps = 0;
            while (left > target && heap.Count > 0)
            {
                var it = Pop();
                if (it.stamp != stamp[it.vertex] || facesOf[it.vertex].Count == 0) continue;
                if ((steps++ & 2047) == 0 && progress != null && progress(Mathf.Clamp01((res.trianglesBefore - left) / (float)Mathf.Max(1, res.trianglesBefore - target)))) { res.cancelled = true; return res; }
                left -= TryRemove(it.vertex);
            }
            res.hitLimit = left > target;
            res.trianglesAfter = left;

            var lists = new List<int>[subMeshes.Length];
            for (int s = 0; s < lists.Length; s++) lists[s] = new List<int>();
            for (f = 0; f < total; f++)
            {
                if (dead[f]) continue;
                int a = tri[f * 3], b = tri[f * 3 + 1], c = tri[f * 3 + 2];
                lists[subOf[f]].Add(a); lists[subOf[f]].Add(b); lists[subOf[f]].Add(c);
                if (normal != null && Vector3.Dot(Cross(a, b, c), normal[a] + normal[b] + normal[c]) < 0) res.flipped++;
                if (covered[f] != null) foreach (int v in covered[f]) res.worstError = Mathf.Max(res.worstError, Mathf.Sqrt(distSqr[v]));
            }
            res.triangles = new int[lists.Length][];
            for (int s = 0; s < lists.Length; s++) res.triangles[s] = lists[s].ToArray();
            return res;
        }

        Vector3 Cross(int a, int b, int c) { return Vector3.Cross(p[b] - p[a], p[c] - p[a]); }
        static long Key(int a, int b) { return a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a; }

        // Outer edges, holes, edges shared by three or more triangles, and borders between sub-meshes.
        void LockEdges(int total)
        {
            var count = new Dictionary<long, int>(total * 2, EdgeHash.It);
            var sub = new Dictionary<long, int>(total * 2, EdgeHash.It);
            for (int f = 0; f < total; f++)
            {
                if (dead[f]) continue;
                for (int k = 0; k < 3; k++)
                {
                    long e = Key(tri[f * 3 + k], tri[f * 3 + (k + 1) % 3]);
                    int c, s; count.TryGetValue(e, out c); count[e] = c + 1;
                    if (!sub.TryGetValue(e, out s)) sub[e] = subOf[f]; else if (s != subOf[f]) sub[e] = -1;
                }
            }
            foreach (var kv in count)
                if (kv.Value != 2 || sub[kv.Key] == -1) { locked[(int)(kv.Key >> 32)] = true; locked[(int)(kv.Key & 0xffffffff)] = true; }
        }

        // Two vertices in the same place = a UV / hard-edge seam, or two parts touching: both stay.
        void LockDoubles(Vector3[] at)
        {
            var seen = new Dictionary<Vector3, int>(at.Length, new PointHash());
            for (int i = 0; i < at.Length; i++)
            {
                if (facesOf[i].Count == 0) continue;
                int o;
                if (seen.TryGetValue(at[i], out o)) { locked[i] = true; locked[o] = true; } else seen[at[i]] = i;
            }
        }

        static bool Differs(Color32 a, Color32 b, int step) { return Mathf.Abs(a.r - b.r) > step || Mathf.Abs(a.g - b.g) > step || Mathf.Abs(a.b - b.b) > step || Mathf.Abs(a.a - b.a) > step; }
        int LockPaint(Color32[] c, int step)
        {
            var edge = new bool[c.Length];
            for (int f = 0; f < dead.Length; f++)
            {
                if (dead[f]) continue;
                for (int k = 0; k < 3; k++) { int a = tri[f * 3 + k], b = tri[f * 3 + (k + 1) % 3]; if (Differs(c[a], c[b], step)) edge[a] = edge[b] = true; }
            }
            int n = 0;
            for (int i = 0; i < c.Length; i++) if (edge[i] && !locked[i]) { locked[i] = true; n++; }
            return n;
        }

        void Ring(int v, List<int> into)
        {
            into.Clear();
            foreach (int f in facesOf[v]) for (int k = 0; k < 3; k++) { int w = tri[f * 3 + k]; if (w != v && !into.Contains(w)) into.Add(w); }
        }

        // the length term keeps flat ground evenly meshed
        double Cost(int u, int v) { var q = quad[u]; q.Add(ref quad[v]); double len = (p[u] - p[v]).sqrMagnitude; return Math.Max(0, q.At(p[v])) + 1e-6 * len * len; }

        void Push(int u)
        {
            Ring(u, ringB);
            double best = double.MaxValue;
            foreach (int v in ringB) best = Math.Min(best, Cost(u, v));
            if (best < double.MaxValue) HeapAdd(new HeapItem { cost = best, vertex = u, stamp = stamp[u] });
        }

        int TryRemove(int u)
        {
            Ring(u, ringA);
            options.Clear();
            foreach (int v in ringA) options.Add(new KeyValuePair<double, int>(Cost(u, v), v));
            options.Sort((x, y) => x.Key.CompareTo(y.Key));
            foreach (var o in options) if (Allowed(u, o.Value)) return Collapse(u, o.Value);
            return 0;   // tried again only if something next to it changes
        }

        bool Allowed(int u, int v)
        {
            // exactly two shared neighbours, otherwise the surface would fold or pinch
            Ring(v, ringB);
            int common = 0;
            foreach (int w in ringA) if (ringB.Contains(w)) common++;
            if (common != 2) return false;
            moved.Clear(); points.Clear(); points.Add(u);
            foreach (int f in facesOf[u])
            {
                if (covered[f] != null) points.AddRange(covered[f]);
                int a = tri[f * 3], b = tri[f * 3 + 1], c = tri[f * 3 + 2];
                if (a == v || b == v || c == v) continue;
                if (a == u) a = v; if (b == u) b = v; if (c == u) c = v;
                var cr = Cross(a, b, c); float l = cr.magnitude;
                if (l < 1e-9f) return false;
                if (Vector3.Dot(cr, faceNormal[f]) < 0.5f * l) return false;                                         // turned more than 60 degrees
                if (normal != null && Vector3.Dot(cr, normal[a] + normal[b] + normal[c]) <= 0.1f * l) return false;  // would face away from its own shading
                float e = Mathf.Max((p[a] - p[b]).sqrMagnitude, Mathf.Max((p[b] - p[c]).sqrMagnitude, (p[c] - p[a]).sqrMagnitude));
                if (l < 0.02f * e) return false;                                                                    // needle
                moved.Add(f);
            }
            // every vertex already removed from this patch must still be close to one of the new triangles
            pointFace.Clear(); pointDist.Clear();
            foreach (int q in points)
            {
                float best = float.MaxValue; int at = -1;
                foreach (int f in moved)
                {
                    int a = tri[f * 3], b = tri[f * 3 + 1], c = tri[f * 3 + 2];
                    float d = DistanceSqr(p[q], p[a == u ? v : a], p[b == u ? v : b], p[c == u ? v : c]);
                    if (d < best) { best = d; at = f; }
                }
                if (at < 0 || best > maxErrorSqr) return false;
                pointFace.Add(at); pointDist.Add(best);
            }
            return true;
        }

        int Collapse(int u, int v)
        {
            int gone = 0;
            foreach (int f in facesOf[u])
            {
                covered[f] = null;
                int a = tri[f * 3], b = tri[f * 3 + 1], c = tri[f * 3 + 2];
                if (a == v || b == v || c == v)
                {
                    dead[f] = true; gone++;
                    if (a != u) facesOf[a].Remove(f); if (b != u) facesOf[b].Remove(f); if (c != u) facesOf[c].Remove(f);
                    continue;
                }
                for (int k = 0; k < 3; k++) if (tri[f * 3 + k] == u) tri[f * 3 + k] = v;
                facesOf[v].Add(f);
                faceNormal[f] = Cross(tri[f * 3], tri[f * 3 + 1], tri[f * 3 + 2]).normalized;
            }
            for (int i = 0; i < points.Count; i++)
            {
                int f = pointFace[i];
                if (covered[f] == null) covered[f] = new List<int>();
                covered[f].Add(points[i]); distSqr[points[i]] = pointDist[i];
            }
            facesOf[u].Clear(); stamp[u]++; quad[v].Add(ref quad[u]);
            var touched = new List<int>(ringA);
            Ring(v, ringB);
            foreach (int w in ringB) if (!touched.Contains(w)) touched.Add(w);
            foreach (int w in touched) { if (locked[w] || facesOf[w].Count == 0) continue; stamp[w]++; Push(w); }
            return gone;
        }

        static float DistanceSqr(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 ab = b - a, ac = c - a, ap = p - a;
            float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0 && d2 <= 0) return ap.sqrMagnitude;
            var bp = p - b; float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0 && d4 <= d3) return bp.sqrMagnitude;
            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0 && d1 >= 0 && d3 <= 0) return (p - (a + ab * (d1 / (d1 - d3)))).sqrMagnitude;
            var cp = p - c; float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0 && d5 <= d6) return cp.sqrMagnitude;
            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0 && d2 >= 0 && d6 <= 0) return (p - (a + ac * (d2 / (d2 - d6)))).sqrMagnitude;
            float va = d3 * d6 - d5 * d4;
            if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return (p - (b + (c - b) * ((d4 - d3) / (d4 - d3 + (d5 - d6))))).sqrMagnitude;
            float k = 1f / (va + vb + vc);
            return (p - (a + ab * (vb * k) + ac * (vc * k))).sqrMagnitude;
        }

        // Binary heap, smallest cost on top; out-of-date entries are skipped by their stamp.
        void HeapAdd(HeapItem x)
        {
            heap.Add(x);
            int i = heap.Count - 1;
            while (i > 0) { int q = (i - 1) / 2; if (heap[q].cost <= x.cost) break; heap[i] = heap[q]; i = q; }
            heap[i] = x;
        }
        HeapItem Pop()
        {
            var top = heap[0]; var x = heap[heap.Count - 1];
            heap.RemoveAt(heap.Count - 1);
            int n = heap.Count, i = 0;
            if (n == 0) return top;
            while (true)
            {
                int c = 2 * i + 1;
                if (c >= n) break;
                if (c + 1 < n && heap[c + 1].cost < heap[c].cost) c++;
                if (heap[c].cost >= x.cost) break;
                heap[i] = heap[c]; i = c;
            }
            heap[i] = x;
            return top;
        }
    }
}
