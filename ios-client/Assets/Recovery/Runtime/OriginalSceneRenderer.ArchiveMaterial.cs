using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Kairisei.Recovery
{
    public sealed partial class OriginalSceneRenderer
    {
        private const string ArchiveMaterial = "PastQuestMaterial";
        private const string ArchiveMaterialButton = "1527248355756736";
        private const string ArchiveMaterialSprite = "1657558218238974";
        private const string ArchiveMaterialRail = "1025901758691103";
        private const string ArchiveMaterialThumb = "1985305603660343";
        private JObject archiveMaterialDefinition;
        private Transform materialPanel, materialItems, materialRail, materialThumb;
        private Rect materialViewport;
        private float materialScroll, materialScrollMax, materialPitch, materialThumbTravel;
        private int? materialPointer;
        private Vector2 materialPress;
        private float materialPressScroll;
        private bool materialRailDrag, materialDragged;
        private IReadOnlyList<int> materialCards;
        private int materialColumns, materialPressedCard;
        private Vector2 materialCellOrigin, materialCellHitSize, materialCellPitch;
        private MaterialPropertyBlock materialClip;
        private readonly List<MeshRenderer> materialRenderers = new List<MeshRenderer>();
        private HashSet<string> materialPreviousIcons;

        // Earlier scene bundles still use the period badge while the material popup resource is absent.
        private bool HasArchiveMaterialEntry(CnPastQuestGroup group) => archiveMaterialDefinition != null &&
            pastQuestFilter == CnPastQuestFilter.CanKasirie && group.EvolutionCardIds.Count > 0;

        // Replace the period badge with the authored material button on the fourth archive tab.
        private bool AddArchiveMaterialEntry(Dictionary<string, JObject> source, Dictionary<string, JObject> row,
            string template, int index, CnPastQuestGroup group)
        {
            if (!HasArchiveMaterialEntry(group)) return false;
            CopyWorkRow(source, row, ArchiveMaterialSprite, template);
            JObject button = row[ArchiveMaterialButton];
            AddArchiveHit(button, "material");
            button.Remove("archiveSearchAction");
            button["archiveMaterialIndex"] = index;
            button["hitBox"] = new JObject { { "center", new JArray(0, 0, 0) }, { "size", new JArray(150, 72, 1) } };
            return true;
        }

        // Read hit areas in the authored object's coordinates. The material action has priority over the row.
        private bool BindArchiveMaterial(Widget widget)
        {
            JObject node = widget.Node;
            int? index = (int?)node["archiveMaterialIndex"];
            if (!index.HasValue && (bool?)node["archiveMaterialClose"] != true) return false;
            Vector3 center = Vector(node["hitBox"]["center"]), size = Vector(node["hitBox"]["size"]);
            widget.HitBounds = new Rect(center.x - size.x / 2, center.y - size.y / 2, size.x, size.y);
            widget.Click = index.HasValue
                ? (Action)(() => ShowArchiveMaterial(pastQuestGroups[index.Value].EvolutionCardIds))
                : () => CloseArchiveDialogAnimated(archiveMaterialDefinition, () => { });
            return true;
        }

        // Instantiate the PC popup and place the signed card list in its authored DynamicList area.
        private void ShowArchiveMaterial(IReadOnlyList<int> cards, float restoreOffset = 0, bool playOpen = true)
        {
            if (dialogRoot != null || cards.Count == 0) return;

            var definition = (JObject)archiveMaterialDefinition.DeepClone();
            var nodes = (JArray)definition["nodes"];
            var grid = (JObject)definition["materialGrid"];
            string listId = (string)grid["list"], templateId = (string)grid["cell"];
            var template = nodes.OfType<JObject>().Single(n => (string)n["id"] == templateId);
            var link = nodes.OfType<JObject>().Single(n => (string)n["parent"] == templateId);
            JObject close = nodes.OfType<JObject>().Single(n => (string)n["id"] == (string)grid["close"]);
            AddArchiveHit(close, "closeMaterial");
            close.Remove("archiveSearchAction");
            close["archiveMaterialClose"] = true;
            // The NGUI title label uses its panel draw order. Keep it in front of the title plate in this renderer.
            nodes.OfType<JObject>().Single(n => (string)n["id"] == "1243736805655561")["widgets"][0]["depth"] = 2;
            int columns = (int)grid["columns"];
            Vector3 cellOrigin = Vector(template["position"]);
            float cellWidth = (float)grid["cellSize"][0], cellHeight = (float)grid["cellSize"][1];
            float pitchX = cellWidth + (float)grid["spacing"][0];
            materialPitch = cellHeight + (float)grid["spacing"][1];
            int rows = (cards.Count + columns - 1) / columns;
            float areaWidth = (float)grid["area"][0], areaHeight = (float)grid["area"][1];
            materialViewport = new Rect(0, -areaHeight, areaWidth, areaHeight);
            materialScrollMax = Mathf.Max(0, (rows - 1) * materialPitch + cellHeight - areaHeight);
            materialCards = cards;
            materialColumns = columns;
            materialCellOrigin = new Vector2(cellOrigin.x, cellOrigin.y);
            materialCellHitSize = new Vector2((float)grid["cellHitSize"][0], (float)grid["cellHitSize"][1]);
            materialCellPitch = new Vector2(pitchX, materialPitch);

            template["active"] = false;
            JObject items = CopyCardArt(link, "material-items", listId, Vector2.zero);
            items["name"] = "CardListItems";
            nodes.Add(items);
            for (int index = 0; index < cards.Count; index++)
            {
                int signedId = cards[index];
                int cardId = signedId & Int32.MaxValue;
                var origin = new Vector2(cellOrigin.x + (index % columns) * pitchX,
                    cellOrigin.y - (index / columns) * materialPitch);
                string id = "material-card-" + index;
                JObject cell = CopyCardArt(template, id, "material-items", origin);
                cell["materialCardId"] = cardId;
                nodes.Add(cell);

                JObject card = WorkCardDefinition(cardId);
                string portrait = WorkCardPortrait((long?)card?["normalPicture"] ?? 0);
                if (portrait == null) continue;
                AddArchiveMaterialCardArt(nodes, link, id, cardId, portrait, signedId < 0);
            }

            if (!playOpen)
                foreach (JObject node in nodes.OfType<JObject>()) node["enterAnimation"] = null;
            materialPreviousIcons = new HashSet<string>(visibleCardIcons, StringComparer.Ordinal);
            ShowDialog(ArchiveMaterial, definition);
            materialPanel = objects[ArchiveMaterial + ":" + listId].transform;
            materialItems = objects[ArchiveMaterial + ":material-items"].transform;
            materialRail = objects[ArchiveMaterial + ":" + ArchiveMaterialRail].transform;
            materialThumb = objects[ArchiveMaterial + ":" + ArchiveMaterialThumb].transform;
            // The original top-pivot thumb starts ten units below the top of the rail.
            float railHeight = materialRail.localScale.y - 20;
            float thumbHeight = railHeight * areaHeight / (areaHeight + materialScrollMax);
            materialThumbTravel = railHeight - thumbHeight;
            materialThumb.localScale = new Vector3(materialThumb.localScale.x, thumbHeight, 1);
            materialThumb.gameObject.SetActive(materialScrollMax > 0);
            foreach (Widget widget in widgets.Skip(firstDialogWidget))
                if (widget.ImageMesh != null && widget.Object.transform.IsChildOf(materialItems))
                    materialRenderers.Add(widget.Renderer);
            SetArchiveMaterialScroll(restoreOffset);
            UpdateArchiveMaterialClip();
        }

        // Project the PC Card20 portrait, frame, emblem, occupation badge and rarity stars.
        private void AddArchiveMaterialCardArt(JArray nodes, JObject link, string id, int cardId, string portrait, bool fitsFilter)
        {
            JObject art = archiveMaterialDefinition["materialCardIcon"] as JObject;
            JToken shapes = art?["shapes"];
            JToken color = art?[fitsFilter ? "activeColor" : "filteredColor"] ??
                new JArray(fitsFilter ? 1 : 128f / 255f, fitsFilter ? 1 : 128f / 255f, fitsFilter ? 1 : 128f / 255f, 1);
            var image = new JObject { { "texture", portrait }, { "uv", new JArray(0, 0, 1, 1) } };
            AddArchiveMaterialCardLayer(nodes, link, id, "portrait", shapes?["portrait"], null, image, color);
            JToken profile = art?["profiles"]?[cardId.ToString(System.Globalization.CultureInfo.InvariantCulture)];
            if (profile == null) return;

            AddArchiveMaterialCardSprite(nodes, link, id, "frame", shapes["frame"], (string)profile["frame"], art, color);
            bool matchingRole = owner.OriginalHome != null && (int)profile["role"] != 0 &&
                owner.OriginalHome.ArthurType == (int)profile["role"];
            string emblem = matchingRole ? (string)profile["bonusEmblem"] ?? (string)profile["normalEmblem"] :
                (string)profile["normalEmblem"];
            AddArchiveMaterialCardSprite(nodes, link, id, "emblem", shapes["emblem"], emblem, art, color);
            AddArchiveMaterialCardSprite(nodes, link, id, "job", shapes["job"], (string)profile["job"], art, color);

            int current = (int)profile["rarity"], maximum = (int)profile["maxRarity"];
            var starSlots = (JArray)art["starSlots"];
            Vector3 stars = Vector(shapes["stars"]["position"]);
            // RaritySprite centers the row from its max width, sprite width and authored spacing.
            float start = stars.x + (int)art["starWidth"] / 2 - (int)starSlots[0]["scale"][0] / 2 -
                (maximum - 1) * (float)art["starSpacing"] * 0.5f;
            for (int index = 0; index < maximum; index++)
            {
                var shape = (JObject)starSlots[index].DeepClone();
                Vector3 position = Vector(shape["position"]);
                shape["position"] = new JArray(start + position.x, stars.y + position.y, stars.z + position.z);
                shape["depth"] = (int)shape["depth"] + 6;
                string frame = index < current ? (string)profile["star"] : "Card20_Bottom_03_07";
                AddArchiveMaterialCardSprite(nodes, link, id, "star-" + index, shape, frame, art, color);
            }
        }

        // Resolve optional atlas sprites as the original atlas does when the source attribute has no icon.
        private static void AddArchiveMaterialCardSprite(JArray nodes, JObject link, string id, string key,
            JToken shape, string frame, JObject art, JToken color)
        {
            if (art["sprites"][frame] is JObject sprite)
                AddArchiveMaterialCardLayer(nodes, link, id, key, shape, frame, sprite, color);
        }

        // Mount each authored widget at its prefab position. All layers share the material list's clipping rectangle.
        private static void AddArchiveMaterialCardLayer(JArray nodes, JObject link, string id, string key,
            JToken shape, string frame, JObject sprite, JToken color)
        {
            Vector3 position = shape == null ? Vector3.zero : Vector(shape["position"]);
            JObject node = CopyCardArt(link, id + "-" + key, id, new Vector2(position.x, position.y));
            node["name"] = (string)shape?["name"] ?? "Dmy_Chr";
            node["position"] = new JArray(position.x, position.y, position.z);
            node["scale"] = shape?["scale"]?.DeepClone() ?? new JArray(128, 128, 1);
            var widget = new JObject {
                { "id", id + "-" + key }, { "kind", frame == null ? "UITexture" : "UISprite" },
                { "pivot", (int?)shape?["pivot"] ?? 4 }, { "depth", 5 + ((int?)shape?["depth"] ?? 0) },
                { "enabled", true }, { "color", color.DeepClone() }, { "resolved", sprite.DeepClone() }
            };
            if (frame == null) widget["workCardIcon"] = true;
            else widget["frame"] = frame;
            node["widgets"] = new JArray(widget);
            nodes.Add(node);
        }

        // Clip cards against the original scroll panel during opening, scrolling and closing.
        private void UpdateArchiveMaterialClip()
        {
            if (materialPanel == null) return;
            Vector3 min = materialPanel.TransformPoint(materialViewport.min);
            Vector3 max = materialPanel.TransformPoint(materialViewport.max);
            materialClip ??= new MaterialPropertyBlock();
            materialClip.SetVector(ClipRectId, new Vector4(min.x, min.y, max.x, max.y));
            foreach (MeshRenderer card in materialRenderers) card.SetPropertyBlock(materialClip);
        }

        // Move content continuously and keep the authored scrollbar proportional to the visible page.
        private void SetArchiveMaterialScroll(float offset)
        {
            materialScroll = Mathf.Clamp(offset, 0, materialScrollMax);
            materialItems.localPosition = Vector3.up * materialScroll;
            Vector3 top = materialRail.localPosition;
            float thumbOffset = materialScrollMax > 0 ? materialScroll / materialScrollMax * materialThumbTravel : 0;
            materialThumb.localPosition = new Vector3(top.x, top.y - 10 - thumbOffset, materialThumb.localPosition.z);
        }

        // The scroll panel and rail use their own transformed geometry at each viewport size.
        private bool ArchiveMaterialPoint(Transform item, Vector2 screen, out Vector2 local)
        {
            local = default;
            if (!sceneViewport.Contains(screen) || dialogMotions.Count != 0) return false;
            Ray ray = sceneCamera.ScreenPointToRay(screen);
            if (!new Plane(item.forward, item.position).Raycast(ray, out float distance)) return false;
            local = item.InverseTransformPoint(ray.GetPoint(distance));
            return true;
        }

        // Resolve a card only inside the clip and inside its original list-item collider.
        private int ArchiveMaterialCardAt(Vector2 screen)
        {
            if (!ArchiveMaterialPoint(materialPanel, screen, out Vector2 point) || !materialViewport.Contains(point)) return 0;
            var offset = point - materialCellOrigin - Vector2.up * materialScroll;
            int column = Mathf.RoundToInt(offset.x / materialCellPitch.x);
            int row = Mathf.RoundToInt(-offset.y / materialCellPitch.y);
            if (column < 0 || column >= materialColumns || row < 0 ||
                Mathf.Abs(offset.x - column * materialCellPitch.x) > materialCellHitSize.x / 2 ||
                Mathf.Abs(offset.y + row * materialCellPitch.y) > materialCellHitSize.y / 2) return 0;
            int index = row * materialColumns + column;
            return index < materialCards.Count ? materialCards[index] & Int32.MaxValue : 0;
        }

        // Capture an in-panel drag until release. A gesture ending over the close button does not close the popup.
        private bool HandleArchiveMaterialPointer(int pointer, TouchPhase phase, Vector2 screen)
        {
            if (materialPanel == null) return false;
            if (phase == TouchPhase.Began)
            {
                if (materialPointer.HasValue) return true;
                materialRailDrag = materialScrollMax > 0 && ArchiveMaterialPoint(materialRail, screen, out Vector2 rail) &&
                    new Rect(-0.8f, -1, 1.6f, 1).Contains(rail);
                if (!materialRailDrag && (!ArchiveMaterialPoint(materialPanel, screen, out Vector2 local) ||
                    !materialViewport.Contains(local))) return false;
                materialPointer = pointer;
                materialPress = screen;
                materialPressScroll = materialScroll;
                materialDragged = false;
                materialPressedCard = materialRailDrag ? 0 : ArchiveMaterialCardAt(screen);
            }

            if (materialPointer != pointer) return false;
            if (phase == TouchPhase.Began || phase == TouchPhase.Moved || phase == TouchPhase.Ended)
            {
                if (materialRailDrag && ArchiveMaterialPoint(materialRail, screen, out Vector2 rail))
                    SetArchiveMaterialScroll(-rail.y * materialScrollMax);
                else if (!materialRailDrag && phase != TouchPhase.Began)
                {
                    Vector2 delta = (screen - materialPress) * (DesignHeight / sceneViewport.height);
                    materialDragged |= delta.sqrMagnitude >= 100;
                    if (materialDragged) SetArchiveMaterialScroll(materialPressScroll + delta.y);
                }
            }
            if (phase == TouchPhase.Canceled || phase == TouchPhase.Ended) materialPointer = null;
            if (phase == TouchPhase.Ended && !materialDragged && materialPressedCard != 0 &&
                materialPressedCard == ArchiveMaterialCardAt(screen))
            {
                IReadOnlyList<int> cards = materialCards;
                float offset = materialScroll;
                ShowArchiveCardDetail(materialPressedCard, () => ShowArchiveMaterial(cards, offset, false));
            }
            return true;
        }

        // Handle a wheel step only over the original card area.
        private void ScrollArchiveMaterial(Vector2 screen, float wheel)
        {
            if (materialPanel != null && wheel != 0 && ArchiveMaterialPoint(materialPanel, screen, out Vector2 local) &&
                materialViewport.Contains(local))
                SetArchiveMaterialScroll(materialScroll - Mathf.Sign(wheel) * materialPitch);
        }

        // Clear dialog-only state and release icon textures absent from the underlying archive rows.
        private void ReleaseArchiveMaterial()
        {
            materialPanel = materialItems = materialRail = materialThumb = null;
            materialRenderers.Clear();
            materialPointer = null;
            materialCards = null;
            if (materialPreviousIcons == null) return;
            visibleCardIcons.IntersectWith(materialPreviousIcons);
            materialPreviousIcons = null;
            ReleaseHiddenCardIcons();
        }
    }
}
