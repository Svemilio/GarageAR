using System.Collections.Generic;
using System.IO;
using Unity.InferenceEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace GarageAR.EditorTools
{
    public static class PartSetup
    {
        const string Root = "Packages/com.garagear.parts/";
        const string ScenePath = "Assets/GarageAR/PartiAuto.unity";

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
            c.cullingMask = 0; // everything is drawn by the overlay canvas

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
            AssetDatabase.SaveAssets();
            Debug.Log("Garage AR: scena pronta. Premi Play, oppure passa a iOS e fai Build And Run.");
        }
    }
}
