using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Kairisei.Recovery
{
    public sealed partial class OriginalSceneRenderer
    {
        private const string DeckEditor = "DeckEditor";
        private const string DeckInventory = "DeckInventory";
        private const string QuestDeck = "QuestDeck";
        private const string SlotArtwork = "1011164340880974";
        private const string InventoryTemplate = "1372920208702427";
        private readonly Dictionary<string, Action> deckActions = new Dictionary<string, Action>();
        private readonly Dictionary<long, string> workCardPictures = new Dictionary<long, string>();
        private readonly Dictionary<string, string> cardIconBundles = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, Texture2D> cardIconTextures = new Dictionary<string, Texture2D>(StringComparer.Ordinal);
        private readonly HashSet<string> visibleCardIcons = new HashSet<string>(StringComparer.Ordinal);
        private JObject workCards;

        // An earlier server profile may supply the board without its card-presentation catalog.
        private void LoadWorkCardCatalog()
        {
            TextAsset asset = content.LoadOptional<TextAsset>(WorkBundleName, "originalcards");
            if (asset == null) return;
            var catalog = JObject.Parse(asset.text);
            if ((int?)catalog["schemaVersion"] != 1 || !(catalog["cards"] is JObject cards) || !(catalog["textures"] is JArray portraits))
                throw new FormatException("原卡牌资源清单格式不正确。");
            workCardPictures.Clear();
            foreach (JObject portrait in portraits)
            {
                long picture = (long?)portrait["picture"] ?? 0;
                string key = (string)portrait["key"];
                if (picture <= 0 || key != "card-icon-" + picture.ToString(CultureInfo.InvariantCulture) || workCardPictures.ContainsKey(picture))
                    throw new FormatException("原卡牌插画标识无效。");
                workCardPictures.Add(picture, key);
            }
            workCards = cards;

            TextAsset iconCatalog = content.LoadOptional<TextAsset>(WorkBundleName, CardIconCatalog.Address);
            if (iconCatalog == null) return;
            foreach (JProperty batch in CardIconCatalog.Read(iconCatalog.text).Properties())
                foreach (JProperty icon in ((JObject)batch.Value).Properties())
                    cardIconBundles.Add(icon.Name, CardIconCatalog.BundleName(batch.Name));
        }

        // Pair the inventory instance with its definition. The original icon uses the max portrait only at both caps.
        public (bool Occupied, string Caption, string Portrait) DescribeDeckCard(CnCardCollection collection, long ownedId)
        {
            if (ownedId == 0) return (false, "空槽", null);
            if (!collection.Cards.TryGetValue(ownedId, out CnCard card)) return (true, "库存未返回\n" + ownedId, null);
            JObject definition = WorkCardDefinition(card.CardId);
            string name = WorkCardName(card.CardId, definition);
            long picture = (long?)definition?["normalPicture"] ?? 0;
            JToken levelMax = card.Wire?["3"], love = card.Wire?["5"];
            if (definition != null && levelMax?.Type == JTokenType.Integer && love?.Type == JTokenType.Integer &&
                (long)levelMax > 0 && card.Level >= (long)levelMax && (long)love >= (long)definition["loveMax"])
                picture = (long)definition["maximumPicture"];
            return (true, name + "\nLv." + card.Level, WorkCardPortrait(picture));
        }

        private JObject WorkCardDefinition(long cardId) => workCards?[cardId.ToString(CultureInfo.InvariantCulture)] as JObject;

        private static string WorkCardName(long cardId, JObject definition)
        {
            string name = (string)definition?["name"];
            return String.IsNullOrWhiteSpace(name) ? "卡牌 " + cardId : name;
        }

        private string WorkCardPortrait(long picture)
        {
            string address = CardIconCatalog.CardAddress(picture);
            return cardIconBundles.ContainsKey(address) ? address : workCardPictures.TryGetValue(picture, out string known) ? known : null;
        }

        private Texture2D LoadCardIcon(string bundle, string key)
        {
            if (!cardIconTextures.TryGetValue(key, out Texture2D texture))
            {
                texture = content.Load<Texture2D>(bundle, key);
                cardIconTextures.Add(key, texture);
            }
            visibleCardIcons.Add(key);
            return texture;
        }

        // Keep the icons shared by consecutive pages and release images that are no longer displayed.
        private void ReleaseHiddenCardIcons()
        {
            foreach (string key in cardIconTextures.Keys.Where(key => !visibleCardIcons.Contains(key)).ToArray())
            {
                if (cardIconTextures[key] != null) Resources.UnloadAsset(cardIconTextures[key]);
                cardIconTextures.Remove(key);
            }
        }

        // DeckListCardGroup.m_partdatas supplies the 2.0.4 main deck coordinates.
        private static readonly Vector2[] DeckSlotPositions = {
            new Vector2(-276, 0),
            new Vector2(-210, -137), new Vector2(-80, -137), new Vector2(50, -137),
            new Vector2(-210, -258), new Vector2(-80, -258), new Vector2(50, -258),
            new Vector2(-210, -379), new Vector2(-80, -379), new Vector2(50, -379),
        };

        // Stay in business scenes until the user returns, instead of auto-reentering Home.
        private static bool IsWorkScene(string name)
        {
            return name == DeckEditor || name == DeckInventory || name == QuestDeck || name == SoloBattleScene ||
                name == SoloContinueWindow || name == SoloResultScene || WorkPickers.ContainsKey(name ?? "");
        }

        // Render a single live deck using the original DeckSl board and CardSlot geometry.
        public void ShowDeckEditor(string deckName, IReadOnlyList<(bool Occupied, string Caption, string Portrait)> cards, Action<int> selectSlot,
            Action previous, Action next, Action save, Action back)
        {
            ShowDeckBoard(DeckEditor, deckName, cards, selectSlot, previous, next, save, back);
        }

        // The party deck browser displays the same board with read-only slots and a confirm action.
        public void ShowQuestDeck(string deckName, IReadOnlyList<(bool Occupied, string Caption, string Portrait)> cards, Action previous, Action next,
            Action confirm, Action back)
        {
            ShowDeckBoard(QuestDeck, deckName, cards, null, previous, next, confirm, back);
        }

        // Project the original deck board and bind the controls provided by the current flow.
        private void ShowDeckBoard(string scene, string deckName, IReadOnlyList<(bool Occupied, string Caption, string Portrait)> cards, Action<int> selectSlot,
            Action previous, Action next, Action confirm, Action back)
        {
            var source = WorkNodeIndex("DeckSl");
            var nodes = new Dictionary<string, JObject>();
            deckActions.Clear();
            workPage = null;
            CopyWorkNode(source, nodes, "1320592835458227"); // Deck_Base01
            CopyWorkNode(source, nodes, "1499517081926786"); // Label_DeckName
            CopyWorkNode(source, nodes, "1295926465608920"); // CardSlots
            ((JObject)nodes["1499517081926786"]["widgets"][0])["text"] = deckName;
            SetWorkAxis(nodes["1801075752484240"], 0, 0);
            AddDeckButton(source, nodes, "1239265225482239", "1463395028392447", "back", back);
            AddDeckButton(source, nodes, "1033903555039309", "1045646810609841", scene == QuestDeck ? "confirm" : "save", confirm);
            AddDeckButton(source, nodes, "1726790013014859", "1632746491512912", "previous", previous);
            AddDeckButton(source, nodes, "1693329660128220", "1632746491512912", "next", next);
            var output = new JArray(nodes.Values);
            for (int index = 0; index < cards.Count; index++)
            {
                string key = "slot-" + index;
                int slot = index;
                if (selectSlot != null) deckActions.Add(key, () => selectSlot(slot));
                AddCardTile(output, source, key, "1295926465608920", DeckSlotPositions[index], cards[index],
                    index == 0, selectSlot == null ? null : "deckAction", key);
            }
            ShowScene(scene, new JObject { { "name", scene }, { "nodes", output } });
        }

        // The original CardInve picker lays out five cards per row.
        public void OpenDeckInventory(int count, Func<int, (bool Occupied, string Caption, string Portrait)> card, Action<int> select, Action back)
        {
            workPage = DeckInventory;
            workCount = count;
            workFirst = 0;
            workCapacity = 15;
            inventoryCard = card;
            workSelect = select;
            workBack = back;
            RenderDeckInventory();
        }

        private Func<int, (bool Occupied, string Caption, string Portrait)> inventoryCard;

        // Build only visible inventory tiles. A swipe scrolls by one authored five-card row.
        private void RenderDeckInventory()
        {
            var expanded = WorkNodeIndex("CardInve");
            var deck = WorkNodeIndex("DeckSl");
            var nodes = new Dictionary<string, JObject>();
            deckActions.Clear();
            string parent = (string)expanded[InventoryTemplate]["parent"];
            CopyWorkNode(expanded, nodes, parent);
            SetWorkAxis(nodes["1061268324235159"], 0, 0);
            AddDeckButton(expanded, nodes, "1966426351977976", "1537582596312083", "back", workBack);
            var output = new JArray(nodes.Values);
            Vector3 start = Vector(expanded[InventoryTemplate]["position"]);
            for (int slot = 0; slot < workCapacity && slot + workFirst < workCount; slot++)
            {
                int index = slot + workFirst;
                var position = new Vector2(start.x + slot % 5 * 140, start.y - slot / 5 * 130);
                AddCardTile(output, deck, "owned-" + slot, parent, position, inventoryCard(index), false, "workIndex", index);
            }
            ShowScene(DeckInventory, new JObject { { "name", DeckInventory }, { "nodes", output } });
        }

        private Dictionary<string, JObject> WorkNodeIndex(string scene)
        {
            var result = new Dictionary<string, JObject>();
            foreach (JObject node in (JArray)FindWorkDefinition(workDefinitions, scene)["nodes"]) result.Add((string)node["id"], node);
            return result;
        }

        private void AddDeckButton(Dictionary<string, JObject> source, Dictionary<string, JObject> nodes,
            string button, string panel, string action, Action handler)
        {
            if (handler == null) return;
            CopyWorkNode(source, nodes, button);
            SetWorkAxis(nodes[panel], 0, 0);
            nodes[button]["deckAction"] = action;
            deckActions.Add(action, handler);
        }

        private static void SetWorkAxis(JObject node, int axis, float value) { node["position"][axis] = value; }

        // The selection image belongs to an empty slot. The clickable position stays the same even if card art is absent.
        private static void AddCardTile(JArray output, Dictionary<string, JObject> source, string id, string parent,
            Vector2 origin, (bool Occupied, string Caption, string Portrait) card, bool leader, string actionKey, JToken actionValue)
        {
            Vector2 center = leader ? origin + new Vector2(150, -20) : origin;
            int width = leader ? 292 : 130;
            JObject hit = CopyCardArt(source[SlotArtwork], id, parent, center);
            hit["scale"] = new JArray(width, 120, 1);
            if (card.Occupied)
            {
                var widget = (JObject)hit["widgets"][0];
                widget["kind"] = "UIHitArea";
                widget.Remove("resolved");
            }
            if (actionKey != null) hit[actionKey] = actionValue;
            output.Add(hit);
            if (!card.Occupied) return;

            if (leader)
            {
                // The original LeaderCardSlot links its Card at y=-10. Keep its filter and leader banner at their authored offsets.
                Vector2 linked = origin + new Vector2(0, -10);
                foreach (string art in new[] { "1689364072382846", "1829625606037309" })
                {
                    JObject template = source[art];
                    Vector3 offset = Vector(template["position"]);
                    output.Add(CopyCardArt(template, id + "-" + art, parent, linked + new Vector2(offset.x, offset.y)));
                }
                if (card.Portrait != null)
                    AddCardPortrait(output, source["1215879266689626"], id, parent, linked + new Vector2(212, -11), card.Portrait, 102, 9);
                AddCardCaption(output, id, parent, linked + new Vector2(93, -7), 160, card.Caption, 11);
                return;
            }

            // Card20_00 places a 128 px square portrait under CardSlot/Link_Card at 0.8 scale.
            if (card.Portrait != null)
                AddCardPortrait(output, source["1215879266689626"], id, parent, origin + Vector2.right, card.Portrait, 102.4f, 2);
            AddCardCaption(output, id, parent, origin + new Vector2(0, -41), 120, card.Caption, 3);
        }

        // Clone only the requested original widget, preserving its pivot, texture coordinates and drawing order.
        private static JObject CopyCardArt(JObject template, string id, string parent, Vector2 position)
        {
            var node = (JObject)template.DeepClone();
            node["id"] = id;
            node["parent"] = parent;
            node["position"] = new JArray(position.x, position.y, (float)template["position"][2]);
            node["active"] = true;
            node["enterAnimation"] = null;
            return node;
        }

        // Use the existing verified card icon at its native aspect ratio.
        private static void AddCardPortrait(JArray output, JObject template, string id, string parent, Vector2 position,
            string portrait, float size, int depth)
        {
            JObject node = CopyCardArt(template, id + "-portrait", parent, position);
            node["scale"] = new JArray(size, size, 1);
            var widget = (JObject)node["widgets"][0];
            widget["depth"] = depth;
            widget["resolved"] = new JObject { { "texture", portrait }, { "uv", new JArray(0, 0, 1, 1) } };
            output.Add(node);
        }

        // Keep the known name and level readable until all Card20 attribute fields have a source.
        private static void AddCardCaption(JArray output, string id, string parent, Vector2 position, int width, string caption, int depth)
        {
            output.Add(new JObject {
                { "id", id + "-caption" }, { "parent", parent }, { "name", "CardInventoryLabel" }, { "active", true },
                { "position", new JArray(position.x, position.y, -2) },
                { "scale", new JArray(13, 13, 1) },
                { "rotation", new JArray(0, 0, 0, 1) }, { "scripts", new JArray() },
                { "widgets", new JArray(new JObject {
                    { "id", id + "-caption" }, { "kind", "UILabel" }, { "enabled", true },
                    { "depth", depth }, { "pivot", 4 },
                    { "color", new JArray(1, 1, 1, 1) }, { "maxLineWidth", width }, { "text", caption },
                }) },
            });
        }
    }

    public static class CardIconCatalog
    {
        public const string Directory = "Assets/Recovery/CardIconContent";
        public const string AssetPath = Directory + "/CardIconCatalog.json";
        public const string Address = "cardiconcatalog";
        private static readonly Regex Batch = new Regex(@"\A[0-9]{2}\z");
        private static readonly Regex Icon = new Regex(@"\A(?:card|buddy)-icon-[1-9][0-9]*\z");

        public static string BundleName(string batch) => "recovery/card-icons-" + batch + ".dat";
        public static string CardAddress(long picture) => "card-icon-" + picture.ToString(CultureInfo.InvariantCulture);

        public static JObject Read(string text)
        {
            var catalog = JObject.Parse(text, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if ((int?)catalog["schemaVersion"] != 1 || !(catalog["inputIndexSha256"] is JValue hash) ||
                hash.Type != JTokenType.String || !ContentIntegrity.ValidHash((string)hash) ||
                !(catalog["bundles"] is JObject batches) || !batches.HasValues)
                throw new FormatException("卡牌图标分包清单格式不正确。");
            var addresses = new HashSet<string>(StringComparer.Ordinal);
            foreach (JProperty batch in batches.Properties())
            {
                if (!Batch.IsMatch(batch.Name) || !(batch.Value is JObject icons) || !icons.HasValues)
                    throw new FormatException("卡牌图标分包编号无效：" + batch.Name);
                foreach (JProperty icon in icons.Properties())
                    if (!Icon.IsMatch(icon.Name) || !addresses.Add(icon.Name) ||
                        icon.Value.Type != JTokenType.String || !ContentIntegrity.ValidHash((string)icon.Value))
                        throw new FormatException("卡牌图标地址或校验值无效：" + icon.Name);
            }
            return batches;
        }
    }
}
