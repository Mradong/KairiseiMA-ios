using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Kairisei.Recovery
{
    public sealed partial class OriginalSceneRenderer
    {
        private const string ArchiveSearch = "PastQuestSearch";
        private const string ArchivePicker = "PastQuestSearchPicker";
        private const string ArchiveSearchSprite = "1581786255902400";
        private const string ArchivePickerRow = "1044625135789424";
        private const string ArchivePickerLabel = "1589667821646929";
        private const float ArchivePickerPitch = 90;
        private static readonly string[] ArchiveSearchLabelIds = { "1733206282342372", "1672306508523268", "1900271049623953" };
        // These original captions share a backdrop with sprites whose flattened renderer depth is higher.
        private static readonly string[] ArchiveSearchFrontLabels = { "1220653531496868", "1002669891404536" };

        private JObject archiveSearchDefinition, archivePickerDefinition;
        private readonly List<(string Value, string Text)>[] archiveOptions = {
            new List<(string, string)>(), new List<(string, string)>(), new List<(string, string)>()
        };
        private readonly string[] archiveSelected = new string[3], archiveDraft = new string[3];
        private int archivePickerMode, archivePickerIndex;
        private int? archivePickerFinger;
        private Vector2 archivePickerTouchStart;
        private bool archivePickerDragged;
        private Action archiveAfterClose;

        // Older resource versions retain the four tabs. The search needs both original windows and the PC card definitions.
        private void PrepareArchiveSearch(IReadOnlyList<CnPastQuestGroup> groups)
        {
            PrepareArchiveCardDetail();
            archiveMaterialDefinition = ((JArray)layout["definitions"]).OfType<JObject>()
                .FirstOrDefault(item => (string)item["name"] == ArchiveMaterial);
            archiveSearchDefinition = ((JArray)layout["definitions"]).OfType<JObject>()
                .FirstOrDefault(scene => (string)scene["name"] == ArchiveSearch && scene["cardTraits"] is JObject);
            archivePickerDefinition = ((JArray)layout["definitions"]).OfType<JObject>()
                .FirstOrDefault(scene => (string)scene["name"] == ArchivePicker);
            if (archiveSearchDefinition == null || archivePickerDefinition == null)
            {
                Array.Clear(archiveSelected, 0, archiveSelected.Length);
                return;
            }

            var copy = (JObject)archiveSearchDefinition["searchCopy"];
            foreach (var options in archiveOptions)
            {
                options.Clear();
                options.Add(("", (string)copy["labels"]["20"]));
            }
            var periods = new HashSet<string>(StringComparer.Ordinal);
            var attributes = new SortedSet<int>();
            var roles = new SortedSet<int>();
            foreach (CnPastQuestGroup group in groups)
            {
                if (periods.Add(group.PeriodName))
                    archiveOptions[0].Add((group.PeriodName, group.PeriodName));
                int? trait = (int?)archiveSearchDefinition["cardTraits"]?[group.SearchCardId.GetValueOrDefault().ToString(CultureInfo.InvariantCulture)];
                if (!trait.HasValue) continue;
                attributes.Add(trait.Value / 8);
                roles.Add(trait.Value % 8);
            }
            AddArchiveTraitOptions(archiveOptions[1], attributes, (JObject)copy["attributes"]);
            AddArchiveTraitOptions(archiveOptions[2], roles, (JObject)copy["roles"]);
            for (int mode = 0; mode < archiveSelected.Length; mode++)
            {
                if (!archiveOptions[mode].Any(option => option.Value == archiveSelected[mode]))
                    archiveSelected[mode] = "";
            }
        }

        // Only traits present in this publication are offered. The leading All option is independent of numeric zero.
        private static void AddArchiveTraitOptions(List<(string Value, string Text)> options, IEnumerable<int> values, JObject labels)
        {
            foreach (int value in values)
            {
                string key = value.ToString(CultureInfo.InvariantCulture);
                if ((string)labels[key] is string text) options.Add((key, text));
            }
        }

        // Apply the search on the All tab. The reward tabs continue to use the original account-state predicates.
        private IReadOnlyList<CnPastQuestGroup> ArchiveSearchResults()
        {
            if (pastQuestFilter != CnPastQuestFilter.All || !ArchiveSearchActive())
                return CnProtocol.FilterPastQuestGroups(pastQuestCatalog, pastQuestFilter);
            return CnProtocol.SearchPastQuestGroups(pastQuestCatalog, (JObject)archiveSearchDefinition["cardTraits"],
                archiveSelected[0], ArchiveTrait(archiveSelected[1]), ArchiveTrait(archiveSelected[2]));
        }

        // A filled choice uses its original icon even when the combination yields zero rows.
        private bool ArchiveSearchActive() => archiveSelected.Any(value => !String.IsNullOrEmpty(value));

        // None is represented as -1 so the original numeric zero remains a selectable trait.
        private static int ArchiveTrait(string value) =>
            Int32.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : -1;

        // Position the search rail at its authored left-top anchor and use the committed search marker.
        private void AddArchiveSearchEntry(Dictionary<string, JObject> source, Dictionary<string, JObject> projected)
        {
            if (pastQuestFilter != CnPastQuestFilter.All || archiveSearchDefinition == null || archivePickerDefinition == null) return;
            CopyWorkNode(source, projected, ArchiveSearchSprite);
            projected["1000955326284023"]["position"][0] = 0;
            JObject node = projected[ArchiveSearchSprite];
            node["archiveSearchAction"] = "search";
            if (!ArchiveSearchActive()) return;

            var widget = (JObject)node["widgets"][0];
            var sprite = (JObject)widget["resolved"];
            widget["frame"] = "btn_leftside_instance_01";
            sprite["uv"] = new JArray(103d / 1024, 712d / 1024, 97d / 1024, 99d / 1024);
            sprite["outer"] = new JArray(103, 213, 97, 99);
            sprite["inner"] = sprite["outer"].DeepClone();
        }

        // Reopen the original filter window with a draft copied from the committed conditions.
        private void BeginArchiveSearch()
        {
            Array.Copy(archiveSelected, archiveDraft, archiveSelected.Length);
            ShowDialog(ArchiveSearch, ProjectArchiveSearch(true, true));
        }

        // Reuse the authored colliders on their own objects. A visual underlay keeps the draft visible behind the picker.
        private JObject ProjectArchiveSearch(bool animate, bool interactive)
        {
            var definition = (JObject)archiveSearchDefinition.DeepClone();
            var nodes = (JArray)definition["nodes"];
            for (int mode = 0; mode < archiveDraft.Length; mode++)
            {
                JObject label = nodes.OfType<JObject>().First(node => (string)node["id"] == ArchiveSearchLabelIds[mode]);
                label["widgets"][0]["text"] = archiveOptions[mode].First(option => option.Value == archiveDraft[mode]).Text;
                label["widgets"][0]["depth"] = 6;
            }
            foreach (string id in ArchiveSearchFrontLabels)
            {
                JObject label = nodes.OfType<JObject>().First(node => (string)node["id"] == id);
                label["widgets"][0]["depth"] = 8;
            }
            if (!animate) nodes[0]["enterAnimation"] = null;
            if (interactive)
                foreach (JObject node in nodes)
                {
                    string method = node["scripts"].FirstOrDefault(script => (string)script["method"] != "")?["method"]?.Value<string>();
                    if (node["hitBox"] is JObject && !String.IsNullOrEmpty(method) && method != "onSubmit")
                        AddArchiveHit(node, method);
                }
            return definition;
        }

        // The prefab's button colliders live on separate parents from their visible sprites.
        private static void AddArchiveHit(JObject node, string action)
        {
            node["archiveSearchAction"] = action;
            node["widgets"] = new JArray(new JObject {
                { "id", (string)node["id"] + "-hit" }, { "kind", "UIHitArea" },
                { "pivot", 4 }, { "depth", 16 }, { "enabled", true }, { "color", new JArray(1, 1, 1, 1) }
            });
        }

        // Open the common selector at the draft choice; rows are centered around the authored selection strip.
        private void OpenArchivePicker(int mode)
        {
            archivePickerMode = mode;
            archivePickerIndex = archiveOptions[mode].FindIndex(option => option.Value == archiveDraft[mode]);
            var definition = (JObject)archivePickerDefinition.DeepClone();
            var nodes = (JArray)definition["nodes"];
            JObject row = nodes.OfType<JObject>().First(node => (string)node["id"] == ArchivePickerRow);
            JObject label = nodes.OfType<JObject>().First(node => (string)node["id"] == ArchivePickerLabel);
            row.Remove();
            label.Remove();
            foreach (JObject node in nodes)
            {
                string method = node["scripts"].FirstOrDefault(script => (string)script["method"] != "")?["method"]?.Value<string>();
                if (method == "OnCloseButton" || method == "OnDecisionButton") AddArchiveHit(node, method);
            }
            for (int offset = -1; offset <= 1; offset++)
            {
                var item = (JObject)row.DeepClone();
                var text = (JObject)label.DeepClone();
                string suffix = "_" + offset;
                item["id"] = ArchivePickerRow + suffix;
                item["position"][1] = (float)row["position"][1] - ArchivePickerPitch * offset;
                item["hitBox"] = new JObject { { "center", new JArray(0, 0, 0) }, { "size", new JArray(500, ArchivePickerPitch, 1) } };
                AddArchiveHit(item, "pickerRow");
                item["archivePickerOffset"] = offset;
                text["id"] = ArchivePickerLabel + suffix;
                text["parent"] = (string)item["id"];
                text["archivePickerOffset"] = offset;
                text["widgets"][0]["text"] = "";
                nodes.Add(item);
                nodes.Add(text);
            }
            // Both authored windows use the same object IDs. Prefix the lower window's IDs and leave only the picker interactive.
            foreach (JObject node in (JArray)ProjectArchiveSearch(false, false)["nodes"])
            {
                node["id"] = "search_" + (string)node["id"];
                if (node["parent"].Type != JTokenType.Null) node["parent"] = "search_" + (string)node["parent"];
                nodes.Add(node.DeepClone());
            }
            foreach (JObject node in nodes)
                if (!((string)node["id"]).StartsWith("search_", StringComparison.Ordinal))
                    foreach (JObject widget in (JArray)node["widgets"]) widget["depth"] = (int)widget["depth"] + 100;
            ShowDialog(ArchivePicker, definition);
            SetArchivePickerIndex(archivePickerIndex);
        }

        // Update the three fully visible rows without rebuilding the animated dialog on each swipe.
        private void SetArchivePickerIndex(int index)
        {
            var options = archiveOptions[archivePickerMode];
            archivePickerIndex = Mathf.Clamp(index, 0, options.Count - 1);
            for (int i = firstDialogWidget; i < widgets.Count; i++)
            {
                Widget widget = widgets[i];
                if ((int?)widget.Node["archivePickerOffset"] is not int offset) continue;
                int at = archivePickerIndex + offset;
                bool shown = at >= 0 && at < options.Count;
                widget.Object.SetActive(shown);
                if (shown && widget.Label != null) widget.Label.text = options[at].Text;
            }
        }

        // End the picker with its own original animation before reactivating the filter window.
        private void CloseArchivePicker(bool accept)
        {
            CloseArchiveDialogAnimated(archivePickerDefinition, () =>
            {
                if (accept) archiveDraft[archivePickerMode] = archiveOptions[archivePickerMode][archivePickerIndex].Value;
                ShowDialog(ArchiveSearch, ProjectArchiveSearch(false, true));
            });
        }

        // Commit to the current session on confirmation. Closing leaves the committed list intact.
        private void CommitArchiveSearch()
        {
            CloseArchiveDialogAnimated(archiveSearchDefinition, () =>
            {
                Array.Copy(archiveDraft, archiveSelected, archiveDraft.Length);
                ShowPastQuestFilter(CnPastQuestFilter.All, 0);
            });
        }

        // Play the prefab's close clip. Update completes the transition after the last frame.
        private void CloseArchiveDialogAnimated(JObject definition, Action afterClose)
        {
            if (archiveAfterClose != null || dialogMotions.Count != 0) return;
            archiveAfterClose = afterClose;
            string clip = Path.GetFileNameWithoutExtension((string)definition["closeAnimation"]);
            dialogMotions.Add(StartMotion(clip, dialogRoot.transform.GetChild(0)));
        }

        // Bind the six original filter actions and the original picker's confirmation and close buttons.
        private bool BindArchiveSearch(Widget widget)
        {
            if ((string)widget.Node["archiveSearchAction"] is not string action) return false;
            if (widget.Node["hitBox"] is JObject box)
            {
                Vector3 center = Vector(box["center"]), size = Vector(box["size"]);
                widget.HitBounds = new Rect(center.x - size.x / 2, center.y - size.y / 2, size.x, size.y);
            }
            Action press;
            switch (action)
            {
                case "search": press = BeginArchiveSearch; break;
                case "onClickType": press = () => OpenArchivePicker(0); break;
                case "onClickATTR": press = () => OpenArchivePicker(1); break;
                case "onClickARTHUR": press = () => OpenArchivePicker(2); break;
                case "onClickClearFilter":
                    press = () =>
                    {
                        for (int i = 0; i < archiveDraft.Length; i++) archiveDraft[i] = "";
                        ShowDialog(ArchiveSearch, ProjectArchiveSearch(false, true));
                    };
                    break;
                case "onClickOK": press = CommitArchiveSearch; break;
                case "onClickClose": press = () => CloseArchiveDialogAnimated(archiveSearchDefinition, () => { }); break;
                case "OnDecisionButton": press = () => CloseArchivePicker(true); break;
                case "OnCloseButton": press = () => CloseArchivePicker(false); break;
                case "pickerRow": press = () => SetArchivePickerIndex(archivePickerIndex + (int)widget.Node["archivePickerOffset"]); break;
                default: return false;
            }
            widget.Click = () =>
            {
                if (dialogRoot == null || (archiveAfterClose == null && dialogMotions.Count == 0)) press();
            };
            return true;
        }

        // Scroll the 500×340 original selector in design units across iPad and iPhone viewports.
        private bool ArchivePickerContains(Vector2 screen)
        {
            if (!sceneViewport.Contains(screen) || dialogMotions.Count != 0) return false;
            Transform panel = objects[ArchivePicker + ":1709867586078768"].transform;
            Ray ray = sceneCamera.ScreenPointToRay(screen);
            if (!new Plane(panel.forward, panel.position).Raycast(ray, out float distance)) return false;
            return new Rect(0, -363, 500, 340).Contains(panel.InverseTransformPoint(ray.GetPoint(distance)));
        }

        // Defer row taps until release, and consume swipes so they cannot activate a modal button.
        private bool HandleArchivePickerTouch(Touch touch)
        {
            if (currentDialog != ArchivePicker) return false;
            if (touch.phase == TouchPhase.Began && ArchivePickerContains(touch.position))
            {
                archivePickerFinger = touch.fingerId;
                archivePickerTouchStart = touch.position;
                archivePickerDragged = false;
                return true;
            }
            if (archivePickerFinger != touch.fingerId) return false;
            if (touch.phase == TouchPhase.Canceled) archivePickerFinger = null;
            if (touch.phase != TouchPhase.Ended && touch.phase != TouchPhase.Moved) return true;

            float distance = (touch.position.y - archivePickerTouchStart.y) * DesignHeight / sceneViewport.height;
            int rows = (int)(distance / ArchivePickerPitch);
            if (rows != 0)
            {
                SetArchivePickerIndex(archivePickerIndex + rows);
                archivePickerDragged = true;
                archivePickerTouchStart.y += rows * ArchivePickerPitch * sceneViewport.height / DesignHeight;
            }
            if (touch.phase == TouchPhase.Ended)
            {
                archivePickerFinger = null;
                if (!archivePickerDragged && Mathf.Abs(distance) >= 28)
                    SetArchivePickerIndex(archivePickerIndex + (distance > 0 ? 1 : -1));
                else if (!archivePickerDragged &&
                    (touch.position - archivePickerTouchStart).magnitude * DesignHeight / sceneViewport.height < 28 &&
                    ArchivePickerContains(touch.position))
                    HandlePress(sceneCamera.ScreenPointToRay(touch.position), touch.position);
            }
            return true;
        }
    }
}
