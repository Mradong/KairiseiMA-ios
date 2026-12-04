using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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
        private const string DeckStatusPanel = "1061268324235159";
        private const string DeckStatusPortrait = "1372920208702427";
        private const string DeckStatusRank = "1589667821646929";
        private static readonly string[] DeckStatusStats = {
            "1977153420339851", "1985305603660343", "1336590748365959", "1256069497284392"
        };
        private const string DeckStatusHit = "deck-status-press";
        private const string DeckStatusPopupRoot = "1711914853252429";
        private const string DeckStatusPopupPanel = "1918264173551851";
        private const string DeckStatusPopupBase = "1587397909062814";
        private static readonly string[] DeckStatusPopupRows = {
            "1694121525821480", "1371939378208658", "1017697238300914", "1733206282342372"
        };
        private Widget deckStatusHit;
        private Transform deckStatusPopup, deckStatusAnimation, deckStatusBackground;
        private string deckStatusOpenClip, deckStatusCloseClip;
        private int? deckStatusPointer;
        private OriginalSceneMotion deckStatusMotion;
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

        // Mission rows name and draw card rewards, so they need the same catalog the deck pages use.
        // Loading is idempotent: RefreshContent clears it once and every caller re-reads the same asset.
        private void EnsureWorkCardCatalog()
        {
            if (workCards == null) LoadWorkCardCatalog();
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

        // Central-square destination pages reached from Home stay open until their own back entry.
        internal static readonly string[] CentralSquarePages =
        {
            "Present", "Gacha", "Mission", "Shop", "EventPage", "Explore", "ProfileBG", "Profile", "ItemInve", "PvPUI", "AvatarShop", "Option_Window",
            "CardCl", "Friend", "Story", "StoryMenu", "StMainSl", "StMainSlCN", "StSubSl",
            "Fusion", "FusionEv", "CardSell", "CardDev", "CardExchange"
        };

        // Business scenes load card/quest artwork from the work bundle.
        private static bool IsWorkScene(string name)
        {
            return name == DeckEditor || name == DeckInventory || name == QuestDeck || name == SoloBattleScene ||
                name == SoloContinueWindow || name == SoloResultScene || WorkPickers.ContainsKey(name ?? "");
        }

        // Scenes that must stay open until their own back entry, instead of auto-reentering Home.
        private static bool IsPinnedScene(string name)
        {
            return IsWorkScene(name) || (name != null && Array.IndexOf(CentralSquarePages, name) >= 0);
        }

        // Render a single live deck using the original DeckSl board and CardSlot geometry.
        public void ShowDeckEditor(CnDeck deck, CnCardCollection collection, long[] draft, bool edited, Action<int> selectSlot,
            Action previous, Action next, Action save, Action back)
        {
            ShowDeckBoard(DeckEditor, deck.Name, collection, draft, selectSlot, previous, next, save, back, deck.LeaderSlot, deck.ArthurType,
                (source, nodes) => AddDeckStatus(source, nodes, deck, collection, draft, edited));
        }

        // The party deck browser displays the same board with read-only slots and a confirm action.
        public void ShowQuestDeck(string deckName, CnDeck deck, CnCardCollection collection, Action previous, Action next,
            Action confirm, Action back)
        {
            ShowDeckBoard(QuestDeck, deckName, collection, deck.Cards, null, previous, next, confirm, back, deck.LeaderSlot, deck.ArthurType);
        }

        // Project the original deck board and bind the controls provided by the current flow.
        private void ShowDeckBoard(string scene, string deckName, CnCardCollection collection, IReadOnlyList<long> cards,
            Action<int> selectSlot, Action previous, Action next, Action confirm, Action back, int leaderSlot, long arthurType,
            Action<Dictionary<string, JObject>, Dictionary<string, JObject>> addStatus = null)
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
            addStatus?.Invoke(source, nodes);
            AddDeckButton(source, nodes, "1239265225482239", "1463395028392447", "back", back);
            AddDeckButton(source, nodes, "1033903555039309", "1045646810609841", scene == QuestDeck ? "confirm" : "save", confirm);
            AddDeckButton(source, nodes, "1726790013014859", "1632746491512912", "previous", previous);
            AddDeckButton(source, nodes, "1693329660128220", "1632746491512912", "next", next);
            JObject deckLayout = FindWorkDefinition(workDefinitions, "DeckSl");
            var leaderArt = deckLayout["leaderArt"] as JObject;
            var cardArt = deckLayout["card20Art"] as JObject;
            var output = new JArray(nodes.Values);
            for (int index = 0; index < cards.Count; index++)
            {
                // The large leader tile comes first, while Edit still targets the original array slot.
                int slot = index == 0 ? leaderSlot : index <= leaderSlot ? index - 1 : index;
                string key = "slot-" + slot;
                if (selectSlot != null) deckActions.Add(key, () => selectSlot(slot));
                var visual = DescribeDeckCard(collection, cards[slot]);
                collection.Cards.TryGetValue(cards[slot], out CnCard card);
                if (index == 0 && leaderArt != null)
                {
                    AddDeckLeaderTile(output, source, key, "1295926465608920", DeckSlotPositions[index],
                        card, visual, leaderArt, arthurType, selectSlot != null);
                }
                else if (index != 0 && cardArt != null)
                {
                    AddDeckCardTile(output, source[SlotArtwork], key, "1295926465608920", DeckSlotPositions[index],
                        card, visual, cardArt, arthurType, selectSlot != null);
                }
                else AddCardTile(output, source, key, "1295926465608920", DeckSlotPositions[index], visual,
                    index == 0, selectSlot == null ? null : "deckAction", key);
            }
            ShowScene(scene, new JObject { { "name", scene }, { "nodes", output } });
        }

        private void AddDeckStatus(Dictionary<string, JObject> source, Dictionary<string, JObject> nodes,
            CnDeck deck, CnCardCollection collection, long[] draft, bool edited)
        {
            CopyWorkNode(source, nodes, "1044625135789424"); // Deck_Status_00
            SetWorkAxis(nodes[DeckStatusPanel], 0, 0);
            JObject authored = FindWorkDefinition(workDefinitions, "DeckSl");
            var sprites = authored["statusSprites"] as JObject;
            if (deck.ArthurType >= 1 && deck.ArthurType <= 5)
                AddDeckStatusSprite(source, nodes, sprites, DeckStatusPortrait,
                    "Deck_ArthurFace" + deck.ArthurType.ToString("00", CultureInfo.InvariantCulture) + "_00");

            JToken rank = deck.Wire?["11"];
            if (!edited && rank?.Type == JTokenType.Integer && ((JValue)rank).Value is long rankValue && rankValue >= 0 && rankValue <= 17)
                AddDeckStatusSprite(source, nodes, sprites, DeckStatusRank, "Deck_Rank_" + rankValue.ToString("00", CultureInfo.InvariantCulture));

            long[] parameters = deck.DeckParameters(owner.OriginalHome, collection, draft,
                cardId => (long?)WorkCardDefinition(cardId)?["loveMax"]);
            if (parameters != null)
                for (int index = 0; index < parameters.Length; index++)
                    AddDeckStatusLabel(source, nodes, DeckStatusStats[index], parameters[index].ToString(CultureInfo.InvariantCulture));

            long? fame = deck.LeaderFame(collection, draft);
            if (fame.HasValue)
                AddDeckStatusLabel(source, nodes, "1705390221481576", fame.Value.ToString(CultureInfo.InvariantCulture));
            else if (draft[deck.LeaderSlot] == 0 && (string)authored["statusPopup"]?["emptyFame"] is string emptyFame)
                AddDeckStatusLabel(source, nodes, "1705390221481576", emptyFame);

            if (parameters != null && authored["statusPopup"] is JObject popup)
                AddDeckStatusPopup(source, nodes, popup, deck.DeckJobParameters(owner.OriginalHome), parameters);
        }

        private static void AddDeckStatusLabel(Dictionary<string, JObject> source, Dictionary<string, JObject> nodes,
            string id, string text)
        {
            CopyWorkNode(source, nodes, id);
            nodes[id]["widgets"][0]["text"] = text;
        }

        private static void AddDeckStatusSprite(Dictionary<string, JObject> source, Dictionary<string, JObject> nodes,
            JObject sprites, string id, string frame)
        {
            var original = source[id]["widgets"][0];
            JToken resolved = (string)original["frame"] == frame ? original["resolved"] : sprites?[frame]?["resolved"];
            if (resolved == null) return;
            CopyWorkNode(source, nodes, id);
            nodes[id]["widgets"][0]["frame"] = frame;
            nodes[id]["widgets"][0]["resolved"] = resolved.DeepClone();
        }

        // Project the authored hold target and the five popup labels. The card contribution is the total minus the job value.
        private void AddDeckStatusPopup(Dictionary<string, JObject> source, Dictionary<string, JObject> nodes,
            JObject popup, long[] job, long[] total)
        {
            var copy = (JArray)popup["strings"];
            var hit = CopyCardArt(source[DeckStatusPopupBase], DeckStatusHit, DeckStatusPanel, Vector2.zero);
            hit["position"] = popup["hitBox"]["center"].DeepClone();
            hit["scale"] = popup["hitBox"]["size"].DeepClone();
            hit["widgets"] = new JArray(new JObject {
                { "kind", "UIHitArea" }, { "enabled", true }, { "pivot", 4 },
                { "depth", 0 }, { "color", new JArray(1, 1, 1, 1) }
            });
            hit["statusOpenClip"] = Path.GetFileNameWithoutExtension((string)popup["openAnimation"]);
            hit["statusCloseClip"] = Path.GetFileNameWithoutExtension((string)popup["closeAnimation"]);
            nodes.Add(DeckStatusHit, hit);
            CopyWorkNode(source, nodes, DeckStatusPopupBase);
            nodes[DeckStatusPopupRoot]["active"] = false;
            nodes[DeckStatusPopupBase]["widgets"][0]["depth"] = 100;
            const string title = "1320256170494724";
            AddDeckStatusLabel(source, nodes, title, (string)copy[0]);
            nodes[title]["widgets"][0]["depth"] = 101;

            for (int index = 0; index < DeckStatusPopupRows.Length; index++)
            {
                const string yellow = "<color yellow>";
                string text = String.Format(CultureInfo.InvariantCulture, (string)copy[index + 1], job[index], total[index] - job[index]);
                string id = DeckStatusPopupRows[index];
                AddDeckStatusLabel(source, nodes, id, text.Replace(yellow, "").Replace("</color>", ""));
                nodes[id]["widgets"][0]["yellowFrom"] = text.IndexOf(yellow, StringComparison.Ordinal);
                nodes[id]["widgets"][0]["depth"] = 101;
            }
        }

        private void ResetDeckStatusPopup()
        {
            deckStatusHit = null;
            deckStatusPopup = deckStatusAnimation = deckStatusBackground = null;
            deckStatusPointer = null;
            deckStatusMotion = null;
        }

        private void BindDeckStatusPopup()
        {
            if (!objects.TryGetValue(DeckEditor + ":" + DeckStatusPopupRoot, out GameObject popup)) return;
            Widget hit = widgets.Find(widget => (string)widget.Node["id"] == DeckStatusHit);
            deckStatusOpenClip = (string)hit.Node["statusOpenClip"];
            deckStatusCloseClip = (string)hit.Node["statusCloseClip"];
            if (motionData["clips"]?[deckStatusOpenClip] == null || motionData["clips"]?[deckStatusCloseClip] == null) return;
            deckStatusHit = hit;
            deckStatusPopup = popup.transform;
            deckStatusAnimation = objects[DeckEditor + ":" + DeckStatusPopupPanel].transform;
            deckStatusBackground = objects[DeckEditor + ":" + DeckStatusPopupBase].transform;
        }

        private bool HandleDeckStatusPopupInput()
        {
            if (deckStatusHit == null) return false;
            if (deckStatusPointer == -1 || Input.touchCount == 0)
            {
                if (deckStatusPointer.HasValue && deckStatusPointer != -1)
                    return HandleDeckStatusPopupPointer(deckStatusPointer.Value, TouchPhase.Canceled, default);
                TouchPhase phase = Input.GetMouseButtonDown(0) ? TouchPhase.Began :
                    Input.GetMouseButton(0) ? TouchPhase.Stationary : TouchPhase.Ended;
                return HandleDeckStatusPopupPointer(-1, phase, Input.mousePosition);
            }
            for (int index = 0; index < Input.touchCount; index++)
            {
                Touch touch = Input.GetTouch(index);
                if (deckStatusPointer == null || deckStatusPointer == touch.fingerId)
                    return HandleDeckStatusPopupPointer(touch.fingerId, touch.phase, touch.position);
            }
            return HandleDeckStatusPopupPointer(deckStatusPointer.Value, TouchPhase.Canceled, default);
        }

        // UIButtonMessage uses OnPress. The popup tracks the held pointer and closes when it is released or canceled.
        private bool HandleDeckStatusPopupPointer(int pointer, TouchPhase phase, Vector2 screen)
        {
            if (deckStatusPointer.HasValue)
            {
                if (deckStatusPointer != pointer) return true;
                if (phase == TouchPhase.Ended || phase == TouchPhase.Canceled)
                {
                    deckStatusPointer = null;
                    deckStatusMotion = StartMotion(deckStatusCloseClip, deckStatusAnimation);
                }
                else PositionDeckStatusPopup(screen);
                return true;
            }
            if (phase != TouchPhase.Began || deckStatusHit == null || deckStatusMotion != null || dialogRoot != null ||
                owner.OriginalBusy || !sceneViewport.Contains(screen) || !WidgetContains(deckStatusHit, sceneCamera.ScreenPointToRay(screen)))
                return false;

            deckStatusPointer = pointer;
            PositionDeckStatusPopup(screen);
            deckStatusPopup.gameObject.SetActive(true);
            deckStatusMotion = StartMotion(deckStatusOpenClip, deckStatusAnimation);
            return true;
        }

        // Keep the original horizontal pointer offset and the authored vertical offset within the fitted view.
        private void PositionDeckStatusPopup(Vector2 screen)
        {
            float designWidth = DesignHeight * sceneCamera.aspect;
            float pointerX = (screen.x - sceneViewport.xMin) * designWidth / sceneViewport.width;
            float popupWidth = deckStatusBackground.localScale.x;
            Vector3 authored = deckStatusAnimation.localPosition;
            float left = pointerX >= popupWidth ? pointerX - popupWidth : pointerX;
            float center = Mathf.Clamp(left + authored.x, popupWidth / 2, designWidth - popupWidth / 2);
            float halfHeight = deckStatusBackground.localScale.y / 2;
            float y = Mathf.Clamp(authored.y, -DesignHeight / 2 + halfHeight, DesignHeight / 2 - halfHeight);
            deckStatusPopup.localPosition = new Vector3(center - authored.x, y - authored.y, 0);
        }

        private void UpdateDeckStatusPopupMotion()
        {
            if (deckStatusMotion == null || deckStatusMotion.Sample(Time.unscaledTime)) return;
            deckStatusMotion = null;
            if (!deckStatusPointer.HasValue) deckStatusPopup.gameObject.SetActive(false);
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

        private void AddDeckLeaderTile(JArray output, Dictionary<string, JObject> source, string id, string parent,
            Vector2 origin, CnCard card, (bool Occupied, string Caption, string Portrait) visual, JObject art, long arthurType, bool editable)
        {
            Vector3 center = Vector(art["collider"]["center"]);
            JObject hit = CopyCardArt(source["1397768327470545"], id, parent, origin + new Vector2(center.x, center.y));
            hit["position"][2] = center.z;
            hit["scale"] = art["collider"]["size"].DeepClone();
            hit["widgets"] = new JArray(new JObject {
                { "kind", "UIHitArea" }, { "enabled", true }, { "pivot", 4 },
                { "depth", 0 }, { "color", new JArray(1, 1, 1, 1) }
            });
            if (editable) hit["deckAction"] = id;
            output.Add(hit);

            // Deck_Base01 already contains the empty slot prompt. Original LeaderCardSlot hides Card when its ID is zero.
            if (!visual.Occupied) return;
            Vector2 linked = origin + Vector2.down * 10;
            JObject definition = card == null ? null : WorkCardDefinition(card.CardId);
            JToken frames = art["frames"];
            if ((int?)definition?["rarity"] is int rarity)
            {
                string suffix = rarity.ToString("00", CultureInfo.InvariantCulture);
                AddDeckLeaderSprite(output, source["1722951815217645"], id + "-front", parent, linked,
                    frames, "Deck_LeaderBg_" + suffix);
                AddDeckLeaderSprite(output, source["1045458335737618"], id + "-back", parent, linked,
                    frames, "Deck_LeaderBgBack_" + suffix);
            }
            output.Add(CopyDeckLeaderLayer(source["1689364072382846"], id + "-filter", parent, linked));
            output.Add(CopyDeckLeaderLayer(source["1829625606037309"], id + "-mark", parent, linked));
            JObject description = CopyDeckLeaderLayer(source["1799762105739359"], id + "-effect", parent, linked);
            description["widgets"][0]["depth"] = 13; // Keep the authored label above the banner in this renderer.
            output.Add(description);
            if (visual.Portrait != null)
            {
                JObject portrait = CopyDeckLeaderLayer(source["1215879266689626"], id + "-portrait", parent, linked + new Vector2(212, -11));
                portrait["scale"][2] = 1;
                var widget = (JObject)portrait["widgets"][0];
                widget["depth"] = 9;
                widget["resolved"] = new JObject { { "texture", visual.Portrait }, { "uv", art["portraitUv"].DeepClone() } };
                output.Add(portrait);
            }
            if (IsDeckCardLocked(card))
                output.Add(CopyDeckLeaderLayer(source["1552309709192268"], id + "-lock", parent, linked));
            if (art["badges"] is JObject badgeNodes && definition?["badges"] is JObject badges)
            {
                AddDeckLeaderSprite(output, source[(string)badgeNodes["emblem"]], id + "-emblem", parent, linked,
                    frames, DeckCardEmblem(badges, arthurType));
                AddDeckLeaderSprite(output, source[(string)badgeNodes["job"]], id + "-job", parent, linked, frames, (string)badges["jobFrame"]);
            }
            else if (art["badges"] == null)
                AddCardCaption(output, id, parent, linked + new Vector2(93, -7), 160, visual.Caption, 11);

            JToken skill = DeckDisplayedSkill(definition, arthurType);
            if (art["skill"] is JObject skillNodes && skill != null)
            {
                AddDeckLeaderSprite(output, source[(string)skillNodes["kind"]], id + "-skill-kind", parent, linked,
                    frames, (string)skill["kind"]);
                if ((bool)skill["delay"])
                    AddDeckLeaderSprite(output, source[(string)skillNodes["delay"]], id + "-skill-delay", parent, linked,
                        frames, "Card20_SkillDelay_01");
            }
        }

        private static bool DeckCardMatchesRole(JToken badges, long arthurType) =>
            (int?)badges?["job"] is int job && job != 0 && job == arthurType;

        private static string DeckCardEmblem(JObject badges, long arthurType)
        {
            string bonus = DeckCardMatchesRole(badges, arthurType) ? (string)badges["bonus"] : null;
            return bonus ?? (string)badges["normal"];
        }

        private static JToken DeckDisplayedSkill(JObject definition, long arthurType)
        {
            // DeckSl opens main-deck cards in Skill view for the four ordinary professions.
            if (arthurType < 1 || arthurType > 4 || !(definition?["deckSkill"] is JObject skill)) return null;
            return DeckCardMatchesRole(definition["badges"], arthurType) && skill["bonus"] is JObject bonus
                ? bonus : skill["normal"];
        }

        private static bool IsDeckCardLocked(CnCard card) => (card?.Wire?["15"] as JValue)?.Value is long locked && locked != 0;

        private void AddDeckCardTile(JArray output, JObject slotTemplate, string id, string parent, Vector2 origin,
            CnCard card, (bool Occupied, string Caption, string Portrait) visual, JObject art, long arthurType, bool editable)
        {
            if (editable)
            {
                Vector3 center = Vector(art["collider"]["center"]);
                JObject hit = CopyCardArt(slotTemplate, id, parent, origin + new Vector2(center.x, center.y));
                hit["position"][2] = center.z;
                hit["scale"] = art["collider"]["size"].DeepClone();
                hit["widgets"][0]["kind"] = "UIHitArea";
                ((JObject)hit["widgets"][0]).Remove("resolved");
                hit["deckAction"] = id;
                output.Add(hit);
            }
            if (!visual.Occupied)
                output.Add(CopyCardArt(slotTemplate, id + "-empty", parent, origin));
            if (!visual.Occupied || card == null) return;

            string linkId = id + "-card";
            var link = (JObject)art["link"];
            Vector3 offset = Vector(link["position"]);
            JObject contentNode = CopyCardArt(slotTemplate, linkId, parent, origin + new Vector2(offset.x, offset.y));
            contentNode["name"] = "Link_Card";
            contentNode["position"][2] = offset.z;
            contentNode["scale"] = link["scale"].DeepClone();
            contentNode["widgets"] = new JArray();
            output.Add(contentNode);

            JToken layers = art["layers"], sprites = art["sprites"];
            if (visual.Portrait != null)
                AddDeckCardLayer(output, contentNode, id + "-portrait", layers["portrait"], null,
                    new JObject { { "texture", visual.Portrait }, { "uv", new JArray(0, 0, 1, 1) } });
            JObject definition = WorkCardDefinition(card.CardId);
            if ((string)definition?["card20Frame"] is string frame)
                AddDeckCardLayer(output, contentNode, id + "-frame", layers["frame"], frame, sprites[frame]);
            if (definition?["badges"] is JObject badges)
            {
                string emblem = DeckCardEmblem(badges, arthurType);
                AddDeckCardLayer(output, contentNode, id + "-emblem", layers["emblem"], emblem, sprites[emblem]);
                string job = (string)badges["jobFrame"];
                AddDeckCardLayer(output, contentNode, id + "-job", layers["job"], job, sprites[job]);
            }
            if (IsDeckCardLocked(card))
            {
                string lockFrame = (string)layers["lock"]["templateFrame"];
                AddDeckCardLayer(output, contentNode, id + "-lock", layers["lock"], lockFrame, sprites[lockFrame]);
            }
            JToken skill = DeckDisplayedSkill(definition, arthurType);
            if (layers["skillKind"] != null && skill != null)
            {
                string kind = (string)skill["kind"];
                AddDeckCardLayer(output, contentNode, id + "-skill-kind", layers["skillKind"], kind, sprites[kind]);
                if ((bool)skill["delay"])
                {
                    const string delay = "Card20_SkillDelay_01";
                    AddDeckCardLayer(output, contentNode, id + "-skill-delay", layers["skillDelay"], delay, sprites[delay]);
                }
            }
        }

        private static void AddDeckCardLayer(JArray output, JObject link, string id, JToken layer, string frame, JToken sprite)
        {
            if (sprite == null) return;
            var node = CopyCardArt(link, id, (string)link["id"], Vector2.zero);
            node["name"] = layer["name"].DeepClone();
            node["position"] = layer["position"].DeepClone();
            node["scale"] = layer["scale"].DeepClone();
            node["widgets"] = new JArray(new JObject {
                { "id", id }, { "kind", frame == null ? "UITexture" : "UISprite" }, { "enabled", true },
                { "frame", frame }, { "pivot", layer["pivot"].DeepClone() }, { "depth", layer["depth"].DeepClone() },
                { "color", new JArray(1, 1, 1, 1) }, { "resolved", sprite.DeepClone() }
            });
            output.Add(node);
        }

        private static void AddDeckLeaderSprite(JArray output, JObject template, string id, string parent,
            Vector2 linked, JToken frames, string frame)
        {
            JToken resolved = frames[frame]?["resolved"];
            if (resolved == null) return;
            JObject node = CopyDeckLeaderLayer(template, id, parent, linked);
            node["widgets"][0]["frame"] = frame;
            node["widgets"][0]["resolved"] = resolved.DeepClone();
            // The source delay marker draws above the portrait within the NGUI panel.
            if (frame == "Card20_SkillDelay_01") node["widgets"][0]["depth"] = 12;
            output.Add(node);
        }

        private static JObject CopyDeckLeaderLayer(JObject template, string id, string parent, Vector2 linked)
        {
            Vector3 offset = Vector(template["position"]);
            return CopyCardArt(template, id, parent, linked + new Vector2(offset.x, offset.y));
        }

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
