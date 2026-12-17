using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Valkyrie.Simulation.Core;
using Valkyrie.Simulation.Match;
using Valkyrie.UI;
using Valkyrie.UnityBridge.Bootstrap;
using Valkyrie.UnityBridge.CameraRig;

namespace Valkyrie.Editor
{
    /// <summary>
    /// One-click Editor tools for Stage 1 Greybox Scene creation & headless MVP balance sanity runs.
    /// </summary>
    public static class GreyboxSceneBuilder
    {
        private const string SceneDir = "Assets/_Project/Scenes";
        private const string ScenePath = "Assets/_Project/Scenes/Greybox_Sector01.unity";

        [MenuItem("Valkyrie/Build & Open Greybox Sector 01 Scene")]
        public static void BuildAndOpenGreyboxScene()
        {
            Directory.CreateDirectory(SceneDir);

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // Directional Light
            var lightGo = new GameObject("Directional Light");
            var light = lightGo.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.15f;
            light.color = new Color(1f, 0.98f, 0.94f);
            lightGo.transform.rotation = Quaternion.Euler(52f, -32f, 0f);

            // OB Director Main Camera
            var camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.14f, 0.17f, 0.22f);
            cam.farClipPlane = 300f;
            camGo.AddComponent<AudioListener>();
            camGo.AddComponent<OBCameraController>();

            // Greybox Match Runner + Dual-Layer HUD
            var runnerGo = new GameObject("ValkyrieGreyboxRunner");
            runnerGo.AddComponent<GreyboxMatchRunner>();
            runnerGo.AddComponent<GreyboxHudController>();

            EditorSceneManager.SaveScene(scene, ScenePath);

            // Register as default scene in Build Settings
            EditorBuildSettings.scenes = new[]
            {
                new EditorBuildSettingsScene(ScenePath, true)
            };

            AssetDatabase.Refresh();
            Debug.Log($"[Valkyrie] Built & saved Stage 1 Greybox scene at {ScenePath}. Press Play to start!");
        }

        [MenuItem("Valkyrie/Run Headless 180s Balance Report")]
        public static void RunHeadlessBalanceReport()
        {
            var world = new SimWorld(seed: 20261215);
            world.EnableAttackerCoachAI = true;
            world.EnableDefenderCoachAI = true;

            for (int step = 0; step < 3600 && !world.IsMatchOver; step++)
            {
                world.Tick(0.05f);
            }

            string summary = $"[Valkyrie Headless 5v5] Time={world.MatchTime:F1}s | Winner={world.Winner} | Tickets={world.AttackerTickets}/{world.Config.AttackerStartingTickets} | " +
                             $"PointA={world.PointA.AttackerProgress:F0}% | PointB={world.PointB.AttackerProgress:F0}%";
            Debug.Log(summary);
            for (int i = 0; i < world.Units.Count; i++)
            {
                var u = world.Units[i];
                Debug.Log($"  {u.Team} {u.Spec.DisplayName}: Dmg={u.Stats.EffectiveDamageDealt:F0}, Melee={u.Stats.MeleeHitsLanded}, Dodges={u.Stats.DodgesPerformed}, Ejections={u.Stats.EjectionsCaused}/{u.Stats.TimesEjected}, Airdrops={u.Stats.AirdropsSecured}, Retreats={u.Stats.SuccessfulRetreats}, Cap={u.Stats.CaptureSeconds:F1}s");
            }
        }
    }
}
