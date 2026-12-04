// Mow Poly - what it does to the scene. Writes thinned copies of meshes to Assets/MowPoly_Meshes and points the objects
// at them. Source files are never changed. Each copy remembers its source (in its .meta), so it can be restored.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace ChickenAndRibs.MowPoly
{
    [Serializable]
    public class MowSettings
    {
        public float keep = 0.10f, maxError = 0.15f, distance = 300f;
        public bool keepPaint = true, colliders = true, protectPlay = true;
        public int paintStep = 8, minVertices = 5000;
        public string playWords = "Tee, Green, Fairway, Fringe, Bunker";
        public string[] Words() { return playWords.Split(',').Select(w => w.Trim()).Where(w => w.Length > 0).ToArray(); }
    }

    public class MowRow
    {
        public string name, note;
        public int vertsBefore, vertsAfter, locked, paintLocked, flipped;
        public float error;
        public long bytesBefore, bytesAfter;
        public bool ok;
    }

    public static class MowPolyScene
    {
        public const string Folder = "Assets/MowPoly_Meshes";
        const string Mark = "MowPoly|";

        // ---------------------------------------------------------------- picking

        /// <summary>Whole words only, so "Tee" does not match "Steel".</summary>
        public static bool IsPlay(string name, string[] words)
        {
            return Regex.Split(name, "[^A-Za-z]+").Any(x => words.Any(w => string.Equals(x, w, StringComparison.OrdinalIgnoreCase)));
        }

        public static List<MeshFilter> Filters(IEnumerable<GameObject> roots)
        {
            return roots.Where(g => g && g.scene.IsValid()).SelectMany(g => g.GetComponentsInChildren<MeshFilter>(true)).Where(m => m.sharedMesh).Distinct().ToList();
        }

        public static List<MeshFilter> AllInScene()
        {
            var roots = new List<GameObject>();
            for (int i = 0; i < SceneManager.sceneCount; i++) if (SceneManager.GetSceneAt(i).isLoaded) roots.AddRange(SceneManager.GetSceneAt(i).GetRootGameObjects());
            return Filters(roots);
        }

        /// <summary>Heavy meshes whose footprint is at least s.distance from every tee, green, fairway... (by object name).</summary>
        public static List<GameObject> FarFromPlay(MowSettings s, out int playObjects)
        {
            var words = s.Words(); var all = AllInScene();
            var play = all.Where(m => IsPlay(m.name, words) && m.GetComponent<Renderer>()).ToList();
            playObjects = play.Count;
            var pts = new List<Vector2>();
            foreach (var m in play)
            {
                var b = m.GetComponent<Renderer>().bounds;
                for (float x = b.min.x; x < b.max.x + 10; x += 10) for (float z = b.min.z; z < b.max.z + 10; z += 10) pts.Add(new Vector2(Mathf.Min(x, b.max.x), Mathf.Min(z, b.max.z)));
            }
            var res = new List<GameObject>();
            if (pts.Count == 0) return res;
            foreach (var m in all)
            {
                var r = m.GetComponent<Renderer>();
                if (!r || IsPlay(m.name, words) || m.sharedMesh.vertexCount < s.minVertices || !m.gameObject.activeInHierarchy) continue;
                var b = r.bounds; bool far = true;
                foreach (var q in pts)
                {
                    float dx = Mathf.Max(0, Mathf.Max(b.min.x - q.x, q.x - b.max.x)), dz = Mathf.Max(0, Mathf.Max(b.min.z - q.y, q.y - b.max.z));
                    if (dx * dx + dz * dz < s.distance * s.distance) { far = false; break; }
                }
                if (far) res.Add(m.gameObject);
            }
            return res;
        }

        // ---------------------------------------------------------------- where a mowed mesh came from: "MowPoly|guid|fileId|hash|name"

        static string[] Info(Mesh m)
        {
            if (!m) return null;
            var path = AssetDatabase.GetAssetPath(m);
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".asset")) return null;
            var imp = AssetImporter.GetAtPath(path);
            if (!imp || !imp.userData.StartsWith(Mark)) return null;
            var f = imp.userData.Split('|');
            return f.Length >= 5 ? f : null;
        }
        public static bool IsMowed(Mesh m) { return Info(m) != null; }

        public static Mesh Source(Mesh mowed)
        {
            var f = Info(mowed);
            if (f == null) return null;
            var path = AssetDatabase.GUIDToAssetPath(f[1]);
            if (string.IsNullOrEmpty(path)) return null;
            var all = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().ToArray();
            return all.FirstOrDefault(m => FileId(m) == f[2]) ?? all.FirstOrDefault(m => m.name == f[4]);
        }

        static string FileId(Mesh m)
        {
            string g; long id;
            return AssetDatabase.TryGetGUIDAndLocalFileIdentifier(m, out g, out id) ? id.ToString() : "0";
        }

        static string Hash(string path)
        {
            if (!File.Exists(path)) return "none";
            using (var md5 = MD5.Create()) using (var s = File.OpenRead(path)) return BitConverter.ToString(md5.ComputeHash(s)).Replace("-", "");
        }

        /// <summary>True when the source file has changed since this mesh was mowed, so the copy shows an old version.</summary>
        public static bool IsStale(Mesh mowed) { var f = Info(mowed); return f != null && Hash(AssetDatabase.GUIDToAssetPath(f[1])) != f[3]; }

        // ---------------------------------------------------------------- mowing

        static string Problem(MeshFilter mf, Mesh src, MowSettings s)
        {
            if (!src) return "the source mesh is missing";
            if (s.protectPlay && IsPlay(mf.name, s.Words())) return "part of play (by name) - skipped";
            var path = AssetDatabase.GetAssetPath(src);
            if (string.IsNullOrEmpty(path)) return "the mesh lives only in the scene, not in a file - skipped";
            if (!path.StartsWith("Assets/")) return "built-in mesh - skipped";
            if (!src.isReadable) return "turn on Read/Write Enabled in the model's import settings";
            if (src.vertexCount < s.minVertices) return "already small (" + src.vertexCount + " vertices) - skipped";
            if (src.blendShapeCount > 0 || src.bindposes.Length > 0) return "animated mesh - skipped";
            for (int i = 0; i < src.subMeshCount; i++) if (src.GetTopology(i) != MeshTopology.Triangles) return "not made of triangles - skipped";
            var mr = mf.GetComponent<MeshRenderer>();
            if (mr && mr.additionalVertexStreams) return "paint is stored on the object itself - bake it into the mesh first";
            var t = mf.transform.lossyScale;
            return Mathf.Abs(t.x * t.y * t.z) < 1e-9f ? "zero scale - skipped" : null;
        }

        static float Biggest(MeshFilter m) { var s = m.transform.lossyScale; return Mathf.Max(Mathf.Abs(s.x), Mathf.Max(Mathf.Abs(s.y), Mathf.Abs(s.z))); }

        static long Bytes(Mesh m, int verts, int indices)
        {
            int b = 12 + (m.normals.Length > 0 ? 12 : 0) + (m.tangents.Length > 0 ? 16 : 0) + (m.colors32.Length > 0 ? 4 : 0);
            for (int c = 0; c < 4; c++) { var l = new List<Vector2>(); m.GetUVs(c, l); if (l.Count > 0) b += 8; }
            return (long)verts * b + (long)indices * (verts > 65535 ? 4 : 2);
        }

        /// <summary>apply = false: work everything out and report, change nothing. progress(text, 0..1) returns true to cancel.</summary>
        public static List<MowRow> Mow(IList<MeshFilter> filters, MowSettings s, bool apply, Func<string, float, bool> progress)
        {
            var rows = new List<MowRow>();
            if (EditorApplication.isPlayingOrWillChangePlaymode) { rows.Add(new MowRow { name = "-", note = "leave Play mode first" }); return rows; }
            var order = new List<Mesh>(); var users = new Dictionary<Mesh, List<MeshFilter>>();
            foreach (var mf in filters)
            {
                var src = IsMowed(mf.sharedMesh) ? Source(mf.sharedMesh) : mf.sharedMesh;   // always cut from the original, never from a cut
                var why = Problem(mf, src, s);
                if (why != null) { rows.Add(new MowRow { name = mf.name, note = why }); continue; }
                if (!users.ContainsKey(src)) { users[src] = new List<MeshFilter>(); order.Add(src); }
                users[src].Add(mf);
            }
            int done = 0; bool stop = false;
            Undo.IncrementCurrentGroup(); int undo = Undo.GetCurrentGroup();
            try
            {
                foreach (var src in order)
                {
                    var row = new MowRow { name = users[src][0].name, vertsBefore = src.vertexCount, vertsAfter = src.vertexCount };
                    rows.Add(row);
                    if (stop) { row.note = "cancelled"; continue; }
                    MowOne(src, users[src], row, s, apply, q => progress != null && progress((done + 1) + " of " + order.Count + ": " + src.name, (done + q) / order.Count));
                    if (row.note == "cancelled") stop = true;
                    done++;
                }
            }
            finally { if (apply) { AssetDatabase.SaveAssets(); Undo.CollapseUndoOperations(undo); } }
            return rows;
        }

        static void MowOne(Mesh src, List<MeshFilter> users, MowRow row, MowSettings s, bool apply, Func<float, bool> progress)
        {
            // Work in metres at the biggest placement of this mesh, so the error limit holds for every copy of it.
            var matrix = users.OrderByDescending(Biggest).First().transform.localToWorldMatrix;
            var world = src.vertices.Select(v => matrix.MultiplyPoint3x4(v)).ToArray();
            Vector3[] normals = null;
            if (src.normals.Length == world.Length) { var it = matrix.inverse.transpose; normals = src.normals.Select(v => it.MultiplyVector(v).normalized).ToArray(); }
            var subs = Enumerable.Range(0, src.subMeshCount).Select(i => src.GetTriangles(i)).ToArray();

            var r = MowPolyMesh.Simplify(world, normals, src.colors32, subs, s.keep, s.maxError, s.keepPaint ? s.paintStep : -1, progress);
            if (r.cancelled) { row.note = "cancelled"; return; }
            row.locked = r.lockedVertices; row.paintLocked = r.paintLocked; row.error = r.worstError; row.flipped = r.flipped;

            var map = new Dictionary<int, int>(); var keep = new List<int>();
            var cut = new int[subs.Length][];
            for (int k = 0; k < subs.Length; k++)
            {
                cut[k] = new int[r.triangles[k].Length];
                for (int i = 0; i < cut[k].Length; i++) { int v = r.triangles[k][i], j; if (!map.TryGetValue(v, out j)) { map[v] = j = keep.Count; keep.Add(v); } cut[k][i] = j; }
            }
            row.bytesBefore = Bytes(src, src.vertexCount, subs.Sum(t => t.Length));
            row.bytesAfter = Bytes(src, keep.Count, cut.Sum(t => t.Length));
            if (!Outline(subs).SetEquals(Outline(r.triangles))) { row.note = "REFUSED: the outer edge would change"; return; }
            if (row.bytesAfter > row.bytesBefore * 0.9f) { row.note = "nothing worth saving - left alone"; return; }
            row.vertsAfter = keep.Count; row.ok = true;
            if (r.hitLimit) row.note = "stopped early: the rest is needed to stay within the limits";
            if (!apply) return;

            var asset = Save(src, Build(src, keep, cut));
            foreach (var mf in users) SetMesh(mf, asset, src, s.colliders, "Mow Poly");
            int others = AllInScene().Count(m => m.sharedMesh == src);
            if (others > 0) row.note = (row.note == null ? "" : row.note + "; ") + others + " other object(s) still use the full mesh, so it stays in the build";
        }

        // Edges that belong to one triangle only: the outline that must not change (checked apart from the simplifier itself).
        static HashSet<long> Outline(int[][] subs)
        {
            var count = new Dictionary<long, int>(EdgeHash.It);
            foreach (var t in subs)
                for (int i = 0; i < t.Length; i += 3)
                {
                    if (t[i] == t[i + 1] || t[i + 1] == t[i + 2] || t[i] == t[i + 2]) continue;
                    for (int k = 0; k < 3; k++) { long a = t[i + k], b = t[i + (k + 1) % 3], e = a < b ? (a << 32) | b : (b << 32) | a; int n; count.TryGetValue(e, out n); count[e] = n + 1; }
                }
            return new HashSet<long>(count.Where(q => q.Value == 1).Select(q => q.Key), EdgeHash.It);
        }

        static T[] Pick<T>(T[] all, List<int> keep) { return all.Length == 0 ? all : keep.Select(i => all[i]).ToArray(); }

        static Mesh Build(Mesh src, List<int> keep, int[][] subs)
        {
            var m = new Mesh { name = src.name + "_mowed" };
            if (keep.Count > 65535) m.indexFormat = IndexFormat.UInt32;
            m.vertices = Pick(src.vertices, keep); m.normals = Pick(src.normals, keep); m.tangents = Pick(src.tangents, keep); m.colors32 = Pick(src.colors32, keep);
            for (int c = 0; c < 4; c++) { var u = new List<Vector2>(); src.GetUVs(c, u); if (u.Count > 0) m.SetUVs(c, keep.Select(i => u[i]).ToList()); }
            m.subMeshCount = subs.Length;
            for (int i = 0; i < subs.Length; i++) m.SetTriangles(subs[i], i);
            m.RecalculateBounds();
            return m;
        }

        static Mesh Save(Mesh src, Mesh m)
        {
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets", Folder.Substring("Assets/".Length));
            var from = AssetDatabase.GetAssetPath(src); var guid = AssetDatabase.AssetPathToGUID(from); var id = FileId(src);
            var safe = new string(src.name.Select(ch => char.IsLetterOrDigit(ch) || ch == '-' || ch == '_' ? ch : '_').ToArray());
            var path = Folder + "/" + safe + "_" + guid.Substring(0, 8) + "_" + id + ".asset";
            var old = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            m.name = Path.GetFileNameWithoutExtension(path);
            if (old) { CopyInto(m, old); UnityEngine.Object.DestroyImmediate(m); EditorUtility.SetDirty(old); }
            else AssetDatabase.CreateAsset(m, path);
            AssetDatabase.SaveAssets();
            var imp = AssetImporter.GetAtPath(path);
            imp.userData = Mark + guid + "|" + id + "|" + Hash(from) + "|" + src.name.Replace('|', '_');
            imp.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<Mesh>(path);
        }

        /// <summary>Re-mowing writes into the existing copy. Do it through the Mesh API, not EditorUtility.CopySerialized: CopySerialized
        /// changes the stored data but the open editor keeps drawing (and colliding with) the mesh it already uploaded (fixed in 1.0.1).</summary>
        static void CopyInto(Mesh from, Mesh to)
        {
            to.Clear();
            to.indexFormat = from.indexFormat;
            to.vertices = from.vertices; to.normals = from.normals; to.tangents = from.tangents; to.colors32 = from.colors32;
            for (int c = 0; c < 4; c++) { var u = new List<Vector2>(); from.GetUVs(c, u); to.SetUVs(c, u); }
            to.subMeshCount = from.subMeshCount;
            for (int i = 0; i < from.subMeshCount; i++) to.SetTriangles(from.GetTriangles(i), i);
            to.RecalculateBounds();
        }

        static void SetMesh(MeshFilter mf, Mesh to, Mesh source, bool collider, string undo)
        {
            var was = mf.sharedMesh;
            Undo.RecordObject(mf, undo);
            if (was == to) mf.sharedMesh = null;   // same (rewritten) mesh: re-bind so the renderer picks up the new data
            mf.sharedMesh = to; EditorUtility.SetDirty(mf);
            if (collider)
                foreach (var mc in mf.GetComponents<MeshCollider>())
                    if (mc.sharedMesh && (mc.sharedMesh == was || mc.sharedMesh == source || Source(mc.sharedMesh) == source))
                    {
                        Undo.RecordObject(mc, undo);
                        mc.sharedMesh = null; mc.sharedMesh = to;   // always re-assign: a collider keeps the shape it cooked until then
                        EditorUtility.SetDirty(mc);
                    }
            EditorSceneManager.MarkSceneDirty(mf.gameObject.scene);
        }

        /// <summary>Back to the full mesh. Returns how many objects; names that could not be restored go in failed.</summary>
        public static int Restore(IEnumerable<MeshFilter> filters, List<string> failed)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) { failed.Add("leave Play mode first"); return 0; }
            int n = 0;
            Undo.IncrementCurrentGroup();
            foreach (var mf in filters)
            {
                if (!IsMowed(mf.sharedMesh)) continue;
                var src = Source(mf.sharedMesh);
                if (!src) { failed.Add(mf.name); continue; }
                SetMesh(mf, src, src, true, "Mow Poly restore"); n++;
            }
            return n;
        }
    }
}
