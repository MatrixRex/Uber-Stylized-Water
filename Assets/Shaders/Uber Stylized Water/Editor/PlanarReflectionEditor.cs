using UnityEngine;
using UnityEditor;

public static class PlanarReflectionEditor
{
    [MenuItem("UWa/Setup Planar Reflection")]
    public static void SetupPlanarReflection()
    {
        // 1. Setup Planar Reflection Manager
        PlanarReflectionManager manager = GameObject.FindAnyObjectByType<PlanarReflectionManager>();
        if (manager == null)
        {
            GameObject managerGo = new GameObject("Planar Reflection Manager");
            manager = managerGo.AddComponent<PlanarReflectionManager>();
            Undo.RegisterCreatedObjectUndo(managerGo, "Create Planar Reflection Manager");
        }

        // 2. Setup Planar Reflection Volume, placed on the water it reflects
        Renderer water = FindWaterRenderer();

        GameObject volumeGo = new GameObject("Planar Reflection Volume");
        var volume = volumeGo.AddComponent<PlanarReflectionVolume>();
        Undo.RegisterCreatedObjectUndo(volumeGo, "Create Planar Reflection Volume");

        if (water != null)
        {
            Bounds bounds = water.bounds;
            volumeGo.transform.position = bounds.center;
            volume.volumeSize = new Vector3(Mathf.Max(bounds.size.x, 10f), 20f, Mathf.Max(bounds.size.z, 10f));
            volume.reflectionTargets.Add(water.gameObject);
        }
        else
        {
            // Nothing to attach to: drop it where the user is looking, not at the world origin
            if (SceneView.lastActiveSceneView != null)
            {
                volumeGo.transform.position = SceneView.lastActiveSceneView.pivot;
            }
            Debug.LogWarning("[UWa] No water renderer found. Assign a reflection target on the Planar Reflection Volume manually.");
        }

        EditorUtility.SetDirty(volume);

        // Select the volume in the hierarchy
        Selection.activeGameObject = volumeGo;

        // Mark the active scene dirty
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(UnityEngine.SceneManagement.SceneManager.GetActiveScene());
    }

    // Picks the renderer to reflect. A selected renderer wins. Otherwise a renderer using a water
    // shader beats one that is only named "water", and ties go to the one nearest the Scene View.
    private static Renderer FindWaterRenderer()
    {
        if (Selection.activeGameObject != null && Selection.activeGameObject.TryGetComponent<Renderer>(out var selected))
        {
            return selected;
        }

        Vector3 origin = SceneView.lastActiveSceneView != null ? SceneView.lastActiveSceneView.pivot : Vector3.zero;

        Renderer best = null;
        int bestLevel = int.MaxValue;
        float bestDistance = float.MaxValue;

        foreach (var r in GameObject.FindObjectsByType<Renderer>(FindObjectsSortMode.None))
        {
            int level;
            if (r.sharedMaterial != null && r.sharedMaterial.shader != null && r.sharedMaterial.shader.name.ToLower().Contains("water"))
                level = 0;
            else if (r.gameObject.name.ToLower().Contains("water"))
                level = 1;
            else
                continue;

            float distance = (r.bounds.center - origin).sqrMagnitude;
            if (level < bestLevel || (level == bestLevel && distance < bestDistance))
            {
                best = r;
                bestLevel = level;
                bestDistance = distance;
            }
        }

        return best;
    }
}
