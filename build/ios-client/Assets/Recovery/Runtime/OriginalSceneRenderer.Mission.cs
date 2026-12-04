using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Kairisei.Recovery
{
    // P016 每日任务. The exported Mission scene keeps its authored chrome: tabs, side buttons,
    // back/home and the row frame. Only the rows, the tab selection and the row actions are
    // rebuilt from /MissionShow, so nothing here invents layout the original scene lacks.
    public sealed partial class OriginalSceneRenderer
    {
        private const string MissionScene = "Mission";
        // The exported picker authors a 200px row with a 12px margin inside a 479px window,
        // so two rows fit exactly; the authored template sits at the picker's base position.
        private const int MissionVisibleRows = 2;
        private const float MissionRowPitch = 212f;
        private const float MissionRowBaseY = -106f;
        private const float MissionRowBaseX = 430f;
        private const string MissionRowTemplate = "72";
        // Mission.cs loads 05_Image_Assets/bg/Bg_Cmn00 into the authored Bg_Mission00 UITexture.
        private const string MissionBackgroundNode = "44";
        private const string MissionBackgroundTexture = "mission-bg";
        private static readonly Dictionary<long, string> MissionCurrencyIcons = new Dictionary<long, string> {
            { 4, "mission-icon-gold" }, { 9, "mission-icon-friend" }, { 10, "mission-icon-crystal" }
        };

        private IReadOnlyList<CnMission> missions = new List<CnMission>();
        private bool missionHistory;
        private int missionTab;
        private int missionFirst;
        private Action missionBack;
        private Action missionAllReceive;
        private Action<int> missionReceive;
        private Action<int> missionDetail;
        private Action<int> missionChallenge;
        private Action missionPresent;
        private Action missionEvent;
        private Action missionRetry;

        // The page shows a fixed row window; the server list can be longer, so paging mirrors the
        // original picker instead of relying on clipping the exporter never produced.
        public void OpenMissions(IReadOnlyList<CnMission> rows, int tab, bool history, int first,
            Action back, Action allReceive, Action<int> receive, Action<int> detail, Action<int> challenge,
            Action present, Action evt, Action retry)
        {
            missions = rows ?? new List<CnMission>();
            missionTab = tab;
            missionHistory = history;
            missionBack = back;
            missionAllReceive = allReceive;
            missionReceive = receive;
            missionDetail = detail;
            missionChallenge = challenge;
            missionPresent = present;
            missionEvent = evt;
            missionRetry = retry;
            missionFirst = Mathf.Max(0, first);
            RenderMission();
        }

        public void SetMissionRows(IReadOnlyList<CnMission> rows, bool history)
        {
            missions = rows ?? new List<CnMission>();
            missionHistory = history;
            missionFirst = Mathf.Clamp(missionFirst, 0, Mathf.Max(0, MissionRows().Count - 1));
            if (currentScene == MissionScene) RenderMission();
        }

        // Switching tabs or paging re-frames the same authored scene definition.
        public void SelectMissionTab(int tab)
        {
            if (missionTab == tab) return;
            missionTab = tab;
            missionFirst = 0;
            if (currentScene == MissionScene) RenderMission();
        }

        public void ScrollMissions(int direction)
        {
            List<CnMission> rows = MissionRows();
            int first = Mathf.Clamp(missionFirst + direction * MissionVisibleRows, 0,
                Mathf.Max(0, rows.Count - 1) / MissionVisibleRows * MissionVisibleRows);
            if (first == missionFirst) return;
            missionFirst = first;
            if (currentScene == MissionScene) RenderMission();
        }

        public CnMission MissionAt(int index)
        {
            List<CnMission> rows = MissionRows();
            return index >= 0 && index < rows.Count ? rows[index] : null;
        }

        // The original Mission_InfoWindow prefab is not part of the exported scene set yet, so the
        // detail view reuses the restored Confirm window and shows the authored fields verbatim.
        public void ShowMissionDetail(CnMission mission)
        {
            if (mission == null) return;
            var message = new System.Text.StringBuilder();
            if (!String.IsNullOrEmpty(mission.Description)) message.Append(mission.Description);
            string progress = MissionProgress(mission);
            if (progress.Length > 0) message.Append(message.Length > 0 ? "\n" : "").Append("进度 ").Append(progress);
            string limit = MissionLimitTime(mission);
            if (limit.Length > 0) message.Append(message.Length > 0 ? "\n" : "").Append(limit);
            JArray rewards = mission.Rewards ?? new JArray();
            if (rewards.Count > 0)
            {
                message.Append(message.Length > 0 ? "\n" : "").Append("奖励：");
                for (int i = 0; i < rewards.Count; i++)
                {
                    if (i > 0) message.Append("、");
                    message.Append(DescribeMissionReward(rewards[i] as JObject));
                }
            }
            if (message.Length == 0) message.Append("该任务没有更多说明。");
            string openUrl = mission.OpenUrl;
            if (String.IsNullOrEmpty(openUrl) || mission.State != 0)
            {
                ShowConfirmation(mission.Title, message.ToString(), "确定", null);
                return;
            }
            // Only a still-open task with an authored URL offers the original 前往 action.
            ShowConfirmation(mission.Title, message.ToString(), "前往", () => owner.ChallengeOriginalMissionUrl(openUrl));
        }

        public void ShowMissionRewardResult(CnMissionReward reward, Action afterClose)
        {
            var message = new System.Text.StringBuilder();
            message.Append("已领取 ").Append(reward.Claimed.Count).Append(" 个任务奖励，奖励已发送至邮件。");
            foreach (CnMission mission in reward.Claimed) message.Append("\n· ").Append(mission.Title);
            ShowConfirmation("任务奖励", message.ToString(), "确定", afterClose);
        }

        // Reward kinds mirror the solo result description so both pages name rewards the same way.
        private string DescribeMissionReward(JObject reward)
        {
            if (reward == null) return "奖励";
            long type = (long?)reward["type"] ?? 0;
            long typeId = (long?)reward["reward_typeid"] ?? 0;
            long num = (long?)reward["num"] ?? 0;
            string name;
            switch (type)
            {
                case 0: name = "经验"; break;
                case 4: name = "金币"; break;
                case 6:
                case 13:
                    JObject card = WorkCardDefinition(typeId);
                    name = card == null ? "卡牌 " + typeId : WorkCardName(typeId, card);
                    break;
                case 8: name = "道具 " + typeId; break;
                case 9: name = "友情点"; break;
                case 10: name = "水晶"; break;
                case 12: name = "战斗点"; break;
                case 15: name = "球 " + typeId; break;
                case 19: name = "伙伴 " + typeId; break;
                default: name = "奖励 " + type + "/" + typeId; break;
            }
            return name + " × " + num.ToString(CultureInfo.InvariantCulture);
        }

        public List<CnMission> ClaimableMissions()
        {
            return MissionRows().Where(row => row.State == 1).ToList();
        }

        private List<CnMission> MissionRows()
        {
            var rows = new List<CnMission>();
            foreach (CnMission row in missions)
                if (row != null && row.TabType == missionTab && (row.State == 2) == missionHistory) rows.Add(row);
            return rows;
        }

        private void RenderMission()
        {
            JArray authored = Definition(MissionScene)?["nodes"] as JArray;
            if (authored == null)
            {
                ShowWorkError("每日任务场景资源未就绪，请连接提供该资源的服务器后重试。", missionRetry);
                return;
            }

            var source = new Dictionary<string, JObject>();
            foreach (JObject node in authored.OfType<JObject>())
                if ((string)node["id"] is string id) source[id] = node;
            if (!source.ContainsKey(MissionRowTemplate))
            {
                ShowWorkError("每日任务列表模板缺失，无法显示任务。", missionRetry);
                return;
            }

            // The exported chrome sits on the first frame of its entry animation: Mission_BoxList
            // starts at x -1000 and every side button at x +500. Dropping the animation would leave
            // the whole page off screen, so it plays on the way in and settles afterwards.
            bool enter = currentScene != MissionScene;
            var nodes = new Dictionary<string, JObject>();
            foreach (string id in MissionChrome)
                if (source.ContainsKey(id)) CopyMissionChrome(source, nodes, id, enter);

            // Card rewards draw the same portrait the deck pages use; the catalog is optional, so a
            // missing work bundle leaves the authored ItamBase frame rather than failing the page.
            EnsureWorkCardCatalog();

            List<CnMission> rows = MissionRows();
            missionFirst = Mathf.Clamp(missionFirst, 0, Mathf.Max(0, rows.Count - 1));
            ApplyMissionTabs(nodes);
            ApplyMissionSideButtons(nodes, rows);
            ApplyMissionEmptyState(nodes, rows);
            ApplyMissionScroll(nodes, rows);

            int shown = Math.Min(MissionVisibleRows, rows.Count - missionFirst);
            for (int slot = 0; slot < shown; slot++)
                AddMissionRow(source, nodes, slot, missionFirst + slot, rows[missionFirst + slot]);

            // The authored template itself is never shown; every visible row is a copy.
            if (nodes.TryGetValue(MissionRowTemplate, out JObject template)) template["active"] = false;

            ShowScene(MissionScene, new JObject { { "name", MissionScene }, { "nodes", new JArray(nodes.Values) } });
            BuildWorkHud();
        }

        // CopyWorkNode strips entry animations because work pages redraw in place. Mission chrome
        // needs the opposite on the first draw and the settled pose on every later redraw, so the
        // animation is kept once and then replaced by its final frame values.
        private void CopyMissionChrome(Dictionary<string, JObject> source, Dictionary<string, JObject> destination, string id, bool enter)
        {
            if (id == null || destination.ContainsKey(id) || !source.ContainsKey(id)) return;
            JObject node = (JObject)source[id].DeepClone();
            CopyMissionChrome(source, destination, (string)node["parent"], enter);
            JObject animation = node["enterAnimation"] as JObject;
            if (!enter && animation != null) SettleMissionNode(node, animation);
            if (id == MissionBackgroundNode) AttachMissionBackground(node);
            destination.Add(id, node);
        }

        // The authored UITexture has no texture reference; the original page binds Bg_Cmn00
        // asynchronously after start, so the recovered page binds the same exported bytes.
        private static void AttachMissionBackground(JObject node)
        {
            if (!(node["widgets"] is JArray widgets) || widgets.Count == 0) return;
            var widget = (JObject)widgets[0];
            widget["resolved"] = new JObject {
                { "texture", MissionBackgroundTexture }, { "uv", new JArray(0, 0, 1, 1) }
            };
        }

        // The entry clips end at the authored rest pose, so the last key of each track is the
        // position and opacity the node should keep after the animation is gone.
        private static void SettleMissionNode(JObject node, JObject animation)
        {
            foreach (JObject track in (animation["position"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
            {
                JObject last = (track["keys"] as JArray)?.OfType<JObject>().LastOrDefault();
                JArray value = last?["value"] as JArray;
                if (value != null && value.Count >= 3) node["position"] = new JArray(value[0], value[1], value[2]);
            }
            node["enterAnimation"] = null;
        }

        private void ApplyMissionTabs(Dictionary<string, JObject> nodes)
        {
            // TabType 0/1/3 are the three published tabs; 2 exists in the enum but has no tab node.
            int[] tabs = { 0, 1, 3 };
            string[] sprites = { "26", "32", "77" };
            string[] bases = { "41", "67", "2" };
            for (int i = 0; i < tabs.Length; i++)
            {
                bool selected = tabs[i] == missionTab;
                if (nodes.TryGetValue(sprites[i], out JObject sprite))
                {
                    sprite["missionTab"] = tabs[i];
                    SetMissionFrame(sprite, selected ? "Mission_Tag_0" + (i + 1) + "_01" : "Mission_Tag_0" + (i + 1) + "_00");
                }
                if (nodes.TryGetValue(bases[i], out JObject basis))
                    SetMissionFrame(basis, selected ? "Cmn_TagBase_01" : "Cmn_TagBase_00");
            }
        }

        // Recompute the atlas slice from the exported frame rectangle so a swapped frame keeps
        // the authored pivot and slicing metadata.
        private static void SetMissionFrame(JObject node, string frame)
        {
            if (!(node["widgets"] is JArray widgets) || widgets.Count == 0) return;
            JObject widget = (JObject)widgets[0];
            if ((string)widget["frame"] == frame) return;
            if (!MissionFrames.TryGetValue(frame, out Rect origin)) return;
            widget["frame"] = frame;
            JObject resolved = widget["resolved"] as JObject ?? new JObject();
            widget["resolved"] = resolved;
            resolved["uv"] = new JArray(origin.x / 1024f, 1f - (origin.y + origin.height) / 1024f,
                origin.width / 1024f, origin.height / 1024f);
            resolved["outer"] = new JArray(origin.x, origin.y, origin.width, origin.height);
        }

        private void ApplyMissionSideButtons(Dictionary<string, JObject> nodes, List<CnMission> rows)
        {
            // Only the widget-bearing child of each authored side slot can receive a click.
            if (nodes.TryGetValue("74", out JObject all))
            {
                all["missionAction"] = "all";
                all["active"] = !missionHistory;
            }
            if (nodes.TryGetValue("76", out JObject log))
            {
                log["missionAction"] = "history";
                SetMissionFrame(log, missionHistory ? "SideBtn_Mission_00" : "SideBtn_GetLog_00");
            }
            if (nodes.TryGetValue("12", out JObject present)) present["missionAction"] = "present";
            if (nodes.TryGetValue("27", out JObject evt)) evt["missionAction"] = "event";
            // Mission.cs shows the present-box button for a normal entry and the event button
            // only when the page was entered from an event (is_event). The recovered entry is
            // always the normal one, so mirror that branch instead of the authored inactive slot.
            if (nodes.TryGetValue("11", out JObject presentSlot)) presentSlot["active"] = true;
            if (nodes.TryGetValue("38", out JObject eventSlot)) eventSlot["active"] = false;
            if (nodes.TryGetValue("70", out JObject back)) back["missionAction"] = "back";
            if (nodes.TryGetValue("57", out JObject home)) home["missionAction"] = "home";
        }

        private static void ApplyMissionEmptyState(Dictionary<string, JObject> nodes, List<CnMission> rows)
        {
            if (nodes.TryGetValue("17", out JObject blank)) blank["active"] = rows.Count == 0;
        }

        private void ApplyMissionScroll(Dictionary<string, JObject> nodes, List<CnMission> rows)
        {
            int pages = Mathf.Max(1, Mathf.CeilToInt(rows.Count / (float)MissionVisibleRows));
            int page = Mathf.Clamp(missionFirst / MissionVisibleRows, 0, pages - 1);
            if (!nodes.TryGetValue("6", out JObject thumb)) return;
            float height = 479f / pages;
            thumb["scale"] = new JArray(18, height, 1);
            thumb["position"] = new JArray(0, -40f - (479f - height) * page / Mathf.Max(1, pages - 1), 0);
        }

        private void AddMissionRow(Dictionary<string, JObject> source, Dictionary<string, JObject> nodes,
            int slot, int index, CnMission mission)
        {
            var row = new Dictionary<string, JObject>();
            foreach (string id in MissionRowNodes)
                if (source.ContainsKey(id)) CopyWorkRow(source, row, id, MissionRowTemplate);

            // Row copies keep their authored local offsets; only the template root moves per slot.
            // A parent stays authored unless the parent is itself part of the row subtree.
            foreach (KeyValuePair<string, JObject> pair in row)
            {
                JObject node = pair.Value;
                string parent = (string)node["parent"];
                node["id"] = MissionRowKey(pair.Key, slot);
                node["parent"] = MissionRowNodes.Contains(parent) ? MissionRowKey(parent, slot) : parent;
                node["enterAnimation"] = null;
                node["active"] = true;
                if (pair.Key == MissionRowTemplate)
                    node["position"] = new JArray(MissionRowBaseX, MissionRowBaseY - MissionRowPitch * slot, 0);
                nodes[(string)node["id"]] = node;
            }

            SetMissionText(nodes, MissionRowKey("59", slot), mission.Title);
            SetMissionText(nodes, MissionRowKey("19", slot), MissionProgress(mission));
            SetMissionText(nodes, MissionRowKey("42", slot), MissionLimitTime(mission));

            bool claimed = mission.State == 2;
            bool claimable = mission.State == 1;
            bool challenge = mission.State == 0 && !String.IsNullOrEmpty(mission.OpenUrl);
            ToggleMissionNode(nodes, MissionRowKey("7", slot), claimed);
            ToggleMissionNode(nodes, MissionRowKey("42", slot), !claimed && mission.ClearLimitTime > 0);
            ToggleMissionNode(nodes, MissionRowKey("28", slot), claimable);
            ToggleMissionNode(nodes, MissionRowKey("19", slot), mission.ProgressShowType == 1);

            // 领取 collects a claimable reward; 前往 opens the authored challenge URL.
            if (nodes.TryGetValue(MissionRowKey("66", slot), out JObject get))
            {
                get["missionAction"] = claimable ? "receive" : challenge ? "challenge" : "";
                get["missionRow"] = index;
                get["active"] = claimable || challenge;
            }
            if (nodes.TryGetValue(MissionRowKey("53", slot), out JObject getSlot))
                getSlot["active"] = claimable || challenge;
            if (nodes.TryGetValue(MissionRowKey("78", slot), out JObject detail))
            {
                detail["missionAction"] = "detail";
                detail["missionRow"] = index;
            }

            AddMissionRewards(nodes, slot, mission);
        }

        private static string MissionRowKey(string authoredId, int slot)
        {
            return authoredId + "_" + slot.ToString(CultureInfo.InvariantCulture);
        }

        private void AddMissionRewards(Dictionary<string, JObject> nodes, int slot, CnMission mission)
        {
            string[] slots = { "64", "50", "43", "9" };
            JArray rewards = mission.Rewards ?? new JArray();
            for (int i = 0; i < slots.Length; i++)
            {
                string id = MissionRowKey(slots[i], slot);
                if (!nodes.TryGetValue(id, out JObject node)) continue;
                if (i >= rewards.Count || !(rewards[i] is JObject reward))
                {
                    node["active"] = false;
                    continue;
                }
                node["active"] = true;
                AddMissionRewardIcon(nodes, id, reward);
            }
        }

        // Currency rewards use the original item icon atlas; cards use the deck portrait.
        private void AddMissionRewardIcon(Dictionary<string, JObject> nodes, string parent, JObject reward)
        {
            long type = (long?)reward["type"] ?? 0;
            if (MissionCurrencyIcons.TryGetValue(type, out string currency))
            {
                AddMissionRewardIcon(nodes, parent, currency, false);
                return;
            }
            if (type != 6 && type != 13) return;
            JObject card = WorkCardDefinition((long?)reward["reward_typeid"] ?? 0);
            long picture = (long?)card?["normalPicture"] ?? 0;
            string portrait = picture > 0 ? WorkCardPortrait(picture) : null;
            if (portrait != null) AddMissionRewardIcon(nodes, parent, portrait, true);
        }

        private static void AddMissionRewardIcon(Dictionary<string, JObject> nodes, string parent, string texture, bool workBundle)
        {
            nodes[parent + "-icon"] = new JObject {
                { "id", parent + "-icon" }, { "parent", parent }, { "name", "Mission_RewardIcon" },
                { "active", true }, { "position", new JArray(0, 0, -1) }, { "scale", new JArray(92, 92, 1) },
                { "rotation", new JArray(0, 0, 0, 1) }, { "scripts", new JArray() },
                { "widgets", new JArray(new JObject {
                    { "id", parent + "-icon-w" }, { "kind", "UISprite" }, { "enabled", true }, { "depth", 1 },
                    { "pivot", 4 }, { "color", new JArray(1, 1, 1, 1) }, { "workCardIcon", workBundle },
                    { "resolved", new JObject { { "texture", texture }, { "uv", new JArray(0, 0, 1, 1) } } }
                }) }
            };
        }

        private static string MissionProgress(CnMission mission)
        {
            if (mission.ProgressShowType != 1) return "";
            return mission.ProgressNow.ToString(CultureInfo.InvariantCulture) + "/" +
                mission.ProgressMax.ToString(CultureInfo.InvariantCulture);
        }

        // The server sends an absolute deadline; the original label reads "剩余○小时".
        private static string MissionLimitTime(CnMission mission)
        {
            if (mission.ClearLimitTime <= 0) return "";
            long remaining = mission.ClearLimitTime - DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (remaining <= 0) return "已结束";
            long hours = remaining / 3600;
            if (hours >= 1) return "剩余" + hours.ToString(CultureInfo.InvariantCulture) + "小时";
            return "剩余" + Math.Max(1, remaining / 60).ToString(CultureInfo.InvariantCulture) + "分钟";
        }

        private static void SetMissionText(Dictionary<string, JObject> nodes, string id, string text)
        {
            if (!nodes.TryGetValue(id, out JObject node)) return;
            if (!(node["widgets"] is JArray widgets) || widgets.Count == 0) return;
            widgets[0]["text"] = text ?? "";
        }

        private static void ToggleMissionNode(Dictionary<string, JObject> nodes, string id, bool active)
        {
            if (nodes.TryGetValue(id, out JObject node)) node["active"] = active;
        }

        private bool BindMissionAction(Widget widget)
        {
            JObject node = widget.Node;
            if ((int?)node["missionTab"] is int tab)
            {
                widget.Click = () => SelectMissionTab(tab);
                return true;
            }
            if ((string)node["missionAction"] is not string action || action.Length == 0) return false;
            int row = (int?)node["missionRow"] ?? -1;
            switch (action)
            {
                case "all": widget.Click = missionAllReceive; break;
                case "history": widget.Click = () => owner.ToggleOriginalMissionHistory(); break;
                case "present": widget.Click = missionPresent; break;
                case "event": widget.Click = missionEvent; break;
                case "back":
                case "home": widget.Click = missionBack; break;
                case "receive": widget.Click = () => missionReceive?.Invoke(row); break;
                case "challenge": widget.Click = () => missionChallenge?.Invoke(row); break;
                case "detail": widget.Click = () => missionDetail?.Invoke(row); break;
                default: return false;
            }
            // The shared hit test already spans the whole authored sprite: BuildImage emits a unit
            // quad scaled by localScale and WidgetContains tests in that unit space.
            return true;
        }

        private static readonly string[] MissionChrome = {
            "3", "47", "54", "5", "62", "49", "22", "63", "26", "32", "77", "41", "67", "2", "31",
            "17", "36", "75", "37", "8", "6", "25", "44",
            "39", "24", "74", "40", "35", "76", "11", "15", "12", "38", "71", "27",
            "10", "65", "70", "20", "61", "57"
        };

        private static readonly string[] MissionRowNodes = {
            "72", "51", "59", "19", "7", "42", "28", "45", "16", "78", "53", "55", "66",
            "64", "23", "79", "50", "21", "1", "43", "48", "68", "9", "13", "14"
        };

        // Frame rectangles come from the exported Mission atlas (1024x1024, unrotated, untrimmed).
        private static readonly Dictionary<string, Rect> MissionFrames = new Dictionary<string, Rect> {
            { "Mission_Tag_01_00", new Rect(183, 350, 170, 38) }, { "Mission_Tag_01_01", new Rect(368, 318, 170, 38) },
            { "Mission_Tag_02_00", new Rect(539, 293, 170, 38) }, { "Mission_Tag_02_01", new Rect(368, 279, 170, 38) },
            { "Mission_Tag_03_00", new Rect(382, 240, 170, 38) }, { "Mission_Tag_03_01", new Rect(382, 201, 170, 38) },
            { "Cmn_TagBase_00", new Rect(646, 576, 111, 68) }, { "Cmn_TagBase_01", new Rect(831, 533, 111, 68) },
            { "SideBtn_GetLog_00", new Rect(685, 430, 145, 145) }, { "SideBtn_Mission_00", new Rect(166, 389, 145, 145) }
        };
    }
}
