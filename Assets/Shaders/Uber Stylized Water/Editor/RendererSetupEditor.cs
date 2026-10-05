using UnityEngine;
using UnityEditor;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

public static class RendererSetupEditor
{
    [MenuItem("UWa/Setup Renderer")]
    public static void SetupRenderer()
    {
        // 1. Find active UniversalRenderPipelineAsset
        UniversalRenderPipelineAsset urpAsset = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
        if (urpAsset == null)
        {
            urpAsset = GraphicsSettings.defaultRenderPipeline as UniversalRenderPipelineAsset;
        }

        if (urpAsset == null)
        {
            EditorUtility.DisplayDialog("UWa Setup Renderer", "No active Universal Render Pipeline (URP) asset found. Please make sure URP is set up in Graphics Settings.", "OK");
            return;
        }

        // 2. Retrieve the renderer data list (public API)
        var rendererDataList = urpAsset.rendererDataList;
        if (rendererDataList.Length == 0)
        {
            EditorUtility.DisplayDialog("UWa Setup Renderer", "The URP asset has no renderers configured.", "OK");
            return;
        }

        // 3. Determine the active/current renderer index in use
        int activeRendererIndex = GetActiveRendererIndex(urpAsset);

        if (activeRendererIndex < 0 || activeRendererIndex >= rendererDataList.Length)
        {
            activeRendererIndex = 0;
        }

        ScriptableRendererData rendererData = rendererDataList[activeRendererIndex];
        if (rendererData == null)
        {
            EditorUtility.DisplayDialog("UWa Setup Renderer", "Active/current renderer data is null.", "OK");
            return;
        }

        // 4. Check if feature already exists. Matched by name, or by what it does (a RenderObjects
        //    pass that stencil-culls the water layer), so a renamed copy still counts.
        string featureName = "WaterStencilCullFeature";
        int waterLayer = LayerMask.NameToLayer("Water");
        if (waterLayer < 0 || waterLayer > 31)
        {
            waterLayer = 4; // Unity's default Water layer
        }

        ScriptableRendererFeature existingFeature = null;
        foreach (var feature in rendererData.rendererFeatures)
        {
            if (feature == null) continue;

            bool sameName = feature.name == featureName;
            bool sameEffect = feature is RenderObjects ro
                && ro.settings.filterSettings.LayerMask == (1 << waterLayer)
                && ro.settings.stencilSettings.overrideStencilState
                && ro.settings.stencilSettings.stencilCompareFunction == CompareFunction.NotEqual;

            if (sameName || sameEffect)
            {
                existingFeature = feature;
                break;
            }
        }

        if (existingFeature != null)
        {
            EditorUtility.DisplayDialog("UWa Setup Renderer", $"Renderer feature '{featureName}' already exists on the renderer '{rendererData.name}'.", "OK");
            return;
        }

        // 5. Create and configure RenderObjects feature
        Undo.RegisterCompleteObjectUndo(rendererData, "Add Water Stencil Cull Feature");

        RenderObjects newFeature = ScriptableObject.CreateInstance<RenderObjects>();
        newFeature.name = featureName;

        // Configure standard RenderObjects settings
        newFeature.settings.Event = RenderPassEvent.AfterRenderingTransparents;
        
        // Filter Settings
        newFeature.settings.filterSettings.RenderQueueType = RenderQueueType.Transparent;
        newFeature.settings.filterSettings.LayerMask = 1 << waterLayer;
        newFeature.settings.filterSettings.PassNames = null;

        // Overrides
        newFeature.settings.overrideMode = RenderObjects.RenderObjectsSettings.OverrideMaterialMode.None;
        newFeature.settings.overrideDepthState = false;

        // Stencil Settings
        newFeature.settings.stencilSettings.overrideStencilState = true;
        newFeature.settings.stencilSettings.stencilReference = 1;
        newFeature.settings.stencilSettings.stencilCompareFunction = CompareFunction.NotEqual;
        newFeature.settings.stencilSettings.passOperation = StencilOp.Keep;
        newFeature.settings.stencilSettings.failOperation = StencilOp.Keep;
        newFeature.settings.stencilSettings.zFailOperation = StencilOp.Keep;

        // Add to AssetDatabase as sub-asset. Registering the creation lets Undo remove the
        // sub-asset again, not just the entry in the feature list.
        AssetDatabase.AddObjectToAsset(newFeature, rendererData);
        Undo.RegisterCreatedObjectUndo(newFeature, "Add Water Stencil Cull Feature");
        rendererData.rendererFeatures.Add(newFeature);

        // Mark dirty. SetDirty() makes URP rebuild the renderer's passes.
        EditorUtility.SetDirty(rendererData);
        rendererData.SetDirty();

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        EditorUtility.DisplayDialog("UWa Setup Renderer", $"Successfully added '{featureName}' feature to the renderer '{rendererData.name}'.", "OK");
    }

    private static int GetActiveRendererIndex(UniversalRenderPipelineAsset urpAsset)
    {
        // 1. Check if a Camera is selected in the Hierarchy
        if (Selection.activeGameObject != null
            && Selection.activeGameObject.TryGetComponent<UniversalAdditionalCameraData>(out var selectedCameraData))
        {
            int index = FindRendererIndex(urpAsset, selectedCameraData.scriptableRenderer);
            if (index >= 0) return index;
        }

        // 2. Check the Main Camera in the scene
        var mainCamera = Camera.main;
        if (mainCamera != null && mainCamera.TryGetComponent<UniversalAdditionalCameraData>(out var mainCamData))
        {
            int index = FindRendererIndex(urpAsset, mainCamData.scriptableRenderer);
            if (index >= 0) return index;
        }

        // 3. Fallback: the pipeline asset's default renderer
        return FindRendererIndex(urpAsset, urpAsset.scriptableRenderer);
    }

    // Maps a ScriptableRenderer back to its slot in the asset's renderer list (-1 if not found).
    private static int FindRendererIndex(UniversalRenderPipelineAsset urpAsset, ScriptableRenderer renderer)
    {
        if (renderer == null) return -1;

        var dataList = urpAsset.rendererDataList;
        for (int i = 0; i < dataList.Length; i++)
        {
            if (dataList[i] != null && urpAsset.GetRenderer(i) == renderer) return i;
        }
        return -1;
    }
}
