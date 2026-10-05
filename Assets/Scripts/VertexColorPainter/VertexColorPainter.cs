using System.Collections.Generic;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace RiverTools
{
    [ExecuteAlways]
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    public class VertexColorPainter : MonoBehaviour
    {
        /// <summary>Vertex colour of unpainted vertices. Alpha 1 = no overlay.</summary>
        public static readonly Color DefaultVertexColor = new Color(0f, 0f, 0f, 1f);

        /// <summary>UV2 of unpainted vertices. W 0 = no reduction.</summary>
        public static readonly Vector4 DefaultUV2 = new Vector4(1f, 1f, 1f, 0f);

        [HideInInspector] [SerializeField] private Mesh m_OriginalMesh;
        [HideInInspector] [SerializeField] private Mesh m_CopyMesh;

        public Mesh OriginalMesh => m_OriginalMesh;
        public Mesh CopyMesh => m_CopyMesh;

        public void Initialize(Mesh original)
        {
            if (original == null) return;

            var filter = GetComponent<MeshFilter>();

            #if UNITY_EDITOR
            if (!Application.isPlaying)
                Undo.RecordObject(filter, "Initialize Vertex Painter");
            #endif

            m_OriginalMesh = original;

            // Duplicate original mesh to prevent mutating the source asset
            m_CopyMesh = Instantiate(original);
            m_CopyMesh.name = original.name + "_ColorPainted";

            #if UNITY_EDITOR
            if (!Application.isPlaying)
                Undo.RegisterCreatedObjectUndo(m_CopyMesh, "Initialize Vertex Painter");
            #endif

            // Initialize vertex colors array to the unpainted default if missing
            Color[] colors = m_CopyMesh.colors;
            if (colors == null || colors.Length != m_CopyMesh.vertexCount)
            {
                colors = new Color[m_CopyMesh.vertexCount];
                for (int i = 0; i < colors.Length; i++)
                {
                    colors[i] = DefaultVertexColor;
                }
                m_CopyMesh.colors = colors;
            }

            // Initialize UV2 (channel 1) as Vector4 list if missing or incorrect length
            List<Vector4> uv2 = new List<Vector4>();
            m_CopyMesh.GetUVs(1, uv2);
            if (uv2 == null || uv2.Count != m_CopyMesh.vertexCount)
            {
                uv2 = new List<Vector4>(m_CopyMesh.vertexCount);
                for (int i = 0; i < m_CopyMesh.vertexCount; i++)
                {
                    uv2.Add(DefaultUV2);
                }
                m_CopyMesh.SetUVs(1, uv2);
            }

            filter.sharedMesh = m_CopyMesh;
        }

        public void ResetToOriginal()
        {
            var filter = GetComponent<MeshFilter>();

            #if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                // Undoable. The painted copy is left alive on purpose, so Undo can bring the painting back.
                if (m_OriginalMesh != null)
                {
                    Undo.RecordObject(filter, "Reset Painted Mesh");
                    filter.sharedMesh = m_OriginalMesh;
                }
                Undo.DestroyObjectImmediate(this);
                return;
            }
            #endif

            if (m_OriginalMesh != null)
            {
                filter.sharedMesh = m_OriginalMesh;
            }
            if (m_CopyMesh != null)
            {
                Destroy(m_CopyMesh);
            }
            Destroy(this);
        }

        public void ExportMesh(string savePath)
        {
#if UNITY_EDITOR
            if (m_CopyMesh == null) return;

            // Save copy mesh as an Asset in the project
            AssetDatabase.CreateAsset(m_CopyMesh, savePath);
            AssetDatabase.SaveAssets();

            // Update MeshFilter to reference the newly saved Asset mesh
            GetComponent<MeshFilter>().sharedMesh = m_CopyMesh;

            // Clean up the painting helper component since baking is finished
            if (Application.isPlaying)
                Destroy(this);
            else
                DestroyImmediate(this);
#endif
        }
    }
}
