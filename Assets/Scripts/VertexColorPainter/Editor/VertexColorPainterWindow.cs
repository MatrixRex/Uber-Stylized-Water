using UnityEngine;
using UnityEditor;
using UnityEngine.UIElements;
using UnityEditor.UIElements;
using System.Collections.Generic;

namespace RiverTools
{
    public class VertexColorPainterWindow : EditorWindow
    {
        [MenuItem("UWa/Vertex Color Painter")]
        public static void ShowWindow()
        {
            GetWindow<VertexColorPainterWindow>("Vertex Painter");
        }

        /// <summary>Re-evaluates the selection in every open painter window (e.g. after Reset Mesh).</summary>
        public static void RefreshOpenWindows()
        {
            foreach (var window in Resources.FindObjectsOfTypeAll<VertexColorPainterWindow>())
            {
                window.OnSelectionChanged();
            }
        }

        private enum PaintTool
        {
            Select,
            Paint,
            Erase
        }

        private enum PaintSubTool
        {
            ColorAndAlpha,
            OnlyAlpha
        }

        private PaintTool m_ActiveTool = PaintTool.Select;
        private PaintSubTool m_ActiveSubTool = PaintSubTool.ColorAndAlpha;

        private float m_BrushSize = 1.0f;
        private float m_BrushStrength = 0.5f;
        private bool m_SmoothFalloff = true;
        private Color m_BrushColor = Color.red;
        private float m_BrushAlpha = 1.0f;

        private VertexColorPainter m_ActivePainter;
        private Vector3 m_HitPointWorld;
        private Vector3 m_HitNormalWorld;
        private bool m_HasHit = false;

        private Tool m_LastActiveTool = Tool.Move;

        // Geometry is cached per mesh (it doesn't change while painting), and the colour / UV2
        // buffers are reused, so painting doesn't allocate per mouse event.
        private Mesh m_CachedMesh;
        private Vector3[] m_CachedVertices;
        private int[] m_CachedTriangles;
        private readonly List<Color> m_ColorBuffer = new List<Color>();
        private readonly List<Vector4> m_UVBuffer = new List<Vector4>();
        private double m_LastPaintTime;

        // UI Panels
        private VisualElement m_NoSelectionPanel;
        private VisualElement m_InitPanel;
        private VisualElement m_BrushPanel;

        // Controls
        private Button m_SelectBtn;
        private Button m_PaintBtn;
        private Button m_EraseBtn;

        private VisualElement m_SubToolContainer;
        private Button m_SubColorBtn;
        private Button m_SubAlphaBtn;

        private VisualElement m_BrushSettingsContainer;
        private Slider m_SizeSlider;
        private Slider m_StrengthSlider;
        private Toggle m_FalloffToggle;
        private ColorField m_ColorField;
        private Slider m_AlphaSlider;

        // Collapsible Helpboxes
        private Foldout m_SelectHelpFoldout;
        private Foldout m_PaintHelpFoldout;
        private Foldout m_EraseHelpFoldout;

        private void OnEnable()
        {
            SceneView.duringSceneGui += OnSceneGUI;
            Selection.selectionChanged += OnSelectionChanged;
            Undo.undoRedoPerformed += OnSelectionChanged;
        }

        // The painter component can vanish without the selection changing (Reset Mesh, Undo, manual remove).
        private void OnHierarchyChange()
        {
            OnSelectionChanged();
        }

        private void OnDisable()
        {
            SceneView.duringSceneGui -= OnSceneGUI;
            Selection.selectionChanged -= OnSelectionChanged;
            Undo.undoRedoPerformed -= OnSelectionChanged;

            if (m_ActiveTool != PaintTool.Select)
            {
                Tools.current = m_LastActiveTool;
            }
        }

        public void CreateGUI()
        {
            VisualElement root = rootVisualElement;

            m_NoSelectionPanel = new VisualElement
            {
                style = {
                    paddingTop = 10,
                    paddingBottom = 10,
                    paddingLeft = 10,
                    paddingRight = 10
                }
            };
            m_NoSelectionPanel.Add(new Label("Please select a GameObject with a MeshFilter in the hierarchy.")
            {
                style = { whiteSpace = WhiteSpace.Normal }
            });
            root.Add(m_NoSelectionPanel);

            m_InitPanel = new VisualElement
            {
                style = {
                    paddingTop = 10,
                    paddingBottom = 10,
                    paddingLeft = 10,
                    paddingRight = 10
                }
            };
            m_InitPanel.Add(new Label("Selected object is ready for painting. Click 'Init Paint' to start.")
            {
                style = { whiteSpace = WhiteSpace.Normal, marginBottom = 10 }
            });
            m_InitPanel.Add(new Button(OnInitPaintClick) { text = "Init Paint" });
            root.Add(m_InitPanel);

            m_BrushPanel = new VisualElement
            {
                style = {
                    paddingTop = 10,
                    paddingBottom = 10,
                    paddingLeft = 10,
                    paddingRight = 10
                }
            };

            // --- Main Tools ---
            m_BrushPanel.Add(new Label("Vertex Painter Tool") { style = { unityFontStyleAndWeight = FontStyle.Bold, marginBottom = 5 } });

            var toolbarContainer = new VisualElement
            {
                style = {
                    flexDirection = FlexDirection.Row,
                    marginBottom = 15
                }
            };

            m_SelectBtn = new Button(() => SetActiveTool(PaintTool.Select))
            {
                text = "Select",
                style = {
                    flexGrow = 1.0f,
                    height = 25,
                    borderTopLeftRadius = 4,
                    borderBottomLeftRadius = 4,
                    borderTopRightRadius = 0,
                    borderBottomRightRadius = 0
                }
            };

            m_PaintBtn = new Button(() => SetActiveTool(PaintTool.Paint))
            {
                text = "Paint",
                style = {
                    flexGrow = 1.0f,
                    height = 25,
                    borderTopLeftRadius = 0,
                    borderBottomLeftRadius = 0,
                    borderTopRightRadius = 0,
                    borderBottomRightRadius = 0
                }
            };

            m_EraseBtn = new Button(() => SetActiveTool(PaintTool.Erase))
            {
                text = "Erase",
                style = {
                    flexGrow = 1.0f,
                    height = 25,
                    borderTopLeftRadius = 0,
                    borderBottomLeftRadius = 0,
                    borderTopRightRadius = 4,
                    borderBottomRightRadius = 4
                }
            };

            toolbarContainer.Add(m_SelectBtn);
            toolbarContainer.Add(m_PaintBtn);
            toolbarContainer.Add(m_EraseBtn);
            m_BrushPanel.Add(toolbarContainer);

            // --- Paint Sub-Tools ---
            m_SubToolContainer = new VisualElement { style = { marginBottom = 15 } };
            m_SubToolContainer.Add(new Label("Paint Sub-Tool") { style = { unityFontStyleAndWeight = FontStyle.Bold, marginBottom = 5 } });

            var subToolbar = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            m_SubColorBtn = new Button(() => SetActiveSubTool(PaintSubTool.ColorAndAlpha))
            {
                text = "Color + Alpha",
                style = {
                    flexGrow = 1.0f,
                    height = 22,
                    borderTopLeftRadius = 4,
                    borderBottomLeftRadius = 4,
                    borderTopRightRadius = 0,
                    borderBottomRightRadius = 0
                }
            };
            m_SubAlphaBtn = new Button(() => SetActiveSubTool(PaintSubTool.OnlyAlpha))
            {
                text = "Only Alpha",
                style = {
                    flexGrow = 1.0f,
                    height = 22,
                    borderTopLeftRadius = 0,
                    borderBottomLeftRadius = 0,
                    borderTopRightRadius = 4,
                    borderBottomRightRadius = 4
                }
            };
            subToolbar.Add(m_SubColorBtn);
            subToolbar.Add(m_SubAlphaBtn);
            m_SubToolContainer.Add(subToolbar);
            m_BrushPanel.Add(m_SubToolContainer);

            // --- Brush Settings ---
            m_BrushSettingsContainer = new VisualElement { style = { marginBottom = 15 } };
            m_BrushSettingsContainer.Add(new Label("Brush Settings") { style = { unityFontStyleAndWeight = FontStyle.Bold, marginBottom = 5 } });

            m_SizeSlider = new Slider("Brush Size", 0.1f, 10f) { value = m_BrushSize };
            m_SizeSlider.RegisterValueChangedCallback(evt => m_BrushSize = evt.newValue);
            m_BrushSettingsContainer.Add(m_SizeSlider);

            m_StrengthSlider = new Slider("Brush Strength", 0.01f, 1.0f) { value = m_BrushStrength };
            m_StrengthSlider.RegisterValueChangedCallback(evt => m_BrushStrength = evt.newValue);
            m_BrushSettingsContainer.Add(m_StrengthSlider);

            m_FalloffToggle = new Toggle("Smooth Falloff") { value = m_SmoothFalloff };
            m_FalloffToggle.RegisterValueChangedCallback(evt => m_SmoothFalloff = evt.newValue);
            m_BrushSettingsContainer.Add(m_FalloffToggle);

            m_ColorField = new ColorField("Brush Color (RGBA)") { value = m_BrushColor };
            m_ColorField.RegisterValueChangedCallback(evt => m_BrushColor = evt.newValue);
            m_BrushSettingsContainer.Add(m_ColorField);

            m_AlphaSlider = new Slider("Brush Alpha", 0.0f, 1.0f) { value = m_BrushAlpha };
            m_AlphaSlider.RegisterValueChangedCallback(evt => m_BrushAlpha = evt.newValue);
            m_BrushSettingsContainer.Add(m_AlphaSlider);

            m_BrushPanel.Add(m_BrushSettingsContainer);

            // --- Collapsible Helpboxes ---
            m_BrushPanel.Add(new Label("Help & Shortcuts") { style = { unityFontStyleAndWeight = FontStyle.Bold, marginBottom = 5 } });

            m_SelectHelpFoldout = new Foldout { text = "Select Mode Help", value = false };
            m_SelectHelpFoldout.Add(new Label("• Hides the brush gizmo.\n• Allows you to use Unity's default transform tools (Move, Rotate, Scale).\n• Safe mode for selection changes.")
            {
                style = { whiteSpace = WhiteSpace.Normal, paddingLeft = 10 }
            });
            m_BrushPanel.Add(m_SelectHelpFoldout);

            m_PaintHelpFoldout = new Foldout { text = "Paint Mode Help", value = false };
            m_PaintHelpFoldout.Add(new Label("• Drag left-mouse in Scene View to paint.\n• Sub-tools:\n  - Color + Alpha: Paints RGB color to vertex channels, and Color's Alpha to UV2.w.\n  - Only Alpha: Paints transparency values (Brush Alpha) directly to UV2.w.\n• Escape (Esc): Switched back to Select Mode.\n• Orbit (Alt + drag) & zoom are fully preserved.")
            {
                style = { whiteSpace = WhiteSpace.Normal, paddingLeft = 10 }
            });
            m_BrushPanel.Add(m_PaintHelpFoldout);

            m_EraseHelpFoldout = new Foldout { text = "Erase Mode Help", value = false };
            m_EraseHelpFoldout.Add(new Label("• Drag left-mouse in Scene View to erase.\n• Erases both painted colors (resets to transparent) and transparency multipliers (resets to 1.0) simultaneously.\n• Escape (Esc): Switched back to Select Mode.")
            {
                style = { whiteSpace = WhiteSpace.Normal, paddingLeft = 10 }
            });
            m_BrushPanel.Add(m_EraseHelpFoldout);

            root.Add(m_BrushPanel);

            UpdateToolStyles();
            OnSelectionChanged();
        }

        private void SetActiveTool(PaintTool tool)
        {
            m_ActiveTool = tool;

            if (m_ActiveTool == PaintTool.Select)
            {
                Tools.current = m_LastActiveTool;
            }
            else
            {
                if (Tools.current != Tool.None)
                {
                    m_LastActiveTool = Tools.current;
                }
                Tools.current = Tool.None;
            }

            UpdateToolStyles();
            SceneView.RepaintAll();
        }

        private void SetActiveSubTool(PaintSubTool subTool)
        {
            m_ActiveSubTool = subTool;
            UpdateToolStyles();
            SceneView.RepaintAll();
        }

        private void UpdateToolStyles()
        {
            if (m_SelectBtn == null || m_PaintBtn == null || m_EraseBtn == null) return;

            Color activeColor = new Color(0.2f, 0.4f, 0.6f);

            m_SelectBtn.style.backgroundColor = m_ActiveTool == PaintTool.Select ? new StyleColor(activeColor) : new StyleColor(StyleKeyword.Null);
            m_PaintBtn.style.backgroundColor = m_ActiveTool == PaintTool.Paint ? new StyleColor(activeColor) : new StyleColor(StyleKeyword.Null);
            m_EraseBtn.style.backgroundColor = m_ActiveTool == PaintTool.Erase ? new StyleColor(activeColor) : new StyleColor(StyleKeyword.Null);

            if (m_SubColorBtn != null && m_SubAlphaBtn != null)
            {
                m_SubColorBtn.style.backgroundColor = m_ActiveSubTool == PaintSubTool.ColorAndAlpha ? new StyleColor(activeColor) : new StyleColor(StyleKeyword.Null);
                m_SubAlphaBtn.style.backgroundColor = m_ActiveSubTool == PaintSubTool.OnlyAlpha ? new StyleColor(activeColor) : new StyleColor(StyleKeyword.Null);
            }

            bool isPaint = m_ActiveTool == PaintTool.Paint;
            bool isErase = m_ActiveTool == PaintTool.Erase;

            if (m_SubToolContainer != null) m_SubToolContainer.style.display = isPaint ? DisplayStyle.Flex : DisplayStyle.None;
            if (m_BrushSettingsContainer != null) m_BrushSettingsContainer.style.display = (isPaint || isErase) ? DisplayStyle.Flex : DisplayStyle.None;

            if (m_ColorField != null) m_ColorField.style.display = (isPaint && m_ActiveSubTool == PaintSubTool.ColorAndAlpha) ? DisplayStyle.Flex : DisplayStyle.None;
            if (m_AlphaSlider != null) m_AlphaSlider.style.display = (isPaint && m_ActiveSubTool == PaintSubTool.OnlyAlpha) ? DisplayStyle.Flex : DisplayStyle.None;

            if (m_SelectHelpFoldout != null) m_SelectHelpFoldout.style.display = m_ActiveTool == PaintTool.Select ? DisplayStyle.Flex : DisplayStyle.None;
            if (m_PaintHelpFoldout != null) m_PaintHelpFoldout.style.display = m_ActiveTool == PaintTool.Paint ? DisplayStyle.Flex : DisplayStyle.None;
            if (m_EraseHelpFoldout != null) m_EraseHelpFoldout.style.display = m_ActiveTool == PaintTool.Erase ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void OnInitPaintClick()
        {
            GameObject selected = Selection.activeGameObject;
            if (selected == null) return;

            MeshFilter filter = selected.GetComponent<MeshFilter>();
            if (filter == null) return;

            // One undo step for adding the painter and swapping the mesh
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Init Vertex Painter");
            int undoGroup = Undo.GetCurrentGroup();

            m_ActivePainter = Undo.AddComponent<VertexColorPainter>(selected);
            m_ActivePainter.Initialize(filter.sharedMesh);

            Undo.CollapseUndoOperations(undoGroup);

            SetActiveTool(PaintTool.Paint);
            OnSelectionChanged();
        }

        private void OnSelectionChanged()
        {
            GameObject selected = Selection.activeGameObject;
            if (selected == null)
            {
                m_ActivePainter = null;
                ReleasePaintTool();
                SetPanelVisibility(showNoSelection: true, showInit: false, showBrush: false);
                return;
            }

            MeshFilter filter = selected.GetComponent<MeshFilter>();
            if (filter == null)
            {
                m_ActivePainter = null;
                ReleasePaintTool();
                SetPanelVisibility(showNoSelection: true, showInit: false, showBrush: false);
                return;
            }

            m_ActivePainter = selected.GetComponent<VertexColorPainter>();
            if (m_ActivePainter == null)
            {
                ReleasePaintTool();
                SetPanelVisibility(showNoSelection: false, showInit: true, showBrush: false);
            }
            else
            {
                SetPanelVisibility(showNoSelection: false, showInit: false, showBrush: true);
            }
        }

        // With nothing to paint, give the transform tools back instead of leaving Tool.None active.
        private void ReleasePaintTool()
        {
            if (m_ActiveTool != PaintTool.Select)
            {
                SetActiveTool(PaintTool.Select);
            }
        }

        private void SetPanelVisibility(bool showNoSelection, bool showInit, bool showBrush)
        {
            if (m_NoSelectionPanel != null) m_NoSelectionPanel.style.display = showNoSelection ? DisplayStyle.Flex : DisplayStyle.None;
            if (m_InitPanel != null) m_InitPanel.style.display = showInit ? DisplayStyle.Flex : DisplayStyle.None;
            if (m_BrushPanel != null) m_BrushPanel.style.display = showBrush ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void OnSceneGUI(SceneView sceneView)
        {
            if (m_ActivePainter == null || m_ActiveTool == PaintTool.Select)
                return;

            Event current = Event.current;

            // Exit painting mode on ESC (Switches to Select tool)
            if (current.type == EventType.KeyDown && current.keyCode == KeyCode.Escape)
            {
                SetActiveTool(PaintTool.Select);
                current.Use();
                Repaint();
                return;
            }

            // Check navigation: hide the brush and leave the event to the scene view
            bool isNavigating = current.alt || current.button == 1 || current.button == 2;
            if (isNavigating)
            {
                m_HasHit = false;
                return;
            }

            Transform targetTransform = m_ActivePainter.transform;
            Mesh copyMesh = m_ActivePainter.CopyMesh;
            if (copyMesh == null) return;

            // Ask for mouse-move events so the brush follows the cursor without a constant repaint.
            sceneView.wantsMouseMove = true;

            int controlID = GUIUtility.GetControlID(FocusType.Passive);
            if (current.type == EventType.Layout)
            {
                HandleUtility.AddDefaultControl(controlID);
            }

            bool isMouseEvent = current.type == EventType.MouseMove
                             || current.type == EventType.MouseDrag
                             || current.type == EventType.MouseDown;

            if (isMouseEvent)
            {
                RefreshMeshCache(copyMesh);

                Ray worldRay = HandleUtility.GUIPointToWorldRay(current.mousePosition);
                Vector3 localOrigin = targetTransform.InverseTransformPoint(worldRay.origin);
                Vector3 localDirection = targetTransform.InverseTransformDirection(worldRay.direction).normalized;
                Ray localRay = new Ray(localOrigin, localDirection);

                m_HasHit = RaycastMesh(localRay, copyMesh, m_CachedVertices, m_CachedTriangles,
                                       out Vector3 localHitPoint, out Vector3 localHitNormal, out float hitDistance);

                if (m_HasHit)
                {
                    m_HitPointWorld = targetTransform.TransformPoint(localHitPoint);
                    m_HitNormalWorld = targetTransform.TransformDirection(localHitNormal).normalized;

                    if ((current.type == EventType.MouseDown || current.type == EventType.MouseDrag) && current.button == 0)
                    {
                        bool strokeStart = current.type == EventType.MouseDown;

                        // Real time since the last paint event, so strength doesn't depend on the event rate.
                        // The first event of a stroke counts as one frame so a plain click still paints.
                        double now = EditorApplication.timeSinceStartup;
                        float deltaTime = strokeStart ? 0.016f : Mathf.Clamp((float)(now - m_LastPaintTime), 0f, 0.1f);
                        m_LastPaintTime = now;

                        PaintMesh(m_HitPointWorld, targetTransform, copyMesh, strokeStart, deltaTime);
                        current.Use();
                    }
                }

                // Redraw only when the cursor moved or painted, so the brush follows the mouse
                sceneView.Repaint();
            }

            if (current.type == EventType.Repaint && m_HasHit)
            {
                Handles.color = m_ActiveTool == PaintTool.Erase ? Color.blue : m_BrushColor;
                Handles.DrawWireDisc(m_HitPointWorld, m_HitNormalWorld, m_BrushSize);
            }
        }

        private void RefreshMeshCache(Mesh mesh)
        {
            if (m_CachedMesh != mesh || m_CachedVertices == null || m_CachedVertices.Length != mesh.vertexCount)
            {
                m_CachedMesh = mesh;
                m_CachedVertices = mesh.vertices;
                m_CachedTriangles = mesh.triangles;
            }
        }

        private void PaintMesh(Vector3 hitPointWorld, Transform targetTransform, Mesh mesh, bool strokeStart, float deltaTime)
        {
            // One undo step per stroke: snapshot the mesh once on mouse down, not on every drag event.
            if (strokeStart)
            {
                Undo.IncrementCurrentGroup();
                Undo.RegisterCompleteObjectUndo(mesh, "Paint Vertex Colors and UV2");
            }

            Vector3[] vertices = m_CachedVertices;
            int vertexCount = vertices.Length;

            // Missing or mismatched data falls back to the same defaults the painter initialises with.
            mesh.GetColors(m_ColorBuffer);
            if (m_ColorBuffer.Count != vertexCount)
            {
                m_ColorBuffer.Clear();
                for (int i = 0; i < vertexCount; i++) m_ColorBuffer.Add(VertexColorPainter.DefaultVertexColor);
            }

            mesh.GetUVs(1, m_UVBuffer);
            if (m_UVBuffer.Count != vertexCount)
            {
                m_UVBuffer.Clear();
                for (int i = 0; i < vertexCount; i++) m_UVBuffer.Add(VertexColorPainter.DefaultUV2);
            }

            float opacityStep = m_BrushStrength * deltaTime * 10f;
            bool isDirty = false;
            Matrix4x4 localToWorld = targetTransform.localToWorldMatrix;

            for (int i = 0; i < vertexCount; i++)
            {
                Vector3 vertexWorld = localToWorld.MultiplyPoint3x4(vertices[i]);
                float dist = Vector3.Distance(vertexWorld, hitPointWorld);

                if (dist <= m_BrushSize)
                {
                    float factor = 1.0f - (dist / m_BrushSize);
                    if (m_SmoothFalloff)
                    {
                        factor = factor * factor * (3.0f - 2.0f * factor);
                    }

                    float stepStrength = opacityStep * factor;

                    if (m_ActiveTool == PaintTool.Paint && m_ActiveSubTool == PaintSubTool.ColorAndAlpha)
                    {
                        Color oldColor = m_ColorBuffer[i];
                        float newAlpha = Mathf.Lerp(oldColor.a, 0.0f, stepStrength);
                        float newR = oldColor.r * (1.0f - stepStrength) + m_BrushColor.r * stepStrength;
                        float newG = oldColor.g * (1.0f - stepStrength) + m_BrushColor.g * stepStrength;
                        float newB = oldColor.b * (1.0f - stepStrength) + m_BrushColor.b * stepStrength;
                        Color targetColor = new Color(newR, newG, newB, newAlpha);
                        if (oldColor != targetColor)
                        {
                            m_ColorBuffer[i] = targetColor;
                            isDirty = true;
                        }
                    }
                    else if (m_ActiveTool == PaintTool.Erase)
                    {
                        Color oldColor = m_ColorBuffer[i];
                        float newAlpha = Mathf.Lerp(oldColor.a, 1.0f, stepStrength);
                        float newR = oldColor.r * (1.0f - stepStrength);
                        float newG = oldColor.g * (1.0f - stepStrength);
                        float newB = oldColor.b * (1.0f - stepStrength);
                        Color targetColor = new Color(newR, newG, newB, newAlpha);
                        if (oldColor != targetColor)
                        {
                            m_ColorBuffer[i] = targetColor;
                            isDirty = true;
                        }
                    }

                    Vector4 oldUV = m_UVBuffer[i];
                    float newW = oldUV.w;

                    if (m_ActiveTool == PaintTool.Paint)
                    {
                        if (m_ActiveSubTool == PaintSubTool.ColorAndAlpha)
                        {
                            newW = Mathf.Lerp(oldUV.w, 1.0f - m_BrushColor.a, stepStrength);
                        }
                        else if (m_ActiveSubTool == PaintSubTool.OnlyAlpha)
                        {
                            newW = Mathf.Lerp(oldUV.w, 1.0f - m_BrushAlpha, stepStrength);
                        }
                    }
                    else if (m_ActiveTool == PaintTool.Erase)
                    {
                        newW = Mathf.Lerp(oldUV.w, 0.0f, stepStrength);
                    }

                    if (newW != oldUV.w)
                    {
                        m_UVBuffer[i] = new Vector4(oldUV.x, oldUV.y, oldUV.z, newW);
                        isDirty = true;
                    }
                }
            }

            if (isDirty)
            {
                mesh.SetColors(m_ColorBuffer);
                mesh.SetUVs(1, m_UVBuffer);
                mesh.UploadMeshData(false);
            }
        }

        private static bool RaycastMesh(Ray localRay, Mesh mesh, Vector3[] vertices, int[] triangles,
                                        out Vector3 localHitPoint, out Vector3 localHitNormal, out float hitDistance)
        {
            localHitPoint = Vector3.zero;
            localHitNormal = Vector3.up;
            hitDistance = float.MaxValue;
            bool hasHit = false;

            if (!mesh.bounds.IntersectRay(localRay, out float boundsDistance))
                return false;

            for (int i = 0; i < triangles.Length; i += 3)
            {
                Vector3 v0 = vertices[triangles[i]];
                Vector3 v1 = vertices[triangles[i + 1]];
                Vector3 v2 = vertices[triangles[i + 2]];

                if (RayTriangleIntersection(localRay, v0, v1, v2, out float t, out Vector3 normal))
                {
                    if (t < hitDistance)
                    {
                        hitDistance = t;
                        localHitPoint = localRay.GetPoint(t);
                        localHitNormal = normal;
                        hasHit = true;
                    }
                }
            }

            return hasHit;
        }

        private static bool RayTriangleIntersection(Ray ray, Vector3 v0, Vector3 v1, Vector3 v2, out float t, out Vector3 normal)
        {
            t = 0;
            normal = Vector3.zero;

            Vector3 edge1 = v1 - v0;
            Vector3 edge2 = v2 - v0;
            Vector3 h = Vector3.Cross(ray.direction, edge2);
            float a = Vector3.Dot(edge1, h);

            if (a > -0.00001f && a < 0.00001f)
                return false;

            float f = 1.0f / a;
            Vector3 s = ray.origin - v0;
            float u = f * Vector3.Dot(s, h);

            if (u < 0.0f || u > 1.0f)
                return false;

            Vector3 q = Vector3.Cross(s, edge1);
            float v = f * Vector3.Dot(ray.direction, q);

            if (v < 0.0f || u + v > 1.0f)
                return false;

            t = f * Vector3.Dot(edge2, q);
            if (t > 0.00001f)
            {
                normal = Vector3.Cross(edge1, edge2).normalized;
                return true;
            }

            return false;
        }
    }
}
