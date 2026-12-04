using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Kairisei.Recovery.Editor
{
    public static class RecoveryBuild
    {
        private const string ScenePath = "Assets/Recovery/Scenes/Title.unity";
        private const string CandidateContentId = "e0cc7c9fa97b540dc78ffb1e8a070d625f244f8bae2f0b4d2fdadf710c6badbe";

        [Serializable]
        private sealed class BuildStage
        {
            public string stage = "ios-server-resource-bootstrap";
            public string resourceDelivery = "server-only";
            public bool gameplayReady = false;
            public bool nativeBattleValidation = true;
            public string unityVersion;
            public string platform = "iOS";
            public string deviceModel = "iPhone 13";
            public string deviceOS = "17.4.1";
            public string generatedAt;
            public string expectedContentId;
        }

        [InitializeOnLoadMethod]
        private static void PrepareFirstOpen()
        {
            if (Application.isBatchMode || File.Exists(ScenePath)) return;
            EditorApplication.delayCall += delegate {
                if (!File.Exists(ScenePath) && !EditorApplication.isPlayingOrWillChangePlaymode) CreateScene();
            };
        }

        [MenuItem("Recovery/Create Connection Test Scene")]
        public static void CreateScene()
        {
            Directory.CreateDirectory("Assets/Recovery/Scenes");
            AssetDatabase.Refresh();
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            GameObject cameraObject = new GameObject("Camera");
            Camera camera = cameraObject.AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.04f, 0.06f, 0.12f);
            RecoveryBootstrap bootstrap = new GameObject("RecoveryBootstrap").AddComponent<RecoveryBootstrap>();
            ConfigureStartupScenes(bootstrap);
            if (!EditorSceneManager.SaveScene(scene, ScenePath)) throw new InvalidOperationException("Could not save recovery scene");
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
            AssetDatabase.SaveAssets();
        }

        private static void ConfigureStartupScenes(RecoveryBootstrap bootstrap)
        {
            const string directory = "Assets/Recovery/OriginalSceneContent/";
            JObject layout = JObject.Parse(File.ReadAllText(directory + "OriginalScenes.json"));
            JObject motion = JObject.Parse(File.ReadAllText(directory + "OriginalSceneMotion.json"));
            string[] sceneNames = { "Title", "Confirm", "Download", "ServerList" };
            var scenes = new JArray(sceneNames.Select(name => ((JArray)layout["definitions"]).OfType<JObject>()
                .Single(scene => (string)scene["name"] == name).DeepClone()));
            JObject clips = (JObject)motion["clips"];
            var clipNames = scenes.SelectTokens("$..enterAnimation.source")
                .Select(source => Path.GetFileNameWithoutExtension((string)source))
                .Concat(new[] { "Title_Connect_Loop_00", "Title_TS_Loop_00" }).Distinct(StringComparer.Ordinal);
            var startupClips = new JObject(clipNames.Select(name => new JProperty(name,
                (clips[name] ?? throw new InvalidDataException("缺少启动动画：" + name)).DeepClone())));
            var keys = scenes.SelectTokens("$..resolved.texture").Values<string>().Distinct(StringComparer.Ordinal).ToArray();
            var descriptors = ((JArray)layout["textures"]).OfType<JObject>().ToDictionary(item => (string)item["key"]);
            var serialized = new SerializedObject(bootstrap);
            serialized.FindProperty("startupLayout").stringValue = new JObject { ["definitions"] = scenes }.ToString(Formatting.None);
            serialized.FindProperty("startupMotion").stringValue = new JObject {
                ["schemaVersion"] = motion["schemaVersion"].DeepClone(),
                ["titleHitBox"] = motion["titleHitBox"].DeepClone(),
                ["clips"] = startupClips
            }.ToString(Formatting.None);
            SerializedProperty textures = serialized.FindProperty("startupTextures");
            textures.arraySize = keys.Length;
            for (int i = 0; i < keys.Length; i++)
            {
                string key = keys[i];
                string asset = directory + key + ".png";
                JObject descriptor = descriptors[key];
                Texture2D texture = AssetDatabase.LoadAssetAtPath<Texture2D>(asset);
                if (texture == null || texture.name != key || ContentIntegrity.HashFile(asset) != (string)descriptor["sha256"])
                    throw new InvalidDataException("启动贴图校验失败：" + key);
                textures.GetArrayElementAtIndex(i).objectReferenceValue = texture;
            }
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        [MenuItem("Recovery/Build iOS Connection Test")]
        public static void BuildIOS()
        {
            BuildPlayer(true);
        }

        public static void BuildIOSPlayerOnly()
        {
            BuildPlayer(false);
        }

        private static void BuildPlayer(bool buildResourceFixture)
        {
            if (Application.unityVersion != CnProtocol.UnityVersion)
                throw new InvalidOperationException("Use Unity " + CnProtocol.UnityVersion + "; resource profiles are version-specific.");
            if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.iOS, BuildTarget.iOS))
                throw new InvalidOperationException("Unity iOS Build Support is not installed.");
            // Reject legacy bundle staging before exporting the actual player.
            if (Directory.Exists("Assets/StreamingAssets/RecoveryContent") ||
                Directory.GetFiles("Assets", "IosContentManifest.*", SearchOption.AllDirectories).Length != 0)
                throw new InvalidOperationException("Legacy embedded iOS content exists under Assets. Use a clean project checkout.");
            CreateScene();
            PlayerSettings.companyName = "KairiseiRecovery";
            PlayerSettings.productName = "Kairisei Recovery";
            PlayerSettings.bundleVersion = "0.0.14";
            PlayerSettings.iOS.buildNumber = "1401";
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.iOS, "local.kairisei.recovery");
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.iOS, ScriptingImplementation.IL2CPP);
            PlayerSettings.SetArchitecture(NamedBuildTarget.iOS, 1); // ARM64
            PlayerSettings.iOS.targetOSVersionString = "15.0";
            // Package the same landscape player for both device families.
            PlayerSettings.iOS.targetDevice = iOSTargetDevice.iPhoneAndiPad;
            PlayerSettings.iOS.requiresFullScreen = true;
            PlayerSettings.defaultInterfaceOrientation = UIOrientation.AutoRotation;
            PlayerSettings.allowedAutorotateToPortrait = false;
            PlayerSettings.allowedAutorotateToPortraitUpsideDown = false;
            PlayerSettings.allowedAutorotateToLandscapeLeft = true;
            PlayerSettings.allowedAutorotateToLandscapeRight = true;
            PlayerSettings.insecureHttpOption = InsecureHttpOption.AlwaysAllowed;
            string output = Path.GetFullPath("Builds/iOS");
            string[] arguments = Environment.GetCommandLineArgs();
            string serverContent = Path.GetFullPath("Builds/ServerContent");
            for (int i = 0; i + 1 < arguments.Length; i++)
            {
                if (arguments[i] == "-recoveryOutput") output = Path.GetFullPath(arguments[i + 1]);
                if (arguments[i] == "-recoveryResourceOutput") serverContent = Path.GetFullPath(arguments[i + 1]);
            }
            string separator = Path.DirectorySeparatorChar.ToString();
            string playerRoot = output.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + separator;
            string deliveryRoot = serverContent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + separator;
            if (buildResourceFixture)
            {
                if (deliveryRoot.StartsWith(playerRoot, StringComparison.OrdinalIgnoreCase) ||
                    playerRoot.StartsWith(deliveryRoot, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Use separate directories for the Xcode export and server resources.");
                RecoveryContentBuild.BuildIOS(serverContent);
            }
            BuildReport report = BuildPipeline.BuildPlayer(new BuildPlayerOptions {
                scenes = new[] { ScenePath }, locationPathName = output, target = BuildTarget.iOS, options = BuildOptions.None
            });
            if (report.summary.result != BuildResult.Succeeded)
                throw new InvalidOperationException("iOS build failed: " + report.summary.result);
            File.WriteAllText(Path.Combine(output, "recovery-build.json"), JsonUtility.ToJson(new BuildStage {
                unityVersion = Application.unityVersion, generatedAt = DateTime.UtcNow.ToString("o"),
                expectedContentId = buildResourceFixture ? null : CandidateContentId
            }, true));
            Debug.Log("Recovery connection test exported to: " + output);
        }
    }
}
