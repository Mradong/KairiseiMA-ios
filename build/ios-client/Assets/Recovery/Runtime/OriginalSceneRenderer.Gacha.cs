using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace Kairisei.Recovery
{
    /// <summary>
    /// Restores the original Gacha scene (P060) from the exported Gacha.unity definition.
    /// The right-hand column lists gacha categories, the banner shows the selected category's
    /// group with its single or double draw buttons, and the bottom-left panel shows currency.
    /// </summary>
    public sealed partial class OriginalSceneRenderer
    {
        private const string GachaScene = "Gacha";
        private const string GachaKindTemplate = "2";
        private const string GachaBannerTemplate = "39";
        private const string GachaSingleButton = "35";
        private const string GachaDoubleButton = "37";
        private const float GachaKindPitch = 130f;
        private const float GachaKindBaseY = -60f;
        private const int GachaVisibleKinds = 5;
        private const int GachaBannerMaxBytes = 4 * 1024 * 1024;

        private CnGachaCatalog gachaCatalog;
        private int gachaCategory;
        private int gachaGroup;
        private int gachaKindFirst;
        private Action gachaBack;
        private Action<CnGacha> gachaPlay;
        private Action<CnGacha> gachaLineup;
        private Action gachaOdds;
        private Action gachaAddCrystal;
        private Action gachaRetry;
        private Texture2D gachaBannerTexture;
        private UnityWebRequest gachaBannerRequest;

        public void OpenGacha(
            CnGachaCatalog catalog,
            Action back,
            Action<CnGacha> play,
            Action<CnGacha> lineup,
            Action odds,
            Action addCrystal,
            Action retry)
        {
            gachaCatalog = catalog;
            gachaBack = back;
            gachaPlay = play;
            gachaLineup = lineup;
            gachaOdds = odds;
            gachaAddCrystal = addCrystal;
            gachaRetry = retry;
            if (gachaCategory >= GachaCategoryCount()) gachaCategory = 0;
            if (gachaGroup >= GachaGroupCount()) gachaGroup = 0;
            RenderGacha();
        }

        public void SetGachaCatalog(CnGachaCatalog catalog)
        {
            gachaCatalog = catalog;
            if (gachaCategory >= GachaCategoryCount()) gachaCategory = 0;
            if (gachaGroup >= GachaGroupCount()) gachaGroup = 0;
            if (currentScene == GachaScene) RenderGacha();
        }

        public void SelectGachaCategory(int index)
        {
            if (index < 0 || index >= GachaCategoryCount() || index == gachaCategory) return;
            gachaCategory = index;
            gachaGroup = 0;
            if (currentScene == GachaScene) RenderGacha();
        }

        public void ScrollGachaKinds(int direction)
        {
            int total = GachaCategoryCount();
            int next = Mathf.Clamp(gachaKindFirst + direction, 0, Mathf.Max(0, total - GachaVisibleKinds));
            if (next == gachaKindFirst) return;
            gachaKindFirst = next;
            if (currentScene == GachaScene) RenderGacha();
        }

        public void SelectGachaGroup(int index)
        {
            if (index < 0 || index >= GachaGroupCount() || index == gachaGroup) return;
            gachaGroup = index;
            if (currentScene == GachaScene) RenderGacha();
        }

        public CnGacha SelectedGacha()
        {
            CnGachaGroup group = GachaGroup();
            if (group == null || group.Gachas.Count == 0) return null;
            return group.Gachas[Mathf.Clamp(gachaGroup, 0, group.Gachas.Count - 1)];
        }

        private int GachaCategoryCount()
        {
            return gachaCatalog == null ? 0 : gachaCatalog.Categories.Count;
        }

        private CnGachaCategory GachaCategory()
        {
            return gachaCatalog == null || gachaCategory < 0 || gachaCategory >= gachaCatalog.Categories.Count
                ? null
                : gachaCatalog.Categories[gachaCategory];
        }

        private int GachaGroupCount()
        {
            CnGachaCategory category = GachaCategory();
            return category == null ? 0 : category.Groups.Count;
        }

        private CnGachaGroup GachaGroup()
        {
            CnGachaCategory category = GachaCategory();
            if (category == null || category.Groups.Count == 0) return null;
            return category.Groups[Mathf.Clamp(gachaGroup, 0, category.Groups.Count - 1)];
        }

        private void RenderGacha()
        {
            JArray template = Definition(GachaScene)?["nodes"] as JArray;
            if (template == null)
            {
                ShowWorkError("扭蛋场景资源未就绪，请连接提供该资源的服务器后重试。", gachaRetry);
                return;
            }

            var source = new Dictionary<string, JObject>();
            foreach (JObject node in template)
            {
                source[(string)node["id"]] = node;
            }

            if (!source.ContainsKey(GachaKindTemplate) || !source.ContainsKey(GachaBannerTemplate))
            {
                ShowWorkError("扭蛋列表模板缺失，无法显示扭蛋。", gachaRetry);
                return;
            }

            bool enter = currentScene != GachaScene;
            var nodes = new Dictionary<string, JObject>();
            foreach (KeyValuePair<string, JObject> pair in source)
            {
                CopyGachaNode(source, nodes, pair.Key, enter);
            }

            ApplyGachaDynamicSlots(nodes);
            ApplyGachaKinds(source, nodes);
            ApplyGachaBanner(nodes);
            ApplyGachaWallet(nodes);

            // Only the category row template is retired: the five visible rows are its copies. The
            // banner row is used as authored, and hiding it would also hide the draw buttons and the
            // comment that live under it.
            nodes[GachaKindTemplate]["active"] = false;
            ShowScene(GachaScene, new JObject { { "name", GachaScene }, { "nodes", new JArray(nodes.Values) } });
            BuildWorkHud();
            LoadGachaBanner();
        }

        private static void CopyGachaNode(Dictionary<string, JObject> source, Dictionary<string, JObject> nodes, string id, bool enter)
        {
            if (nodes.ContainsKey(id)) return;
            JObject original = source[id];
            string parent = (string)original["parent"];
            if (parent != null && source.ContainsKey(parent)) CopyGachaNode(source, nodes, parent, enter);
            JObject node = (JObject)original.DeepClone();
            if (!enter && node["enterAnimation"] is JObject animation) SettleGachaNode(node, animation);
            nodes[id] = node;
        }

        private static void SettleGachaNode(JObject node, JObject animation)
        {
            if (animation["position"] is JArray tracks)
            {
                foreach (JObject track in tracks.OfType<JObject>())
                {
                    if (!(track["keys"] is JArray keys) || keys.Count == 0) continue;
                    if (!(keys[keys.Count - 1] is JObject last) || !(last["value"] is JArray value) || value.Count < 3) continue;
                    node["position"] = new JArray(value[0], value[1], value[2]);
                }
            }

            node["enterAnimation"] = null;
        }

        private static void ApplyGachaDynamicSlots(Dictionary<string, JObject> nodes)
        {
            // The exported Gacha.unity leaves these UITexture slots without an atlas frame: the
            // original client filled them at runtime (category icon, page background, gacha banner).
            // Give each a 1x1 slice of an existing atlas so a mesh exists for the banner swap, and a
            // flat tint for the two decorative slots whose artwork was never exported.
            SetGachaPlaceholder(nodes, "1", new JArray(0.86f, 0.74f, 0.36f, 1f));
            SetGachaPlaceholder(nodes, "5", new JArray(0.05f, 0.06f, 0.09f, 1f));
            // The banner stays a dark panel until a real image_l_url arrives; a white tile would read
            // as a rendering fault rather than as an empty slot.
            SetGachaPlaceholder(nodes, "23", new JArray(0.10f, 0.11f, 0.15f, 1f));
        }

        private static void SetGachaPlaceholder(Dictionary<string, JObject> nodes, string id, JArray color)
        {
            if (!nodes.ContainsKey(id)) return;
            if (!(nodes[id]["widgets"] is JArray widgets) || widgets.Count == 0) return;
            JObject widget = (JObject)widgets[0];
            widget["color"] = color;
            // Sample the Gacha_3 atlas's solid white tile (480,33 32x32) rather than a corner of
            // NumItalic, whose top-left pixel is fully transparent and left the slot invisible.
            widget["resolved"] = new JObject
            {
                { "texture", "original-9711a47b8599b2ba" },
                { "uv", new JArray(480f / 512f, 1f - 65f / 512f, 32f / 512f, 32f / 512f) },
            };
        }

        private void ApplyGachaKinds(Dictionary<string, JObject> source, Dictionary<string, JObject> nodes)
        {
            int total = GachaCategoryCount();
            gachaKindFirst = Mathf.Clamp(gachaKindFirst, 0, Mathf.Max(0, total - GachaVisibleKinds));
            List<string> template = GachaDescendants(source, GachaKindTemplate).ToList();
            var inside = new HashSet<string>(template);
            for (int slot = 0; slot < GachaVisibleKinds; slot++)
            {
                int index = gachaKindFirst + slot;
                if (index >= total) break;
                CnGachaCategory category = gachaCatalog.Categories[index];
                string suffix = "-k" + slot.ToString(CultureInfo.InvariantCulture);
                foreach (string id in template)
                {
                    JObject original = source[id];
                    JObject node = (JObject)original.DeepClone();
                    string parent = (string)original["parent"];
                    node["id"] = id + suffix;
                    node["parent"] = parent != null && inside.Contains(parent) ? parent + suffix : parent;
                    node["enterAnimation"] = null;
                    node["active"] = true;
                    if (id == GachaKindTemplate)
                    {
                        node["position"] = new JArray(96f, GachaKindBaseY - GachaKindPitch * slot, 0f);
                    }
                    nodes[id + suffix] = node;
                }

                SetGachaAction(nodes, GachaKindTemplate + suffix, "category", index);
                AddGachaKindLabel(nodes, GachaKindTemplate + suffix, category, index == gachaCategory);
                // The kind row's icon slot has no exported frame either, so the copies need the same
                // placeholder the template got before Build() decides whether to create a mesh.
                SetGachaPlaceholder(nodes, "1" + suffix, new JArray(0.86f, 0.74f, 0.36f, 1f));
            }
        }

        private static void AddGachaKindLabel(Dictionary<string, JObject> nodes, string rowId, CnGachaCategory category, bool selected)
        {
            string id = rowId + "-label";
            nodes[id] = new JObject
            {
                { "id", id },
                { "parent", rowId },
                { "name", "Gacha_KindLabel" },
                { "active", true },
                { "position", new JArray(0f, 0f, -1f) },
                // Glyph size follows the node scale, exactly as the authored labels in this scene do
                // (Label_Text is 18x18, Label_TiNum 26x26); at scale 1 the text shrinks to a dot.
                { "scale", new JArray(20f, 20f, 1f) },
                { "rotation", new JArray(0f, 0f, 0f, 1f) },
                { "scripts", new JArray() },
                {
                    "widgets", new JArray(new JObject
                    {
                        { "id", id + "-widget" },
                        { "kind", "UILabel" },
                        { "enabled", true },
                        { "depth", 3 },
                        { "pivot", 4 },
                        { "color", new JArray(selected ? 1f : 0.85f, selected ? 1f : 0.85f, selected ? 1f : 0.85f, 1f) },
                        { "text", category.Label },
                        { "maxLineWidth", 170 },
                    })
                },
            };
        }

        private void ApplyGachaBanner(Dictionary<string, JObject> nodes)
        {
            CnGachaGroup group = GachaGroup();
            CnGacha first = group == null || group.Gachas.Count == 0 ? null : group.Gachas[0];
            bool paired = group != null && group.Gachas.Count > 1;
            ToggleGachaNode(nodes, GachaSingleButton, first != null && !paired);
            ToggleGachaNode(nodes, GachaDoubleButton, first != null && paired);

            if (first == null)
            {
                SetGachaText(nodes, "26", "当前分类没有可抽取的扭蛋。");
                return;
            }

            if (paired)
            {
                CnGacha left = group.Gachas[0];
                CnGacha right = group.Gachas[1];
                SetGachaNumber(nodes, "18", left.CardNum);
                SetGachaNumber(nodes, "19", right.CardNum);
                SetGachaAction(nodes, "30", "draw", 0);
                SetGachaAction(nodes, "25", "draw", 0);
                SetGachaAction(nodes, "32", "draw", 1);
            }
            else
            {
                SetGachaNumber(nodes, "17", first.CardNum);
                SetGachaAction(nodes, "30", "draw", 0);
            }

            SetGachaAction(nodes, "34", "lineup", 0);
            SetGachaAction(nodes, "38", "lineup", 0);
            SetGachaText(nodes, "26", GachaCommentText());
            SetGachaAction(nodes, "54", "crystal", 0);
            SetGachaAction(nodes, "44", "back", 0);
            SetGachaAction(nodes, "42", "back", 0);
            bool odds = first.OddsView;
            ToggleGachaNode(nodes, "62", odds);
            if (odds) SetGachaAction(nodes, "62", "odds", 0);
        }

        private string GachaCommentText()
        {
            CnGachaGroup group = GachaGroup();
            CnGacha gacha = group == null || group.Gachas.Count == 0 ? null : group.Gachas[0];
            if (gacha == null) return "当前分类没有可抽取的扭蛋。";
            if (gacha.EndTime <= 0) return "出售时间\n无期限";
            long remaining = gacha.EndTime - DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (remaining <= 0) return "出售时间\n已结束";
            // The PC capture reads "还有4067天" for a deadline that far out, i.e. the remaining part
            // of the last day still counts as a day, so round up instead of truncating.
            long days = (remaining + 86399L) / 86400L;
            return "出售时间\n还有" + days.ToString(CultureInfo.InvariantCulture) + "天";
        }

        private void ApplyGachaWallet(Dictionary<string, JObject> nodes)
        {
            CnGachaWallet wallet = gachaCatalog?.Wallet;
            if (wallet == null) return;
            SetGachaText(nodes, "53", wallet.Crystals.ToString(CultureInfo.InvariantCulture));
            SetGachaText(nodes, "51", wallet.Gold.ToString(CultureInfo.InvariantCulture));
            SetGachaText(nodes, "52", wallet.FriendPoint.ToString(CultureInfo.InvariantCulture));
        }

        private static void SetGachaNumber(Dictionary<string, JObject> nodes, string container, long value)
        {
            if (!nodes.ContainsKey(container)) return;
            string ones = null;
            string tens = null;
            foreach (KeyValuePair<string, JObject> pair in nodes)
            {
                if ((string)pair.Value["parent"] != container) continue;
                string name = (string)pair.Value["name"];
                if (name == "Num_1") ones = pair.Key;
                else if (name == "Num_2") tens = pair.Key;
            }

            string text = value.ToString(CultureInfo.InvariantCulture);
            SetGachaDigit(nodes, ones, text.Length > 0 ? text[text.Length - 1] : ' ');
            SetGachaDigit(nodes, tens, text.Length > 1 ? text[text.Length - 2] : ' ');
        }

        private static void SetGachaDigit(Dictionary<string, JObject> nodes, string id, char digit)
        {
            if (id == null || !nodes.ContainsKey(id)) return;
            JObject node = nodes[id];
            if (!(node["widgets"] is JArray widgets) || widgets.Count == 0) return;
            JObject widget = (JObject)widgets[0];
            if (digit < '0' || digit > '9')
            {
                widget["enabled"] = false;
                return;
            }

            widget["enabled"] = true;
            if (!(widget["resolved"] is JObject resolved)) return;
            int value = digit - '0';
            // NumItalic_020 reads 9 8 7 / 6 5 4 / 3 2 1 from the top row down, with 0 alone on the
            // fourth row, so the row counts down as the digit rises.
            int column = value == 0 ? 0 : 2 - (value - 1) % 3;
            int row = value == 0 ? 3 : 2 - (value - 1) / 3;
            const float atlasWidth = 128f;
            const float atlasHeight = 256f;
            const float frameWidth = 35f;
            const float frameHeight = 42f;
            float x = column * 36f;
            float y = row * 43f;
            resolved["uv"] = new JArray(x / atlasWidth, 1f - (y + frameHeight) / atlasHeight, frameWidth / atlasWidth, frameHeight / atlasHeight);
            resolved["outer"] = new JArray((int)x, (int)y, (int)frameWidth, (int)frameHeight);
        }

        private static void SetGachaText(Dictionary<string, JObject> nodes, string id, string text)
        {
            if (!nodes.ContainsKey(id)) return;
            if (!(nodes[id]["widgets"] is JArray widgets) || widgets.Count == 0) return;
            JObject widget = (JObject)widgets[0];
            widget["text"] = text ?? string.Empty;
            widget["enabled"] = true;
        }

        private static void ToggleGachaNode(Dictionary<string, JObject> nodes, string id, bool active)
        {
            if (!nodes.ContainsKey(id)) return;
            nodes[id]["active"] = active;
        }

        private static void SetGachaAction(Dictionary<string, JObject> nodes, string id, string action, int index)
        {
            if (!nodes.ContainsKey(id)) return;
            foreach (string key in GachaDescendants(nodes, id))
            {
                nodes[key]["gachaAction"] = action;
                nodes[key]["gachaIndex"] = index;
            }
        }

        private static IEnumerable<string> GachaDescendants(Dictionary<string, JObject> source, string root)
        {
            var found = new HashSet<string> { root };
            bool changed = true;
            while (changed)
            {
                changed = false;
                foreach (KeyValuePair<string, JObject> pair in source)
                {
                    string parent = (string)pair.Value["parent"];
                    if (parent == null || !found.Contains(parent) || found.Contains(pair.Key)) continue;
                    found.Add(pair.Key);
                    changed = true;
                }
            }

            return found;
        }

        private void LoadGachaBanner()
        {
            ReleaseGachaBanner();
            CnGachaGroup group = GachaGroup();
            CnGacha first = group == null || group.Gachas.Count == 0 ? null : group.Gachas[0];
            if (first == null || string.IsNullOrEmpty(first.ImageLargeUrl)) return;
            if (!Uri.TryCreate(first.ImageLargeUrl, UriKind.Absolute, out Uri uri)) return;
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return;
            StartCoroutine(LoadGachaBannerTexture(uri));
        }

        private System.Collections.IEnumerator LoadGachaBannerTexture(Uri uri)
        {
            using (UnityWebRequest download = UnityWebRequest.Get(uri))
            {
                gachaBannerRequest = download;
                download.timeout = 10;
                download.redirectLimit = 0;
                yield return download.SendWebRequest();
                if (gachaBannerRequest != download || currentScene != GachaScene)
                {
                    gachaBannerRequest = null;
                    yield break;
                }

                gachaBannerRequest = null;
                if (download.result != UnityWebRequest.Result.Success) yield break;
                byte[] bytes = download.downloadHandler.data;
                if (bytes == null || bytes.Length == 0 || bytes.Length > GachaBannerMaxBytes) yield break;
                Texture2D next = new Texture2D(2, 2) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
                if (!ImageConversion.LoadImage(next, bytes, true))
                {
                    Destroy(next);
                    yield break;
                }

                Widget banner = widgets.Find(widget => widget.Node != null && (string)widget.Node["id"] == "23");
                if (banner?.Renderer == null)
                {
                    Destroy(next);
                    yield break;
                }

                Destroy(gachaBannerTexture);
                gachaBannerTexture = next;
                banner.Renderer.sharedMaterial.mainTexture = next;
            }
        }

        private void ReleaseGachaBanner()
        {
            if (gachaBannerRequest != null)
            {
                gachaBannerRequest.Dispose();
                gachaBannerRequest = null;
            }

            Destroy(gachaBannerTexture);
            gachaBannerTexture = null;
        }

        private bool BindGachaAction(Widget widget, JObject definition)
        {
            if (currentScene != GachaScene) return false;
            string action = null;
            int index = 0;
            JObject node = widget.Node;
            while (node != null && action == null)
            {
                action = (string)node["gachaAction"];
                if (action != null)
                {
                    index = (int?)node["gachaIndex"] ?? 0;
                    break;
                }

                string parent = (string)node["parent"];
                node = null;
                if (parent == null) continue;
                foreach (JObject candidate in (JArray)definition["nodes"])
                {
                    if ((string)candidate["id"] != parent) continue;
                    node = candidate;
                    break;
                }
            }

            if (action == null) return false;
            switch (action)
            {
                case "category":
                    widget.Click = () => SelectGachaCategory(index);
                    return true;
                case "draw":
                    widget.Click = () => DrawGacha(index);
                    return true;
                case "lineup":
                    widget.Click = () => RequestGachaLineup();
                    return true;
                case "crystal":
                    widget.Click = () => gachaAddCrystal?.Invoke();
                    return true;
                case "odds":
                    widget.Click = () => gachaOdds?.Invoke();
                    return true;
                case "back":
                    widget.Click = () => gachaBack?.Invoke();
                    return true;
                default:
                    return false;
            }
        }

        private void DrawGacha(int index)
        {
            CnGachaGroup group = GachaGroup();
            if (group == null || index < 0 || index >= group.Gachas.Count) return;
            gachaPlay?.Invoke(group.Gachas[index]);
        }

        private void RequestGachaLineup()
        {
            CnGacha gacha = SelectedGacha();
            if (gacha == null) return;
            gachaLineup?.Invoke(gacha);
        }

        public void ShowGachaConfirmation(string title, string message, Action accept)
        {
            ShowConfirmation(string.IsNullOrEmpty(title) ? "扭蛋确认" : title, message, "抽取", accept, "取消");
        }

        public void ShowGachaResult(CnGacha gacha, CnGachaDrawResult result, Action retry)
        {
            if (result == null)
            {
                ShowWorkError("扭蛋结果缺失。", retry);
                return;
            }

            // Card rewards are named from the work card table, which is lazy-loaded the first time a
            // page needs it; without this the result falls back to raw card ids.
            EnsureWorkCardCatalog();
            var lines = new List<string>();
            foreach (CnGachaReward reward in result.Rewards) lines.Add(DescribeGachaReward(reward));
            if (lines.Count == 0) lines.Add("没有获得任何奖励。");
            if (result.GiftDirect.Count > 0)
            {
                lines.Add("—— 附赠 ——");
                foreach (CnGachaReward reward in result.GiftDirect) lines.Add(DescribeGachaReward(reward));
            }

            if (result.GiftPresent.Count > 0)
            {
                lines.Add("—— 已送入礼物箱 ——");
                foreach (CnGachaReward reward in result.GiftPresent) lines.Add(DescribeGachaReward(reward));
            }

            string title = (gacha?.Name ?? "扭蛋") + " 结果";
            ShowConfirmation(title, string.Join("\n", lines), "确定", null);
        }

        public void ShowGachaLineup(CnGacha gacha, CnGachaLineup lineup)
        {
            EnsureWorkCardCatalog();
            var lines = new List<string>();
            lines.Add("卡池：" + (gacha?.Name ?? "扭蛋"));
            lines.Add("抽取：" + (gacha?.CardNum ?? 0).ToString(CultureInfo.InvariantCulture) + " 张");
            lines.Add("消耗：" + (gacha?.Price ?? 0).ToString(CultureInfo.InvariantCulture) + " " + (gacha?.PayLabel ?? "未知货币"));
            lines.Add("可自选上限：" + (gacha?.UserSelectMax ?? 0).ToString(CultureInfo.InvariantCulture));
            lines.Add("阵容：");
            if (lineup == null || lineup.Entries.Count == 0)
            {
                lines.Add("服务器未返回阵容数据。");
            }
            else
            {
                foreach (CnGachaLineupEntry entry in lineup.Entries) lines.Add(DescribeGachaReward(entry.Prize));
            }

            ShowConfirmation("扭蛋阵容", string.Join("\n", lines), "确定", null);
        }

        public void ShowGachaOdds(CnGacha gacha, string odds)
        {
            string message = string.IsNullOrEmpty(odds) ? "服务器未返回概率说明。" : odds;
            ShowConfirmation((gacha?.Name ?? "扭蛋") + " 概率", message, "确定", null);
        }

        private string DescribeGachaReward(CnGachaReward reward)
        {
            if (reward == null) return "未知奖励";
            string label;
            switch (reward.Type)
            {
                case 6:
                case 13:
                    // The PC client names the drawn card; the raw id is only a fallback when the
                    // work card table has no entry for it.
                    label = WorkCardName(reward.RewardTypeId, WorkCardDefinition(reward.RewardTypeId));
                    break;
                case 4:
                    label = "金币";
                    break;
                case 8:
                    label = "道具";
                    break;
                case 9:
                    label = "友情点";
                    break;
                case 10:
                    label = "水晶";
                    break;
                default:
                    label = "奖励";
                    break;
            }

            string text = reward.Type == 6 || reward.Type == 13
                ? label + " ×" + reward.Num.ToString(CultureInfo.InvariantCulture)
                : label + " " + reward.RewardTypeId.ToString(CultureInfo.InvariantCulture)
                    + " ×" + reward.Num.ToString(CultureInfo.InvariantCulture);
            return reward.IsNew ? text + "（新）" : text;
        }
    }
}
