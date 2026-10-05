using UnityEngine;
using UnityEngine.Splines;
using Unity.Mathematics;
using System.Collections.Generic;

namespace RiverTools
{
    public enum RiverOrientationMode
    {
        KeepLevel = 0,
        SplineKnotRotation = 1
    }

    /// <summary>
    /// Drop-in replacement for SplineExtrude, purpose-built for flat, variable-width
    /// river ribbons. Unlike SplineExtrude / IExtrudeShape, U is derived from actual
    /// world-space width at each ring, so a tiling texture never stretches as the
    /// river gets wider or narrower - only TexelsPerUnit controls tile density.
    ///
    /// Tested against com.unity.splines 2.8.4.
    /// </summary>
    [ExecuteAlways]
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    [AddComponentMenu("Splines/River Extrude")]
    public class RiverExtrude : MonoBehaviour
    {
        [Header("Source")]
        [SerializeField] SplineContainer m_Container;

        [Tooltip("Which spline of the container the river follows (0 = first). A container can hold several splines, but one RiverExtrude builds one river from one spline.")]
        [SerializeField, Min(0)] int m_SplineIndex = 0;

        [Header("Orientation")]
        [Tooltip("KeepLevel forces the river surface cross-section to stay flat and level (no banking/tilt along curves). SplineKnotRotation follows Unity Spline knot roll angles.")]
        [SerializeField] RiverOrientationMode m_OrientationMode = RiverOrientationMode.KeepLevel;

        [Header("Shape")]
        [Tooltip("Flat width in world units, used everywhere a knot's multiplier is 1.")]
        [SerializeField, Min(0f)] float m_BaseWidth = 4f;

        [Tooltip("One multiplier per knot, in knot order (auto-resized to match the spline). 1 = BaseWidth at that knot, 0.5 = half width, 2 = double width. Values are linearly interpolated between knots.")]
        [SerializeField] List<float> m_KnotWidthMultipliers = new List<float>();

        [Header("Mesh Density")]
        [Tooltip("Target size of each quad face in world units. Automatically calculates longitudinal steps and lateral columns to keep quads square across variable river widths.")]
        [SerializeField, Min(0.05f)] float m_TargetQuadSize = 5f;

        [Header("UVs / Tiling")]
        [Tooltip("World units covered by one texture tile across the width (U axis). Width-correct: no stretching as river width changes.")]
        [SerializeField, Min(0.01f)] float m_UTexelSize = 1f;

        [Tooltip("World units covered by one texture tile along the flow direction (V axis).")]
        [SerializeField, Min(0.01f)] float m_VTexelSize = 1f;

        [Header("Update")]
        [SerializeField] bool m_RebuildOnSplineChange = true;
        [SerializeField] bool m_RebuildEveryFrame = false;

        [Header("Collider (optional)")]
        [SerializeField] bool m_UpdateMeshCollider = false;

        [HideInInspector] [SerializeField] bool m_IsBaked = false;
        [HideInInspector] [SerializeField] Mesh m_BakedMesh = null;

        Mesh m_Mesh;
        bool m_RebuildRequested = true;
        bool m_WasPaintLocked;

        public Mesh GeneratedMesh => m_Mesh;

        public bool IsBaked
        {
            get => m_IsBaked;
            set => m_IsBaked = value;
        }

        public Mesh BakedMesh
        {
            get => m_BakedMesh;
            set => m_BakedMesh = value;
        }

        public bool UpdateMeshCollider
        {
            get => m_UpdateMeshCollider;
            set => m_UpdateMeshCollider = value;
        }

        public SplineContainer Container
        {
            get => m_Container;
            set { m_Container = value; m_RebuildRequested = true; }
        }

        public int SplineIndex
        {
            get => m_SplineIndex;
            set { m_SplineIndex = Mathf.Max(0, value); m_RebuildRequested = true; }
        }

        /// <summary>
        /// The spline of the container this river follows, or null if there is none.
        /// The index is clamped, so a stale value never points past the end of the container.
        /// </summary>
        public Spline ActiveSpline
        {
            get
            {
                if (m_Container == null) return null;
                var splines = m_Container.Splines;
                if (splines == null || splines.Count == 0) return null;
                return splines[ActiveSplineIndex];
            }
        }

        int ActiveSplineIndex
        {
            get
            {
                int count = m_Container != null && m_Container.Splines != null ? m_Container.Splines.Count : 0;
                return Mathf.Clamp(m_SplineIndex, 0, Mathf.Max(0, count - 1));
            }
        }

        /// <summary>
        /// True while a VertexColorPainter is attached and showing its painted mesh copy. The river then
        /// stays frozen: it won't swap the mesh, rebuild, or reset the painted colours and UV2.
        /// </summary>
        public bool IsPaintLocked => TryGetComponent<VertexColorPainter>(out var painter) && painter.CopyMesh != null;

        public RiverOrientationMode OrientationMode
        {
            get => m_OrientationMode;
            set { m_OrientationMode = value; m_RebuildRequested = true; }
        }

        public float BaseWidth
        {
            get => m_BaseWidth;
            set { m_BaseWidth = Mathf.Max(0f, value); m_RebuildRequested = true; }
        }

        /// <summary>
        /// Gets the width multiplier for a specific knot (0 = first knot).
        /// Returns 1f if index is out of range.
        /// </summary>
        public float GetKnotWidthMultiplier(int knotIndex)
        {
            if (m_KnotWidthMultipliers == null || knotIndex < 0 || knotIndex >= m_KnotWidthMultipliers.Count)
                return 1f;
            return m_KnotWidthMultipliers[knotIndex];
        }

        /// <summary>
        /// Sets the width multiplier for a specific knot (0 = first knot). Resizes the
        /// list if needed. 1 = BaseWidth, 0.5 = half width at that knot, etc.
        /// </summary>
        public void SetKnotWidthMultiplier(int knotIndex, float multiplier)
        {
            EnsureKnotWidthListSize(knotIndex + 1);
            m_KnotWidthMultipliers[knotIndex] = Mathf.Max(0f, multiplier);
            m_RebuildRequested = true;
        }

        void EnsureKnotWidthListSize(int count)
        {
            while (m_KnotWidthMultipliers.Count < count)
                m_KnotWidthMultipliers.Add(1f);
        }

        public float TargetQuadSize
        {
            get => m_TargetQuadSize;
            set { m_TargetQuadSize = Mathf.Max(0.05f, value); m_RebuildRequested = true; }
        }

        public float UTexelSize
        {
            get => m_UTexelSize;
            set { m_UTexelSize = Mathf.Max(0.01f, value); m_RebuildRequested = true; }
        }

        public float VTexelSize
        {
            get => m_VTexelSize;
            set { m_VTexelSize = Mathf.Max(0.01f, value); m_RebuildRequested = true; }
        }

        void OnEnable()
        {
            EnsureMeshExists();
            Spline.Changed += OnSplineChanged;
            m_RebuildRequested = true;
        }

        void OnDisable()
        {
            Spline.Changed -= OnSplineChanged;
        }

        void OnDestroy()
        {
            // The generated mesh is DontSave and owned by this component, so free it with the component.
            if (m_Mesh != null)
            {
                if (Application.isPlaying) Destroy(m_Mesh);
                else DestroyImmediate(m_Mesh);
                m_Mesh = null;
            }
        }

        /// <summary>
        /// Raised whenever this river extrude instance is modified or rebuilt.
        /// </summary>
        public event System.Action<RiverExtrude> OnRiverChanged;

        /// <summary>
        /// Global event raised whenever ANY RiverExtrude instance in the scene is modified or rebuilt.
        /// </summary>
        public static event System.Action<RiverExtrude> OnAnyRiverChanged;

        [SerializeField]
        private UnityEngine.Events.UnityEvent<RiverExtrude> m_OnRiverChanged = new UnityEngine.Events.UnityEvent<RiverExtrude>();

        /// <summary>
        /// UnityEvent exposed for Inspector binding or code subscription.
        /// </summary>
        public UnityEngine.Events.UnityEvent<RiverExtrude> onRiverChanged => m_OnRiverChanged;

        void OnValidate()
        {
            m_BaseWidth = Mathf.Max(0f, m_BaseWidth);
            for (int i = 0; i < m_KnotWidthMultipliers.Count; i++)
                m_KnotWidthMultipliers[i] = Mathf.Max(0f, m_KnotWidthMultipliers[i]);
            m_TargetQuadSize = Mathf.Max(0.05f, m_TargetQuadSize);
            m_UTexelSize = Mathf.Max(0.01f, m_UTexelSize);
            m_VTexelSize = Mathf.Max(0.01f, m_VTexelSize);
            m_SplineIndex = Mathf.Max(0, m_SplineIndex);
            // Rebuild() notifies once it has run. Calling NotifyListeners() here would SendMessage
            // from OnValidate, which Unity forbids.
            m_RebuildRequested = true;
        }

        /// <summary>
        /// Broadcasts an update signal to C# event subscribers, UnityEvents, and attached components without hard dependencies.
        /// </summary>
        public void NotifyListeners()
        {
            OnRiverChanged?.Invoke(this);
            OnAnyRiverChanged?.Invoke(this);
            m_OnRiverChanged?.Invoke(this);

            // Broadcast message to attached components on the same GameObject
            SendMessage("OnRiverChanged", this, SendMessageOptions.DontRequireReceiver);
        }

        [System.Obsolete("Use NotifyListeners() or OnRiverChanged event instead.")]
        public void NotifyCarver() => NotifyListeners();

        void OnSplineChanged(Spline spline, int knotIndex, SplineModification modification)
        {
            // Only react to the spline this river follows.
            if (m_Container == null || spline != ActiveSpline)
                return;

            // Widths are stored per knot index, so adding or removing a knot must shift them with it.
            // The count check makes this a no-op when the list was already out of step.
            if (modification == SplineModification.KnotInserted && m_KnotWidthMultipliers.Count == spline.Count - 1)
                InsertKnotWidth(knotIndex);
            else if (modification == SplineModification.KnotRemoved && m_KnotWidthMultipliers.Count == spline.Count + 1)
                RemoveKnotWidth(knotIndex);

            if (m_RebuildOnSplineChange)
                m_RebuildRequested = true;
        }

        // New knots start at the width of their neighbours, so inserting one doesn't pinch the river.
        void InsertKnotWidth(int knotIndex)
        {
            #if UNITY_EDITOR
            UnityEditor.Undo.RecordObject(this, "Insert Knot Width");
            #endif

            int index = Mathf.Clamp(knotIndex, 0, m_KnotWidthMultipliers.Count);
            float prev = index > 0 ? m_KnotWidthMultipliers[index - 1]
                                   : (m_KnotWidthMultipliers.Count > 0 ? m_KnotWidthMultipliers[0] : 1f);
            float next = index < m_KnotWidthMultipliers.Count ? m_KnotWidthMultipliers[index] : prev;
            m_KnotWidthMultipliers.Insert(index, (prev + next) * 0.5f);
        }

        void RemoveKnotWidth(int knotIndex)
        {
            if (knotIndex < 0 || knotIndex >= m_KnotWidthMultipliers.Count)
                return;

            #if UNITY_EDITOR
            UnityEditor.Undo.RecordObject(this, "Remove Knot Width");
            #endif

            m_KnotWidthMultipliers.RemoveAt(knotIndex);
        }

        void Update()
        {
            // A vertex painter owns the mesh while it is attached. Stay out of its way, and pick the
            // river back up when it goes.
            bool paintLocked = IsPaintLocked;
            if (paintLocked != m_WasPaintLocked)
            {
                m_WasPaintLocked = paintLocked;
                if (!paintLocked) ResumeAfterPainter();
            }
            if (paintLocked)
                return;

            // RebuildEveryFrame keeps the mesh fresh without announcing a change every frame.
            // Listeners are only notified for a real change (m_RebuildRequested).
            bool changed = m_RebuildRequested;
            if (changed || m_RebuildEveryFrame)
            {
                Rebuild(changed);
                m_RebuildRequested = false;
            }
        }

        void ResumeAfterPainter()
        {
            #if UNITY_EDITOR
            // If the painter exported its mesh to an asset, keep that mesh instead of overwriting it:
            // adopt it as the baked mesh. (Release Bake in the inspector brings the procedural river back.)
            var filter = GetComponent<MeshFilter>();
            if (!m_IsBaked && filter != null && filter.sharedMesh != null && filter.sharedMesh != m_Mesh
                && UnityEditor.EditorUtility.IsPersistent(filter.sharedMesh))
            {
                m_BakedMesh = filter.sharedMesh;
                m_IsBaked = true;
            }
            #endif

            m_RebuildRequested = true;
        }

        /// <summary>
        /// Evaluates world position and frame vectors (forward, up, right) at normalized spline position t [0, 1].
        /// Respects OrientationMode to guarantee a level surface when configured.
        /// </summary>
        public void EvaluateFrame(float t, out float3 worldPos, out float3 fwd, out float3 up, out float3 right)
        {
            if (ActiveSpline == null)
            {
                worldPos = transform.position;
                fwd = transform.forward;
                up = transform.up;
                right = transform.right;
                return;
            }

            m_Container.Evaluate(ActiveSplineIndex, t, out worldPos, out float3 tangent, out float3 splineUp);
            fwd = math.normalizesafe(tangent, new float3(0, 0, 1));

            if (m_OrientationMode == RiverOrientationMode.KeepLevel)
            {
                // Orthogonal to World Up (0,1,0) and forward tangent -> cross-section is strictly horizontal in XZ plane
                float3 worldUpRef = new float3(0, 1, 0);
                right = math.normalizesafe(math.cross(worldUpRef, fwd), new float3(1, 0, 0));
                up = math.normalizesafe(math.cross(fwd, right), new float3(0, 1, 0));
            }
            else
            {
                // Follow Unity Spline knot frame evaluation
                up = math.normalizesafe(splineUp, new float3(0, 1, 0));
                right = math.normalizesafe(math.cross(up, fwd), new float3(1, 0, 0));
            }
        }

        /// <summary>
        /// Resets/aligns all knot rotations in the SplineContainer to be level with upright horizon orientation.
        /// </summary>
        public void AlignKnotRotationsLevel()
        {
            var spline = ActiveSpline;
            if (spline == null)
                return;

            int count = spline.Count;
            if (count == 0) return;

            for (int i = 0; i < count; i++)
            {
                var knot = spline[i];
                float3 tangent = math.mul(knot.Rotation, new float3(0, 0, 1));
                float3 fwd = math.normalizesafe(tangent, new float3(0, 0, 1));
                if (math.lengthsq(fwd) < 0.001f)
                    fwd = new float3(0, 0, 1);

                quaternion flatRot = quaternion.LookRotationSafe(fwd, new float3(0, 1, 0));
                knot.Rotation = flatRot;
                spline[i] = knot;
            }

            m_RebuildRequested = true;
        }

        /// <summary>
        /// Evaluates the actual world width of the river at normalized spline position t [0, 1].
        /// </summary>
        public float GetEvaluatedWidthAt(float normalizedT)
        {
            var spline = ActiveSpline;
            if (spline == null)
                return m_BaseWidth;

            float mult = EvaluateKnotWidthMultiplier(spline, normalizedT, spline.Count);
            return Mathf.Max(0f, m_BaseWidth * mult);
        }

        /// <summary>
        /// Converts a normalized spline t into a fractional knot index, then linearly
        /// interpolates between the two surrounding entries in m_KnotWidthMultipliers.
        /// </summary>
        public float EvaluateKnotWidthMultiplier(Spline spline, float normalizedT, int knotCount)
        {
            if (knotCount <= 0 || m_KnotWidthMultipliers == null || m_KnotWidthMultipliers.Count == 0)
                return 1f;
            if (knotCount == 1)
                return m_KnotWidthMultipliers[0];

            EnsureKnotWidthListSize(knotCount);

            float knotT = spline.ConvertIndexUnit(normalizedT, PathIndexUnit.Normalized, PathIndexUnit.Knot);
            int i0 = Mathf.FloorToInt(knotT);
            float frac = knotT - i0;
            int i1 = i0 + 1;

            if (spline.Closed)
            {
                i0 = ((i0 % knotCount) + knotCount) % knotCount;
                i1 = ((i1 % knotCount) + knotCount) % knotCount;
            }
            else
            {
                i0 = Mathf.Clamp(i0, 0, knotCount - 1);
                i1 = Mathf.Clamp(i1, 0, knotCount - 1);
            }

            return Mathf.Lerp(m_KnotWidthMultipliers[i0], m_KnotWidthMultipliers[i1], frac);
        }

        void EnsureMeshExists()
        {
            if (IsPaintLocked)
                return;

            var filter = GetComponent<MeshFilter>();
            if (m_IsBaked)
            {
                if (m_BakedMesh != null && filter != null)
                {
                    if (filter.sharedMesh != m_BakedMesh)
                        filter.sharedMesh = m_BakedMesh;
                }
                return;
            }

            if (m_Mesh == null)
            {
                m_Mesh = new Mesh { name = "River Mesh" };
                m_Mesh.hideFlags = HideFlags.DontSave;
            }

            if (filter != null && filter.sharedMesh != m_Mesh)
                filter.sharedMesh = m_Mesh;
        }

        /// <summary>
        /// Rebuild the river mesh immediately. Safe to call manually (e.g. from an
        /// editor tool or after procedurally changing the spline/width curve).
        /// </summary>
        public void Rebuild() => Rebuild(true);

        /// <summary>
        /// Rebuild the river mesh. notify = false skips the change notification (used for the
        /// per-frame rebuild, where nothing actually changed).
        /// </summary>
        public void Rebuild(bool notify)
        {
            if (IsPaintLocked)
                return;

            if (m_IsBaked)
            {
                EnsureMeshExists();
                if (m_UpdateMeshCollider && TryGetComponent<MeshCollider>(out var bakedCollider) && m_BakedMesh != null)
                {
                    if (bakedCollider.sharedMesh != m_BakedMesh)
                        bakedCollider.sharedMesh = m_BakedMesh;
                }
                return;
            }

            var spline = ActiveSpline;
            if (spline == null || spline.Count < 2)
                return;

            EnsureMeshExists();

            // World-space length (accounts for this transform's scale/rotation).
            float length = m_Container.CalculateLength(ActiveSplineIndex);
            if (length <= 0f)
                return;

            float targetSize = Mathf.Max(0.05f, m_TargetQuadSize);
            int steps = Mathf.Clamp(Mathf.RoundToInt(length / targetSize), 1, 10000);
            float segLength = length / steps;
            int knotCount = spline.Count;

            EnsureKnotWidthListSize(knotCount);

            // Sample width along spline to compute average river width across variable knots
            float totalWidth = 0f;
            for (int i = 0; i <= steps; i++)
            {
                float sampleT = i / (float)steps;
                float wMult = EvaluateKnotWidthMultiplier(spline, sampleT, knotCount);
                totalWidth += Mathf.Max(0f, m_BaseWidth * wMult);
            }
            float avgWidth = totalWidth / (steps + 1);

            // Determine columns required to keep lateral width per quad approximately equal to segLength (square aspect ratio)
            int cols = Mathf.Clamp(Mathf.RoundToInt(avgWidth / segLength) + 1, 2, 256);

            int vertCount = (steps + 1) * cols;
            var vertices = new List<Vector3>(vertCount);
            var normals = new List<Vector3>(vertCount);
            var uvs = new List<Vector2>(vertCount);
            var tris = new List<int>(steps * (cols - 1) * 6);

            float3 prevWorldPos = default;
            float distanceSoFar = 0f;

            float vTexelSize = m_VTexelSize;
            if (spline.Closed)
            {
                float totalV = length / m_VTexelSize;
                float roundedV = Mathf.Round(totalV);
                if (roundedV < 1f) roundedV = 1f;
                vTexelSize = length / roundedV;
            }

            for (int i = 0; i <= steps; i++)
            {
                float t = i / (float)steps;

                EvaluateFrame(t, out float3 worldPos, out float3 fwd, out float3 up, out float3 right);

                if (i > 0)
                    distanceSoFar += math.distance(worldPos, prevWorldPos);
                prevWorldPos = worldPos;

                // Interpolate the width multiplier between the two nearest knots.
                float widthMultiplier = EvaluateKnotWidthMultiplier(spline, t, knotCount);
                float width = Mathf.Max(0f, m_BaseWidth * widthMultiplier);
                float v = distanceSoFar / vTexelSize;

                for (int c = 0; c < cols; c++)
                {
                    float frac = cols == 1 ? 0.5f : c / (float)(cols - 1); // 0 = left edge, 1 = right edge
                    float lateralOffset = (frac - 0.5f) * width;

                    float3 worldVert = worldPos + right * lateralOffset;

                    // Convert back to local space since the mesh lives under this transform.
                    Vector3 localVert = transform.InverseTransformPoint(worldVert);
                    vertices.Add(localVert);

                    Vector3 localNormal = transform.InverseTransformDirection(up);
                    normals.Add(localNormal.normalized);

                    // U is driven by actual world distance from the left edge, so texel
                    // density stays constant regardless of how wide the river gets.
                    float u = (frac * width) / m_UTexelSize;
                    uvs.Add(new Vector2(u, v));
                }
            }

            for (int i = 0; i < steps; i++)
            {
                int rowA = i * cols;
                int rowB = (i + 1) * cols;

                for (int c = 0; c < cols - 1; c++)
                {
                    int a = rowA + c;
                    int b = rowA + c + 1;
                    int cIdx = rowB + c;
                    int d = rowB + c + 1;

                    // Wind so the face points along +up (matches upVector from the spline).
                    tris.Add(a); tris.Add(cIdx); tris.Add(b);
                    tris.Add(b); tris.Add(cIdx); tris.Add(d);
                }
            }

            m_Mesh.Clear();
            m_Mesh.indexFormat = (vertCount > 65535) 
                ? UnityEngine.Rendering.IndexFormat.UInt32 
                : UnityEngine.Rendering.IndexFormat.UInt16;
            m_Mesh.SetVertices(vertices);
            m_Mesh.SetNormals(normals);
            m_Mesh.SetUVs(0, uvs);

            // Initialize vertex colors to clear black with 1.0 alpha (no overlay)
            Color[] colors = new Color[vertices.Count];
            for (int k = 0; k < colors.Length; k++)
            {
                colors[k] = new Color(0f, 0f, 0f, 1f);
            }
            m_Mesh.colors = colors;

            // Initialize UV2 (channel 1) with Vector4 values (1, 1, 1, 0)
            List<Vector4> uv2 = new List<Vector4>(vertices.Count);
            for (int k = 0; k < vertices.Count; k++)
            {
                uv2.Add(new Vector4(1f, 1f, 1f, 0f));
            }
            m_Mesh.SetUVs(1, uv2);

            m_Mesh.SetTriangles(tris, 0);
            m_Mesh.RecalculateBounds();
            m_Mesh.RecalculateTangents();

            if (m_UpdateMeshCollider && TryGetComponent<MeshCollider>(out var collider))
                collider.sharedMesh = m_Mesh;

            if (notify)
                NotifyListeners();
        }
    }
}