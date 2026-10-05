using UnityEngine;
using UnityEditor;
using UnityEngine.Splines;
using UnityEditor.Splines;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Globalization;

namespace RiverTools
{
    [CustomEditor(typeof(RiverExtrude))]
    public class RiverExtrudeEditor : Editor
    {
        public override void OnInspectorGUI()
        {
            RiverExtrude extrude = (RiverExtrude)target;

            if (extrude.IsBaked)
            {
                GUILayout.Space(10);
                EditorGUILayout.HelpBox("This River is currently BAKED to a static mesh asset. Procedural updates are disabled.", MessageType.Info);

                using (new EditorGUI.DisabledGroupScope(true))
                {
                    EditorGUILayout.ObjectField("Baked Mesh", extrude.BakedMesh, typeof(Mesh), false);
                }

                GUILayout.Space(10);
                if (GUILayout.Button("Release Bake", GUILayout.Height(40)))
                {
                    ReleaseBake(extrude);
                }
                return;
            }

            if (extrude.IsPaintLocked)
            {
                EditorGUILayout.HelpBox("A Vertex Color Painter is attached, so this river is frozen to keep the painted mesh. Use Reset Mesh in the painter to rebuild the river from the spline, or Export in the painter to keep the painted mesh as a baked asset.", MessageType.Info);
            }

            DrawDefaultInspector();

            if (extrude.Container != null && extrude.Container.Splines.Count > 1)
            {
                EditorGUILayout.HelpBox($"The container has {extrude.Container.Splines.Count} splines. This river follows spline {Mathf.Clamp(extrude.SplineIndex, 0, extrude.Container.Splines.Count - 1)} only. For another spline, add a River Extrude on a separate GameObject with this container and a different Spline Index.", MessageType.Info);
            }

            GUILayout.Space(15);
            GUILayout.Label("Bake Mesh Tools", EditorStyles.boldLabel);

            using (new GUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Bake to Asset", GUILayout.Height(30)))
                {
                    BakeToAsset(extrude);
                }

                if (GUILayout.Button("Export to OBJ", GUILayout.Height(30)))
                {
                    BakeToOBJ(extrude);
                }
            }
        }

        private HashSet<int> GetSelectedKnotIndices(RiverExtrude extrude)
        {
            HashSet<int> selectedKnotIndices = new HashSet<int>();
            if (extrude == null || extrude.Container == null || extrude.ActiveSpline == null)
                return selectedKnotIndices;

            var container = extrude.Container;
            var splineInfo = new SplineInfo(container, Mathf.Clamp(extrude.SplineIndex, 0, container.Splines.Count - 1));

            // 1. Query selected knots for this spline
            List<SelectableKnot> selectedKnots = new List<SelectableKnot>();
            SplineSelection.GetElements(splineInfo, selectedKnots);
            foreach (var knot in selectedKnots)
            {
                if (knot.KnotIndex >= 0 && knot.KnotIndex < extrude.ActiveSpline.Count)
                {
                    selectedKnotIndices.Add(knot.KnotIndex);
                }
            }

            // 2. Query selected tangents for this spline
            List<SelectableTangent> selectedTangents = new List<SelectableTangent>();
            SplineSelection.GetElements(splineInfo, selectedTangents);
            foreach (var tangent in selectedTangents)
            {
                if (tangent.KnotIndex >= 0 && tangent.KnotIndex < extrude.ActiveSpline.Count)
                {
                    selectedKnotIndices.Add(tangent.KnotIndex);
                }
            }

            return selectedKnotIndices;
        }

        // Styles are built once. Allocating them every OnSceneGUI (several times per frame) creates garbage.
        private static GUIStyle s_LabelStyle;
        private static GUIStyle s_LabelBgStyle;

        private static GUIStyle LabelStyle
        {
            get
            {
                if (s_LabelStyle == null)
                {
                    s_LabelStyle = new GUIStyle(EditorStyles.boldLabel)
                    {
                        alignment = TextAnchor.MiddleCenter,
                        fontSize = 12
                    };
                    s_LabelStyle.normal.textColor = Color.white;
                }
                return s_LabelStyle;
            }
        }

        private static GUIStyle LabelBgStyle
        {
            get
            {
                if (s_LabelBgStyle == null)
                {
                    s_LabelBgStyle = new GUIStyle(GUI.skin.box)
                    {
                        padding = new RectOffset(6, 6, 2, 2)
                    };
                }
                return s_LabelBgStyle;
            }
        }

        private void OnSceneGUI()
        {
            RiverExtrude extrude = (RiverExtrude)target;
            if (extrude == null || extrude.IsBaked || extrude.IsPaintLocked || extrude.ActiveSpline == null)
                return;

            var spline = extrude.ActiveSpline;
            int knotCount = spline.Count;
            if (knotCount < 1)
                return;

            HashSet<int> selectedIndices = GetSelectedKnotIndices(extrude);
            if (selectedIndices.Count == 0)
                return;

            GUIStyle labelStyle = LabelStyle;
            GUIStyle labelBgStyle = LabelBgStyle;

            // Draw width gizmos ONLY for selected knots
            foreach (int i in selectedIndices)
            {
                if (i < 0 || i >= knotCount)
                    continue;

                float normalizedT = knotCount == 1 ? 0f : spline.ConvertIndexUnit(i, PathIndexUnit.Knot, PathIndexUnit.Normalized);
                extrude.EvaluateFrame(normalizedT, out Unity.Mathematics.float3 fWorldPos, out Unity.Mathematics.float3 fFwd, out Unity.Mathematics.float3 fUp, out Unity.Mathematics.float3 fRight);

                Vector3 knotWorldPos = fWorldPos;
                Vector3 rightDir = ((Vector3)fRight).normalized;
                Vector3 upDir = ((Vector3)fUp).normalized;

                float baseWidth = extrude.BaseWidth;
                float knotMult = extrude.GetKnotWidthMultiplier(i);
                float knotWidth = Mathf.Max(0.01f, baseWidth * knotMult);
                float halfWidth = knotWidth * 0.5f;

                Vector3 leftEdge = knotWorldPos - rightDir * halfWidth;
                Vector3 rightEdge = knotWorldPos + rightDir * halfWidth;

                // Draw SELECTED knot width gizmo bar
                Handles.color = new Color(0f, 1f, 1f, 0.95f);
                Handles.DrawLine(leftEdge, rightEdge, 4f);

                // Draw reference circle at knot center
                Handles.color = new Color(1f, 1f, 0.2f, 0.8f);
                Handles.DrawWireDisc(knotWorldPos, upDir, HandleUtility.GetHandleSize(knotWorldPos) * 0.08f);

                // Interactive Slider Handles on Left and Right Edges
                float handleSize = HandleUtility.GetHandleSize(leftEdge) * 0.12f;

                EditorGUI.BeginChangeCheck();

                Handles.color = new Color(0.1f, 0.9f, 1f, 1f);
                Vector3 newRightEdge = Handles.Slider(rightEdge, rightDir, handleSize, Handles.DotHandleCap, 0.05f);

                Handles.color = new Color(0.1f, 0.9f, 1f, 1f);
                Vector3 newLeftEdge = Handles.Slider(leftEdge, -rightDir, handleSize, Handles.DotHandleCap, 0.05f);

                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RegisterCompleteObjectUndo(extrude, "Change Knot Width");

                    float distRight = Vector3.Dot(newRightEdge - knotWorldPos, rightDir);
                    float distLeft = Vector3.Dot(knotWorldPos - newLeftEdge, rightDir);

                    float newHalfWidth = halfWidth;
                    if (Mathf.Abs(distRight - halfWidth) > 0.001f)
                    {
                        newHalfWidth = Mathf.Max(0.05f, distRight);
                    }
                    else if (Mathf.Abs(distLeft - halfWidth) > 0.001f)
                    {
                        newHalfWidth = Mathf.Max(0.05f, distLeft);
                    }

                    float newWidth = newHalfWidth * 2f;
                    float newMultiplier = baseWidth > 0.0001f ? newWidth / baseWidth : 1f;

                    extrude.SetKnotWidthMultiplier(i, newMultiplier);
                    EditorUtility.SetDirty(extrude);
                }

                // Floating text label displaying Knot Width details
                Vector3 labelPos = knotWorldPos + upDir * (HandleUtility.GetHandleSize(knotWorldPos) * 0.35f);
                Handles.BeginGUI();
                Vector2 guiPoint = HandleUtility.WorldToGUIPoint(labelPos);
                string text = $"Knot #{i}\nWidth: {knotWidth:F2}m";
                GUIContent content = new GUIContent(text);
                Vector2 size = labelStyle.CalcSize(content);

                Rect labelRect = new Rect(guiPoint.x - size.x * 0.5f - 6, guiPoint.y - size.y * 0.5f - 4, size.x + 12, size.y + 8);
                Color prevBg = GUI.backgroundColor;
                GUI.backgroundColor = new Color(0.05f, 0.15f, 0.25f, 0.85f);
                GUI.Box(labelRect, GUIContent.none, labelBgStyle);
                GUI.backgroundColor = prevBg;

                GUI.Label(new Rect(guiPoint.x - size.x * 0.5f, guiPoint.y - size.y * 0.5f, size.x, size.y), content, labelStyle);
                Handles.EndGUI();
            }
        }

        // Rebuilds the river and returns its mesh, or shows a dialog and returns false if there is
        // nothing worth baking (no spline, fewer than 2 knots, or an empty mesh).
        private static bool TryGetBakeableMesh(RiverExtrude extrude, out Mesh mesh)
        {
            mesh = null;

            if (extrude.IsPaintLocked)
            {
                EditorUtility.DisplayDialog("Bake Mesh Error", "A Vertex Color Painter is attached. Reset or export it first, then bake.", "OK");
                return false;
            }

            extrude.Rebuild();
            mesh = extrude.GeneratedMesh;

            if (mesh == null || mesh.vertexCount == 0 || mesh.subMeshCount == 0 || mesh.GetIndexCount(0) == 0)
            {
                EditorUtility.DisplayDialog("Bake Mesh Error", "The river has no mesh to bake. Check that the Spline Container is assigned and its spline has at least 2 knots.", "OK");
                mesh = null;
                return false;
            }

            return true;
        }

        private static void BakeToAsset(RiverExtrude extrude)
        {
            if (!TryGetBakeableMesh(extrude, out Mesh sourceMesh))
                return;

            string defaultName = extrude.gameObject.name + "_RiverMesh";
            string path = EditorUtility.SaveFilePanelInProject("Save Mesh Asset", defaultName, "asset", "Please enter a file name to save the mesh to");
            if (string.IsNullOrEmpty(path))
                return;

            Mesh meshToSave = Instantiate(sourceMesh);
            meshToSave.name = Path.GetFileNameWithoutExtension(path);
            meshToSave.hideFlags = HideFlags.None;

            // One undo step for the whole bake, including the new asset.
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Bake River to Asset");
            int undoGroup = Undo.GetCurrentGroup();

            AssetDatabase.CreateAsset(meshToSave, path);
            Undo.RegisterCreatedObjectUndo(meshToSave, "Bake to Asset");
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            // Load the saved asset reference
            Mesh savedMeshAsset = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (savedMeshAsset == null)
            {
                EditorUtility.DisplayDialog("Bake Mesh Error", "Failed to load the saved mesh asset.", "OK");
                return;
            }

            Undo.RegisterCompleteObjectUndo(extrude, "Bake to Asset");

            // Turn off spline (SplineContainer on same GameObject)
            var splineContainer = extrude.GetComponent<UnityEngine.Splines.SplineContainer>();
            if (splineContainer != null)
            {
                Undo.RegisterCompleteObjectUndo(splineContainer, "Disable SplineContainer");
                splineContainer.enabled = false;
                EditorUtility.SetDirty(splineContainer);
            }

            extrude.BakedMesh = savedMeshAsset;
            extrude.IsBaked = true;

            // Apply to MeshFilter & Collider
            var filter = extrude.GetComponent<MeshFilter>();
            if (filter != null)
            {
                Undo.RecordObject(filter, "Assign Baked Mesh");
                filter.sharedMesh = savedMeshAsset;
            }

            if (extrude.GetComponent<MeshCollider>() != null && extrude.UpdateMeshCollider)
            {
                var collider = extrude.GetComponent<MeshCollider>();
                Undo.RecordObject(collider, "Assign Baked Mesh Collider");
                collider.sharedMesh = savedMeshAsset;
            }

            EditorUtility.SetDirty(extrude);
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(extrude.gameObject.scene);
            Undo.CollapseUndoOperations(undoGroup);

            EditorUtility.DisplayDialog("Bake Mesh Success", $"Mesh successfully saved to:\n{path}\n\nThe RiverExtrude component is now locked in baked mode.", "OK");
        }

        private static void ReleaseBake(RiverExtrude extrude)
        {
            Undo.RegisterCompleteObjectUndo(extrude, "Release Bake");

            // Re-enable SplineContainer on same GameObject if it exists
            var splineContainer = extrude.GetComponent<UnityEngine.Splines.SplineContainer>();
            if (splineContainer != null)
            {
                Undo.RegisterCompleteObjectUndo(splineContainer, "Enable SplineContainer");
                splineContainer.enabled = true;
                EditorUtility.SetDirty(splineContainer);
            }

            extrude.IsBaked = false;
            extrude.BakedMesh = null;

            // Force a rebuild to recreate the procedural mesh
            extrude.Rebuild();

            EditorUtility.SetDirty(extrude);
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(extrude.gameObject.scene);
        }

        private static void BakeToOBJ(RiverExtrude extrude)
        {
            if (!TryGetBakeableMesh(extrude, out Mesh sourceMesh))
                return;

            string defaultName = extrude.gameObject.name + "_RiverMesh";
            string path = EditorUtility.SaveFilePanel("Save OBJ File", "Assets", defaultName, "obj");
            if (string.IsNullOrEmpty(path))
                return;

            try
            {
                string objText = MeshToObjString(sourceMesh);
                File.WriteAllText(path, objText);

                // If the path is within the project directory, refresh the database.
                string absoluteDataPath = Path.GetFullPath(Application.dataPath);
                string absolutePath = Path.GetFullPath(path);
                if (absolutePath.StartsWith(absoluteDataPath, System.StringComparison.OrdinalIgnoreCase))
                {
                    AssetDatabase.Refresh();
                }

                EditorUtility.DisplayDialog("Bake OBJ Success", $"Mesh successfully exported to OBJ at:\n{path}", "OK");
            }
            catch (System.Exception ex)
            {
                EditorUtility.DisplayDialog("Bake OBJ Error", $"Failed to export OBJ:\n{ex.Message}", "OK");
            }
        }

        private static string MeshToObjString(Mesh mesh)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# River Extrude Mesh OBJ Export");
            sb.AppendLine($"# Vertices: {mesh.vertexCount}");
            sb.AppendLine($"# Triangles: {mesh.triangles.Length / 3}");
            sb.AppendLine();

            Vector3[] vertices = mesh.vertices;
            Vector3[] normals = mesh.normals;
            Vector2[] uvs = mesh.uv;

            // Vertices: Flip X for Unity (left-handed) to OBJ (right-handed) conversion.
            foreach (Vector3 v in vertices)
            {
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "v {0:F6} {1:F6} {2:F6}", -v.x, v.y, v.z));
            }
            sb.AppendLine();

            // Normals: Flip X to match vertices conversion.
            if (normals != null && normals.Length > 0)
            {
                foreach (Vector3 n in normals)
                {
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "vn {0:F6} {1:F6} {2:F6}", -n.x, n.y, n.z));
                }
                sb.AppendLine();
            }

            // UVs
            if (uvs != null && uvs.Length > 0)
            {
                foreach (Vector2 uv in uvs)
                {
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "vt {0:F6} {1:F6}", uv.x, uv.y));
                }
                sb.AppendLine();
            }

            // Faces: Flip winding order because of the X flip to maintain correct face orientation.
            int[] triangles = mesh.triangles;
            for (int i = 0; i < triangles.Length; i += 3)
            {
                int v1 = triangles[i] + 1;
                int v2 = triangles[i + 1] + 1;
                int v3 = triangles[i + 2] + 1;

                if (uvs != null && uvs.Length > 0 && normals != null && normals.Length > 0)
                {
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "f {0}/{0}/{0} {1}/{1}/{1} {2}/{2}/{2}", v3, v2, v1));
                }
                else if (uvs != null && uvs.Length > 0)
                {
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "f {0}/{0} {1}/{1} {2}/{2}", v3, v2, v1));
                }
                else if (normals != null && normals.Length > 0)
                {
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "f {0}//{0} {1}//{1} {2}//{2}", v3, v2, v1));
                }
                else
                {
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "f {0} {1} {2}", v3, v2, v1));
                }
            }

            return sb.ToString();
        }
    }
}
