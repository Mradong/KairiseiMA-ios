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
        private const string AlchemistQuests = "AlchemistQuests";
        private const string EventQuests = "EventQuests";
        private IReadOnlyList<CnPastQuestGroup> pastQuestCatalog, pastQuestGroups;
        private CnPastQuestFilter pastQuestFilter;
        private CnQuest archivePickerPreview;
        private long lastArchivePictureId;
        private string workQuestKind;
        private long workFrontPictureId;
        private Func<int, long> workScrollArt;
        private Func<int, long> workRowArt;
        private readonly Dictionary<string, Action> workActions = new Dictionary<string, Action>();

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
            { PastQuestGroups, new WorkPicker("TeamSlSt", PastQuestPanel, "1995682140751655", "1722951815217645", 200, 3, "1884547391421755", "1603576887721950") },
            { AlchemistQuests, new WorkPicker("TeamSlSt", "1026196548002408", "1279359913592680", "1722951815217645", 165, 3, "1884547391421755", "1574190619683098") },
            { EventQuests, new WorkPicker("TeamSlSt", "1026196548002408", "1279359913592680", "1722951815217645", 165, 3, "1884547391421755", "1574190619683098") },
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
            Action back, int first = 0, CnQuest archivePreview = null, Func<int, long> frontArtAt = null)
        {
            workPage = page;
            archivePickerPreview = archivePreview;
            workRowArt = frontArtAt;
            workCount = count;
            workCapacity = WorkPickers[page].Visible;
            workFirst = Mathf.Clamp(first, 0, Mathf.Max(0, workCount - workCapacity));
            workText = text;
            workSelect = select;
            workBack = back;
            RenderWorkPicker();
        }

        // The difficulty page keeps the header of the list it was opened from.
        internal void SetQuestListKind(string kind) { workQuestKind = kind; }

        internal void OpenAlchemistQuests(int count, Func<int, Dictionary<string, string>> text, Action<int> select,
            Action back, Action editDeck, long frontPictureId, Func<int, long> frontArtAt)
        {
            workQuestKind = "alchemist";
            workFrontPictureId = frontPictureId;
            workScrollArt = frontArtAt;
            workActions.Clear();
            workActions["alchemist-deck"] = editDeck;
            OpenWorkPicker(AlchemistQuests, count, text, select, back);
        }

        internal void OpenEventQuestGroups(int count, Func<int, Dictionary<string, string>> text, Action<int> select,
            Action back, Action normal, Action active, Action key, long frontPictureId, Func<int, long> frontArtAt)
        {
            workQuestKind = "event";
            workFrontPictureId = frontPictureId;
            workScrollArt = frontArtAt;
            workActions.Clear();
            workActions["event-normal"] = normal;
            workActions["event-active"] = active;
            workActions["event-key"] = key;
            OpenWorkPicker(EventQuests, count, text, select, back);
        }

        // Project the archive on the separate TeamSlSt_PastBoss hierarchy from the original scene.
        internal void OpenPastQuestGroups(IReadOnlyList<CnPastQuestGroup> groups, CnPastQuestFilter filter, int first,
            Action<CnPastQuestGroup, CnPastQuestFilter, int> select, Action back, CnPastQuestGroup selected = null)
        {
            workPage = PastQuestGroups;
            workQuestKind = "past";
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
            projected[picker.Panel]["position"] = new JArray(panelPosition.x, panelPosition.y, panelPosition.z);
            if (workPage == PastQuestGroups)
            {
                AddPastQuestTabs(sourceNodes, projected);
                AddArchiveSearchEntry(sourceNodes, projected);
                AddPastQuestTrack(sourceNodes, projected);
            }
            AddArchivePreview(sourceNodes, projected, archivePickerPreview);
            // Main-quest and quest lists keep the authored common battle background.
            if (picker.Scene == "TeamSlSt") AddWorkBackground(sourceNodes, projected);
            // The partner page's scenery is a bare UITexture. Its authored scene bundle
            // (main_c/scenes/scene_teamslpl.dat) is not mounted yet, so the shared battle room
            // stands in until the original scene layers are recovered.
            if (picker.Scene == "TeamSlPl" && battlePortraitCatalog?["archivePreviews"]?["background"] is JArray partnerBackground)
            {
                const string backgroundNode = "1099118695303065";
                CopyWorkNode(sourceNodes, projected, backgroundNode);
                var background = (JObject)projected[backgroundNode]["widgets"][0];
                background["workPreviewTexture"] = partnerBackground.DeepClone();
                background["workPreviewCover"] = true;
                // The export keeps the scenery at depth 0; it belongs behind the HUD plates.
                background["depth"] = -300;
            }
            if (workPage == MainQuestChapterPage) AddMainQuestFrontArt(sourceNodes, projected);
            if ((workPage == AlchemistQuests || workPage == EventQuests) && workFrontPictureId > 0)
                AddQuestFrontArt(sourceNodes, projected, workFrontPictureId);
            // The main-quest difficulty rows carry only the frame; the boss art is authored into
            // the same TeamSlSt_EnImage link from the row's own picture id.
            if (workPage == "QuestDifficulties" && archivePickerPreview == null && workRowArt != null)
            {
                long pictureId = workRowArt(workFirst);
                if (pictureId > 0) AddQuestFrontArt(sourceNodes, projected, pictureId);
            }
            lastArchivePictureId = archivePickerPreview?.PreviewPictureId ?? 0;
            if (workPage == MainQuestChapterPage) AddMainQuestScroll(sourceNodes, projected);
            if (workPage == AlchemistQuests || workPage == EventQuests) AddQuestScroll(sourceNodes, projected);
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

            AddQuestDirectoryControls(sourceNodes, projected);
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
                if (workPage == AlchemistQuests || workPage == EventQuests)
                    CopyWorkRow(sourceNodes, included, "1009931292380359", picker.Template);
                // The authored category badge (普通) precedes every 强敌选择 row.
                if (workPage == EventQuests) CopyWorkRow(sourceNodes, included, "1964469411310401", picker.Template);
                // The PC opens both directories with the first row selected, drawn in the gold frame.
                if ((workPage == PastQuestGroups || workPage == EventQuests) && index == 0)
                    StyleSelectedRow(included, workPage);
                if (workPage == MainQuestChapterPage) BindMainQuestChapterRow(sourceNodes, included, picker.Template, mainQuestChapters[index]);
                if (workPage == MainQuestGroupPage && rowText.ContainsKey("1167524263268962"))
                {
                    CopyWorkRow(sourceNodes, included, "1641631609468814", picker.Template);
                    CopyWorkRow(sourceNodes, included, "1533803739292891", picker.Template);
                }
                if (workPage == AlchemistQuests) StyleAlchemistRow(included, picker);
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
                        // The chapter picker uses the original first-row offset; other lists
                        // have independent runtime positions.
                        // The main-quest pickers (chapters and their difficulties) keep the original
                        // first-row offset under the header; other lists have independent runtime positions.
                        if (workPage != MainQuestChapterPage && workPage != PastQuestGroups &&
                            workPage != "QuestDifficulties") position.y = -103;
                        // The alchemy rows are taller and start below the page caption.
                        if (workPage == AlchemistQuests) position.y = -204.5f;
                        if (workPage == AlchemistQuests) position.x -= 1.8f;
                        // The authored event list also starts below the caption bar.
                        if (workPage == EventQuests) position.y = -204;
                        node["position"] = new JArray(position.x, position.y - picker.Pitch * slot, position.z);
                    }
                    if (id == picker.PictureNodes[0]) node["workIndex"] = index;
                    if (rowText.TryGetValue(id, out string value))
                        foreach (JObject widget in (JArray)node["widgets"]) if ((string)widget["kind"] == "UILabel") widget["text"] = value;
                    nodes.Add(node);
                }
            }
            ShowScene(workPage, new JObject { { "name", workPage }, { "nodes", nodes } });
            BuildWorkHud();
            BuildWorkPageHeaderForCurrentPage(sourceNodes);
        }

        // The page header is the original Menu_Title bar with this page's title texture and caption.
        private void BuildWorkPageHeaderForCurrentPage(Dictionary<string, JObject> workSource)
        {
            switch (workPage)
            {
                case MainQuestChapterPage:
                    BuildWorkPageHeader(370, "请选择路线", workSource);
                    break;
                case PastQuestGroups:
                    BuildWorkPageHeader(901, "", workSource);
                    break;
                case AlchemistQuests:
                    BuildWorkPageHeader(53, "请选择关卡", workSource);
                    break;
                case EventQuests:
                    BuildWorkPageHeader(60, "请选择要战斗的敌人", workSource);
                    break;
                case "QuestDifficulties":
                    if (workQuestKind == "past") BuildWorkPageHeader(901, "", workSource);
                    else if (workQuestKind == "alchemist") BuildWorkPageHeader(53, "请选择关卡", workSource);
                    else if (workQuestKind == "event") BuildWorkPageHeader(60, "请选择要战斗的敌人", workSource);
                    else BuildWorkPageHeader(370, "请选择路线", workSource);
                    break;
            }
        }

        // Alchemy edits its own deck; the event directory keeps the four authored side shortcuts.
        // The authored roots park at the right of the anchor; the original switch buttons settle
        // them flush against the right edge, so reproduce that settled x directly.
        private void AddQuestDirectoryControls(Dictionary<string, JObject> source, Dictionary<string, JObject> projected)
        {
            if (workPage == AlchemistQuests)
            {
                const string deckEdit = "1067212629291419";
                CopyWorkSubtree(source, projected, deckEdit);
                SetWorkAxis(projected[deckEdit], 0, 0);
                projected[deckEdit]["workAction"] = "alchemist-deck";
            }
            if (workPage != EventQuests) return;
            foreach (var entry in new[]
            {
                new KeyValuePair<string, string>("1969505138979683", "event-normal"),
                new KeyValuePair<string, string>("1024252914577434", "event-active"),
                new KeyValuePair<string, string>("1083739296819378", "event-key"),
            })
            {
                CopyWorkSubtree(source, projected, entry.Key);
                SetWorkAxis(projected[entry.Key], 0, 0);
                projected[entry.Key]["workAction"] = entry.Value;
            }
            // This directory is the event list, so the switch button offers 普通副本.
            var change = (JObject)projected["1240571728440943"]["widgets"][0];
            change["frame"] = "SideBtn_TeamSlStChange_01";
            var changeRect = new JArray(722, 546, 165, 165);
            var changeAtlas = (JObject)change["resolved"];
            changeAtlas["outer"] = changeRect.DeepClone();
            changeAtlas["inner"] = changeRect.DeepClone();
            changeAtlas["uv"] = new JArray(722d / 1024, 313d / 1024, 165d / 1024, 165d / 1024);
        }

        // The PC directory opens with its first row selected. Both row families ship a gold
        // variant in the same atlas as the default frame, so only the sprite is swapped.
        private static void StyleSelectedRow(Dictionary<string, JObject> row, string page)
        {
            string baseId, frame, texture;
            JArray outer;
            if (page == PastQuestGroups)
            {
                baseId = "1603576887721950"; frame = "ListBase04_01";
                texture = "original-dd69df63ca389696"; outer = new JArray(0, 431, 420, 200);
            }
            else
            {
                baseId = "1574190619683098"; frame = "TeamSlSt_Base1_00_01";
                texture = "original-62d6c4ff032eefa5"; outer = new JArray(455, 447, 454, 147);
            }
            double x = (int)outer[0], y = (int)outer[1],
                width = (int)outer[2], height = (int)outer[3], atlas = 1024;
            JObject sprite = (JObject)row[baseId]["widgets"][0];
            sprite["frame"] = frame;
            sprite["resolved"] = new JObject {
                ["texture"] = texture,
                ["uv"] = new JArray(x / atlas, 1 - (y + height) / atlas, width / atlas, height / atlas),
                ["outer"] = outer.DeepClone(),
                ["inner"] = outer.DeepClone(),
                ["rotated"] = false
            };
        }

        // The alchemy directory lists towers on the authored blue Base1_08 row with the
        // blue star type icon; both sprites ship in the original TeamSlSt atlases.
        private static void StyleAlchemistRow(Dictionary<string, JObject> row, WorkPicker picker)
        {
            JObject baseNode = row["1574190619683098"];
            baseNode["scale"] = new JArray(506, 148, 1);
            JObject sprite = (JObject)baseNode["widgets"][0];
            sprite["frame"] = "TeamSlSt_Base1_05_01";
            sprite["resolved"] = new JObject {
                ["texture"] = "original-8981be1fe05bc34b",
                ["uv"] = new JArray(0d, 298d / 512, 506d / 512, 148d / 512),
                ["outer"] = new JArray(0, 66, 506, 148),
                ["inner"] = new JArray(0, 66, 506, 148),
                ["rotated"] = false
            };
            JObject name = row["1806657225351454"];
            name["position"][0] = -130;
            const string iconId = "alchemy-type-icon";
            row[iconId] = new JObject {
                ["id"] = iconId, ["parent"] = picker.Template, ["name"] = "AlchemyTypeIcon",
                ["active"] = true, ["position"] = new JArray(-160, 40, -5),
                ["scale"] = new JArray(46, 44, 1), ["rotation"] = new JArray(0, 0, 0, 1),
                ["scripts"] = new JArray(), ["widgets"] = new JArray(new JObject {
                    ["id"] = iconId + "-sprite", ["kind"] = "UISprite", ["enabled"] = true,
                    ["depth"] = 0, ["pivot"] = 4, ["color"] = new JArray(1, 1, 1, 1),
                    ["frame"] = "TeamSlSt_Icon06",
                    ["resolved"] = new JObject {
                        ["texture"] = "original-24eae463388aa5db",
                        ["uv"] = new JArray(657d / 1024, 130d / 1024, 56d / 1024, 54d / 1024),
                        ["outer"] = new JArray(657, 840, 56, 54),
                        ["inner"] = new JArray(657, 840, 56, 54),
                        ["rotated"] = false
                    }
                })
            };
        }

        // The authored shortcut keeps its sprite on a child, so the root and its subtree travel together.
        private static void CopyWorkSubtree(Dictionary<string, JObject> source, Dictionary<string, JObject> destination, string root)
        {
            CopyWorkNode(source, destination, root);
            foreach (var entry in source)
                if (WithinWorkNode(source, entry.Key, root)) CopyWorkNode(source, destination, entry.Key);
        }

        // The published sub-scenes draw the shared battle background behind the authored list.
        private void AddWorkBackground(Dictionary<string, JObject> source, Dictionary<string, JObject> projected)
        {
            const string backgroundNode = "1694121525821480";
            if (projected.ContainsKey(backgroundNode) ||
                !(battlePortraitCatalog?["archivePreviews"]?["background"] is JArray background)) return;
            CopyWorkNode(source, projected, backgroundNode);
            var widget = (JObject)projected[backgroundNode]["widgets"][0];
            widget["workPreviewTexture"] = background.DeepClone();
            widget["workPreviewCover"] = true;
        }

        // The sub-scenes keep the persistent upper status bar and menu button of the Menu scene.
        private void BuildWorkHud()
        {
            JObject source = Definition("Menu");
            var sourceNodes = new Dictionary<string, JObject>();
            foreach (JObject node in (JArray)source["nodes"]) sourceNodes.Add((string)node["id"], node);
            var kept = new Dictionary<string, JObject>();
            foreach (var entry in sourceNodes)
                if (WithinWorkNode(sourceNodes, entry.Key, "1964469411310401") ||
                    WithinWorkNode(sourceNodes, entry.Key, "1239265225482239"))
                    CopyWorkHudNode(sourceNodes, kept, entry.Key);
            // The EXP caption and its gradient base are authored inactive for the home screen but
            // the original directory HUD always shows them.
            foreach (string id in new[] { "1641631609468814", "1533803739292891" })
                if (kept.TryGetValue(id, out JObject expNode)) expNode["active"] = true;
            // The rookie clover animates three stacked frames; a still capture shows the base leaf
            // alone, not the two white glow atlases.
            foreach (string id in new[] { "1358105479016104", "1649986673806370" })
                if (kept.TryGetValue(id, out JObject animNode)) animNode["active"] = false;
            var definition = new JObject {
                ["name"] = "Menu",
                ["nodes"] = new JArray(kept.Values),
                ["bindings"] = source["bindings"].DeepClone(),
                ["menuSubgroups"] = new JArray()
            };
            int first = widgets.Count;
            Build(definition, sceneRoot.transform);
            if (owner.OriginalHome == null) return;
            for (int i = first; i < widgets.Count; i++)
            {
                Widget widget = widgets[i];
                if (widget.ImageMesh != null) BindHomeSprite(widget);
                if (widget.Label != null) BindHomeLabel(widget);
            }
            foreach (Widget widget in widgets)
            {
                if (widget.Node["id"] == null) continue;
                string id = (string)widget.Node["id"];
                if (id == "1964469411310401" || id == "1570723408815475" || id == "1658330495870062" || id == "1694121525821480")
                    UnityEngine.Debug.LogWarning($"HUD {id} {widget.Object.name} active={widget.Object.activeInHierarchy} pos={widget.Object.transform.position} scale={widget.Object.transform.lossyScale} depth={widget.Depth} screen={sceneCamera.WorldToScreenPoint(widget.Object.transform.position)} text={(widget.Label == null ? "-" : widget.Label.text)} mesh={(widget.ImageMesh == null ? "none" : widget.ImageMesh.bounds.ToString())}");
            }
        }

        // Unlike the list projection, the HUD keeps its original enter clips and settled positions.
        private static void CopyWorkHudNode(Dictionary<string, JObject> source, Dictionary<string, JObject> kept, string id)
        {
            if (id == null || kept.ContainsKey(id)) return;
            JObject node = (JObject)source[id].DeepClone();
            // The authored HUD sits where the enter clip starts (e.g. 1000px above its slot);
            // settle it on the clip's last key so a still capture matches the menu's end state.
            if (node["enterAnimation"] is JObject enter)
                foreach (string property in new[] { "position", "scale" })
                    if (enter[property] is JArray tracks)
                        foreach (JObject track in tracks)
                            if (String.IsNullOrEmpty((string)track["path"]) && track["keys"] is JArray keys && keys.Count > 0)
                                node[property] = ((JObject)keys[keys.Count - 1])["value"].DeepClone();
            // A still capture must show the settled HUD; the enter clips fade and slide the
            // EXP caption, so leaving them running makes captures nondeterministic.
            node["enterAnimation"] = null;
            CopyWorkHudNode(source, kept, (string)node["parent"]);
            kept.Add(id, node);
        }

        // Windows' archive uses Bg_Cmn01 and the selected group's first boss picture, even on the difficulty page.
        private void AddArchivePreview(Dictionary<string, JObject> source, Dictionary<string, JObject> projected, CnQuest quest)
        {
            if (quest == null || battlePortraitCatalog?["archivePreviews"] is not JObject preview) return;
            AddWorkBackground(source, projected);

            string key = quest.PreviewPictureId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (preview["portraits"]?[key] is not JArray portrait) return;
            bool animate = !((currentScene == PastQuestGroups || currentScene == "QuestDifficulties") &&
                lastArchivePictureId == quest.PreviewPictureId);
            AddFrontCharacterArt(source, projected, "archive-preview-image", portrait, animate);
        }

        // The main-quest chapter picker feeds section.bg_pictid to the same TeamSlSt front image.
        private void AddMainQuestFrontArt(Dictionary<string, JObject> source, Dictionary<string, JObject> projected)
        {
            if (mainQuestChapters == null || mainQuestChapters.Count == 0) return;
            CnMainQuestSection section = mainQuestChapters[Mathf.Clamp(workFirst, 0, mainQuestChapters.Count - 1)];
            JArray art = MainQuestFrontArt(section.BackgroundId);
            if (art != null) AddFrontCharacterArt(source, projected, "main-quest-front-art", art, true);
        }

        // The alchemy and event directories show the selected group's authored picture through
        // TeamSlSt_EnImage. Prefer the archive catalog; fall back to the chr60/chr10 package map.
        private void AddQuestFrontArt(Dictionary<string, JObject> source, Dictionary<string, JObject> projected, long pictureId)
        {
            string key = pictureId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (battlePortraitCatalog?["archivePreviews"]?["portraits"]?[key] is JArray portrait)
            {
                AddFrontCharacterArt(source, projected, "quest-directory-front-art", portrait, true);
                return;
            }
            JArray art = MainQuestFrontArt(pictureId);
            if (art != null) AddFrontCharacterArt(source, projected, "quest-directory-front-art", art, true);
        }

        // Map the published picture id to the original art package. New chapters ship
        // 6000xxxx key art in main_c/image/image_chr60_*.dat; the legacy training
        // chapter's 101530xx picture is a chr10 card image.
        private static JArray MainQuestFrontArt(long pictId)
        {
            if (pictId <= 0) return null;
            string id = pictId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (id.Length != 8) return null;
            string group = ((pictId / 1000) % 1000).ToString("000");
            if (id[0] == '6')
                return new JArray("main_c/image/image_chr60_" + id + ".dat",
                    "assets/resources/05_image_assets/chr60/60/" + group + "/chr60_" + id + ".pvr");
            if (id[0] == '1')
                return new JArray("card/img/10/" + group + "/card_" + (pictId - pictId % 10) + "_img.dat",
                    "assets/resources/05_image_assets/chr10/10/" + group + "/chr10_" + id + ".pvr");
            if (id[0] == '9')
                return new JArray("main_c/image/jp_boss_entries_" + BossEntryPack(pictId) + ".dat",
                    "assets/resources/05_image_assets/chr60/" + id.Substring(0, 2) + "/" + group + "/chr60_" + id + ".pvr");
            return null;
        }

        // 96xxxxxx boss pictures are published in packs of eight; the tower and past-boss
        // pages use them for their front art. Verified against the 96000008-96000035 packs.
        private static string BossEntryPack(long pictId)
        {
            long n = pictId % 1000000;
            if (n >= 30 && n <= 35) return "009";
            return (n / 8).ToString("000");
        }

        // Card60_00 defines a centered 1024 × 1024 texture. TeamSlSt supplies the scale and offset of each link.
        private void AddFrontCharacterArt(Dictionary<string, JObject> source, Dictionary<string, JObject> projected,
            string nodeId, JArray art, bool animate)
        {
            const string enemyRoot = "1969106005120503";
            const string largeLink = "1711914853252429", standardLink = "1587397909062814";
            bool large = ((string)art[1]).Contains("/chr60/");
            string link = large ? largeLink : standardLink;
            CopyWorkNode(source, projected, link);

            projected.Add(nodeId, new JObject {
                { "id", nodeId }, { "parent", link }, { "name", "Dmy_Chr" }, { "active", true },
                { "position", new JArray(large ? -2.3 : 0, 0, 0) }, { "scale", new JArray(1024, 1024, 1) },
                { "rotation", new JArray(0, 0, 0, 1) }, { "scripts", new JArray() },
                { "widgets", new JArray(new JObject {
                    { "id", nodeId + "-texture" }, { "kind", "UITexture" }, { "enabled", true },
                    { "depth", -5 }, { "pivot", 4 }, { "color", new JArray(1, 1, 1, 1) },
                    { "workPreviewTexture", art.DeepClone() }
                }) }
            });
            if (animate && motionData["clips"]?["TeamSlSt_Chr_In_00"] != null)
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

        // The event and alchemy directories share the authored TeamSlSt list panel, including its
        // vertical scroll rail. Show the rail only while the published rows exceed the viewport.
        private void AddQuestScroll(Dictionary<string, JObject> source, Dictionary<string, JObject> projected)
        {
            if (workCount <= workCapacity) return;
            const string scrollId = "1601984538237284", trackId = "1785330607447594", thumbId = "1007513189690300";
            CopyWorkNode(source, projected, scrollId);
            CopyWorkNode(source, projected, trackId);
            CopyWorkNode(source, projected, thumbId);
            const float track = 495;
            // The PC slider keeps a small authored knob instead of stretching the thumb to the
            // content ratio; only its position along the track follows the first visible row.
            const float length = 60;
            float percent = workFirst / (float)(workCount - workCapacity);
            projected[scrollId]["position"][1] = -179;
            projected[thumbId]["scale"][1] = length;
            projected[thumbId]["position"][1] = (track - length) * (0.5f - percent) - 5;
        }

        // The archived row owns its period badge. Only show a reward tile when the original card artwork is available.
        private void AddPastQuestRow(Dictionary<string, JObject> source, Dictionary<string, JObject> row, string template, int index)
        {
            CnPastQuestGroup group = pastQuestGroups[index];
            if (!AddArchiveMaterialEntry(source, row, template, index, group)) CopyWorkRow(source, row, "1832474124979885", template);
            // The archive row always carries the authored boss-type tag and crystal-reward badge.
            CopyWorkRow(source, row, "1066338149260220", template);
            if (group.BossType == 6 || group.BossType == 7)
            {
                // Master field 3 selects the published 超级妖精 / 常駐妖精 tag from the same atlas.
                var tag = (JObject)row["1066338149260220"]["widgets"][0];
                bool super = group.BossType == 6;
                var rect = super ? new JArray(255, 270, 58, 54) : new JArray(952, 290, 55, 52);
                tag["frame"] = super ? "TeamSlSt_Icon13" : "TeamSlSt_Icon14";
                var atlas = (JObject)tag["resolved"];
                atlas["outer"] = rect.DeepClone();
                atlas["inner"] = rect.DeepClone();
                atlas["uv"] = new JArray(
                    (int)rect[0] / 1024d, (1024d - (int)rect[1] - (int)rect[3]) / 1024d,
                    (int)rect[2] / 1024d, (int)rect[3] / 1024d);
            }
            CopyWorkRow(source, row, "1446691751160785", template);
            CopyWorkRow(source, row, "1904079258986964", template);
            CopyWorkRow(source, row, "1578716238308850", template);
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

        // A side shortcut marks its root; the sprite child resolves the action through its parents.
        private static string FindWorkAction(JObject node, JObject definition)
        {
            while (node != null)
            {
                if ((string)node["workAction"] is string action) return action;
                string parent = (string)node["parent"];
                node = null;
                if (parent == null) break;
                foreach (JObject candidate in (JArray)definition["nodes"])
                    if ((string)candidate["id"] == parent) { node = candidate; break; }
            }
            return null;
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
            if ((workPage == AlchemistQuests || workPage == EventQuests) && workScrollArt != null)
                workFrontPictureId = workScrollArt(workFirst);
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
