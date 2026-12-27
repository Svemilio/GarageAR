using System.Collections.Generic;
using System.IO;
using Unity.InferenceEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.Management;

namespace GarageAR.EditorTools
{
    public static class PartSetup
    {
        const string Root = "Packages/com.garagear.parts/";
        const string ScenePath = "Assets/Scenes/PartiAuto.unity";

        [MenuItem("Garage AR/Prepara scena e impostazioni")]
        public static void Prepare()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;

            var model = AssetDatabase.LoadAssetAtPath<ModelAsset>(Root + "Models/partnet.onnx");
            var overlay = AssetDatabase.LoadAssetAtPath<Shader>(Root + "Shaders/PartOverlay.shader");
            var upright = AssetDatabase.LoadAssetAtPath<Shader>(Root + "Shaders/CameraUpright.shader");
            if (model == null || overlay == null || upright == null)
            {
                Debug.LogError("Garage AR: modello o shader non importati, controlla gli errori sopra.");
                return;
            }

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var cam = new GameObject("Main Camera", typeof(Camera), typeof(AudioListener)) { tag = "MainCamera" };
            var c = cam.GetComponent<Camera>();
            c.clearFlags = CameraClearFlags.SolidColor;
            c.backgroundColor = Color.black;

            var parts = new GameObject("Part Highlighter").AddComponent<PartHighlighter>();
            parts.model = model;
            parts.overlayShader = overlay;
            parts.uprightShader = upright;

            Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
            EditorSceneManager.SaveScene(scene, ScenePath);

            var scenes = new List<EditorBuildSettingsScene> { new EditorBuildSettingsScene(ScenePath, true) };
            foreach (var s in EditorBuildSettings.scenes)
                if (s.path != ScenePath) scenes.Add(new EditorBuildSettingsScene(s.path, false));
            EditorBuildSettings.scenes = scenes.ToArray();

            PlayerSettings.iOS.cameraUsageDescription = "Garage AR usa la fotocamera per riconoscere le parti dell'auto.";
            ConfigureAr();
            Debug.Log("Garage AR: scena pronta. Premi Play, oppure passa a iOS e fai Build And Run.");
        }

        /// <summary>
        /// Everything ARKit needs that is not code: the XR loader for iOS and the camera background
        /// in the URP renderers. Leaves the scene alone and can be run again safely.
        /// </summary>
        [MenuItem("Garage AR/Configura AR per iOS")]
        public static void ConfigureAr()
        {
            const string key = XRGeneralSettings.settingsKey, folder = "Assets/XR", path = folder + "/XRGeneralSettingsPerBuildTarget.asset";
            if (!EditorBuildSettings.TryGetConfigObject(key, out XRGeneralSettingsPerBuildTarget all) || all == null)
            {
                Directory.CreateDirectory(folder);
                all = AssetDatabase.LoadAssetAtPath<XRGeneralSettingsPerBuildTarget>(path);
                if (all == null)
                {
                    all = ScriptableObject.CreateInstance<XRGeneralSettingsPerBuildTarget>();
                    AssetDatabase.CreateAsset(all, path);
                }
                EditorBuildSettings.AddConfigObject(key, all, true);
            }
            if (!all.HasManagerSettingsForBuildTarget(BuildTargetGroup.iOS)) all.CreateDefaultManagerSettingsForBuildTarget(BuildTargetGroup.iOS);
            var manager = all.ManagerSettingsForBuildTarget(BuildTargetGroup.iOS);
            bool loader = manager.activeLoaders.Count > 0 ||
                XRPackageMetadataStore.AssignLoader(manager, "UnityEngine.XR.ARKit.ARKitLoader", BuildTargetGroup.iOS);
            EditorUtility.SetDirty(manager);
            EditorUtility.SetDirty(all);

            int renderers = 0;
            foreach (string guid in AssetDatabase.FindAssets("t:UniversalRendererData", new[] { "Assets" }))
            {
                var data = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(AssetDatabase.GUIDToAssetPath(guid));
                renderers++;
                if (data.TryGetRendererFeature<ARBackgroundRendererFeature>(out _)) continue;
                var feature = ScriptableObject.CreateInstance<ARBackgroundRendererFeature>();
                feature.name = "AR Background";
                AssetDatabase.AddObjectToAsset(feature, data);
                data.rendererFeatures.Add(feature);
                data.SetDirty();
                EditorUtility.SetDirty(data);
            }
            AssetDatabase.SaveAssets();
            if (loader) Debug.Log($"Garage AR: ARKit attivo per iOS, sfondo AR in {renderers} renderer.");
            else Debug.LogError("Garage AR: loader ARKit non assegnato, controlla XR Plug-in Management.");
        }
    }
}
