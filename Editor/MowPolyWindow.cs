// Mow Poly - the window (Tools > chickenandribs > Mow Poly).
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace ChickenAndRibs.MowPoly
{
    public class MowPolyWindow : EditorWindow
    {
        [SerializeField] MowSettings s = new MowSettings();
        string status = "";
        List<MowRow> rows = new List<MowRow>();
        List<MeshFilter> picked = new List<MeshFilter>();
        Vector2 scroll;
        const string Prefs = "ChickenAndRibs.MowPoly.Settings";

        [MenuItem("Tools/chickenandribs/Mow Poly")]
        static void Open() { GetWindow<MowPolyWindow>("Mow Poly").minSize = new Vector2(460, 500); }

        void OnEnable() { var j = EditorPrefs.GetString(Prefs, ""); if (j != "") JsonUtility.FromJsonOverwrite(j, s); OnSelectionChange(); }
        void OnDisable() { SavePrefs(); }
        void SavePrefs() { EditorPrefs.SetString(Prefs, JsonUtility.ToJson(s)); }
        void OnSelectionChange() { picked = MowPolyScene.Filters(Selection.gameObjects); Repaint(); }
        void OnHierarchyChange() { OnSelectionChange(); }

        static GUIContent G(string label, string tip) { return new GUIContent(label, tip); }

        void OnGUI()
        {
            picked.RemoveAll(m => !m || !m.sharedMesh);
            System.Action todo = null;
            scroll = EditorGUILayout.BeginScrollView(scroll);

            EditorGUILayout.LabelField("1. Pick the meshes", EditorStyles.boldLabel);
            s.distance = EditorGUILayout.FloatField(G("Distance from play (m)", "Only meshes at least this far from every tee, green, fairway..."), s.distance);
            s.playWords = EditorGUILayout.TextField(G("Play names", "Objects with one of these words in their name count as play"), s.playWords);
            s.minVertices = EditorGUILayout.IntField(G("Ignore below (vertices)", "Small meshes are not worth it"), s.minVertices);
            s.protectPlay = EditorGUILayout.Toggle(G("Never mow play meshes", "Skip anything that counts as play, even when it is selected"), s.protectPlay);
            if (GUILayout.Button("Select heavy meshes far from play")) todo = SelectFar;
            EditorGUILayout.LabelField("Selected: " + picked.Count + " meshes, " + picked.Sum(m => (long)m.sharedMesh.vertexCount).ToString("N0") + " vertices");

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("2. How short to cut", EditorStyles.boldLabel);
            s.keep = EditorGUILayout.Slider(G("Keep (share)", "0.1 = aim for 10% of the triangles"), s.keep, 0.02f, 0.9f);
            s.maxError = Mathf.Max(0.001f, EditorGUILayout.FloatField(G("Max change (m)", "No removed vertex may end up farther than this from the new surface"), s.maxError));
            s.keepPaint = EditorGUILayout.Toggle(G("Keep paint borders", "Vertices where the vertex paint changes are kept"), s.keepPaint);
            s.colliders = EditorGUILayout.Toggle(G("Mow colliders too", "Mesh Colliders that use the same mesh get the mowed one"), s.colliders);
            if (!s.colliders) EditorGUILayout.HelpBox("With this off, colliders still use the full mesh, so it stays in the build and you save little or nothing.", MessageType.Warning);

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("3. Mow", EditorStyles.boldLabel);
            using (new EditorGUI.DisabledScope(picked.Count == 0 || EditorApplication.isPlaying))
            {
                if (GUILayout.Button("Trial run (changes nothing)")) todo = () => Run(false);
                if (GUILayout.Button("Mow selected")) todo = () => Run(true);
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Grow it back", EditorStyles.boldLabel);
            using (new EditorGUI.DisabledScope(EditorApplication.isPlaying))
            {
                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button("Restore selected")) todo = () => Restore(picked);
                if (GUILayout.Button("Restore all in scene")) todo = () => { if (EditorUtility.DisplayDialog("Mow Poly", "Put every mowed mesh in this scene back to full detail?", "Restore all", "Cancel")) Restore(MowPolyScene.AllInScene()); };
                if (GUILayout.Button(G("Find out of date", "Selects mowed meshes whose model file has changed since"))) todo = FindStale;
                EditorGUILayout.EndHorizontal();
            }

            if (status != "") EditorGUILayout.HelpBox(status, MessageType.Info);
            foreach (var r in rows.Take(300)) EditorGUILayout.LabelField(r.name + ":  " + (r.ok ? r.vertsBefore.ToString("N0") + " > " + r.vertsAfter.ToString("N0") + " vertices, max change " + (r.error * 100).ToString("F1") + " cm  " : "") + r.note, EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.EndScrollView();
            if (todo != null) EditorApplication.delayCall += () => { todo(); if (this) Repaint(); };
        }

        void SelectFar()
        {
            int play; var far = MowPolyScene.FarFromPlay(s, out play);
            if (play == 0) { status = "No object has a play name, so distance can't be measured. Change Play names, or select the meshes yourself."; return; }
            Selection.objects = far.ToArray();
            status = far.Count + " meshes selected, measured from " + play + " play meshes. Look them over before mowing.";
        }

        void Run(bool apply)
        {
            SavePrefs();
            try { rows = MowPolyScene.Mow(picked, s, apply, (t, q) => EditorUtility.DisplayCancelableProgressBar("Mow Poly", t, q)); }
            finally { EditorUtility.ClearProgressBar(); }
            status = Summary(rows, apply);
        }

        public static string Summary(List<MowRow> rows, bool apply)
        {
            var ok = rows.Where(r => r.ok).ToList();
            float a = ok.Sum(r => r.bytesBefore) / 1048576f, b = ok.Sum(r => r.bytesAfter) / 1048576f;
            return (apply ? "Mowed " : "Trial run: ") + ok.Count + " meshes, " + ok.Sum(r => (long)r.vertsBefore).ToString("N0") + " > " + ok.Sum(r => (long)r.vertsAfter).ToString("N0") + " vertices, about "
                + a.ToString("F1") + " > " + b.ToString("F1") + " MB uncompressed. Biggest change " + (ok.Count == 0 ? 0 : ok.Max(r => r.error) * 100).ToString("F1") + " cm, flipped faces " + ok.Sum(r => r.flipped) + "."
                + (rows.Count > ok.Count ? " Not mowed: " + (rows.Count - ok.Count) + " (reasons below)." : "") + (apply ? " Save the scene to keep it." : " Nothing was changed.");
        }

        void Restore(List<MeshFilter> list)
        {
            var failed = new List<string>(); int n = MowPolyScene.Restore(list, failed);
            status = n + " objects back to full detail." + (failed.Count > 0 ? " Could not restore: " + string.Join(", ", failed.ToArray()) : "");
            rows.Clear();
        }

        void FindStale()
        {
            var old = MowPolyScene.AllInScene().Where(m => MowPolyScene.IsStale(m.sharedMesh)).Select(m => m.gameObject).ToArray();
            if (old.Length > 0) Selection.objects = old;
            status = old.Length == 0 ? "Every mowed mesh is up to date." : old.Length + " mowed meshes are out of date (selected). Mow them again, or restore them.";
        }
    }
}
