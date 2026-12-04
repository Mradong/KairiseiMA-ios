using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Kairisei.Recovery
{
    public sealed partial class OriginalSceneRenderer
    {
        private void BuildMainQuestRouteHeader() => BuildWorkPageHeader(370, "请选择路线");

        // Every dungeon directory uses the same authored Menu_Title bar. The title texture id and
        // caption are the page's own Menu.Title value, so route, archive, alchemy and event pages
        // keep their original headers.
        private void BuildWorkPageHeader(long titleId, string captionText,
            Dictionary<string, JObject> workSource = null)
        {
            string titleAsset = "assets/resources/05_image_assets/title/title_" +
                titleId.ToString("000", System.Globalization.CultureInfo.InvariantCulture) + ".png";
            string titleKey = "work-page-title-" + titleId;
            Texture2D title = content.LoadOptional<Texture2D>("main_c/image/image_title.dat", titleAsset);
            var source = ((JArray)Definition("Menu")["nodes"]).Cast<JObject>()
                .ToDictionary(node => (string)node["id"]);
            var header = new Dictionary<string, JObject>();
            const string caption = "1955215445487071", titleNode = "1056905764334025";
            foreach (string id in new[] { "1038333544927157", caption,
                "1232415838589296", "1249237965167194", "1739268104783211", "1391225667286877" })
                CopyWorkNode(source, header, id);
            // CopyWorkNode strips entry clips. Use the settled positions of the authored bars.
            header["1168105826085154"]["position"][0] = 0;
            header["1360591974699550"]["position"][1] = 0;
            header[caption]["widgets"][0]["text"] = captionText;
            if (title != null)
            {
                CopyWorkNode(source, header, titleNode);
                textures[BundleName + ":" + titleKey] = title;
                header[titleNode]["widgets"][0]["resolved"] = new JObject {
                    ["texture"] = titleKey, ["uv"] = new JArray(0, 0, 1, 1)
                };
            }
            // The 炼金 banner is baked into the page title texture (title_053), so the header
            // needs no separate category tab.
            Build(new JObject { ["name"] = "WorkPageHeader", ["nodes"] = new JArray(header.Values) },
                sceneRoot.transform);
        }

        // Project the battle chapters on the original 500 × 118 TeamSlSt picker.
        internal void OpenMainQuestSections(IReadOnlyList<CnMainQuestSection> sections, int first,
            Action<CnMainQuestSection, int> select, Action back)
        {
            mainQuestChapters = sections;
            workQuestKind = "main";
            OpenWorkPicker(MainQuestChapterPage, sections.Count, index =>
            {
                CnMainQuestSection section = sections[index];
                var labels = new Dictionary<string, string> { { "1838352681112328", section.Title } };
                long completed = 0, total = 0;
                foreach (CnMainQuestGroup group in section.Groups)
                {
                    completed += group.Completed ?? 0;
                    total += group.Total ?? 0;
                }
                if (total > 0) labels.Add("1911451331743778", $"{completed}/{total}");
                return labels;
            }, index => select(sections[index], workFirst), back, first);
        }

        // The original large-item page shows the chapter's battle groups in server order.
        internal void OpenMainQuestGroups(IReadOnlyList<CnMainQuestGroup> groups, int first,
            Action<CnMainQuestGroup, int> select, Action back)
        {
            OpenWorkPicker(MainQuestGroupPage, groups.Count, index =>
            {
                CnMainQuestGroup group = groups[index];
                var labels = new Dictionary<string, string> { { "1806657225351454", group.Name } };
                if (group.Completed.HasValue && group.Total > 0)
                    labels.Add("1167524263268962", $"{group.Completed}/{group.Total}");
                return labels;
            }, index => select(groups[index], workFirst), back, first);
        }

        // Keep the on-screen lock and achievement badge tied to this row's actual account state.
        private static void BindMainQuestChapterRow(Dictionary<string, JObject> source, Dictionary<string, JObject> row,
            string template, CnMainQuestSection section)
        {
            if (section.Locked != 0) CopyWorkRow(source, row, "1433881075115309", template);
            long completed = 0, total = 0;
            foreach (CnMainQuestGroup group in section.Groups)
            {
                completed += group.Completed ?? 0;
                total += group.Total ?? 0;
            }
            // The authored row keeps NEW while the chapter has unclaimed achievements and
            // swaps to the Clear stamp only after the account completes every achievement.
            if (section.Locked == 0 && total > 0 && completed < total)
                CopyWorkRow(source, row, "1055535033279528", template);
            else if (total > 0 && completed >= total)
                CopyWorkRow(source, row, "1878983242975409", template);
            if (row.ContainsKey("1911451331743778"))
            {
                CopyWorkRow(source, row, "1105912343260855", template);
                CopyWorkRow(source, row, "1350143044813081", template);
            }

            // The published battle chapter uses pictid 10. Its authored plate is in the same atlas as the prefab frame.
            if (section.IconId == 10)
            {
                var sprite = (JObject)row[MainQuestChapterBase]["widgets"][0];
                var rect = new JArray(497, 668, 496, 118);
                var atlas = (JObject)sprite["resolved"];
                sprite["frame"] = "TeamSlSt_Base1_10_00";
                atlas["outer"] = rect;
                atlas["inner"] = rect.DeepClone();
                atlas["uv"] = new JArray(497d / 1024, 238d / 1024, 496d / 1024, 118d / 1024);
            }
        }

        // The chapter prefab references the same Common scroll sprites as the large-item prefab.
        private void AddMainQuestScroll(Dictionary<string, JObject> source, Dictionary<string, JObject> projected)
        {
            if (workCount <= workCapacity) return;
            const string trackId = "1573076885614623", thumbId = "1681721672847880";
            CopyWorkNode(source, projected, trackId);
            CopyWorkNode(source, projected, thumbId);
            projected[trackId]["widgets"][0]["resolved"] = source["1785330607447594"]["widgets"][0]["resolved"].DeepClone();
            projected[thumbId]["widgets"][0]["resolved"] = source["1007513189690300"]["widgets"][0]["resolved"].DeepClone();
            const float track = 495;
            float length = Mathf.Max(24, track * workCapacity / workCount);
            projected[thumbId]["scale"][1] = length;
            projected[thumbId]["position"][1] = (track - length) * (0.5f - workFirst / (float)(workCount - workCapacity));
        }

        // The PC's chapter condition dialog stays open over the directory and reads server-owned prerequisites.
        internal void ShowMainQuestLock(JObject unlock)
        {
            var conditions = new List<string>();
            if (unlock?["boss_infos"] is JArray bosses)
                foreach (JToken boss in bosses)
                {
                    string name = (string)boss["name"];
                    if (!String.IsNullOrEmpty(name)) conditions.Add(name + " " + (string)boss["difficulty"]);
                }
            string story = (string)unlock?["story_title"];
            if (!String.IsNullOrEmpty(story)) conditions.Add(story);
            string text = conditions.Count == 0 ? "此章节尚未解锁。" : String.Join("\n", conditions);
            ShowConfirmation("开放条件", text, "关闭", null, "关闭");
        }

        private const string CapacityDialog = "CapacityLimit";
        private bool capacityClosing;

        // Use the verified PC popup and its exact localized capacity variant.
        // Keep the prior alert available with older scene bundles during rollout.
        internal void ShowMainQuestCapacity(CnInventoryKind kind, long count, long capacity)
        {
            JObject source = null;
            foreach (JObject scene in (JArray)layout["definitions"])
                if ((string)scene["name"] == CapacityDialog) { source = scene; break; }

            if (source == null)
            {
                string unit = kind == CnInventoryKind.Buddy ? "枚" : "张";
                ShowConfirmation("持有卡牌数量超过上限", $"当前持有量（{count} / {capacity}{unit}）", "关闭", null, "关闭");
                return;
            }

            var definition = (JObject)source.DeepClone();
            var copy = (JObject)definition["capacityCopy"];
            string bodyId = kind == CnInventoryKind.Card ? "2" : kind == CnInventoryKind.Sphere ? "42" : "52";
            string body = String.Format((string)copy[bodyId], count, capacity)
                .Replace("<br>", "\n").Replace("<color red>", "").Replace("</color>", "");

            bool canExpand = kind == CnInventoryKind.Card && CnProtocol.TryQuoteCardExpansion(owner.OriginalHome, out _, out _);
            canExpand = canExpand && ((JArray)layout["definitions"]).FirstOrDefault(scene => (string)scene["name"] == CapacityPurchaseDialog) != null;
            // Keep the left and center actions disabled while their management pages are being restored.
            foreach (JObject node in (JArray)definition["nodes"])
            {
                string name = (string)node["name"];
                if (name == "WindowBase") node["scale"][2] = 1; // Keep the touch transform invertible.
                foreach (JObject widget in (JArray)node["widgets"])
                {
                    switch (name)
                    {
                        case "Label_Title": widget["text"] = copy["1"].DeepClone(); break;
                        case "Label_Text": widget["text"] = body; break;
                        case "Label_01": widget["text"] = copy["3"].DeepClone(); break;
                        case "Label_02": widget["text"] = copy["4"].DeepClone(); break;
                        case "Label_03": widget["text"] = copy["5"].DeepClone(); break;
                    }
                    if (name == "Base_03" && canExpand) node["cardExpansion"] = true;
                    else if (name.StartsWith("Base_0", StringComparison.Ordinal))
                    {
                        widget["frame"] = "Cmn_Btn21_02";
                        widget["resolved"] = definition["capacityDisabledButton"].DeepClone();
                    }
                }
            }
            ShowDialog(CapacityDialog, definition);
        }

        private const string CapacityPurchaseDialog = "CardCapacityPurchase";
        private Action capacityClosed;
        private Action confirmCardExpansion;

        // Show the authored single-choice expansion popup. The server remains responsible for the balance.
        internal void ShowCardCapacityPurchase(long capacity, long balance, Action confirm)
        {
            JObject definition = (JObject)Definition(CapacityPurchaseDialog).DeepClone();
            JObject copy = (JObject)definition["purchaseCopy"];
            string description = String.Format((string)copy["215,60,1"], CnProtocol.CardExpansionPrice, CnProtocol.CardExpansionAmount);
            string difference = String.Format((string)copy["215,60,2"], capacity, capacity + CnProtocol.CardExpansionAmount);
            var labels = new Dictionary<string, string>
            {
                { "1002669891404536", (string)copy["215,60,0"] },
                { "1256069497284392", String.Format((string)copy["215,62,0"], description, difference).Replace("<br>", "\n") },
                { "1161607090078389", String.Format((string)copy["215,62,1"], balance) },
                { "1709867586078768", (string)copy[balance >= CnProtocol.CardExpansionPrice ? "215,62,2" : "215,62,3"] },
            };
            foreach (JObject node in (JArray)definition["nodes"])
            {
                string id = (string)node["id"];
                if (labels.TryGetValue(id, out string text)) node["widgets"][0]["text"] = text;
                if (balance < CnProtocol.CardExpansionPrice && id == "1044625135789424")
                {
                    var frame = (JObject)node["widgets"][0];
                    frame["frame"] = "Cmn_Btn21_02";
                    frame["resolved"] = Definition(CapacityDialog)["capacityDisabledButton"].DeepClone();
                }
            }
            ShowDialog(CapacityPurchaseDialog, definition);
            confirmCardExpansion = balance >= CnProtocol.CardExpansionPrice ? confirm : null;
        }

        // The capacity returned by CoinUse is authoritative for the result and the next admission check.
        internal void ShowCardCapacityResult(long maximum)
        {
            JObject copy = (JObject)Definition(CapacityPurchaseDialog)["purchaseCopy"];
            string message = String.Format((string)copy["215,63,0"], maximum).Replace("<br>", "\n");
            ShowConfirmation((string)copy["215,60,0"], message, (string)copy["100,0,12"], null, (string)copy["100,0,12"]);
        }

        // Bind only the authored right action, purchase confirmation and close controls.
        private bool BindCapacityAction(Widget widget, string scene)
        {
            string id = (string)widget.Node["id"];
            if (scene == CapacityDialog && (bool?)widget.Node["cardExpansion"] == true)
            {
                widget.Click = () => CloseCapacityDialog(owner.OpenCardCapacityPurchase);
                return true;
            }
            if (scene == CapacityPurchaseDialog && id == "1044625135789424")
            {
                widget.Click = () =>
                {
                    if (confirmCardExpansion != null) CloseCapacityDialog(confirmCardExpansion);
                };
                return true;
            }
            if (scene == CapacityPurchaseDialog && id == "1243736805655561")
            {
                widget.Click = () => CloseCapacityDialog();
                return true;
            }
            return false;
        }

        // Animate back to the existing Home state. Ignore repeated input while the dialog moves.
        private void CloseCapacityDialog(Action afterClose = null)
        {
            if (capacityClosing || dialogMotions.Count != 0 ||
                (currentDialog != CapacityDialog && currentDialog != CapacityPurchaseDialog)) return;
            string clip = System.IO.Path.GetFileNameWithoutExtension((string)Definition(CapacityDialog)["closeAnimation"]);
            capacityClosed = afterClose;
            dialogMotions.Add(StartMotion(clip, dialogRoot.transform.GetChild(0)));
            capacityClosing = true;
        }

        // On touch devices the dimmed area serves as the back action while management is unavailable.
        private void HandleCapacityBackdrop(Ray ray)
        {
            for (int index = firstDialogWidget; index < widgets.Count; index++)
            {
                Widget widget = widgets[index];
                if (widget.Object.name == "WindowBase" && WidgetContains(widget, ray)) return;
            }
            CloseCapacityDialog();
        }
    }
}
