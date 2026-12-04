using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Kairisei.Recovery
{
    // P013/P014 HOME-E008. The exported Present scene supplies every panel, row widget and side
    // button. Only the lists, labels and callbacks are rebuilt from /PresentBoxShow; no rewards or
    // mail state are invented here.
    public sealed partial class OriginalSceneRenderer
    {
        private const string PresentScene = "Present";
        private const string PresentBoxTemplate = "27";
        private const string PresentLogTemplate = "68";
        // The original picker places its first row at (418,-103) with one 398px row per 410px pitch.
        private const float PresentRowBaseX = 418f;
        private const float PresentRowBaseY = -103f;
        private const float PresentRowPitch = 410f;
        private const int PresentVisibleRows = 2;

        private CnPresentCollection presents = new CnPresentCollection {
            Presents = new List<CnPresentMail>(), Histories = new List<CnPresentMail>()
        };
        private bool presentLogMode;
        private bool presentUnclaimedOnly;
        private int presentFirst;
        private Action presentBack;
        private Action<long> presentReceive;
        private Action presentReceiveAll;
        private Action<long> presentDelete;
        private Action presentDeleteAll;
        private Action<bool> presentOpenUrl;
        private Action presentRetry;

        public void OpenPresent(CnPresentCollection collection, bool logMode,
            Action back, Action<long> receive, Action receiveAll, Action<long> delete,
            Action deleteAll, Action<bool> openUrl, Action retry)
        {
            presents = collection ?? new CnPresentCollection {
                Presents = new List<CnPresentMail>(), Histories = new List<CnPresentMail>()
            };
            presentLogMode = logMode;
            presentFirst = 0;
            presentBack = back;
            presentReceive = receive;
            presentReceiveAll = receiveAll;
            presentDelete = delete;
            presentDeleteAll = deleteAll;
            presentOpenUrl = openUrl;
            presentRetry = retry;
            RenderPresent();
        }

        public void SetPresentCollection(CnPresentCollection collection)
        {
            presents = collection ?? new CnPresentCollection {
                Presents = new List<CnPresentMail>(), Histories = new List<CnPresentMail>()
            };
            presentFirst = Mathf.Clamp(presentFirst, 0, Mathf.Max(0, PresentRows().Count - 1));
            if (currentScene == PresentScene) RenderPresent();
        }

        public void TogglePresentLog()
        {
            presentLogMode = !presentLogMode;
            presentFirst = 0;
            if (currentScene == PresentScene) RenderPresent();
        }

        public void ScrollPresent(int direction)
        {
            List<CnPresentMail> rows = PresentRows();
            int first = Mathf.Clamp(presentFirst + direction * PresentVisibleRows, 0,
                Mathf.Max(0, rows.Count - 1) / PresentVisibleRows * PresentVisibleRows);
            if (first == presentFirst) return;
            presentFirst = first;
            if (currentScene == PresentScene) RenderPresent();
        }

        public CnPresentMail PresentAt(int index)
        {
            List<CnPresentMail> rows = PresentRows();
            return index >= 0 && index < rows.Count ? rows[index] : null;
        }

        private List<CnPresentMail> PresentRows()
        {
            IReadOnlyList<CnPresentMail> source = presentLogMode ? presents.Histories : presents.Presents;
            var rows = new List<CnPresentMail>();
            foreach (CnPresentMail mail in source ?? new List<CnPresentMail>())
            {
                if (mail == null) continue;
                if (presentLogMode || !presentUnclaimedOnly || !mail.Claimed) rows.Add(mail);
            }
            return rows;
        }

        private void RenderPresent()
        {
            JArray authored = Definition(PresentScene)?["nodes"] as JArray;
            if (authored == null)
            {
                ShowWorkError("邮件场景资源未就绪，请连接提供该资源的服务器后重试。", presentRetry);
                return;
            }
            var source = new Dictionary<string, JObject>();
            foreach (JObject node in authored.OfType<JObject>())
                if ((string)node["id"] is string id) source[id] = node;
            if (!source.ContainsKey(PresentBoxTemplate) || !source.ContainsKey(PresentLogTemplate))
            {
                ShowWorkError("邮件列表模板缺失，无法显示邮件。", presentRetry);
                return;
            }

            // Keep every authored node; the inactive authored panels stay outside the screen until
            // the mode switches. This avoids inventing a replacement for exported chrome.
            var nodes = new Dictionary<string, JObject>();
            foreach (KeyValuePair<string, JObject> pair in source)
                nodes[pair.Key] = (JObject)pair.Value.DeepClone();

            List<CnPresentMail> rows = PresentRows();
            presentFirst = Mathf.Clamp(presentFirst, 0, Mathf.Max(0, rows.Count - 1));
            ApplyPresentPanels(nodes);
            // P013 is also opened directly from Home, where CanOpenWork has not loaded the
            // work/card catalog; SetPresentReward needs it before it can create reward icons.
            EnsureWorkCardCatalog();
            ApplyPresentHeader(nodes);
            ApplyPresentSideButtons(nodes);
            ApplyPresentEmpty(nodes, rows);

            int shown = Math.Min(PresentVisibleRows, rows.Count - presentFirst);
            for (int slot = 0; slot < shown; slot++)
                AddPresentRow(source, nodes, slot, presentFirst + slot, rows[presentFirst + slot]);

            nodes[PresentBoxTemplate]["active"] = false;
            nodes[PresentLogTemplate]["active"] = false;

            ShowScene(PresentScene, new JObject {
                { "name", PresentScene }, { "nodes", new JArray(nodes.Values) }
            });
            BuildWorkHud();
        }

        private void ApplyPresentPanels(Dictionary<string, JObject> nodes)
        {
            SetPresentPanel(nodes, "80", !presentLogMode);
            SetPresentPanel(nodes, "95", presentLogMode);
            SetPresentPanel(nodes, "97", !presentLogMode);
        }

        private static void SetPresentPanel(Dictionary<string, JObject> nodes, string id, bool active)
        {
            if (!nodes.TryGetValue(id, out JObject node)) return;
            node["active"] = active;
            node["position"] = new JArray(active ? 0f : -1000f, 0f, 0f);
        }

        private void ApplyPresentHeader(Dictionary<string, JObject> nodes)
        {
            SetPresentText(nodes, "37", "(" + presents.Presents.Count.ToString(CultureInfo.InvariantCulture) +
                "/" + CnPresentCollection.BoxCapacity.ToString(CultureInfo.InvariantCulture) + ")");
        }

        private void ApplyPresentSideButtons(Dictionary<string, JObject> nodes)
        {
            // Log mode: 85 is 未领取一览; the bulk buttons belong to the inbox only.
            SetPresentAction(nodes, "85", "41", presentLogMode ? "box" : "log");
            SetPresentText(nodes, "85", presentLogMode ? "未领取一览" : "删除记录");
            SetPresentAction(nodes, "88", "38", "deleteall");
            SetPresentAction(nodes, "90", "36", "receiveall");
            SetPresentAction(nodes, "101", "35", "filter");
            TogglePresentNode(nodes, "88", !presentLogMode && presents.Presents.Count > 0);
            TogglePresentNode(nodes, "90", !presentLogMode && presents.Presents.Any(mail => !mail.Claimed));
            TogglePresentNode(nodes, "101", !presentLogMode && presents.Presents.Count > 0);
            if (nodes.TryGetValue("35", out JObject filter))
                SetPresentFrame(filter, presentUnclaimedOnly ? "SideBtn_PresentFilter_01" : "SideBtn_PresentFilter_00");
            if (presentLogMode) AddPresentLogReturnLabel(nodes);
        }

        // The exported Present atlas has no 未领取一览 sprite. The native P014 button is a text
        // control on top of the existing side-button anchor, so add that label without touching the
        // read-only source atlas.
        private static void AddPresentLogReturnLabel(Dictionary<string, JObject> nodes)
        {
            const string id = "P014-return-label";
            if (nodes.ContainsKey(id)) return;
            nodes[id] = new JObject {
                { "id", id }, { "parent", "85" }, { "name", "Present_UnclaimedReturn" },
                { "active", true }, { "position", new JArray(0, 0, -1) }, { "scale", new JArray(1, 1, 1) },
                { "rotation", new JArray(0, 0, 0, 1) }, { "scripts", new JArray() },
                { "widgets", new JArray(new JObject {
                    { "id", id + "-widget" }, { "kind", "UILabel" }, { "enabled", true },
                    { "depth", 2 }, { "pivot", 4 }, { "color", new JArray(1, 1, 1, 1) },
                    { "text", "未领取一览" }, { "maxLineWidth", 140 }
                }) }
            };
        }

        private void ApplyPresentEmpty(Dictionary<string, JObject> nodes, List<CnPresentMail> rows)
        {
            TogglePresentNode(nodes, "32", !presentLogMode && rows.Count == 0);
            TogglePresentNode(nodes, "75", presentLogMode && rows.Count == 0);
        }

        private void AddPresentRow(Dictionary<string, JObject> source, Dictionary<string, JObject> nodes,
            int slot, int index, CnPresentMail mail)
        {
            string template = presentLogMode ? PresentLogTemplate : PresentBoxTemplate;
            var row = new Dictionary<string, JObject>();
            foreach (string id in DescendantsAndSelf(source, template)) CopyPresentNode(source, row, id);
            foreach (KeyValuePair<string, JObject> pair in row)
            {
                JObject node = pair.Value;
                string parent = (string)node["parent"];
                string newId = pair.Key + "-" + slot;
                node["id"] = newId;
                if (parent == null) node["parent"] = null;
                else node["parent"] = row.ContainsKey(parent) ? parent + "-" + slot : parent;
                node["enterAnimation"] = null;
                node["active"] = true;
                if (pair.Key == template)
                    node["position"] = new JArray(PresentRowBaseX, PresentRowBaseY - PresentRowPitch * slot, 0f);
                nodes[newId] = node;
            }
            string Key(string id) { return id + "-" + slot; }

            if (presentLogMode)
            {
                SetPresentText(nodes, Key("64"), mail.Title);
                SetPresentText(nodes, Key("60"), mail.Comment);
                SetPresentText(nodes, Key("65"), PresentDate(mail.LimitTime));
                SetPresentText(nodes, Key("54"), PresentTime(mail.LimitTime));
                SetPresentText(nodes, Key("67"), PresentElapsed(mail.AddElapsedSec));
                TogglePresentNode(nodes, Key("57"), false);
                TogglePresentNode(nodes, Key("59"), mail.HasUrl);
                SetPresentRowAction(nodes, Key("59"), mail, "url", row, slot, index);
                SetPresentReward(nodes, Key("55"), mail.PrimaryReward);
                if (nodes.TryGetValue(Key("58"), out JObject collected)) collected["active"] = false;
            }
            else
            {
                SetPresentText(nodes, Key("21"), mail.Title);
                SetPresentText(nodes, Key("19"), mail.Comment);
                SetPresentText(nodes, Key("13"), PresentDate(mail.LimitTime));
                SetPresentText(nodes, Key("15"), PresentTime(mail.LimitTime));
                SetPresentText(nodes, Key("16"), PresentElapsed(mail.AddElapsedSec));
                SetPresentText(nodes, Key("25"), mail.PrimaryReward == null ? "" :
                    mail.PrimaryReward.Num.ToString(CultureInfo.InvariantCulture));
                TogglePresentNode(nodes, Key("25"), mail.PrimaryReward != null);
                TogglePresentNode(nodes, Key("11"), true);
                SetPresentMailIcon(nodes, Key("11"), mail.Reason == 18 || mail.Reason == 19);
                TogglePresentNode(nodes, Key("26"), !mail.Claimed);
                TogglePresentNode(nodes, Key("24"), mail.Deletable);
                TogglePresentNode(nodes, Key("20"), mail.HasUrl);
                SetPresentRowAction(nodes, Key("26"), mail, "receive", row, slot, index);
                SetPresentRowAction(nodes, Key("24"), mail, "delete", row, slot, index);
                SetPresentRowAction(nodes, Key("20"), mail, "url", row, slot, index);
                SetPresentReward(nodes, Key("14"), mail.PrimaryReward);
            }
        }

        private void SetPresentRowAction(Dictionary<string, JObject> nodes, string id, CnPresentMail mail,
            string action, Dictionary<string, JObject> row, int slot, int index)
        {
            if (!nodes.TryGetValue(id, out JObject node)) return;
            node["presentAction"] = action;
            node["presentRow"] = index;
            node["presentId"] = mail.PresentId;
            node["active"] = true;
            // Widgets live on the button's sprite children, so propagate the action to descendants.
            foreach (string child in DescendantsAndSelf(nodes, id))
            {
                if (!nodes.TryGetValue(child, out JObject descendant)) continue;
                descendant["presentAction"] = action;
                descendant["presentRow"] = index;
                descendant["presentId"] = mail.PresentId;
                descendant["active"] = true;
            }
        }

        private static HashSet<string> DescendantsAndSelf(Dictionary<string, JObject> source, string root)
        {
            var result = new HashSet<string> { root };
            bool changed;
            do
            {
                changed = false;
                foreach (KeyValuePair<string, JObject> pair in source)
                {
                    if (!result.Contains((string)pair.Value["parent"])) continue;
                    changed |= result.Add(pair.Key);
                }
            } while (changed);
            return result;
        }

        private static void CopyPresentNode(Dictionary<string, JObject> source,
            Dictionary<string, JObject> destination, string id)
        {
            if (destination.ContainsKey(id) || !source.TryGetValue(id, out JObject node)) return;
            string parent = (string)node["parent"];
            if (!String.IsNullOrEmpty(parent)) CopyPresentNode(source, destination, parent);
            destination[id] = (JObject)node.DeepClone();
        }

        private static void SetPresentAction(Dictionary<string, JObject> nodes, string id, string spriteId, string action)
        {
            if (nodes.TryGetValue(id, out JObject node)) node["presentAction"] = action;
            if (nodes.TryGetValue(spriteId, out JObject sprite)) sprite["presentAction"] = action;
        }

        private static void SetPresentText(Dictionary<string, JObject> nodes, string id, string text)
        {
            if (!nodes.TryGetValue(id, out JObject node)) return;
            if (!(node["widgets"] is JArray widgets) || widgets.Count == 0) return;
            widgets[0]["text"] = text ?? "";
            widgets[0]["enabled"] = true;
        }

        private static void TogglePresentNode(Dictionary<string, JObject> nodes, string id, bool active)
        {
            if (nodes.TryGetValue(id, out JObject node)) node["active"] = active;
        }

        private static string PresentDate(long limit)
        {
            // limit_tm is a UNIX deadline. The original shows a deadline date only when one exists.
            if (limit <= 0) return "无期限";
            try
            {
                return DateTimeOffset.FromUnixTimeSeconds(limit).LocalDateTime.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture);
            }
            catch (ArgumentOutOfRangeException) { return "无期限"; }
        }

        private static string PresentTime(long limit)
        {
            if (limit <= 0) return "";
            try
            {
                return DateTimeOffset.FromUnixTimeSeconds(limit).LocalDateTime.ToString("HH:mm", CultureInfo.InvariantCulture);
            }
            catch (ArgumentOutOfRangeException) { return ""; }
        }

        private static string PresentElapsed(long addedSeconds)
        {
            long days = Math.Max(0L, addedSeconds / 86400L);
            return days == 0 ? "本日" : days.ToString(CultureInfo.InvariantCulture) + "日前";
        }

        private void SetPresentReward(Dictionary<string, JObject> nodes, string id, CnPresentReward reward)
        {
            if (!nodes.TryGetValue(id, out JObject node)) return;
            node["active"] = reward != null;
            if (reward == null) return;
            // Reward art is only restored for card types; other kinds keep the authored item frame.
            if (reward.Type != 6 && reward.Type != 13) return;
            JObject card = WorkCardDefinition(reward.RewardTypeId);
            string portrait = card == null ? null : WorkCardPortrait((long?)card["normalPicture"] ?? 0);
            if (portrait == null) return;
            string iconId = id + "-icon";
            nodes[iconId] = new JObject {
                { "id", iconId }, { "parent", id }, { "name", "Present_RewardIcon" },
                { "active", true }, { "position", new JArray(0, 0, -1) }, { "scale", new JArray(92, 92, 1) },
                { "rotation", new JArray(0, 0, 0, 1) }, { "scripts", new JArray() },
                { "widgets", new JArray(new JObject {
                    { "id", iconId + "-widget" }, { "kind", "UISprite" }, { "enabled", true },
                    { "depth", 1 }, { "pivot", 4 }, { "color", new JArray(1, 1, 1, 1) },
                    { "workCardIcon", true },
                    { "resolved", new JObject { { "texture", portrait }, { "uv", new JArray(0, 0, 1, 1) } } }
                }) }
            };
        }

        private static void SetPresentMailIcon(Dictionary<string, JObject> nodes, string id, bool gm)
        {
            if (!nodes.TryGetValue(id, out JObject node)) return;
            if (!(node["widgets"] is JArray widgets) || widgets.Count == 0) return;
            JObject widget = (JObject)widgets[0];
            Rect rect = gm ? new Rect(373, 474, 114, 58) : new Rect(258, 474, 114, 58);
            widget["frame"] = gm ? "mail_icon_gm" : "mail_icon_system";
            JObject resolved = widget["resolved"] as JObject ?? new JObject();
            resolved["uv"] = new JArray(rect.x / 1024f, 1f - (rect.y + rect.height) / 1024f,
                rect.width / 1024f, rect.height / 1024f);
            resolved["outer"] = new JArray(rect.x, rect.y, rect.width, rect.height);
            widget["resolved"] = resolved;
        }

        private static readonly Dictionary<string, Rect> PresentFrames = new Dictionary<string, Rect> {
            { "SideBtn_PresentFilter_00", new Rect(0, 271, 145, 145) },
            { "SideBtn_PresentFilter_01", new Rect(166, 182, 145, 145) }
        };

        private static void SetPresentFrame(JObject node, string frame)
        {
            if (!(node["widgets"] is JArray widgets) || widgets.Count == 0) return;
            JObject widget = (JObject)widgets[0];
            if ((string)widget["frame"] == frame) return;
            if (!PresentFrames.TryGetValue(frame, out Rect rect)) return;
            widget["frame"] = frame;
            JObject resolved = widget["resolved"] as JObject ?? new JObject();
            resolved["uv"] = new JArray(rect.x / 1024f, 1f - (rect.y + rect.height) / 1024f,
                rect.width / 1024f, rect.height / 1024f);
            resolved["outer"] = new JArray(rect.x, rect.y, rect.width, rect.height);
            widget["resolved"] = resolved;
        }

        private bool BindPresentAction(Widget widget, JObject definition)
        {
            JObject node = widget.Node;
            string action = (string)node["presentAction"];
            if (String.IsNullOrEmpty(action))
            {
                action = null;
                string parent = (string)node["parent"];
                while (parent != null)
                {
                    JObject ancestor = null;
                    foreach (JObject candidate in (JArray)definition["nodes"])
                        if ((string)candidate["id"] == parent) { ancestor = candidate; break; }
                    if (ancestor == null) break;
                    if ((string)ancestor["presentAction"] is string inherited && inherited.Length > 0)
                    {
                        action = inherited;
                        node["presentRow"] = ancestor["presentRow"];
                        node["presentId"] = ancestor["presentId"];
                        break;
                    }
                    parent = (string)ancestor["parent"];
                }
            }
            if (action == null) return false;
            int row = (int?)node["presentRow"] ?? -1;
            long id = (long?)node["presentId"] ?? 0;
            switch (action)
            {
                case "box":
                case "log": widget.Click = () => owner.ToggleOriginalPresentLog(); break;
                case "receive": widget.Click = () => presentReceive?.Invoke(id); break;
                case "delete": widget.Click = () => presentDelete?.Invoke(id); break;
                case "receiveall": widget.Click = presentReceiveAll; break;
                case "deleteall": widget.Click = presentDeleteAll; break;
                case "filter": widget.Click = () => {
                    presentUnclaimedOnly = !presentUnclaimedOnly;
                    presentFirst = 0;
                    if (currentScene == PresentScene) RenderPresent();
                    owner.ToggleOriginalPresentFilter(presentUnclaimedOnly);
                }; break;
                case "url": widget.Click = () => { CnPresentMail mail = PresentAt(row); if (mail != null) presentOpenUrl?.Invoke(mail.HasUrl); }; break;
                default: return false;
            }
            return true;
        }
    }
}
