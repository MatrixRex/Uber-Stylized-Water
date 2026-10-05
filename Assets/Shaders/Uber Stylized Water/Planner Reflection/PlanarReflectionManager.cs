using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif
using System;
using System.Collections.Generic;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

[ExecuteAlways]
public class PlanarReflectionManager : MonoBehaviour
{
    public bool runOnEditMode = true;

    private static PlanarReflectionManager _instance;
    public static PlanarReflectionManager Instance
    {
        get
        {
            if (_instance == null)
            {
                _instance = GameObject.FindAnyObjectByType<PlanarReflectionManager>();
                // Only auto-create while playing. Creating a GameObject from a volume's OnEnable in
                // edit mode would silently dirty the scene; the volume inspector offers a create button.
                if (_instance == null && Application.isPlaying)
                {
                    var go = new GameObject("Planar Reflection Manager");
                    _instance = go.AddComponent<PlanarReflectionManager>();
                }
            }
            return _instance;
        }
    }

    private static readonly List<PlanarReflectionVolume> _volumes = new List<PlanarReflectionVolume>();
    private Camera _reflectionCamera;
    private RenderTexture _reflectionTexture;
    private RenderTextureDescriptor _previousDescriptor;
    
    private readonly int _planarReflectionTextureId = Shader.PropertyToID("_PlanarReflectionTexture");
    private static readonly int _planarReflectionBlendId = Shader.PropertyToID("_PlannerReflectionBlend");

    // Blend is written per renderer through a MaterialPropertyBlock, so the shared material assets are
    // never modified (writing them every frame kept the .mat files dirty in source control).
    // Created on first use: MaterialPropertyBlock can't be constructed in a static initializer,
    // which Unity may run from a MonoBehaviour constructor during deserialization.
    private static MaterialPropertyBlock _blendBlock;
    private static readonly Dictionary<Renderer, float> _appliedBlend = new Dictionary<Renderer, float>();
    private static readonly HashSet<Renderer> _activeRenderers = new HashSet<Renderer>();
    private static readonly List<Renderer> _tmpRenderers = new List<Renderer>();
    private static readonly List<Renderer> _staleRenderers = new List<Renderer>();

    public static event Action<Camera> BeginPlanarReflections;

#if UNITY_EDITOR
    private Vector3 _lastSceneViewPos;
    private Quaternion _lastSceneViewRot;
    private bool _sceneViewMoved;
#endif

    private bool _hasLoggedCameraWarning = false;

    public static void RegisterVolume(PlanarReflectionVolume volume)
    {
        if (!_volumes.Contains(volume))
        {
            _volumes.Add(volume);
        }
        // Force instantiation of manager
        var mgr = Instance;
    }

    public static void UnregisterVolume(PlanarReflectionVolume volume)
    {
        _volumes.Remove(volume);
    }

    // Applies the blend to one renderer, skipping the write when it is unchanged.
    public static void SetBlend(Renderer renderer, float blend)
    {
        if (renderer == null) return;
        if (_appliedBlend.TryGetValue(renderer, out float current) && Mathf.Approximately(current, blend)) return;

        if (_blendBlock == null) _blendBlock = new MaterialPropertyBlock();
        renderer.GetPropertyBlock(_blendBlock);
        _blendBlock.SetFloat(_planarReflectionBlendId, blend);
        renderer.SetPropertyBlock(_blendBlock);
        _appliedBlend[renderer] = blend;
    }

    // Puts a volume's targets back to "no planar reflection" (blend 1).
    public static void ResetBlend(PlanarReflectionVolume volume)
    {
        if (volume == null) return;
        volume.GetTargetRenderers(_tmpRenderers);
        foreach (var r in _tmpRenderers)
        {
            if (r != null && _appliedBlend.ContainsKey(r)) SetBlend(r, 1f);
        }
    }

    void OnEnable()
    {
        if (_instance == null) _instance = this;
        #if UNITY_EDITOR
        SceneView.duringSceneGui += OnSceneViewGUI;
        #endif
    }

    void OnDisable()
    {
        #if UNITY_EDITOR
        SceneView.duringSceneGui -= OnSceneViewGUI;
        #endif
        CleanUp();
    }

#if UNITY_EDITOR
    // Edit mode only updates the player loop when something changes. When the Scene View camera
    // moves, ask for one update (and a repaint after it renders) so the reflection follows. This
    // replaces the gizmo hack that forced a repaint every frame.
    private void OnSceneViewGUI(SceneView sceneView)
    {
        if (Application.isPlaying || !runOnEditMode) return;
        if (Event.current.type != EventType.Repaint || sceneView.camera == null) return;

        var t = sceneView.camera.transform;
        if (t.position == _lastSceneViewPos && t.rotation == _lastSceneViewRot) return;

        _lastSceneViewPos = t.position;
        _lastSceneViewRot = t.rotation;
        _sceneViewMoved = true;
        EditorApplication.QueuePlayerLoopUpdate();
    }
#endif

    void OnDestroy()
    {
        CleanUp();
    }

    void LateUpdate()
    {
        Camera targetCamera = null;

        if (Application.isPlaying)
        {
            targetCamera = Camera.main;
            if (targetCamera != null)
            {
                DoPlanarReflections(targetCamera);
            }
        }
        else
        {
            // In Edit Mode
            if (runOnEditMode)
            {
                #if UNITY_EDITOR
                targetCamera = SceneView.lastActiveSceneView?.camera;
                #endif
            }
            else
            {
                targetCamera = Camera.main;
                if (targetCamera == null)
                {
                    LogMissingGameCameraWarning();
                    #if UNITY_EDITOR
                    targetCamera = SceneView.lastActiveSceneView?.camera;
                    #endif
                }
                else
                {
                    _hasLoggedCameraWarning = false;
                }
            }

            if (targetCamera != null)
            {
                DoPlanarReflections(targetCamera);
            }

            #if UNITY_EDITOR
            if (_sceneViewMoved)
            {
                _sceneViewMoved = false;
                SceneView.RepaintAll();
            }
            #endif
        }
    }

    private void LogMissingGameCameraWarning()
    {
        if (!_hasLoggedCameraWarning)
        {
            Debug.LogWarning("[PlanarReflectionManager] Game camera (Camera.main) not found. Falling back to Scene View camera.");
            _hasLoggedCameraWarning = true;
        }
    }

    private PlanarReflectionVolume FindActiveVolume(Camera camera, out float blendFactor)
    {
        PlanarReflectionVolume activeVolume = null;
        float minBlend = 1f;
        int maxPriority = int.MinValue;

        // Cleanup null entries
        for (int i = _volumes.Count - 1; i >= 0; i--)
        {
            if (_volumes[i] == null)
            {
                _volumes.RemoveAt(i);
            }
        }

        foreach (var volume in _volumes)
        {
            if (!volume.gameObject.activeInHierarchy || !volume.enabled) continue;
            if (volume.GetPrimaryTarget() == null) continue;

            float blend = volume.GetBlendFactor(camera);
            if (blend < 1f)
            {
                if (volume.priority > maxPriority)
                {
                    maxPriority = volume.priority;
                    minBlend = blend;
                    activeVolume = volume;
                }
                else if (volume.priority == maxPriority)
                {
                    if (volume.isGlobal && (activeVolume == null || !activeVolume.isGlobal))
                    {
                        minBlend = blend;
                        activeVolume = volume;
                    }
                    else if (volume.isGlobal == (activeVolume != null && activeVolume.isGlobal) && blend < minBlend)
                    {
                        minBlend = blend;
                        activeVolume = volume;
                    }
                }
            }
        }

        blendFactor = minBlend;
        return activeVolume;
    }

    private void DoPlanarReflections(Camera camera)
    {
        if (camera.cameraType == CameraType.Reflection || camera.cameraType == CameraType.Preview) return;

        float activeBlend;
        PlanarReflectionVolume activeVolume = FindActiveVolume(camera, out activeBlend);

        UpdateBlends(activeVolume, activeBlend);

        if (activeVolume == null || activeBlend >= 1f) return;

        UpdateReflectionCamera(camera, activeVolume);
        CreateReflectionTexture(camera, activeVolume);

        var data = new PlanarReflectionSettingData();
        data.Set();

        BeginPlanarReflections?.Invoke(_reflectionCamera);

        if (activeVolume.GetPrimaryTarget() != null)
        {
            RenderPipeline.SubmitRenderRequest(_reflectionCamera, new UniversalRenderPipeline.SingleCameraRequest());
        }

        data.Restore();
        Shader.SetGlobalTexture(_planarReflectionTextureId, _reflectionTexture);
    }

    // Active volume's targets get the blend factor; targets of every other volume get 1 (no planar
    // reflection), unless a renderer is also a target of the active volume.
    private void UpdateBlends(PlanarReflectionVolume activeVolume, float activeBlend)
    {
        // Forget renderers that were destroyed
        _staleRenderers.Clear();
        foreach (var r in _appliedBlend.Keys)
        {
            if (r == null) _staleRenderers.Add(r);
        }
        foreach (var r in _staleRenderers) _appliedBlend.Remove(r);

        _activeRenderers.Clear();
        if (activeVolume != null)
        {
            activeVolume.GetTargetRenderers(_tmpRenderers);
            foreach (var r in _tmpRenderers)
            {
                _activeRenderers.Add(r);
                SetBlend(r, activeBlend);
            }
        }

        foreach (var volume in _volumes)
        {
            if (volume == null || volume == activeVolume) continue;

            volume.GetTargetRenderers(_tmpRenderers);
            foreach (var r in _tmpRenderers)
            {
                if (!_activeRenderers.Contains(r)) SetBlend(r, 1f);
            }
        }
    }

    private void UpdateReflectionCamera(Camera realCamera, PlanarReflectionVolume volume)
    {
        if (_reflectionCamera == null)
        {
            _reflectionCamera = FindReflectionCamera();
            if (_reflectionCamera == null)
            {
                _reflectionCamera = InitializeReflectionCamera(volume);
            }
        }

        _reflectionCamera.gameObject.hideFlags = HideFlags.DontSave;
        if (volume.hideReflectionCamera)
        {
            _reflectionCamera.gameObject.hideFlags |= HideFlags.HideInHierarchy;
        }
        else
        {
            _reflectionCamera.gameObject.hideFlags &= ~HideFlags.HideInHierarchy;
        }

        Vector3 pos = Vector3.zero;
        Vector3 normal = Vector3.up;

        var primaryTarget = volume.GetPrimaryTarget();
        if (primaryTarget != null)
        {
            pos = primaryTarget.transform.position + Vector3.up * volume.reflectionPlaneOffset;
            normal = primaryTarget.transform.up;
        }

        UpdateCamera(realCamera, _reflectionCamera, volume);

        float d = -Vector3.Dot(normal, pos);
        Vector4 reflectionPlane = new Vector4(normal.x, normal.y, normal.z, d);

        Matrix4x4 reflection = Matrix4x4.zero;
        CalculateReflectionMatrix(ref reflection, reflectionPlane);

        Vector3 oldPos = realCamera.transform.position;
        float distFromPlane = Vector3.Dot(normal, oldPos) + d;
        Vector3 newPos = oldPos - (2 * distFromPlane * normal);

        Vector3 oldForward = realCamera.transform.forward;
        Vector3 newForward = oldForward - (2 * Vector3.Dot(oldForward, normal) * normal);

        _reflectionCamera.transform.position = newPos;
        _reflectionCamera.transform.forward = newForward;

        _reflectionCamera.worldToCameraMatrix = realCamera.worldToCameraMatrix * reflection;

        var clipPlane = CameraSpacePlane(_reflectionCamera, pos, normal, 1.0f);
        if (realCamera.orthographic)
        {
            var projection = realCamera.projectionMatrix;
            CalculateObliqueMatrixOrtho(ref projection, clipPlane);
            _reflectionCamera.projectionMatrix = projection;
        }
        else
        {
            var projection = _reflectionCamera.CalculateObliqueMatrix(clipPlane);
            _reflectionCamera.projectionMatrix = projection;
        }

        _reflectionCamera.cullingMask = volume.reflectionLayer;
    }

    private void UpdateCamera(Camera src, Camera dest, PlanarReflectionVolume volume)
    {
        if (dest == null) return;

        dest.CopyFrom(src);
        dest.useOcclusionCulling = false;

        if (dest.gameObject.TryGetComponent(out UnityEngine.Rendering.Universal.UniversalAdditionalCameraData camData))
        {
            camData.renderShadows = false;
            if (volume.reflectSkybox) dest.clearFlags = CameraClearFlags.Skybox;
            else
            {
                dest.clearFlags = CameraClearFlags.SolidColor;
                dest.backgroundColor = Color.black;
            }
        }
    }

    private Camera InitializeReflectionCamera(PlanarReflectionVolume volume)
    {
        var go = new GameObject("", typeof(Camera));
        go.name = "Reflection Camera [" + go.GetInstanceID() + "]";
        go.hideFlags = HideFlags.DontSave;
        
        var camData = go.AddComponent(typeof(UnityEngine.Rendering.Universal.UniversalAdditionalCameraData)) as UnityEngine.Rendering.Universal.UniversalAdditionalCameraData;

        camData.requiresColorOption = CameraOverrideOption.Off;
        camData.requiresDepthOption = CameraOverrideOption.Off;
        camData.SetRenderer(0);

        var t = transform;
        var reflectionCamera = go.GetComponent<Camera>();
        reflectionCamera.transform.SetPositionAndRotation(t.position, t.rotation);
        reflectionCamera.depth = -10;
        reflectionCamera.enabled = false;

        return reflectionCamera;
    }

    private Camera FindReflectionCamera()
    {
        Camera[] cameras = GameObject.FindObjectsByType<Camera>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        foreach (var cam in cameras)
        {
            if (cam.name.Contains("Reflection Camera ["))
            {
                return cam;
            }
        }
        return null;
    }

    private void CreateReflectionTexture(Camera camera, PlanarReflectionVolume volume)
    {
        var descriptor = GetDescriptor(camera, UniversalRenderPipeline.asset.renderScale, volume.renderScale);

        if (_reflectionTexture == null)
        {
            _reflectionTexture = RenderTexture.GetTemporary(descriptor);
            _previousDescriptor = descriptor;
        }
        else if (!descriptor.Equals(_previousDescriptor))
        {
            if (_reflectionTexture) RenderTexture.ReleaseTemporary(_reflectionTexture);

            _reflectionTexture = RenderTexture.GetTemporary(descriptor);
            _previousDescriptor = descriptor;
        }
        _reflectionCamera.targetTexture = _reflectionTexture;
    }

    RenderTextureDescriptor GetDescriptor(Camera camera, float pipelineRenderScale, float renderScale)
    {
        // Clamp to 1 so a minimized view never asks for a zero-sized render texture
        var width = Mathf.Max(1, (int)(camera.pixelWidth * pipelineRenderScale * renderScale));
        var height = Mathf.Max(1, (int)(camera.pixelHeight * pipelineRenderScale * renderScale));
        var hdr = camera.allowHDR;
        var renderTextureFormat = hdr ? RenderTextureFormat.DefaultHDR : RenderTextureFormat.Default;

        return new RenderTextureDescriptor(width, height, renderTextureFormat, 16)
        {
            autoGenerateMips = true,
            useMipMap = true
        };
    }

    private Vector4 CameraSpacePlane(Camera cam, Vector3 pos, Vector3 normal, float sideSign)
    {
        var m = cam.worldToCameraMatrix;
        var cameraPosition = m.MultiplyPoint(pos);
        var cameraNormal = m.MultiplyVector(normal).normalized * sideSign;
        return new Vector4(cameraNormal.x, cameraNormal.y, cameraNormal.z, -Vector3.Dot(cameraPosition, cameraNormal));
    }

    private static void CalculateObliqueMatrixOrtho(ref Matrix4x4 projection, Vector4 clipPlane)
    {
        Vector4 q = projection.inverse * new Vector4(
            Mathf.Sign(clipPlane.x),
            Mathf.Sign(clipPlane.y),
            1.0f,
            1.0f
        );
        Vector4 c = clipPlane * (2.0f / Vector4.Dot(clipPlane, q));
        projection[2, 0] = c.x;
        projection[2, 1] = c.y;
        projection[2, 2] = c.z;
        projection[2, 3] = c.w - 1.0f;
    }

    public static void CalculateReflectionMatrix(ref Matrix4x4 reflectionMatrix, Vector4 plane)
    {
        reflectionMatrix.m00 = (1F - 2F * plane[0] * plane[0]);
        reflectionMatrix.m01 = (-2F * plane[0] * plane[1]);
        reflectionMatrix.m02 = (-2F * plane[0] * plane[2]);
        reflectionMatrix.m03 = (-2F * plane[3] * plane[0]);

        reflectionMatrix.m10 = (-2F * plane[1] * plane[0]);
        reflectionMatrix.m11 = (1F - 2F * plane[1] * plane[1]);
        reflectionMatrix.m12 = (-2F * plane[1] * plane[2]);
        reflectionMatrix.m13 = (-2F * plane[3] * plane[1]);

        reflectionMatrix.m20 = (-2F * plane[2] * plane[0]);
        reflectionMatrix.m21 = (-2F * plane[2] * plane[1]);
        reflectionMatrix.m22 = (1F - 2F * plane[2] * plane[2]);
        reflectionMatrix.m23 = (-2F * plane[3] * plane[2]);

        reflectionMatrix.m30 = 0F;
        reflectionMatrix.m31 = 0F;
        reflectionMatrix.m32 = 0F;
        reflectionMatrix.m33 = 1F;
    }

    void CleanUp()
    {
        if (_reflectionCamera)
        {
            _reflectionCamera.targetTexture = null;
            SafeDestroyObject(_reflectionCamera.gameObject);
            _reflectionCamera = null;
        }

        if (_reflectionTexture)
        {
            RenderTexture.ReleaseTemporary(_reflectionTexture);
            _reflectionTexture = null;
        }
    }

    void SafeDestroyObject(UnityEngine.Object obj)
    {
        if (Application.isPlaying) Destroy(obj);
        else DestroyImmediate(obj);
    }

    class PlanarReflectionSettingData
    {
        private readonly bool fog;
        private readonly int maximumLODLevel;
        private readonly float lodBias;

        public PlanarReflectionSettingData()
        {
            fog = RenderSettings.fog;
            maximumLODLevel = QualitySettings.maximumLODLevel;
            lodBias = QualitySettings.lodBias;
        }

        public void Set()
        {
            GL.invertCulling = true;
            RenderSettings.fog = false;
            QualitySettings.maximumLODLevel = 1;
            QualitySettings.lodBias = lodBias * 0.5f;
        }

        public void Restore()
        {
            GL.invertCulling = false;
            RenderSettings.fog = fog;
            QualitySettings.maximumLODLevel = maximumLODLevel;
            QualitySettings.lodBias = lodBias;
        }
    }
}

#if UNITY_EDITOR
[CustomEditor(typeof(PlanarReflectionManager))]
public class PlanarReflectionManagerEditor : Editor
{
    public override void OnInspectorGUI()
    {
        PlanarReflectionManager manager = (PlanarReflectionManager)target;

        // Draw default fields (e.g. runOnEditMode)
        DrawDefaultInspector();

        EditorGUILayout.Space();
        

        // Scan the scene for an active global volume
        PlanarReflectionVolume globalVolume = null;
        var volumes = GameObject.FindObjectsByType<PlanarReflectionVolume>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        foreach (var vol in volumes)
        {
            if (vol.isActiveAndEnabled && vol.isGlobal)
            {
                globalVolume = vol;
                break;
            }
        }

        if (globalVolume != null)
        {
            EditorGUI.BeginDisabledGroup(true);
            EditorGUILayout.ObjectField("Active Global Volume", globalVolume, typeof(PlanarReflectionVolume), true);
            EditorGUI.EndDisabledGroup();

            EditorGUILayout.HelpBox($"Planar reflections are enabled globally by '{globalVolume.name}'. Click the reference above to find it in the Hierarchy.", MessageType.Info);
        }
       
    }
}
#endif
