using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Kairisei.Recovery
{
    // P030 Explore. The exported Explore scene is the run itself: the original entry sends
    // ExploreStart and switches straight to it, and the scene advances one authored event at a
    // time until ExploreEnd. This keeps that shape and reuses the authored counters, event mark
    // and comment window instead of inventing a page the original does not have.
    public sealed partial class OriginalSceneRenderer
    {
        private const string ExploreScene = "Explore";
        private const string ExploreTapId = "P030-tap";
        private const float ExploreStepSeconds = 0.8f; // Explore_ActionRun -> Dash delay.

        private const string ExploreMapAddress = "explore-map-01000";
        private const string ExploreCharacterAddress = "explore-chr-100";
        private const string ExploreIdleClipAddress = "explore-chr-idle";

        private GameObject exploreWorldRoot;
        private Camera exploreWorldCamera;
        private bool exploreMapMissing;
        private bool exploreCharacterReady;
        private string explorePlayedClip = "";

        private CnExploreRun exploreRun;
        private int exploreStep;
        private bool exploreAdvance;
        private string exploreStatus = "";
        private Action exploreFinished;
        private Coroutine explorePlayback;
        private readonly Dictionary<string, long> exploreTotals = new Dictionary<string, long>();

        public bool IsExploreScene { get { return currentScene == ExploreScene; } }
        public bool ExploreMapReady { get { return exploreWorldRoot != null && !exploreMapMissing; } }
        public bool ExploreMapMissing { get { return exploreMapMissing; } }
        public bool ExploreCharacterReady { get { return exploreCharacterReady; } }
        public string ExploreAnimationName() { return explorePlayedClip; }

        // The caller owns the network. It supplies the completed run and the callback that sends
        // ExploreEnd once every authored event has been shown.
        public void ShowExploreRun(CnExploreRun run, Action finished)
        {
            if (run == null) throw new ArgumentNullException("run");
            exploreRun = run;
            exploreStep = 0;
            exploreFinished = finished;
            exploreTotals.Clear();
            exploreStatus = "探索开始。";
            BuildExploreWorld();
            RenderExplore();
            StartExplorePlayback();
        }

        public void ShowExploreStatus(string message)
        {
            exploreStatus = message ?? "";
            if (currentScene == ExploreScene) RenderExplore();
        }

        // The authored field map is the same prefab the original MapLoader resolves for
        // Stage_01000/sf_01000, imported into the world content as explore-map-01000.
        private void BuildExploreWorld()
        {
            ClearExploreWorld();
            GameObject prefab;
            try { prefab = content.Load<GameObject>(OriginalNaviModel.BundleName, ExploreMapAddress); }
            catch (Exception error) { Debug.LogWarning("Explore map unavailable: " + error.Message); exploreMapMissing = true; return; }
            if (prefab == null) { exploreMapMissing = true; return; }
            exploreMapMissing = false;
            exploreWorldRoot = new GameObject("ExploreWorld");
            exploreWorldRoot.transform.SetParent(transform, false);
            GameObject map = Instantiate(prefab, exploreWorldRoot.transform, false);
            foreach (Transform part in map.GetComponentsInChildren<Transform>(true)) part.gameObject.layer = 28;

            var cameraObject = new GameObject("ExploreCamera");
            cameraObject.transform.SetParent(exploreWorldRoot.transform, false);
            exploreWorldCamera = cameraObject.AddComponent<Camera>();
            exploreWorldCamera.clearFlags = CameraClearFlags.SolidColor;
            exploreWorldCamera.backgroundColor = Color.black;
            exploreWorldCamera.cullingMask = 1 << 28;
            exploreWorldCamera.depth = 1;
            SetCameraViewport(exploreWorldCamera);
            exploreWorldCamera.fieldOfView = 45f * (4f / 3f) / exploreWorldCamera.aspect;

            // Frame the authored map: the original camera pose is not part of the export, so the
            // whole field is fitted inside the authored UI viewport.
            // The field map carries a sky dome; framing on it would bury the ground, so the
            // ground bounds drive the camera and the dome simply fills the background.
            var bounds = new Bounds(map.transform.position, Vector3.zero);
            bool any = false;
            foreach (Renderer renderer in map.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer == null) continue;
                string part = renderer.gameObject.name.ToLowerInvariant();
                if (part.Contains("sky") || part.Contains("tenkuu") || part.Contains("sora")) continue;
                if (!any) { bounds = renderer.bounds; any = true; }
                else bounds.Encapsulate(renderer.bounds);
            }
            if (!any)
                foreach (Renderer renderer in map.GetComponentsInChildren<Renderer>(true))
                {
                    if (renderer == null) continue;
                    if (!any) { bounds = renderer.bounds; any = true; }
                    else bounds.Encapsulate(renderer.bounds);
                }
            foreach (Renderer renderer in map.GetComponentsInChildren<Renderer>(true))
            {
                string part = renderer.gameObject.name.ToLowerInvariant();
                if (!part.Contains("sky")) continue;
                Material material = renderer.sharedMaterial;
                Debug.Log("Explore sky: name=" + renderer.gameObject.name + " bounds=" + renderer.bounds +
                    " enabled=" + renderer.enabled + " active=" + renderer.gameObject.activeInHierarchy +
                    " material=" + (material == null ? "none" : material.name) +
                    " shader=" + (material == null || material.shader == null ? "none" : material.shader.name) +
                    " texture=" + (material == null || material.mainTexture == null ? "none" : material.mainTexture.name) +
                    " color=" + (material == null ? "none" : material.color.ToString()));
            }
            int rendererCount = map.GetComponentsInChildren<Renderer>(true).Length;
            Debug.Log("Explore map instance: renderers=" + rendererCount + " framed=" + any +
                " bounds=" + (any ? bounds.ToString() : "none") + " active=" + map.activeSelf);
            if (!any) return;
            // The run follows the authored road (17_road). The original camera pose is not part of
            // the export, so the camera is placed behind the runner on that road.
            Renderer road = null;
            foreach (Renderer renderer in map.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer == null) continue;
                string part = renderer.gameObject.name.ToLowerInvariant();
                if (part.Contains("road")) { road = renderer; break; }
                if (road == null && part.Contains("ground")) road = renderer;
            }
            Bounds lane = road != null ? road.bounds : bounds;
            Vector3 runDirection = lane.size.z >= lane.size.x ? Vector3.forward : Vector3.right;
            Vector3 start = new Vector3(
                runDirection == Vector3.forward ? lane.center.x : lane.min.x,
                lane.max.y,
                runDirection == Vector3.forward ? lane.min.z : lane.center.z);

            // The exported field is authored in a much larger unit scale than the character, so a
            // single readable figure height drives the model scale and the chase distance.
            float charHeight = Mathf.Max(6f, lane.size.magnitude * 0.03f);
            float chase = charHeight * 3.2f;
            Vector3 eye = start - runDirection * chase + Vector3.up * (charHeight * 1.25f);
            Vector3 target = start + runDirection * (chase * 2.2f) + Vector3.up * (charHeight * 0.55f);
            cameraObject.transform.position = eye;
            cameraObject.transform.LookAt(target);
            // The authored sky dome is a shallow bowl that sits above the ground; the run camera
            // would look under it, so the dome is widened and centred on the camera.
            foreach (Renderer renderer in map.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer == null) continue;
                if (!renderer.gameObject.name.ToLowerInvariant().Contains("sky")) continue;
                Transform dome = renderer.transform;
                // Widen the bowl, centre it on the camera and flip its winding so the inside of
                // the dome is what the chase camera sees.
                dome.localScale = new Vector3(-4f * dome.localScale.x, 4f * dome.localScale.y, 4f * dome.localScale.z);
                Vector3 offset = eye - renderer.bounds.center;
                dome.position = dome.position + new Vector3(offset.x, offset.y * 0.5f, offset.z);
                Material sky = renderer.sharedMaterial;
                Texture skyTexture = sky == null ? null : sky.mainTexture;
                Shader unlit = Shader.Find("Unlit/Texture");
                if (unlit != null && skyTexture != null)
                {
                    var replacement = new Material(unlit) { mainTexture = skyTexture };
                    renderer.sharedMaterial = replacement;
                }
                break;
            }
            BuildExploreCharacter(start + runDirection * (charHeight * 1.2f), runDirection, charHeight);
            exploreWorldCamera.nearClipPlane = 0.3f;
            exploreWorldCamera.farClipPlane = chase + bounds.size.magnitude * 2f;
            Debug.Log("Explore map camera: pos=" + cameraObject.transform.position + " chase=" + chase +
                " charHeight=" + charHeight + " lane=" + lane +
                " fov=" + exploreWorldCamera.fieldOfView + " aspect=" + exploreWorldCamera.aspect);
        }

        // The authored player model for the run, placed on the field in front of the camera.
        private void BuildExploreCharacter(Vector3 spot, Vector3 forward, float height)
        {
            GameObject prefab;
            try { prefab = content.Load<GameObject>(OriginalNaviModel.BundleName, ExploreCharacterAddress); }
            catch (Exception error) { Debug.LogWarning("Explore character unavailable: " + error.Message); return; }
            if (prefab == null) return;
            // The mot_* clip writes chr_root's position, rotation and scale every frame, so a
            // scale/pose placed on the model root would be overwritten. Put it under a container
            // and transform the container instead.
            var container = new GameObject("ExplorePlayer");
            container.transform.SetParent(exploreWorldRoot.transform, false);
            container.transform.rotation = Quaternion.LookRotation(forward, Vector3.up);
            GameObject model = Instantiate(prefab, container.transform, false);
            model.transform.localRotation = Quaternion.identity;

            foreach (Transform part in model.GetComponentsInChildren<Transform>(true)) part.gameObject.layer = 28;
            // The clip addresses bones as chr_root/chr_Spine/...; Unity resolves those paths from
            // the Animation component's own transform, so it must sit on chr_root's parent.
            Transform skeleton = null;
            foreach (Transform part in model.GetComponentsInChildren<Transform>(true))
                if (part.name == "chr_root") { skeleton = part.parent; break; }
            GameObject animationHost = skeleton != null ? skeleton.gameObject : model;
            var animation = animationHost.GetComponent<Animation>();
            if (animation == null) animation = animationHost.AddComponent<Animation>();

            // The imported clip's chr_root rotation curve has been flattened to identity because
            // pl_003 is already Y-up; its limb/spine curves still drive the authored pose.
            bool playedImported = false;
            try
            {
                AnimationClip idleClip = content.Load<AnimationClip>(OriginalNaviModel.BundleName, ExploreIdleClipAddress);
                if (idleClip != null && animation != null)
                {
                    idleClip.wrapMode = WrapMode.Loop;
                    animation.AddClip(idleClip, idleClip.name);
                    animation.Play(idleClip.name);
                    animation[idleClip.name].time = 0.1f;
                    animation.Sample();
                    playedImported = animation.IsPlaying(idleClip.name);
                    if (playedImported) explorePlayedClip = idleClip.name;
                    Debug.Log("Explore character imported clip: " + idleClip.name + " playing=" + playedImported);
                }
            }
            catch (Exception error) { Debug.LogWarning("Explore character idle clip unavailable: " + error.Message); }

            // The mot_0010_run clip is exported from the player's own animation bundle and drives
            // the same chr_root hierarchy, so the container keeps its authored forward rotation.
            Bounds modelBounds = MeasureBounds(model);
            if (!playedImported && modelBounds.size.y < Mathf.Max(modelBounds.size.x, modelBounds.size.z))
            {
                model.transform.localRotation = Quaternion.Euler(-90f, 0f, 0f);
                modelBounds = MeasureBounds(model);
            }
            if (modelBounds.size.y > 0.0001f)
            {
                float factor = height / modelBounds.size.y;
                container.transform.localScale = Vector3.one * factor;
                if (playedImported) { animation.Sample(); }
                modelBounds = MeasureBounds(model);
            }
            // Seat the container on the road; the clip's chr_root translation stays local.
            container.transform.position = new Vector3(spot.x, spot.y + (container.transform.position.y - modelBounds.min.y), spot.z);
            exploreCharacterReady = true;
            int clips = 0;
            var legacy = animationHost.GetComponent<Animation>();
            var sample = new System.Text.StringBuilder();
            if (legacy != null)
                foreach (AnimationState state in legacy)
                {
                    clips++;
                    if (sample.Length < 160 && (state.name.IndexOf("run", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        state.name.IndexOf("idle", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        state.name.IndexOf("walk", StringComparison.OrdinalIgnoreCase) >= 0))
                        sample.Append(state.name).Append(' ');
                }
            Debug.Log("Explore character animation candidates: " + sample);
            if (legacy != null)
            {
                var names = new System.Text.StringBuilder();
                int shown = 0;
                foreach (AnimationState state in legacy)
                {
                    if (state == null || shown >= 24) continue;
                    names.Append(state.name).Append(' ');
                    shown++;
                }
                Debug.Log("Explore character animation names: " + names);
            foreach (SkinnedMeshRenderer skin in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                Debug.Log("Explore character skin: name=" + skin.name + " bones=" + (skin.bones == null ? 0 : skin.bones.Length) +
                    " rootBone=" + (skin.rootBone == null ? "none" : skin.rootBone.name) +
                    " sharedMesh=" + (skin.sharedMesh == null ? "none" : skin.sharedMesh.name));
            }
            Debug.Log("Explore character clips: legacy=" + (legacy != null) +
                " count=" + clips + " animator=" + (model.GetComponentInChildren<Animator>() != null));
            Debug.Log("Explore character instance: position=" + model.transform.position +
                " renderers=" + model.GetComponentsInChildren<Renderer>(true).Length +
                " skinned=" + model.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length +
                " height=" + modelBounds.size.y + " scale=" + model.transform.localScale);
        }

        private static Bounds MeasureBounds(GameObject root)
        {
            var bounds = new Bounds(root.transform.position, Vector3.zero);
            bool any = false;
            foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer == null) continue;
                if (!any) { bounds = renderer.bounds; any = true; }
                else bounds.Encapsulate(renderer.bounds);
            }
            return bounds;
        }

        private void ClearExploreWorld()
        {
            if (exploreWorldRoot == null) return;
            exploreWorldRoot.SetActive(false);
            Destroy(exploreWorldRoot);
            exploreWorldRoot = null;
            exploreWorldCamera = null;
        }

        public void LeaveExplore()
        {
            ClearExploreWorld();
            StopExplorePlayback();
            exploreRun = null;
            exploreFinished = null;
            exploreTotals.Clear();
            Show("Home");
        }

        private void StopExplorePlayback()
        {
            if (explorePlayback != null) { StopCoroutine(explorePlayback); explorePlayback = null; }
        }

        // Explore_ActionRun waits, then Explore_ActionDash handles the event and moves on. A tap
        // during the wait skips it, matching TouchNext/InputNext.
        private void StartExplorePlayback()
        {
            StopExplorePlayback();
            if (!isActiveAndEnabled) return;
            explorePlayback = StartCoroutine(PlayExploreSteps());
        }

        private IEnumerator PlayExploreSteps()
        {
            float remaining = ExploreStepSeconds;
            while (exploreRun != null && !exploreRun.Complete)
            {
                remaining -= Time.deltaTime;
                if (exploreAdvance) remaining = 0;
                if (remaining > 0) { yield return null; continue; }
                exploreAdvance = false;
                if (!exploreRun.Advance())
                {
                    exploreStep = exploreRun.Steps.Count;
                    exploreStatus = "探索结束，正在结算。";
                    RenderExplore();
                    StopExplorePlayback();
                    Action finished = exploreFinished;
                    if (finished != null) finished();
                    yield break;
                }
                exploreStep = exploreRun.Next;
                AccumulateStep(exploreRun.Steps[exploreStep - 1]);
                RenderExplore();
                remaining = ExploreStepSeconds;
            }
            explorePlayback = null;
        }

        private void AccumulateStep(CnExploreStep step)
        {
            if (step == null) return;
            foreach (JToken token in step.Rewards)
            {
                JObject reward = token as JObject;
                if (reward == null) continue;
                long type = (long?)reward["type"] ?? 0, num = (long?)reward["num"] ?? 0;
                string counter = ExploreCounter(type);
                if (counter == null) continue;
                exploreTotals.TryGetValue(counter, out long current);
                exploreTotals[counter] = current + num;
            }
        }

        // The authored GetItemInfo labels are Gold/Exp/Bp/Card/Coin, in that order.
        private static string ExploreCounter(long type)
        {
            switch (type)
            {
                case 0: return "Label_ExpNum";
                case 4: return "Label_GoldNum";
                case 6:
                case 13: return "Label_CardNum";
                case 10: return "Label_CoinNum";
                case 12: return "Label_BpNum";
                default: return null;
            }
        }

        private void RenderExplore()
        {
            JArray authored = Definition(ExploreScene)?["nodes"] as JArray;
            if (authored == null)
            {
                ShowWorkError("探索场景资源未就绪，请连接提供该资源的服务器后重试。", null);
                return;
            }
            var nodes = new Dictionary<string, JObject>();
            foreach (JObject node in authored.OfType<JObject>())
                if ((string)node["id"] is string id) nodes[id] = (JObject)node.DeepClone();

            ApplyExploreCounters(nodes);
            ApplyExploreEvent(nodes);
            AddExploreLabels(nodes);

            ShowScene(ExploreScene, new JObject {
                { "name", ExploreScene }, { "nodes", new JArray(nodes.Values) }
            });
            BindExploreTaps();
        }

        private void ApplyExploreCounters(Dictionary<string, JObject> nodes)
        {
            foreach (string counter in new[] { "Label_GoldNum", "Label_ExpNum", "Label_BpNum", "Label_CardNum", "Label_CoinNum" })
            {
                exploreTotals.TryGetValue(counter, out long value);
                SetExploreText(nodes, counter, value.ToString(CultureInfo.InvariantCulture));
            }
            // The run has no authored button; the original leaves the run through the result page.
            foreach (string name in new[] { "Explore_GetItemInfo", "Explore_EventMark", "Explore_ChrWindow" })
                ToggleExploreNode(nodes, name, exploreRun != null);
        }

        private void ApplyExploreEvent(Dictionary<string, JObject> nodes)
        {
            CnExploreStep step = exploreRun == null || exploreStep >= exploreRun.Steps.Count
                ? null : exploreRun.Steps[exploreStep];
            if (step == null)
            {
                SetExploreText(nodes, "Label_Comment", exploreStatus);
                SetExploreText(nodes, "Label_Name", exploreRun == null ? "" : exploreRun.StageName);
                return;
            }
            string summary = DescribeExploreStep(step);
            SetExploreText(nodes, "Label_Comment", summary);
            // The authored window sprite sits at depth 6 while its own label is depth 2, so the
            // exported ordering would draw the text behind the bubble.
            SetExploreDepth(nodes, "Label_Comment", 7);
            SetExploreText(nodes, "Label_Name", exploreRun.StageName);
            SetExploreDepth(nodes, "Label_Name", 7);
            SetExploreText(nodes, "Label_ExpNum", (exploreTotals.ContainsKey("Label_ExpNum") ? exploreTotals["Label_ExpNum"] : 0).ToString(CultureInfo.InvariantCulture));
        }

        private static string DescribeExploreStep(CnExploreStep step)
        {
            if (step.Kind == CnExploreStepKind.Empty) return "什么也没有发生。";
            var text = new System.Text.StringBuilder(step.Kind == CnExploreStepKind.Treasure ? "宝箱：" : "发现：");
            bool first = true;
            foreach (JToken token in step.Rewards)
            {
                if (!first) text.Append("、");
                first = false;
                text.Append(DescribeExploreReward(token as JObject));
            }
            if (first) text.Append("空");
            return text.ToString();
        }

        private static string DescribeExploreReward(JObject reward)
        {
            if (reward == null) return "奖励";
            // result_rewards rows wrap the settled reward in a "reward" object.
            if (reward["reward"] is JObject settled) reward = settled;
            long type = (long?)reward["type"] ?? 0, typeId = (long?)reward["reward_typeid"] ?? 0, num = (long?)reward["num"] ?? 0;
            string name;
            switch (type)
            {
                case 0: name = "经验"; break;
                case 4: name = "金币"; break;
                case 6:
                case 13: name = "卡牌 " + typeId; break;
                case 8: name = "道具 " + typeId; break;
                case 9: name = "友情点"; break;
                case 10: name = "水晶"; break;
                case 12: name = "战斗点"; break;
                case 15: name = "球 " + typeId; break;
                case 19: name = "伙伴 " + typeId; break;
                default: name = "奖励 " + type + "/" + typeId; break;
            }
            return name + "×" + num.ToString(CultureInfo.InvariantCulture);
        }

        // The authored scene carries no free-form status line and no full-screen skip target, so
        // one label and one invisible hit area are added. Nothing authored is moved or replaced.
        private void AddExploreLabels(Dictionary<string, JObject> nodes)
        {
            if (!nodes.ContainsKey(ExploreTapId))
                nodes[ExploreTapId] = new JObject {
                    { "id", ExploreTapId }, { "parent", null }, { "name", "Explore_Skip" },
                    { "active", exploreRun != null }, { "position", new JArray(0, 0, -2) },
                    { "scale", new JArray(720, 1280, 1) }, { "rotation", new JArray(0, 0, 0, 1) },
                    { "scripts", new JArray() },
                    { "widgets", new JArray(new JObject {
                        { "id", ExploreTapId + "-widget" }, { "kind", "UIHitArea" }, { "enabled", true },
                        { "depth", -2 }, { "pivot", 4 }, { "color", new JArray(1, 1, 1, 0) }
                    }) }
                };
            const string id = "P030-status-label";
            if (nodes.TryGetValue(id, out JObject existing))
            {
                SetExploreWidgetText(existing, exploreStatus);
                return;
            }
            string parent = null;
            foreach (KeyValuePair<string, JObject> pair in nodes)
                if ((string)pair.Value["name"] == "Explore_ChrWindow") { parent = pair.Key; break; }
            if (parent == null) return;
            nodes[id] = new JObject {
                { "id", id }, { "parent", parent }, { "name", "Explore_Status" },
                { "active", true }, { "position", new JArray(0, -86, -1) }, { "scale", new JArray(1, 1, 1) },
                { "rotation", new JArray(0, 0, 0, 1) }, { "scripts", new JArray() },
                { "widgets", new JArray(new JObject {
                    { "id", id + "-widget" }, { "kind", "UILabel" }, { "enabled", true },
                    { "depth", 8 }, { "pivot", 4 }, { "color", new JArray(0f, 0f, 0f, 1f) },
                    { "text", exploreStatus }, { "maxLineWidth", 420 }
                }) }
            };
        }

        private static void SetExploreWidgetText(JObject node, string text)
        {
            if (node["widgets"] is JArray widgets && widgets.Count > 0 && widgets[0] is JObject widget)
                widget["text"] = text;
        }

        private static void SetExploreText(Dictionary<string, JObject> nodes, string name, string text)
        {
            foreach (KeyValuePair<string, JObject> pair in nodes)
            {
                if ((string)pair.Value["name"] != name) continue;
                SetExploreWidgetText(pair.Value, text);
                return;
            }
        }

        private static void SetExploreDepth(Dictionary<string, JObject> nodes, string name, int depth)
        {
            foreach (KeyValuePair<string, JObject> pair in nodes)
            {
                if ((string)pair.Value["name"] != name) continue;
                if (pair.Value["widgets"] is JArray widgets && widgets.Count > 0 && widgets[0] is JObject widget)
                    widget["depth"] = depth;
                return;
            }
        }

        private static void ToggleExploreNode(Dictionary<string, JObject> nodes, string name, bool active)
        {
            foreach (KeyValuePair<string, JObject> pair in nodes)
                if ((string)pair.Value["name"] == name) { pair.Value["active"] = active; return; }
        }

        // Tap anywhere on the authored scene to skip the current wait, like TouchNext.
        private void BindExploreTaps()
        {
            for (int index = 0; index < widgets.Count; index++)
            {
                Widget widget = widgets[index];
                if (widget.Node == null || (string)widget.Node["id"] != ExploreTapId) continue;
                widget.Click = () => exploreAdvance = true;
            }
        }

        // The original settles on the Result scene (scene 13), which the work content already
        // carries for solo battles. Only rows the server settled are shown; the Confirm window is
        // the fallback when that scene or its controls are unavailable.
        public void ShowExploreSettlement(CnExploreSettlement settlement, long ap, Action retry, Action home)
        {
            if (settlement == null) throw new ArgumentNullException("settlement");
            exploreRun = null;
            exploreFinished = null;
            StopExplorePlayback();
            ClearExploreWorld();
            if (TryShowExploreResult(settlement, ap, retry, home, 0)) return;
            var message = new System.Text.StringBuilder();
            if (settlement.Rewards.Count == 0) message.Append("本次探索没有获得奖励。");
            foreach (JToken token in settlement.Rewards)
            {
                if (message.Length > 0) message.Append('\n');
                message.Append(DescribeExploreReward(token as JObject));
            }
            message.Append("\n剩余体力 ").Append(ap.ToString(CultureInfo.InvariantCulture));
            if (settlement.Wire["is_result_reward_in_present_box"] is JToken present && (long?)present == 1)
                message.Append("，奖励已发送至邮件。");
            bool again = CnExplorePolicy.CanRetry(ap) && retry != null;
            ShowConfirmation("探索结果", message.ToString(), again ? "再次探索" : "返回主页",
                again ? retry : home, again ? "返回主页" : null, again ? home : null);
        }

        private bool TryShowExploreResult(CnExploreSettlement settlement, long ap, Action retry, Action home, int firstReward)
        {
            if (!CanOpenWork()) return false;
            Dictionary<string, JObject> source;
            try { source = WorkNodeIndex("Result"); }
            catch (Exception) { return false; }
            if (!source.ContainsKey("130") || !source.ContainsKey("124") || !source.ContainsKey("386")) return false;
            if (!(source["130"]["widgets"] is JArray background) || background.Count == 0 ||
                !(background[0]["resolved"] is JObject)) return false;
            if (!(source["386"]["widgets"] is JArray nextWidgets) || nextWidgets.Count == 0 ||
                !(nextWidgets[0]["resolved"] is JObject)) return false;

            // CopyWorkNode also brings the authored ancestors, which Build requires to resolve
            // parent links; this page is then re-rooted instead of keeping the battle layout.
            // CopyWorkNode also brings the authored ancestors, so every parent link resolves and
            // the page keeps the authored geometry instead of a re-rooted approximation.
            var nodes = new Dictionary<string, JObject>();
            foreach (string id in new[] { "130", "124", "386", "469", "403", "95", "454" })
                if (source.ContainsKey(id)) CopyWorkNode(source, nodes, id);

            JArray size = (JArray)nodes["130"]["widgets"][0]["resolved"]["imageSize"];
            float ratio = (float)size[0] / (float)size[1];
            float width = Mathf.Max(640 * sceneCamera.aspect, 640 * ratio);
            nodes["130"]["scale"] = new JArray(width, width / ratio, 1);
            nodes["130"]["widgets"][0]["depth"] = -40;

            var output = new JArray();
            foreach (JObject node in nodes.Values) output.Add(node);
            // The exported reward list and buttons are parked offscreen for the shared page, so
            // the same authored nodes are moved onto the centre anchor like the solo result.
            nodes["124"]["parent"] = "403";
            nodes["124"]["position"] = new JArray(0, 120, 0);
            SetWorkAxis(nodes["95"], 0, 0);
            SetWorkAxis(nodes["454"], 0, 0);
            nodes["386"]["position"] = new JArray(-96, 27, 0);
            nodes["386"]["scale"] = new JArray(165, 78, 1);
            nodes["386"]["widgets"][0]["pivot"] = 4;
            nodes["386"]["deckAction"] = "explore-result-next";
            // SideBtn_Retry is authored on node 469 under Result_RetryBtn; the containers carry
            // no widget of their own, so the sprite node is the tappable one.
            bool retryShown = false;
            if (CnExplorePolicy.CanRetry(ap) && retry != null && nodes.TryGetValue("469", out JObject retryButton) &&
                retryButton["widgets"] is JArray retryWidgets && retryWidgets.Count > 0 && retryWidgets[0]["resolved"] is JObject)
            {
                retryButton["position"] = new JArray(-96, -60, 0);
                retryButton["scale"] = new JArray(165, 78, 1);
                retryWidgets[0]["pivot"] = 4;
                retryButton["deckAction"] = "explore-result-retry";
                retryShown = true;
            }

            BattleLabel(output, "explore-result-title", "124", new Vector2(0, 30), 26, "探索奖励");
            BattleLabel(output, "explore-result-ap", "124", new Vector2(0, -24 - 4 * 57), 20,
                "剩余体力 " + ap.ToString(CultureInfo.InvariantCulture));
            // result_rewards rows wrap the settled reward in a "reward" object; the shared
            // result helpers work on the inner reward row.
            var rewards = new List<JObject>();
            foreach (JToken token in settlement.Rewards)
                if (token is JObject row) rewards.Add(row["reward"] as JObject ?? row);
            if (rewards.Count == 0)
                BattleLabel(output, "explore-result-empty", "124", new Vector2(0, -28), 23, "无奖励");
            int shown = Math.Min(ResultRewardsPerPage, rewards.Count - firstReward);
            JObject tileTemplate = source.ContainsKey("91") ? source["91"] : null;
            for (int index = 0; index < shown; index++)
            {
                string slot = "explore-reward-" + index;
                int y = -24 - index * 57;
                JObject reward = rewards[firstReward + index];
                if (IsSoloCardReward(reward) && tileTemplate != null)
                {
                    JObject card = WorkCardDefinition((long)reward["reward_typeid"]);
                    string portrait = WorkCardPortrait((long?)card?["normalPicture"] ?? 0);
                    if (portrait != null)
                    {
                        var at = new Vector2(-138, y);
                        JObject tile = BattleNode(tileTemplate, slot, "124", at);
                        tile["scale"] = new JArray(46, 46, 1);
                        output.Add(tile);
                        JObject image = BattleNode(tileTemplate, slot + "-portrait", "124", at);
                        image["scale"] = new JArray(41, 41, 1);
                        image["widgets"][0]["depth"] = 2;
                        image["widgets"][0]["resolved"] = new JObject { { "texture", portrait }, { "uv", new JArray(0, 0, 1, 1) } };
                        output.Add(image);
                    }
                }
                string sourceLabel = SoloResultRewardLabel(reward);
                if (sourceLabel != null)
                    BattleLabel(output, slot + "-source", "124", new Vector2(16, y + 13), 15, sourceLabel);
                BattleLabel(output, slot + "-caption", "124", new Vector2(16, sourceLabel == null ? y : y - 10),
                    22, DescribeSoloReward(reward));
            }

            int next = firstReward + shown;
            deckActions.Clear();
            deckActions["explore-result-next"] = next < rewards.Count
                ? (Action)(() => TryShowExploreResult(settlement, ap, retry, home, next))
                : home;
            if (retryShown) deckActions["explore-result-retry"] = retry;
            workPage = null;
            CloseDialog();
            ShowScene(SoloResultScene, new JObject { { "name", SoloResultScene }, { "nodes", output } });
            return true;
        }
    }
}
