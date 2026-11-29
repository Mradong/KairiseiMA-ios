using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Kairisei.Recovery
{
    public sealed partial class OriginalSceneRenderer
    {
        public const string WorkBundleName = "recovery/work.dat";
        private JArray workDefinitions;
        private string workPage;
        private int workFirst, workCount, workCapacity;
        private int? workFinger;
        private Vector2 workTouchStart;
        private Action<int> workSelect;
        private Action workBack;
        private Func<int, Dictionary<string, string>> workText;
        private string partyDeckCaption, ownedPartnerCaption;
        private const string MainQuestChapterPage = "MainQuestChapters";
        private const string MainQuestGroupPage = "MainQuestGroups";
        private const string MainQuestChapterBase = "1094283985748868";
        private IReadOnlyList<CnMainQuestSection> mainQuestChapters;
        private const string PastQuestGroups = "PastQuestGroups";
        private const string PastQuestPanel = "1703247130969877";
        private IReadOnlyList<CnPastQuestGroup> pastQuestCatalog, pastQuestGroups;
        private CnPastQuestFilter pastQuestFilter;
        private CnQuest archivePickerPreview;
        private long lastArchivePictureId;

        // Order and selected frame origins match the TeamSlSt prefab and its 1024px TeamSlSt7 atlas.
        private static readonly string[] PastQuestTabSprites = { "1965908813272002", "1450889307774998", "1133854062310043", "1729821067651183" };
        private static readonly Vector2Int[] PastQuestSelectedFrameOrigins =
        {
            new Vector2Int(201, 17), new Vector2Int(0, 889), new Vector2Int(809, 700), new Vector2Int(824, 530)
        };

        // Carries the real server values into the original picker templates. Node IDs come from the
        // verified source prefab. Unsupported decorations with authored sample data stay hidden.
        private sealed class WorkPicker
        {
            public readonly string Scene, Panel, Template, Back;
            public readonly float Pitch;
            public readonly int Visible;
            public readonly string Background;
            public readonly string[] PictureNodes;

            public WorkPicker(string scene, string panel, string template, string back, float pitch, int visible, string background, params string[] pictureNodes)
            {
                Scene = scene; Panel = panel; Template = template; Back = back; Pitch = pitch;
                Visible = visible; Background = background; PictureNodes = pictureNodes;
            }
        }

        // DynamicPicker item heights plus the vertical margins in the 2.0.4 scene export.
        private static readonly Dictionary<string, WorkPicker> WorkPickers = new Dictionary<string, WorkPicker>
        {
            { "QuestGroups", new WorkPicker("TeamSlSt", "1026196548002408", "1279359913592680", "1722951815217645", 165, 3, "1884547391421755", "1574190619683098") },
            { MainQuestChapterPage, new WorkPicker("TeamSlSt", "1129116114662800", "1401429660297866", "1722951815217645", 125, 5, "1884547391421755", MainQuestChapterBase) },
            { MainQuestGroupPage, new WorkPicker("TeamSlSt", "1026196548002408", "1279359913592680", "1722951815217645", 165, 3, "1884547391421755", "1574190619683098") },
            { PastQuestGroups, new WorkPicker("TeamSlSt", PastQuestPanel, "1995682140751655", "1722951815217645", 200, 2, "1884547391421755", "1603576887721950") },
            { "QuestDifficulties", new WorkPicker("TeamSlSt", "1617365563186364", "1408345039935966", "1722951815217645", 158, 3, "1884547391421755", "1633296557590524", "1831874417830518", "1177930474251431") },
            { "QuestPartners", new WorkPicker("TeamSlPl", "1408345039935966", "1295428814336086", "1190181876552715", 155, 3, null, "1528911807818478") },
        };

        // The work bundle is optional for earlier server profiles. A failed load leaves Home usable.
        public bool CanOpenWork()
        {
            if (workDefinitions != null) return true;
            try
            {
                JObject work = JObject.Parse(content.Load<TextAsset>(WorkBundleName, "originalwork").text);
                if ((int?)work["schemaVersion"] != 1 || !(work["definitions"] is JArray definitions))
                    throw new FormatException("原版副本场景清单无效。");
                foreach (WorkPicker picker in WorkPickers.Values)
                    FindWorkDefinition(definitions, picker.Scene);
                FindWorkDefinition(definitions, "DeckSl");
                FindWorkDefinition(definitions, "CardInve");
                LoadWorkCardCatalog();
                TextAsset enemyPortraits = content.LoadOptional<TextAsset>(WorkBundleName, "originalenemyportraits");
                if (enemyPortraits != null)
                {
                    var catalog = JObject.Parse(enemyPortraits.text);
                    if ((int?)catalog["schemaVersion"] != 1 || !(catalog["parties"] is JObject) || !(catalog["portraits"] is JObject))
                        throw new FormatException("原版敌人贴图索引无效。");
                    battlePortraitCatalog = catalog;
                }
                workDefinitions = definitions;
                return true;
            }
            catch (Exception error) when (error is InvalidOperationException || error is InvalidDataException || error is FormatException || error is Newtonsoft.Json.JsonException)
            {
                ShowWorkError("原版卡组或副本场景资源未就绪，请连接提供该资源的服务器后重试。", null);
                return false;
            }
        }

        // Open a bounded set of real entries. Swiping reuses the authored templates on the next page.
        public void OpenWorkPicker(string page, int count, Func<int, Dictionary<string, string>> text, Action<int> select,
            Action back, int first = 0, CnQuest archivePreview = null)
        {
            workPage = page;
            archivePickerPreview = archivePreview;
            workCount = count;
            workCapacity = WorkPickers[page].Visible;
            workFirst = Mathf.Clamp(first, 0, Mathf.Max(0, workCount - workCapacity));
            workText = text;
            workSelect = select;
            workBack = back;
            RenderWorkPicker();
        }

        // Project the archive on the separate TeamSlSt_PastBoss hierarchy from the original scene.
        internal void OpenPastQuestGroups(IReadOnlyList<CnPastQuestGroup> groups, CnPastQuestFilter filter, int first,
            Action<CnPastQuestGroup, CnPastQuestFilter, int> select, Action back, CnPastQuestGroup selected = null)
        {
            workPage = PastQuestGroups;
            workCapacity = WorkPickers[PastQuestGroups].Visible;
            workBack = back;
            if (!ReferenceEquals(pastQuestCatalog, groups)) PrepareArchiveSearch(groups);
            pastQuestCatalog = groups;
            workText = index =>
            {
                CnPastQuestGroup group = pastQuestGroups[index];
                var labels = new Dictionary<string, string> { { "1407886329842316", group.Name } };
                if (!HasArchiveMaterialEntry(group))
                {
                    labels.Add("1195931274935818", $"第{group.Period}期");
                    labels.Add("1197515695889172", group.PeriodName);
                }
                return labels;
            };
            workSelect = index => select(pastQuestGroups[index], pastQuestFilter, workFirst);
            ShowPastQuestFilter(filter, first, selected);
        }

        // A different tab starts at the top. Opening from a difficulty passes the previous position.
        private void ShowPastQuestFilter(CnPastQuestFilter filter, int first, CnPastQuestGroup selected = null)
        {
            pastQuestFilter = filter;
            pastQuestGroups = ArchiveSearchResults();
            workCount = pastQuestGroups.Count;
            workFirst = Mathf.Clamp(first, 0, Mathf.Max(0, workCount - workCapacity));
            archivePickerPreview = selected?.Difficulties[0] ?? ArchiveTopQuest();
            RenderWorkPicker();
        }

        // The scroll picker reports the row at its selection position; a new filter starts with its first row.
        private CnQuest ArchiveTopQuest() => workCount == 0 ? null : pastQuestGroups[workFirst].Difficulties[0];

        // Keep the authored player tile visible even if there are no rentable partners.
        public void OpenQuestPartnerPicker(int count, Func<int, Dictionary<string, string>> text, Action<int> select, Action back,
            string deckCaption, Action chooseDeck, string ownCaption, Action chooseOwnedPartner, Action startBattle)
        {
            partyDeckCaption = deckCaption;
            ownedPartnerCaption = ownCaption;
            deckActions.Clear();
            deckActions.Add("choose-party-deck", chooseDeck);
            if (chooseOwnedPartner != null) deckActions.Add("choose-owned-partner", chooseOwnedPartner);
            deckActions.Add("prepare-battle", startBattle);
            OpenWorkPicker("QuestPartners", count, text, select, back);
        }

        // Use the real main scene renderer with only the authored layers needed for this path.
        private void RenderWorkPicker()
        {
            WorkPicker picker = WorkPickers[workPage];
            JObject source = FindWorkDefinition(workDefinitions, picker.Scene);
            var sourceNodes = new Dictionary<string, JObject>();
            foreach (JObject node in (JArray)source["nodes"]) sourceNodes.Add((string)node["id"], node);
            var projected = new Dictionary<string, JObject>();
            CopyWorkNode(sourceNodes, projected, picker.Back);
            Vector3 backPosition = Vector(projected[picker.Back]["position"]);
            backPosition.x = 0;
            if (workPage == PastQuestGroups || archivePickerPreview != null)
            {
                // The authored 220 ? 104 button overhangs the right and bottom edges by 14 and 21 units.
                backPosition.x = -14;
                backPosition.y += 21;
            }
            projected[picker.Back]["position"] = new JArray(backPosition.x, backPosition.y, backPosition.z);
            foreach (var entry in sourceNodes)
                if (WithinWorkNode(sourceNodes, entry.Key, picker.Back))
                {
                    CopyWorkNode(sourceNodes, projected, entry.Key);
                    if (((JArray)projected[entry.Key]["widgets"]).Count > 0) projected[entry.Key]["workBack"] = true;
                }

            // The original TeamSlStBackBtn switches between the Home and Back atlas frames.
            if (workPage == "QuestDifficulties" || workPage == MainQuestGroupPage)
            {
                JObject partner = FindWorkDefinition(workDefinitions, "TeamSlPl");
                foreach (JObject node in (JArray)partner["nodes"])
                    if ((string)node["id"] == "1617365563186364")
                    {
                        var back = (JObject)node["widgets"][0];
                        var home = (JObject)projected["1215879266689626"]["widgets"][0];
                        home["frame"] = back["frame"].DeepClone();
                        home["resolved"] = back["resolved"].DeepClone();
                        break;
                    }
            }

            // Keep the background's authored sprite if present. Its map icons are separate controls.
            if (picker.Background != null) CopyWorkNode(sourceNodes, projected, picker.Background);
            CopyWorkNode(sourceNodes, projected, (string)sourceNodes[picker.Template]["parent"]);
            Vector3 panelPosition = Vector(projected[picker.Panel]["position"]);
            if (picker.Scene == "TeamSlSt") panelPosition.y = 0;
            else panelPosition.x = 0;
            // Keep the 218-unit first tab inside the safe viewport; move the list and its rail together.
            if (workPage == PastQuestGroups) panelPosition.x -= 44;
            projected[picker.Panel]["position"] = new JArray(panelPosition.x, panelPosition.y, panelPosition.z);
            if (workPage == PastQuestGroups)
            {
                AddPastQuestTabs(sourceNodes, projected);
                AddArchiveSearchEntry(sourceNodes, projected);
                AddPastQuestTrack(sourceNodes, projected);
            }
            AddArchivePreview(sourceNodes, projected, archivePickerPreview);
            lastArchivePictureId = archivePickerPreview?.PreviewPictureId ?? 0;
            if (workPage == MainQuestChapterPage) AddMainQuestScroll(sourceNodes, projected);
            if (workPage == "QuestPartners")
            {
                AddPartyDeckTile(sourceNodes, projected);
                if (deckActions.ContainsKey("choose-owned-partner")) AddOwnedPartnerTile(sourceNodes, projected);
                const string start = "1201141531394087", startPanel = "1832474124979885";
                CopyWorkNode(sourceNodes, projected, start);
                SetWorkAxis(projected[startPanel], 0, 0);
                projected[startPanel]["enterAnimation"] = null;
                projected[start]["deckAction"] = "prepare-battle";
            }

            var nodes = new JArray(projected.Values);
            for (int slot = 0; slot < workCapacity && workFirst + slot < workCount; slot++)
            {
                int index = workFirst + slot;
                Dictionary<string, string> rowText = workText(index);
                var included = new Dictionary<string, JObject>();
                CopyWorkRow(sourceNodes, included, picker.Template, picker.Template);
                foreach (string picture in picker.PictureNodes) CopyWorkRow(sourceNodes, included, picture, picker.Template);
                foreach (string label in rowText.Keys) CopyWorkRow(sourceNodes, included, label, picker.Template);
                if (workPage == PastQuestGroups) AddPastQuestRow(sourceNodes, included, picker.Template, index);
                if (workPage == MainQuestChapterPage) BindMainQuestChapterRow(sourceNodes, included, picker.Template, mainQuestChapters[index]);
                if (workPage == MainQuestGroupPage && rowText.ContainsKey("1167524263268962"))
                {
                    CopyWorkRow(sourceNodes, included, "1641631609468814", picker.Template);
                    CopyWorkRow(sourceNodes, included, "1533803739292891", picker.Template);
                }
                foreach (var entry in included)
                {
                    JObject node = entry.Value;
                    string id = entry.Key, parent = (string)node["parent"];
                    node["id"] = id + "_" + slot;
                    node["parent"] = id == picker.Template ? parent : parent + "_" + slot;
                    node["enterAnimation"] = null;
                    node["active"] = true;
                    if (id == picker.Template)
                    {
                        Vector3 position = Vector(node["position"]);
                        // PickerItem is stored at the editor preview position. Its first runtime row
                        // aligns with the top of the scroll area before the authored pitch is applied.
                        if (workPage == MainQuestChapterPage) position = new Vector3(275, -57, position.z);
                        else if (workPage != PastQuestGroups) position.y = -103;
                        node["position"] = new JArray(position.x, position.y - picker.Pitch * slot, position.z);
                    }
                    if (id == picker.PictureNodes[0]) node["workIndex"] = index;
                    if (rowText.TryGetValue(id, out string value))
                        foreach (JObject widget in (JArray)node["widgets"]) if ((string)widget["kind"] == "UILabel") widget["text"] = value;
                    nodes.Add(node);
                }
            }
            ShowScene(workPage, new JObject { { "name", workPage }, { "nodes", nodes } });
        }

        // Windows' archive uses Bg_Cmn01 and the selected group's first boss picture, even on the difficulty page.
        private void AddArchivePreview(Dictionary<string, JObject> source, Dictionary<string, JObject> projected, CnQuest quest)
        {
            const string backgroundNode = "1694121525821480";
            const string enemyRoot = "1969106005120503";
            const string largeLink = "1711914853252429", standardLink = "1587397909062814";
            if (quest == null || battlePortraitCatalog?["archivePreviews"] is not JObject preview) return;
            if (preview["background"] is JArray background)
            {
                CopyWorkNode(source, projected, backgroundNode);
                var widget = (JObject)projected[backgroundNode]["widgets"][0];
                widget["workPreviewTexture"] = background.DeepClone();
                widget["workPreviewCover"] = true;
            }

            string key = quest.PreviewPictureId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (preview["portraits"]?[key] is not JArray portrait) return;
            string address = (string)portrait[1];
            string link = address.Contains("/chr60/") ? largeLink : standardLink;
            CopyWorkNode(source, projected, link);

            // Card60_00 defines a centered 1024 × 1024 texture. TeamSlSt supplies the scale and offset of each link.
            var texture = new JObject {
                { "id", "archive-preview-image" }, { "parent", link }, { "name", "Dmy_Chr" }, { "active", true },
                { "position", new JArray(0, 0, 0) }, { "scale", new JArray(1024, 1024, 1) },
                { "rotation", new JArray(0, 0, 0, 1) }, { "scripts", new JArray() },
                { "widgets", new JArray(new JObject {
                    { "id", "archive-preview-texture" }, { "kind", "UITexture" }, { "enabled", true },
                    { "depth", -5 }, { "pivot", 4 }, { "color", new JArray(1, 1, 1, 1) },
                    { "workPreviewTexture", portrait.DeepClone() }
                }) }
            };
            projected.Add("archive-preview-image", texture);
            if ((currentScene == PastQuestGroups || currentScene == "QuestDifficulties") &&
                lastArchivePictureId == quest.PreviewPictureId) return;
            if (motionData["clips"]?["TeamSlSt_Chr_In_00"] != null)
                projected[enemyRoot]["enterAnimation"] = source[enemyRoot]["enterAnimation"]?.DeepClone();
        }

        // Fill the safe landscape viewport using the authored proportions, cropping only the overflow.
        private void FitArchivePreviewBackground(Widget widget)
        {
            Vector3 authored = Vector(widget.Node["scale"]);
            float neededWidth = DesignHeight * sceneCamera.aspect;
            float cover = Mathf.Max(1, Mathf.Max(neededWidth / authored.x, DesignHeight / authored.y));
            widget.Object.transform.localScale = new Vector3(authored.x * cover, authored.y * cover, authored.z);
        }

        // Project the original rail and swap only the selected tab's frame in the shared atlas.
        private void AddPastQuestTabs(Dictionary<string, JObject> source, Dictionary<string, JObject> projected)
        {
            CopyWorkNode(source, projected, "1041320612064254");
            for (int index = 0; index < PastQuestTabSprites.Length; index++)
            {
                string id = PastQuestTabSprites[index];
                CopyWorkNode(source, projected, id);
                JObject node = projected[id];
                node["pastQuestFilter"] = index;
                if ((int)pastQuestFilter != index) continue;

                var sprite = (JObject)node["widgets"][0];
                var resolved = (JObject)sprite["resolved"];
                int width = (int)resolved["outer"][2], height = (int)resolved["outer"][3];
                Vector2Int origin = PastQuestSelectedFrameOrigins[index];
                const float atlasSize = 1024;
                sprite["frame"] = $"btn_instance_passing_tab{index:00}_01";
                resolved["outer"] = new JArray(origin.x, origin.y, width, height);
                resolved["inner"] = resolved["outer"].DeepClone();
                resolved["uv"] = new JArray(origin.x / atlasSize, 1 - (origin.y + height) / atlasSize,
                    width / atlasSize, height / atlasSize);
            }
        }

        // The original 162 × 101 hit box is on the sprite's parent. Map it to sprite-local space.
        private bool BindPastQuestTab(Widget widget)
        {
            if ((int?)widget.Node["pastQuestFilter"] is not int index) return false;

            Vector3 position = Vector(widget.Node["position"]), scale = Vector(widget.Node["scale"]);
            widget.HitBounds = new Rect((-81 - position.x) / scale.x, (-50.5f - position.y) / scale.y,
                162 / scale.x, 101 / scale.y);
            var filter = (CnPastQuestFilter)index;
            widget.Click = () =>
            {
                if (filter != pastQuestFilter) ShowPastQuestFilter(filter, 0);
            };
            return true;
        }

        // Bind the original empty message or position the scrollbar thumb from the number of published rows.
        private void AddPastQuestTrack(Dictionary<string, JObject> source, Dictionary<string, JObject> projected)
        {
            if (workCount == 0)
            {
                CopyWorkNode(source, projected, "1641204913154593");
                CopyWorkNode(source, projected, "1521597976012101");
                projected["1228214996573471"]["active"] = true;
                return;
            }

            CopyWorkNode(source, projected, "1697715728111791");
            CopyWorkNode(source, projected, "1353891062718048");
            const float track = 510;
            float fraction = Mathf.Min(1, workCapacity / (float)workCount);
            float thumb = Mathf.Max(24, track * fraction);
            float percent = workCount <= workCapacity ? 0 : workFirst / (float)(workCount - workCapacity);
            JObject item = projected["1353891062718048"];
            item["scale"][1] = thumb;
            item["position"][1] = -10 - (track - thumb) * percent;
        }

        // The archived row owns its period badge. Only show a reward tile when the original card artwork is available.
        private void AddPastQuestRow(Dictionary<string, JObject> source, Dictionary<string, JObject> row, string template, int index)
        {
            CnPastQuestGroup group = pastQuestGroups[index];
            if (!AddArchiveMaterialEntry(source, row, template, index, group)) CopyWorkRow(source, row, "1832474124979885", template);
            if (group.RewardCardId == 0) return;
            JObject card = WorkCardDefinition(group.RewardCardId);
            string picture = WorkCardPortrait((long?)card?["normalPicture"] ?? 0);
            if (picture == null) return;
            CopyWorkRow(source, row, "1416529295595857", template);
            JObject image = CopyCardArt(source["1416529295595857"], "archive-reward-art", "1112815651697755", Vector2.zero);
            image["scale"] = new JArray(76, 76, 1);
            if (CanOpenArchiveCardDetail(group.RewardCardId)) image["archiveRewardCardId"] = group.RewardCardId;
            var widget = (JObject)image["widgets"][0];
            widget["kind"] = "UITexture";
            widget["depth"] = -1;
            widget["resolved"] = new JObject { { "texture", picture }, { "uv", new JArray(0, 0, 1, 1) } };
            row.Add("archive-reward-art", image);
        }

        public void ConfirmSoloBattleEntry(CnSoloBattlePreparation prepared, Action startBattle)
        {
            string message = $"消耗战斗点 {prepared.BattlePointCost}，开始战斗？";
            if (prepared.ItemCost > 0) message += $"\n另消耗道具 {prepared.ItemId} × {prepared.ItemCost}";
            ShowConfirmation("开始战斗", message, "开战", startBattle);
        }

        public void ConfirmSoloAdmissionExit(Action resolve)
        {
            ShowConfirmation("找不到已开始的战斗", "结束此次入场等待。若服务器已经扣点，将恢复对应战斗。", "结束等待", resolve);
        }

        // Use the original player plate and label. Offset the exported offscreen templates into the left anchor.
        private void AddPartyDeckTile(Dictionary<string, JObject> source, Dictionary<string, JObject> projected)
        {
            const string playerPanel = "1061268324235159", plate = "1372920208702427", label = "1044625135789424";
            CopyWorkNode(source, projected, plate);
            CopyWorkNode(source, projected, label);
            SetWorkAxis(projected[playerPanel], 0, 0);
            SetWorkAxis(projected[plate], 0, 152);
            SetWorkAxis(projected[label], 0, 152);
            SetWorkAxis(projected[label], 1, (float)projected[plate]["position"][1]);
            projected[plate]["deckAction"] = "choose-party-deck";
            var caption = (JObject)projected[label]["widgets"][0];
            caption["pivot"] = 4;
            caption["maxLineWidth"] = 220;
            caption["text"] = partyDeckCaption;
        }

        // Reuse the original first member's plate for the self-deck selection entry.
        private void AddOwnedPartnerTile(Dictionary<string, JObject> source, Dictionary<string, JObject> projected)
        {
            const string panel = "1985305603660343", member = "1705390221481576";
            const string plate = "1336590748365959", label = "1875609422105747";
            CopyWorkNode(source, projected, plate);
            CopyWorkNode(source, projected, label);
            SetWorkAxis(projected[panel], 0, 0);
            SetWorkAxis(projected[member], 0, 152);
            SetWorkAxis(projected[member], 1, -110);
            SetWorkAxis(projected[label], 0, 0);
            SetWorkAxis(projected[label], 1, 0);
            projected[plate]["deckAction"] = "choose-owned-partner";
            var caption = (JObject)projected[label]["widgets"][0];
            caption["pivot"] = 4;
            caption["maxLineWidth"] = 210;
            caption["text"] = ownedPartnerCaption;
        }

        private static JObject FindWorkDefinition(JArray definitions, string scene)
        {
            foreach (JObject item in definitions) if ((string)item["name"] == scene) return item;
            throw new FormatException("缺少原版副本场景：" + scene);
        }

        private static void CopyWorkNode(Dictionary<string, JObject> source, Dictionary<string, JObject> destination, string id)
        {
            if (id == null || destination.ContainsKey(id)) return;
            JObject node = (JObject)source[id].DeepClone();
            CopyWorkNode(source, destination, (string)node["parent"]);
            node["enterAnimation"] = null;
            destination.Add(id, node);
        }

        private static bool WithinWorkNode(Dictionary<string, JObject> source, string id, string root)
        {
            while (id != null)
            {
                if (id == root) return true;
                id = (string)source[id]["parent"];
            }
            return false;
        }

        private static void CopyWorkRow(Dictionary<string, JObject> source, Dictionary<string, JObject> destination, string id, string root)
        {
            if (destination.ContainsKey(id)) return;
            JObject node = (JObject)source[id].DeepClone();
            if (id != root) CopyWorkRow(source, destination, (string)node["parent"], root);
            destination.Add(id, node);
        }

        // On a row, defer activation until touch release so a swipe never selects a quest.
        private bool HandleWorkTouch(int finger, TouchPhase phase, Vector2 screen)
        {
            if (currentScene != workPage || dialogRoot != null) { workFinger = null; return false; }
            if (phase == TouchPhase.Began)
            {
                if (workFinger.HasValue) return workFinger == finger;
                long reward = ArchiveRewardAt(screen);
                if (reward == 0 && (!sceneViewport.Contains(screen) || !WorkRowAt(sceneCamera.ScreenPointToRay(screen)))) return false;
                workFinger = finger;
                workTouchStart = screen;
                archiveRewardPressCard = reward;
                archiveRewardPressedAt = Time.unscaledTime;
                return true;
            }
            if (workFinger != finger) return false;
            // The original reward controller abandons a hold when the pointer moves away.
            if ((screen - workTouchStart).sqrMagnitude > ArchiveRewardMoveLimit * ArchiveRewardMoveLimit)
                archiveRewardPressCard = 0;
            if (phase != TouchPhase.Canceled && archiveRewardPressCard != 0 &&
                Time.unscaledTime - archiveRewardPressedAt >= ArchiveRewardHoldTime && ArchiveRewardAt(screen) == archiveRewardPressCard)
            {
                workFinger = null;
                ShowArchiveCardDetail(archiveRewardPressCard, null);
                archiveRewardPressCard = 0;
                return true;
            }
            if (phase == TouchPhase.Canceled) workFinger = null;
            if (phase == TouchPhase.Ended)
            {
                workFinger = null;
                Vector2 offset = (screen - workTouchStart) * (DesignHeight / sceneViewport.height);
                if (Mathf.Abs(offset.y) >= 28) ScrollWork(offset.y > 0 ? 1 : -1);
                else if (offset.magnitude < 28) HandlePress(sceneCamera.ScreenPointToRay(screen), screen);
            }
            return true;
        }

        private bool WorkRowAt(Ray ray)
        {
            foreach (Widget widget in widgets)
                if ((widget.Node["workIndex"] != null || widget.Node["archiveMaterialIndex"] != null) && WidgetContains(widget, ray)) return true;
            return false;
        }

        private void ScrollWork(int direction)
        {
            int stride = workPage == DeckInventory ? 5 : 1;
            int last = Mathf.Max(0, Mathf.CeilToInt((workCount - workCapacity) / (float)stride)) * stride;
            int first = Mathf.Clamp(workFirst + direction * stride, 0, last);
            if (first == workFirst) return;
            workFirst = first;
            if (workPage == PastQuestGroups) archivePickerPreview = ArchiveTopQuest();
            if (workPage == DeckInventory) RenderDeckInventory();
            else RenderWorkPicker();
        }

        // Show selection state on the server-derived candidate, without opening a paid battle.
        public void RefreshWorkPicker()
        {
            if (workPage == currentScene) RenderWorkPicker();
        }
    }
}
