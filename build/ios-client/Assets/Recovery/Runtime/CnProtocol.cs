using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Kairisei.Recovery
{
    // The wire format comes from server/internal/cnbootstrap, not from dummy DLL bodies.
    public sealed class ServerEndpoint
    {
        public Uri BaseUri { get; private set; }

        private ServerEndpoint(Uri uri) { BaseUri = uri; }

        public static ServerEndpoint Parse(string value)
        {
            if (String.IsNullOrWhiteSpace(value)) throw new FormatException("请输入服务器地址。");
            value = value.Trim();
            if (Regex.IsMatch(value, @"[\s\\]")) throw new FormatException("服务器地址不能包含空白或反斜线。");
            bool hasScheme = value.Contains("://");
            string authority = hasScheme ? value.Substring(value.IndexOf("://", StringComparison.Ordinal) + 3) : value;
            if (!hasScheme && authority.IndexOf(':') != authority.LastIndexOf(':') && !authority.StartsWith("[", StringComparison.Ordinal))
                throw new FormatException("IPv6 地址请使用 [地址]:端口 格式。");
            Uri uri;
            if (!Uri.TryCreate(hasScheme ? value : "http://" + value, UriKind.Absolute, out uri) ||
                (uri.Scheme != "http" && uri.Scheme != "https") || String.IsNullOrEmpty(uri.Host) ||
                !String.IsNullOrEmpty(uri.UserInfo) || uri.AbsolutePath != "/" ||
                !String.IsNullOrEmpty(uri.Query) || !String.IsNullOrEmpty(uri.Fragment) || uri.Port == 0)
                throw new FormatException("请输入 IP／域名和端口，或 HTTP(S) 根地址。");
            if (!hasScheme && !Regex.IsMatch(authority.TrimEnd('/'), @"(?:\]|[^:]):[0-9]+$"))
            {
                UriBuilder builder = new UriBuilder(uri);
                builder.Port = 26040;
                uri = builder.Uri;
            }
            return new ServerEndpoint(uri);
        }

        public Uri Route(string route)
        {
            if (route == null || !Regex.IsMatch(route, @"\A/[A-Za-z0-9_./-]+\z") || route.Contains(".."))
                throw new ArgumentException("Invalid protocol route", "route");
            return new Uri(BaseUri, route);
        }

        public override string ToString() { return BaseUri.AbsoluteUri; }
    }

    public sealed class CnProtocolException : Exception
    {
        public int Code { get; private set; }
        public CnProtocolException(int code, string message) : base(message) { Code = code; }
    }

    public sealed class CnEnvelope
    {
        public JObject Common { get; internal set; }
        public JToken Payload { get; internal set; }
        public JObject Popup { get; internal set; }
    }

    public sealed class CnLogin
    {
        public long UserId { get; internal set; }
        public string SessionKey { get; internal set; }
        public ServerEndpoint Api { get; internal set; }
        public Uri VersionUrl { get; internal set; }
        internal Uri ImageUrl { get; set; }

        // Use the selected card's picture ID in the native CDN path, without forwarding account state.
        internal Uri EnlargedCardUri(long pictureId)
        {
            if (ImageUrl == null || pictureId <= 0 || pictureId > 99999999) return null;
            string name = "chr51_" + pictureId.ToString("D8", System.Globalization.CultureInfo.InvariantCulture);
            return new Uri(ImageUrl, "chr51/" + name + ".png");
        }
    }

    public sealed class CnConnectState
    {
        public bool UserCreated { get; internal set; }
        public long TutorialFlag { get; internal set; }
    }

    public sealed class CnCreatedUser
    {
        public long UserId { get; internal set; }
        public string Name { get; internal set; }
        public int ArthurType { get; internal set; }
    }

    // FEATURE_TYPE values identify the account bits in notification.unlock_feature_flag.
    internal enum CnHomeFeature
    {
        EventQuest = 14,
        CardDeck = 15,
        CardFusion = 16,
        CardEvolution = 17,
        CardSell = 18,
        Mission = 27,
        Arena = 28
    }

    // Represents a published HomeShow objective. Completed claims are handled separately from guidance.
    public sealed class CnHomeObjective
    {
        public long Id { get; internal set; }
        public string Title { get; internal set; }
        public string Description { get; internal set; }
    }

    // Inventory categories used by the PC main-quest admission check.
    internal enum CnInventoryKind { Card, Sphere, Buddy }

    public sealed class CnHomeState
    {
        public long UserId { get; internal set; }
        public string Name { get; internal set; }
        public long Level { get; internal set; }
        public long ArthurType { get; internal set; }
        public long Ap { get; internal set; }
        public long ApMax { get; internal set; }
        public long Bp { get; internal set; }
        public long BpMax { get; internal set; }
        public long Gold { get; internal set; }
        public long ServerTime { get; internal set; }
        public string BonusNotice { get; internal set; }
        public long? BackgroundId { get; internal set; }
        public long? NaviType { get; internal set; }
        public long? CardCount { get; internal set; }
        public long? CardCapacity { get; internal set; }
        internal long? SphereCount { get; set; }
        internal long? SphereCapacity { get; set; }
        internal long? BuddyCount { get; set; }
        internal long? BuddyCapacity { get; set; }
        public long? BossCoinCount { get; internal set; }
        public long? ArenaPoints { get; internal set; }
        public bool MissionRewardReady { get; internal set; }
        public bool StorySubUnlocked { get; internal set; }
        public CnHomeObjective CurrentObjective { get; internal set; }
        internal long? UnlockedFeatures { get; set; }

        // Older replies omit the feature mask. Only a known bit can establish an account lock.
        internal bool IsFeatureLocked(CnHomeFeature feature)
        {
            return UnlockedFeatures.HasValue && (UnlockedFeatures.Value & (1L << (int)feature)) == 0;
        }
        // PC stops on the first known full inventory, including an exact-capacity match.
        internal (CnInventoryKind Kind, long Count, long Capacity)? MainQuestCapacityBlock()
        {
            if (CardCount.HasValue && CardCapacity.HasValue && CardCount.Value >= CardCapacity.Value)
                return (CnInventoryKind.Card, CardCount.Value, CardCapacity.Value);
            if (SphereCount.HasValue && SphereCapacity.HasValue && SphereCount.Value >= SphereCapacity.Value)
                return (CnInventoryKind.Sphere, SphereCount.Value, SphereCapacity.Value);
            if (BuddyCount.HasValue && BuddyCapacity.HasValue && BuddyCount.Value >= BuddyCapacity.Value)
                return (CnInventoryKind.Buddy, BuddyCount.Value, BuddyCapacity.Value);
            return null;
        }

        public JObject Wire { get; internal set; }
    }

    public sealed class CnCard
    {
        public long UniqueId { get; internal set; }
        public long CardId { get; internal set; }
        public long Level { get; internal set; }
        public JObject Wire { get; internal set; }
    }

    // The solo directory's named alchemy roots. Floors are fetched per tower from TowerQuestShow.
    internal sealed class CnAlchemistGroup
    {
        internal long Id { get; set; }
        internal string Name { get; set; }
        internal long PortraitId { get; set; }
        internal long State { get; set; }
        internal long StageType { get; set; }
    }

    public sealed class CnQuest
    {
        public long GroupId { get; internal set; }
        public string GroupName { get; internal set; }
        public long BossId { get; internal set; }
        public string Difficulty { get; internal set; }
        public long BpCost { get; internal set; }
        internal long PreviewPictureId { get; set; }
        internal long StageType { get; set; }
        internal bool IsAlchemist => StageType == 19 || StageType == 20;
        public long State { get; internal set; }
        public long Locked { get; internal set; }
        public string Category { get; internal set; }
        public CnSoloEntryRules EntryRules { get; internal set; }
        public JObject Wire { get; internal set; }
    }

    // One authored chapter, with the original lock requirements retained for the chapter dialog.
    internal sealed class CnMainQuestSection
    {
        internal long Id { get; set; }
        internal string Title { get; set; }
        internal long BackgroundId { get; set; }
        internal long IconId { get; set; }
        internal long Locked { get; set; }
        internal JObject Unlock { get; set; }
        internal IReadOnlyList<CnMainQuestGroup> Groups { get; set; }
        internal bool IsReadingOnly { get; set; }
    }

    // Group progress and stories share the same authored row as the battle difficulties.
    internal sealed class CnMainQuestGroup
    {
        internal long Id { get; set; }
        internal string Name { get; set; }
        internal long PortraitId { get; set; }
        internal long? Completed { get; set; }
        internal long? Total { get; set; }
        internal IReadOnlyList<CnQuest> Difficulties { get; set; }
        internal JArray Stories { get; set; }
    }

    // Match the order of the four original TeamSlStPastBoss tabs.
    internal enum CnPastQuestFilter { All, HasCrystalReward, HasCardReward, CanKasirie }

    public sealed class CnPastQuestGroup
    {
        public string Name { get; internal set; }
        public long Period { get; internal set; }
        public string PeriodName { get; internal set; }
        // Master field 3: 6 = 超级妖精, 7 = 常駐妖精; other values fall back to the plain tag.
        internal long BossType { get; set; }
        public long RewardCardId { get; internal set; }
        public List<CnQuest> Difficulties { get; internal set; }
        internal bool HasCardReward { get; set; }
        internal bool CanKasirie { get; set; }
        internal IReadOnlyList<int> EvolutionCardIds { get; set; }
        internal int? SearchCardId { get; set; }
    }

    // One row of /MissionShow. The original list item reads title, progress, rewards,
    // state, remaining limit time and the challenge URL from these fields only.
    public sealed class CnMission
    {
        public long Id { get; internal set; }
        public long TabType { get; internal set; }
        public long ViewPriority { get; internal set; }
        public string Title { get; internal set; }
        public string Description { get; internal set; }
        public JArray Rewards { get; internal set; }
        public int State { get; internal set; }
        public long ProgressShowType { get; internal set; }
        public long ProgressNow { get; internal set; }
        public long ProgressMax { get; internal set; }
        public long ClearLimitTime { get; internal set; }
        public string OpenUrl { get; internal set; }
    }

    // /MissionReward answers with both the rows it accepted and the caller's remaining list.
    public sealed class CnMissionReward
    {
        public IReadOnlyList<CnMission> Claimed { get; internal set; }
        public IReadOnlyList<CnMission> Remaining { get; internal set; }
    }

    public sealed class CnSoloBattleStart
    {
        public long Seed { get; internal set; }
        public long StartTime { get; internal set; }
        public int EndTurn { get; internal set; }
        public bool ContinueAllowed { get; internal set; }
        public CnSoloPlayerLoadout Player { get; internal set; }
        public JArray Battles { get; internal set; }
        public JObject Wire { get; internal set; }
    }

    public sealed class CnSoloBattleReport
    {
        internal readonly long UserId;
        internal readonly JObject Wire;
        public long BossId { get { return (long)Wire["bossid"]; } }
        public bool Cleared { get { return (int)Wire["is_clear"] == 1; } }

        internal CnSoloBattleReport(long userId, JObject wire) { UserId = userId; Wire = wire; }

        public string CreateRequest(string sessionKey) { return CnProtocol.CreateSessionRequest(sessionKey, Wire); }
    }

    public sealed class CnSoloBattleReceipt
    {
        internal readonly JObject Wire;
        internal CnSoloBattleReceipt(JObject wire) { Wire = wire; }
        public string Rejection { get { return (string)Wire["rejection"]; } }
        public bool Cleared { get { return (int?)Wire["is_clear"] == 1; } }
        public long BattlePoints { get { return (long)Wire["bp"]; } }
        public long MaximumBattlePoints { get { return (long)Wire["bp_max"]; } }
        public JArray Rewards { get { return (JArray)Wire["rewards"].DeepClone(); } }
    }

    // Retain the exact ordered selection independently of the current login session.
    public sealed class CnSoloBattleSelection
    {
        public long UserId { get; private set; }
        public long BossId { get; private set; }
        public int ArthurType { get; private set; }
        public int DeckIndex { get; private set; }
        internal JArray Partners { get; private set; }
        internal string ContentId { get; set; }
        internal long AdmissionTicket { get; set; }

        internal CnSoloBattleSelection(long userId, long bossId, int arthurType, int deckIndex, JArray partners)
        {
            UserId = userId;
            BossId = bossId;
            ArthurType = arthurType;
            DeckIndex = deckIndex;
            Partners = (JArray)partners.DeepClone();
        }

        // Preflight and recovery submit the same selection body with the current session.
        public string CreateRequest(string sessionKey)
        {
            return CnProtocol.CreateSoloBattleStartRequest(sessionKey, BossId, ArthurType, DeckIndex, Partners, AdmissionTicket, null);
        }

        internal bool SameParty(CnSoloBattleSelection other)
        {
            return other != null && UserId == other.UserId && BossId == other.BossId && ArthurType == other.ArthurType &&
                DeckIndex == other.DeckIndex && JToken.DeepEquals(Partners, other.Partners);
        }
    }

    public sealed class CnSoloBattlePreparation
    {
        internal CnSoloBattleSelection Selection { get; set; }
        public CnSoloBattleStart Opening { get; internal set; }
        public int BattlePointCost { get; internal set; }
        public int ItemId { get; internal set; }
        public int ItemCost { get; internal set; }
        internal string Digest { get; set; }

        public string CreateStartRequest(string sessionKey)
        {
            return CnProtocol.CreateSoloBattleStartRequest(sessionKey, Selection.BossId, Selection.ArthurType,
                Selection.DeckIndex, Selection.Partners, Selection.AdmissionTicket, Digest);
        }
    }

    // Point-in-time loadout from the authenticated player's selected deck.
    public sealed class CnSoloPlayerLoadout
    {
        public long UserId { get; internal set; }
        public long ArthurType { get; internal set; }
        public long Index { get; internal set; }
        public long Health { get; internal set; }
        internal JObject Wire { get; set; }

        // Keep the loadout tied to the inventory snapshot the player reviewed.
        public bool Matches(CnDeck deck, CnCardCollection inventory)
        {
            if (deck == null || inventory == null || ArthurType != deck.ArthurType || Index != deck.Index ||
                !JToken.DeepEquals(Wire["leader_card_idx"], deck.Wire["3"])) return false;
            return MatchCards((JArray)Wire["deck"], deck.Cards, inventory) &&
                MatchCards((JArray)Wire["support_deck"], deck.Support, inventory);
        }

        // Compare slot order, card instances' published definitions and available progression fields.
        private static bool MatchCards(JArray wire, long[] slots, CnCardCollection inventory)
        {
            if (wire.Count != slots.Length) return false;
            for (int index = 0; index < slots.Length; index++)
            {
                var entry = (JObject)wire[index];
                long cardId = (long)entry["cardid"];
                if (slots[index] == 0 && cardId == 0) continue;
                CnCard card;
                if (!inventory.Cards.TryGetValue(slots[index], out card) || card.CardId != cardId ||
                    card.Level != (long)entry["lv"] || !MatchIfPresent(card.Wire["5"], entry["love"]) ||
                    !MatchIfPresent(card.Wire["6"], entry["skill_lv"]) || !MatchIfPresent(card.Wire["17"], entry["fame"])) return false;
            }
            return true;
        }

        // Older CardShow2 profiles may omit auxiliary progression fields.
        private static bool MatchIfPresent(JToken reviewed, JToken current)
        {
            return reviewed == null || JToken.DeepEquals(reviewed, current);
        }
    }

    public sealed class CnSoloPartner
    {
        public long UserId { get; internal set; }
        public long ArthurType { get; internal set; }
        public string Name { get; internal set; }
        public long Level { get; internal set; }
        public long RentalIndex { get; internal set; }
        public JObject Wire { get; internal set; }
    }

    // Decode the lobby's stage and slot restrictions before building an admission request.
    public sealed class CnSoloEntryRules
    {
        private readonly int[] roles = { 1, 2, 3, 4 };
        private readonly int[] sources = new int[4];
        private readonly bool alchemist, onlyOwnDecks;
        public bool AllowsSolo { get; private set; }

        // Both directory wire formats share the same first entry-limit row and ordinary slot defaults.
        internal CnSoloEntryRules(long stageType, JObject boss, bool namedFields = false)
        {
            alchemist = stageType == 19 || stageType == 20;
            onlyOwnDecks = ReadRule(boss, namedFields ? "is_only_my_deck" : "1", 0, Int32.MaxValue) != 0;
            AllowsSolo = ReadRule(boss, namedFields ? "start_rule" : "24", 0, Int32.MaxValue) != 3;
            JToken limits = boss["entry_limit"];
            if (limits == null || limits.Type == JTokenType.Null) return;
            var rows = limits as JArray;
            if (rows == null) throw new FormatException("关卡编队限制格式无效。");
            if (rows.Count == 0) return;
            var slots = rows[0] as JObject;
            if (slots == null) throw new FormatException("关卡编队槽位格式无效。");
            for (int slot = 0; slot < roles.Length; slot++)
            {
                string prefix = "slot" + (slot + 1);
                roles[slot] = ReadRule(slots, prefix + "_arthur_type", -1, 4);
                sources[slot] = ReadRule(slots, prefix + "_partner_type", 0, 2);
            }
        }

        // The service defaults omitted scalar fields to zero. Reject unknown slot restrictions.
        private static int ReadRule(JObject fields, string field, int minimum, int maximum)
        {
            JToken token = fields[field];
            if (token == null || token.Type == JTokenType.Null) return 0;
            if (token.Type != JTokenType.Integer || (long)token < minimum || (long)token > maximum)
                throw new FormatException("关卡编队限制无效：" + field);
            return (int)token;
        }

        // The controlled deck takes the first eligible slot. Borrow-only slots cannot host it.
        private int PlayerSlot(long role)
        {
            if (!AllowsSolo || role < 1 || role > 4) return -1;
            for (int slot = 0; slot < roles.Length; slot++)
                if (sources[slot] != 2 && (roles[slot] == 0 || roles[slot] == role)) return slot;
            return -1;
        }

        // Determine which primary decks can be offered for this stage.
        public bool AllowsPlayer(long role) { return alchemist ? AllowsSolo && role == 5 : PlayerSlot(role) >= 0; }

        // Before picking the primary deck, expose both sources wherever an eligible layout allows them.
        public bool AllowsPartnerSource(bool own)
        {
            if (alchemist) return false;
            for (int role = 1; role <= 4; role++)
            {
                int player = PlayerSlot(role);
                if (player < 0) continue;
                for (int slot = 0; slot < roles.Length; slot++)
                    if (slot != player && roles[slot] >= 0 && SourceMatches(slot, own)) return true;
            }
            return false;
        }

        // Check the stage-wide own-deck restriction and the individual slot's source.
        private bool SourceMatches(int slot, bool own)
        {
            return own ? sources[slot] != 2 : !onlyOwnDecks && sources[slot] != 1;
        }

        // Validate partial parties against the chosen role or any eligible role before one is chosen.
        public bool CanComplete(long role, long userId, IReadOnlyList<CnSoloPartner> selected)
        {
            if (role != 0) return Place(role, userId, selected, false) != null;
            for (int candidate = 1; candidate <= 5; candidate++)
                if (Place(candidate, userId, selected, false) != null) return true;
            return false;
        }

        // Return partners in the server's enabled slot order. A complete entry must fill every slot.
        internal CnSoloPartner[] Place(long role, long userId, IReadOnlyList<CnSoloPartner> selected, bool complete)
        {
            if (alchemist) return AllowsPlayer(role) && selected.Count == 0 ? new CnSoloPartner[0] : null;
            int player = PlayerSlot(role);
            if (player < 0) return null;
            var slots = new List<int>(3);
            for (int slot = 0; slot < roles.Length; slot++)
                if (slot != player && roles[slot] >= 0) slots.Add(slot);
            if (selected.Count > slots.Count || (complete && selected.Count != slots.Count)) return null;
            var ordered = new CnSoloPartner[slots.Count];
            return AssignPartner(0, userId, selected, slots, ordered) ? ordered : null;
        }

        // Try each compatible free slot. At most three partners need assignment.
        private bool AssignPartner(int index, long userId, IReadOnlyList<CnSoloPartner> selected,
            List<int> slots, CnSoloPartner[] ordered)
        {
            if (index == selected.Count) return true;
            CnSoloPartner partner = selected[index];
            for (int target = 0; target < slots.Count; target++)
            {
                int slot = slots[target];
                if (ordered[target] != null || (roles[slot] != 0 && roles[slot] != partner.ArthurType) ||
                    !SourceMatches(slot, partner.UserId == userId)) continue;
                ordered[target] = partner;
                if (AssignPartner(index + 1, userId, selected, slots, ordered)) return true;
                ordered[target] = null;
            }
            return false;
        }
    }

    public sealed class CnSoloPartyDraft
    {
        private readonly List<CnSoloPartner> selected = new List<CnSoloPartner>();
        public int Count { get { return selected.Count; } }
        public CnSoloPartner this[int index] { get { return selected[index]; } }
        // A single account may supply different profession or rental decks.
        public void Add(CnSoloPartner partner)
        {
            if (partner == null || partner.UserId < 1 || partner.ArthurType < 1 || partner.ArthurType > 4 || partner.RentalIndex < 0 || partner.RentalIndex > 127)
                throw new ArgumentException("队友信息无效。");
            if (selected.Count >= 3) throw new InvalidOperationException("最多选择三名队友。");
            if (Contains(partner)) throw new InvalidOperationException("已经选择该队友卡组。");
            selected.Add(partner);
        }

        // Match the exact deck identity across reordered candidate lists and fresh inventory reads.
        private static bool SameDeck(CnSoloPartner a, CnSoloPartner b)
        {
            return a.UserId == b.UserId && a.ArthurType == b.ArthurType && a.RentalIndex == b.RentalIndex;
        }

        public bool Contains(CnSoloPartner partner) { return selected.Exists(entry => SameDeck(entry, partner)); }
        public bool Remove(CnSoloPartner partner) { return selected.RemoveAll(entry => SameDeck(entry, partner)) != 0; }
        public void RemoveLast() { if (selected.Count > 0) selected.RemoveAt(selected.Count - 1); }
        public void Clear() { selected.Clear(); }

        // Remove selected self decks that are no longer present or valid after a fresh CardShow2 read.
        public void ReconcileOwn(long userId, List<CnDeck> available)
        {
            selected.RemoveAll(partner => partner.UserId == userId &&
                !available.Exists(deck => deck.ArthurType == partner.ArthurType && deck.Index == partner.RentalIndex));
        }

        // A partial team can be edited as long as all its choices can occupy compatible slots.
        public bool CanComplete(CnQuest quest, long userId, CnDeck primary)
        {
            return (primary == null || !selected.Exists(partner => partner.UserId == userId &&
                partner.ArthurType == primary.ArthurType && partner.RentalIndex == primary.Index)) &&
                quest.EntryRules.CanComplete(primary == null ? 0 : primary.ArthurType, userId, selected);
        }

        // Encode selected identities without changing their index or profession.
        private static JArray EncodePartners(IEnumerable<CnSoloPartner> ordered)
        {
            var result = new JArray();
            foreach (CnSoloPartner partner in ordered)
                result.Add(new JObject { { "userid", partner.UserId }, { "arthur_type", partner.ArthurType }, { "deck_idx", partner.RentalIndex } });
            return result;
        }
        public JArray RequestPartners() { return EncodePartners(selected); }

        // Encode only a full, rule-compatible formation. Callers still own live admission and recovery.
        public string CreateStartRequest(string sessionKey, CnQuest quest, long userId, CnDeck deck)
        {
            return Confirm(quest, userId, deck).CreateRequest(sessionKey);
        }

        // Keep the server slot order stable even if the draft or session changes later.
        public CnSoloBattleSelection Confirm(CnQuest quest, long userId, CnDeck deck)
        {
            if (quest == null || quest.BossId < 1 || userId < 1 || deck == null || deck.ArthurType < 1 || deck.ArthurType > 5 || deck.Index < 0 || deck.Index > 127)
                throw new ArgumentException("请选择有效的我方卡组。");
            CnSoloPartner[] ordered = quest.EntryRules.Place(deck.ArthurType, userId, selected, true);
            if (ordered == null || !CanComplete(quest, userId, deck)) throw new InvalidOperationException("请按关卡要求补齐编队。");
            return new CnSoloBattleSelection(userId, quest.BossId, (int)deck.ArthurType, (int)deck.Index, EncodePartners(ordered));
        }
    }

    public sealed class CnDeck
    {
        public long ArthurType { get; internal set; }
        public long Index { get; internal set; }
        public string Name { get; internal set; }
        public long[] Cards { get; internal set; }
        public long[] Support { get; internal set; }
        public long[] Spheres { get; internal set; }
        public long[] Buddies { get; internal set; }
        public JObject Wire { get; internal set; }

        internal int LeaderSlot
        {
            get
            {
                JToken leader = Wire?["3"];
                long index = leader?.Type == JTokenType.Integer ? (long)leader : 0;
                return index >= 0 && index < Cards.Length ? (int)index : 0;
            }
        }

        internal long? LeaderFame(CnCardCollection collection, IReadOnlyList<long> mainCards)
        {
            if (LeaderSlot >= mainCards.Count ||
                !collection.Cards.TryGetValue(mainCards[LeaderSlot], out CnCard card))
                return null;
            return ReadStat(card.Wire, "17");
        }

        // DeckArthurListItem uses the profession's job parameters and the current deck draft.
        // The CN card response already contains the owned card's level and affection adjustments.
        internal long[] DeckParameters(CnHomeState home, CnCardCollection collection,
            IReadOnlyList<long> mainCards, Func<long, long?> loveCap)
        {
            long[] totals = DeckJobParameters(home);
            if (totals == null) return null;
            for (int slot = 0; slot < mainCards.Count; slot++)
            {
                long id = mainCards[slot];
                if (id == 0) continue;
                if (!collection.Cards.TryGetValue(id, out CnCard card)) return null;
                JObject alchemist = ArthurType == 5 ? (card.Wire?["alchemist_param"] as JArray)?.First as JObject : null;
                long[] values = alchemist == null ? ReadStats(card.Wire, IndexedStats) : ReadStats(alchemist, NamedStats);
                if (values == null) return null;
                for (int stat = 0; stat < totals.Length; stat++)
                    totals[stat] += slot == LeaderSlot ? values[stat] * 150 / 100 : values[stat];
            }

            foreach (long id in Support)
            {
                if (id == 0) continue;
                if (!collection.Cards.TryGetValue(id, out CnCard card)) return null;
                long[] values = ReadStats(card.Wire, IndexedStats);
                long? cap = loveCap(card.CardId), love = ReadStat(card.Wire, "5");
                if (values == null || !cap.HasValue || cap < 0 || (cap > 0 && !love.HasValue)) return null;
                long percent = cap == 0 ? 100 : Math.Max(0, Math.Min(100, love.Value * 100 / cap.Value));
                double scale = percent * 90.0 / 100 + 10;
                for (int stat = 0; stat < totals.Length; stat++)
                    totals[stat] += (long)((SupportRates[stat] * scale / 100) * values[stat] / 100);
            }
            return totals;
        }

        internal long[] DeckJobParameters(CnHomeState home)
        {
            var jobs = home?.Wire?["user"]?["jobs"] as JArray;
            long? job = ReadStat(Wire, "2");
            return jobs != null && job.HasValue && job.Value >= 0 && job.Value < jobs.Count
                ? ReadStats(jobs[(int)job.Value] as JObject, NamedStats)
                : null;
        }

        private static readonly string[] NamedStats = { "hp", "atkp", "intp", "mndp" };
        private static readonly string[] IndexedStats = { "7", "8", "9", "10" };
        private static readonly int[] SupportRates = { 60, 200, 200, 100 };

        private static long[] ReadStats(JObject source, string[] keys)
        {
            var values = new long[keys.Length];
            for (int index = 0; index < keys.Length; index++)
            {
                long? value = ReadStat(source, keys[index]);
                if (!value.HasValue) return null;
                values[index] = value.Value;
            }
            return values;
        }

        private static long? ReadStat(JObject source, string key)
        {
            JToken value = source?[key];
            if (value?.Type != JTokenType.Integer) return null;
            object raw = ((JValue)value).Value;
            return raw is long && (long)raw >= Int32.MinValue && (long)raw <= Int32.MaxValue ? (long?)raw : null;
        }
    }

    public sealed class CnCardCollection
    {
        public Dictionary<long, CnCard> Cards { get; internal set; }
        public List<CnDeck> Decks { get; internal set; }
    }

    public enum CnDeckRecoveryResult { Saved, RestoreDraft, Conflict }

    // Only reconciles after an authoritative re-read; never sends a write.
    public sealed class CnDeckSaveRecovery
    {
        private readonly long arthurType, index;
        private static readonly string[] EditedAlongsideMain = { "2", "3", "5", "6", "7", "8", "9", "10" };
        private readonly long[] previous, proposed;
        private readonly JObject previousWire;

        public CnDeckSaveRecovery(CnDeck deck, long[] draft)
        {
            if (deck == null || deck.Wire == null || deck.Cards == null || draft == null || deck.Cards.Length != draft.Length)
                throw new ArgumentException("卡组草稿无效。");
            arthurType = deck.ArthurType; index = deck.Index;
            previous = (long[])deck.Cards.Clone(); proposed = (long[])draft.Clone();
            previousWire = (JObject)deck.Wire.DeepClone();
        }

        private static bool Same(long[] a, long[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        public CnDeckRecoveryResult Reconcile(CnCardCollection collection, out int deckIndex, out long[] draft)
        {
            deckIndex = -1; draft = null;
            if (collection == null || collection.Decks == null || collection.Cards == null) return CnDeckRecoveryResult.Conflict;
            for (int i = 0; i < collection.Decks.Count; i++)
            {
                CnDeck deck = collection.Decks[i];
                if (deck == null || deck.ArthurType != arthurType || deck.Index != index) continue;
                if (deckIndex != -1) { deckIndex = -1; return CnDeckRecoveryResult.Conflict; }
                deckIndex = i;
            }
            if (deckIndex < 0) return CnDeckRecoveryResult.Conflict;
            CnDeck currentDeck = collection.Decks[deckIndex];
            // CardDeckSet also writes these fields. A recalculated rank may legitimately change.
            if (currentDeck.Wire == null) return CnDeckRecoveryResult.Conflict;
            foreach (string field in EditedAlongsideMain)
                if (!JToken.DeepEquals(previousWire[field], currentDeck.Wire[field])) return CnDeckRecoveryResult.Conflict;
            long[] current = currentDeck.Cards;
            if (Same(current, proposed)) return CnDeckRecoveryResult.Saved;
            if (!Same(current, previous)) return CnDeckRecoveryResult.Conflict;
            foreach (long card in proposed)
                if (card != 0 && !collection.Cards.ContainsKey(card)) return CnDeckRecoveryResult.Conflict;
            draft = (long[])proposed.Clone();
            return CnDeckRecoveryResult.RestoreDraft;
        }
    }

    public static class CnProtocol
    {
        public const string ClientVersion = "2.0.4";
        public const string ResourcePlatform = "iOS";
        public const string UnityVersion = "6000.3.26f1";
        private static readonly Regex SessionFormat = new Regex(@"\A[A-Za-z0-9_-]{16,128}\z");
        internal const string SoloResultRewards = "result_rewards";
        internal const string SoloFirstClearRewards = "clear_rewards";
        private static readonly string[] SoloRewardSources = {
            SoloResultRewards, SoloFirstClearRewards, "fame_rewards", "score_rewards",
            "challenge_rewards", "clear_rating_rewards"
        };

        public static string NormalizeGuestUuid(string uuid)
        {
            Guid identity;
            if (uuid == null || (uuid.Length != 32 && uuid.Length != 36) || uuid != uuid.Trim() ||
                (!Guid.TryParseExact(uuid, "D", out identity) && !Guid.TryParseExact(uuid, "N", out identity)))
                throw new ArgumentException("Invalid recovery guest UUID", "uuid");
            return identity.ToString("D");
        }

        public static string CreateLogin(string uuid, string unityVersion)
        {
            uuid = NormalizeGuestUuid(uuid);
            if (String.IsNullOrWhiteSpace(unityVersion)) throw new ArgumentException("Unity version required", "unityVersion");
            return new JObject {
                { "uuid", uuid }, { "clver", ClientVersion },
                { "resource_platform", ResourcePlatform }, { "unity_version", unityVersion }
            }.ToString(Formatting.None);
        }

        public static string CreateSessionRequest(string sessionKey, JObject payload)
        {
            if (sessionKey == null || !SessionFormat.IsMatch(sessionKey)) throw new FormatException("Invalid session key");
            // There is no separator: splitCNSessionPayload scans for the first '{' or '['.
            return sessionKey + (payload == null ? "" : payload.ToString(Formatting.None));
        }

        public static string CreateUserRequest(string sessionKey, string name, int arthurType)
        {
            if (String.IsNullOrWhiteSpace(name) || name.Length > 32 || name.Contains(" "))
                throw new ArgumentException("请输入不含空格的角色名称（最多 32 字符）。", "name");
            if (arthurType < 1 || arthurType > 4) throw new ArgumentException("请选择亚瑟职业。", "arthurType");
            return CreateSessionRequest(sessionKey, new JObject { { "name", name }, { "arthur_type", arthurType } });
        }

        public static CnCreatedUser ParseCreatedUser(string content, long expectedUserId)
        {
            JObject payload = ParseEnvelope(content).Payload as JObject;
            JObject user = payload == null ? null : payload["user"] as JObject;
            if (user == null) throw new FormatException("服务器未返回创建的角色。");
            JToken id = user["userid"], role = user["active_arthur_type"];
            string name = RequiredString(user, "name");
            if (id == null || id.Type != JTokenType.Integer || id.Value<long>() != expectedUserId || expectedUserId < 1 ||
                role == null || role.Type != JTokenType.Integer || role.Value<long>() < 1 || role.Value<long>() > 4)
                throw new FormatException("服务器返回的角色身份或职业无效。");
            return new CnCreatedUser { UserId = expectedUserId, Name = name, ArthurType = role.Value<int>() };
        }

        public static int ParseHealth(string content)
        {
            JObject health = ParseObject(content);
            if ((string)health["state"] != "PASS") throw new FormatException("服务器未报告就绪。");
            JToken port = health["battle_port"];
            if (port == null || port.Type != JTokenType.Integer) throw new FormatException("服务器缺少战斗端口。");
            int result = port.Value<int>();
            if (result < 1 || result > 65535) throw new FormatException("服务器战斗端口无效。");
            return result;
        }

        public static CnLogin ParseLogin(string content, ServerEndpoint requestedServer)
        {
            JObject response = ParseObject(content);
            CheckResult(response);
            string session = RequiredString(response, "sess_key");
            if (!SessionFormat.IsMatch(session)) throw new FormatException("服务器返回了无效会话。");
            JToken user = response["userid"];
            if (user == null || user.Type != JTokenType.Integer || user.Value<long>() < 1)
                throw new FormatException("服务器缺少有效角色编号。");
            ServerEndpoint api = ServerEndpoint.Parse(RequiredString(response, "api_url"));
            if (requestedServer == null || !SameOrigin(api.BaseUri, requestedServer.BaseUri))
                throw new FormatException("服务器公布的 API 地址与连接地址不同，请先检查服务端 advertised host 配置。");
            Uri version;
            if (!Uri.TryCreate(RequiredString(response, "version_url"), UriKind.Absolute, out version) ||
                !SameOrigin(version, requestedServer.BaseUri) || !String.IsNullOrEmpty(version.UserInfo))
                throw new FormatException("服务器资源清单地址无效或与连接地址不同。");
            // Older servers can omit the optional image namespace. CDN origins are independent of the account API.
            string imageAddress = response["res_img_url"]?.Type == JTokenType.String ? (string)response["res_img_url"] : null;
            Uri image = null;
            if (Uri.TryCreate(imageAddress, UriKind.Absolute, out Uri proposed) &&
                (proposed.Scheme == Uri.UriSchemeHttps || SameOrigin(proposed, api.BaseUri)) &&
                proposed.UserInfo.Length == 0 && proposed.Query.Length == 0 && proposed.Fragment.Length == 0)
                image = new Uri(proposed.AbsoluteUri.TrimEnd('/') + "/");
            return new CnLogin { UserId = user.Value<long>(), SessionKey = session, Api = api, VersionUrl = version, ImageUrl = image };
        }

        public static CnEnvelope ParseEnvelope(string content)
        {
            if (content == null) throw new FormatException("服务器响应为空。");
            string[] lines = content.TrimStart('\uFEFF').Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
            if (lines.Length != 2 && lines.Length != 3) throw new FormatException("服务器协议分段数量不正确。");
            JObject common = ParseObject(lines[0]);
            CheckResult(common);
            JToken payload = JToken.Parse(lines[1]);
            if (payload.Type != JTokenType.Object && payload.Type != JTokenType.Array)
                throw new FormatException("服务器业务数据必须是对象或数组。");
            return new CnEnvelope { Common = common, Payload = payload, Popup = lines.Length == 3 ? ParseObject(lines[2]) : null };
        }

        public static CnConnectState ParseConnect(string content)
        {
            CnEnvelope envelope = ParseEnvelope(content);
            JObject payload = envelope.Payload as JObject;
            if (payload == null) throw new FormatException("连接状态格式无效。");
            JToken created = payload["is_user"];
            JToken tutorial = payload["tutorial_flag"];
            if (created == null || created.Type != JTokenType.Integer || (created.Value<long>() != 0 && created.Value<long>() != 1))
                throw new FormatException("服务器缺少有效的角色创建状态。");
            if (tutorial == null || tutorial.Type != JTokenType.Integer)
                throw new FormatException("服务器缺少有效的教程状态。");
            return new CnConnectState { UserCreated = created.Value<long>() == 1, TutorialFlag = tutorial.Value<long>() };
        }

        // Home has inventory counts in the method payload and account gates in the common notification.
        public static CnHomeState ParseHome(string content, long expectedUserId)
        {
            CnEnvelope envelope = ParseEnvelope(content);
            JObject payload = envelope.Payload as JObject;
            JObject notification = (envelope.Common["notification"] as JArray)?.First as JObject;
            JObject user = payload == null ? null : payload["user"] as JObject;
            if (user == null) throw new FormatException("主页响应缺少角色信息。");
            long id = RequiredInteger(user, "userid");
            if (id < 1 || id != expectedUserId) throw new FormatException("主页角色与登录身份不一致。");
            return new CnHomeState {
                UserId = id, Name = RequiredString(user, "name"), Level = RequiredInteger(user, "lv"), ArthurType = RequiredInteger(user, "active_arthur_type"),
                Ap = RequiredInteger(user, "ap"), ApMax = RequiredInteger(user, "ap_max"),
                Bp = RequiredInteger(user, "bp"), BpMax = RequiredInteger(user, "bp_max"),
                Gold = RequiredInteger(user, "gold"), ServerTime = RequiredInteger(payload, "server_time"),
                BonusNotice = DescribeHomeBonuses(payload), BackgroundId = OptionalNonNegativeInteger(payload, "background"),
                NaviType = OptionalNonNegativeInteger(user, "navi_type"), Wire = (JObject)payload.DeepClone(),
                CardCount = OptionalNonNegativeInteger(user, "card_num"),
                CardCapacity = OptionalNonNegativeInteger(user, "card_max"),
                SphereCount = OptionalNonNegativeInteger(user, "sphr_num"),
                SphereCapacity = OptionalNonNegativeInteger(user, "sphr_max"),
                BuddyCount = OptionalNonNegativeInteger(user, "buddy_num"),
                BuddyCapacity = OptionalNonNegativeInteger(user, "buddy_max"),
                BossCoinCount = OptionalNonNegativeInteger(payload, "bosscoin_num"),
                ArenaPoints = OptionalNonNegativeInteger(payload, "pvp_point"),
                UnlockedFeatures = notification == null ? null : OptionalNonNegativeInteger(notification, "unlock_feature_flag"),
                MissionRewardReady = notification != null && OptionalNonNegativeInteger(notification, "mission_clear_receive") > 0,
                StorySubUnlocked = notification != null && OptionalNonNegativeInteger(notification, "is_story_sub") > 0,
                CurrentObjective = ReadHomeObjective(payload)
            };
        }

        // Prefer the running objective, falling back to the newly published objective on first entry.
        private static CnHomeObjective ReadHomeObjective(JObject payload)
        {
            if (!(payload["quests"] is JArray groups)) return null;
            foreach (string state in new[] { "now_quest", "new_quest" })
            {
                foreach (JToken item in groups)
                {
                    if (!((item as JObject)?[state] is JArray quests)) continue;
                    foreach (JToken quest in quests)
                    {
                        // JSON 整数超出 Int64 时由读取器保留为 BigInteger，跳过该条仍可显示后续目标。
                        if (!(quest is JObject data) || !((data["questid"] as JValue)?.Value is long id) ||
                            id <= 0 || data["title"]?.Type != JTokenType.String)
                            continue;
                        string title = (string)data["title"];
                        if (String.IsNullOrWhiteSpace(title)) continue;
                        return new CnHomeObjective { Id = id, Title = title,
                            Description = data["description"]?.Type == JTokenType.String ? (string)data["description"] : null };
                    }
                }
            }
            return null;
        }

        private static long? OptionalNonNegativeInteger(JObject source, string key)
        {
            JToken value = source[key];
            if (value == null || value.Type == JTokenType.Null) return null;
            if (value.Type != JTokenType.Integer || value.Value<long>() < 0) throw new FormatException("Invalid field: " + key);
            return value.Value<long>();
        }

        public static List<CnQuest> ParseSoloQuests(string content)
        {
            long? points;
            return ParseSoloQuests(content, out points);
        }

        // Field 0 is the live account balance, refreshed by TeamBattleSoloShow.
        public static List<CnQuest> ParseSoloQuests(string content, out long? battlePoints)
        {
            JObject payload = ParseEnvelope(content).Payload as JObject;
            if (payload == null) throw new FormatException("关卡响应格式无效。");
            battlePoints = OptionalNonNegativeInteger(payload, "0");
            var result = new List<CnQuest>();
            string[] keys = { "9", "10", "11", "12" };
            string[] names = { "普通", "活动", "钥匙", "特别活动" };
            for (int category = 0; category < keys.Length; category++)
            {
                JArray groups = payload[keys[category]] as JArray;
                if (groups == null) throw new FormatException("关卡分类缺失：" + keys[category]);
                foreach (JToken token in groups)
                {
                    JObject group = token as JObject;
                    if (group == null || !(group["10"] is JArray)) throw new FormatException("关卡组格式无效。");
                    long id = RequiredInteger(group, "0");
                    long stageType = OptionalNonNegativeInteger(group, "1") ?? 0;
                    string groupName = FieldString(group, "4");
                    foreach (JToken item in (JArray)group["10"])
                    {
                        result.Add(ParseQuestDifficulty(item, id, groupName, stageType, names[category]));
                    }
                }
            }
            return result;
        }

        // The alchemy directory is the named extension of the same solo response; its roots
        // carry no floor bosses, so each tower is read through TowerQuestShow.
        internal static List<CnAlchemistGroup> ParseAlchemistGroups(string content)
        {
            JObject payload = ParseEnvelope(content).Payload as JObject;
            var result = new List<CnAlchemistGroup>();
            if (payload?["alchemist_groups"] is not JArray groups) return result;
            foreach (JToken token in groups)
            {
                if (token is not JObject group) continue;
                long id = OptionalNonNegativeInteger(group, "boss_groupid") ?? 0;
                string name = OptionalString(group, "name");
                if (id <= 0 || String.IsNullOrWhiteSpace(name)) continue;
                long state = 0;
                if (group["tower_quest_state"] is JArray states && states.Count > 0)
                    state = (long?)states[0] ?? 0;
                // AlchemistSP roots use stage type 20; older payloads omit the field and mean 19.
                long stageType = OptionalNonNegativeInteger(group, "stage_type") ?? 19;
                result.Add(new CnAlchemistGroup {
                    Id = id, Name = name, PortraitId = OptionalNonNegativeInteger(group, "pictid") ?? 0,
                    State = state, StageType = stageType
                });
            }
            return result;
        }

        // TowerQuestShow returns named floor records in the same boss shape as the main-quest groups.
        internal static List<CnQuest> ParseTowerFloors(string content, long towerId, string towerName, long stageType)
        {
            JObject payload = ParseEnvelope(content).Payload as JObject;
            var result = new List<CnQuest>();
            if (payload?["floors"] is not JArray floors) return result;
            foreach (JToken token in floors)
            {
                if (token is not JObject floor || floor["boss"] is not JObject boss) continue;
                CnQuest quest = ParseQuestDifficulty(boss, towerId, towerName, stageType <= 0 ? 19 : stageType, "炼金任务", true);
                // Tower master data keeps the boss BP cost at zero; the floor owns the real cost.
                quest.BpCost = OptionalNonNegativeInteger(floor, "bp_use") ?? quest.BpCost;
                result.Add(quest);
            }
            return result;
        }

        // MainQuestShow uses a named chapter tree. Keep publication order, including empty groups and locked chapters.
        internal static IReadOnlyList<CnMainQuestSection> ParseMainQuestSections(string content)
        {
            JObject payload = ParseEnvelope(content).Payload as JObject;
            if (!(payload?["sections"] is JArray sections)) throw new FormatException("主线任务响应缺少章节目录。");
            var result = new List<CnMainQuestSection>(sections.Count);
            foreach (JToken token in sections)
            {
                if (!(token is JObject section) || !(section["boss_groups"] is JArray groups))
                    throw new FormatException("主线任务章节格式无效。");
                var entries = new List<CnMainQuestGroup>(groups.Count);
                bool hasBattle = false, hasStory = false;
                foreach (JToken value in groups)
                {
                    CnMainQuestGroup group = ParseMainQuestGroup(value);
                    entries.Add(group);
                    hasBattle |= group.Difficulties.Count > 0;
                    hasStory |= group.Stories.Count > 0;
                }
                result.Add(new CnMainQuestSection {
                    Id = RequiredInteger(section, "sectionid"), Title = RequiredString(section, "title"),
                    BackgroundId = RequiredInteger(section, "bg_pictid"), IconId = RequiredInteger(section, "icon_pictid"),
                    Locked = RequiredInteger(section, "is_lock"), Unlock = (JObject)section["unlock"]?.DeepClone(),
                    Groups = entries.AsReadOnly(), IsReadingOnly = !hasBattle && hasStory
                });
            }
            return result.AsReadOnly();
        }

        // Reuse the solo difficulty projection while retaining the named fields needed by the main-quest UI.
        private static CnMainQuestGroup ParseMainQuestGroup(JToken value)
        {
            if (!(value is JObject group) || !(group["bosses"] is JArray bosses) || !(group["stories"] is JArray stories))
                throw new FormatException("主线任务分组格式无效。");
            long id = RequiredInteger(group, "boss_groupid");
            long stageType = RequiredInteger(group, "stage_type");
            string name = RequiredString(group, "name");
            var difficulties = new List<CnQuest>(bosses.Count);
            foreach (JToken boss in bosses)
                difficulties.Add(ParseQuestDifficulty(boss, id, name, stageType, "主线任务", true));
            return new CnMainQuestGroup {
                Id = id, Name = name, PortraitId = RequiredInteger(group, "pictid"),
                Completed = OptionalNonNegativeInteger(group, "main_quest_achievement_num"),
                Total = OptionalNonNegativeInteger(group, "main_quest_achievement_max"),
                Difficulties = difficulties.AsReadOnly(), Stories = (JArray)stories.DeepClone()
            };
        }

        internal const long CardExpansionAmount = 5;
        internal const long CardExpansionPrice = 40;

        // The PC capacity dialog uses the first Card option; the ceiling is base 100 plus the server allowance.
        internal static bool TryQuoteCardExpansion(CnHomeState home, out long capacity, out long balance)
        {
            capacity = home?.CardCapacity ?? 0;
            balance = 0;
            if (capacity <= 0 || !(home.Wire?["user"] is JObject user)) return false;
            long? limit = OptionalNonNegativeInteger(user, "card_extend_limit");
            long? paid = OptionalNonNegativeInteger(user, "coin");
            long? free = OptionalNonNegativeInteger(user, "coin_free");
            if (!limit.HasValue || limit.Value > Int64.MaxValue - 100 || capacity > limit.Value + 100 - CardExpansionAmount ||
                !paid.HasValue || !free.HasValue || paid.Value > Int64.MaxValue - free.Value) return false;
            balance = paid.Value + free.Value;
            return true;
        }

        // Type 2, option 0 is the exact PC request for expansion opened from a full card inventory.
        internal static string CreateCardExpansionRequest(string session)
        {
            return CreateSessionRequest(session, new JObject { { "type", 2 }, { "param", 0 } });
        }

        // The server requires exactly one field per mission request; extra keys are rejected as 400.
        internal static string CreateMissionShowRequest(string session, bool history)
        {
            return CreateSessionRequest(session, new JObject { { "is_reward", history ? 1 : 0 } });
        }

        internal static string CreateMissionRewardRequest(string session, IReadOnlyList<long> missionIds)
        {
            if (missionIds == null || missionIds.Count == 0 || missionIds.Count > 20)
                throw new ArgumentException("请选择1–20个可领取任务。", "missionIds");
            var ids = new JArray();
            var seen = new HashSet<long>();
            foreach (long id in missionIds)
            {
                if (id <= 0 || !seen.Add(id)) throw new ArgumentException("任务编号无效。", "missionIds");
                ids.Add(id);
            }
            return CreateSessionRequest(session, new JObject { { "missionids", ids } });
        }

        internal static string CreateMissionUrlOpenRequest(string session, string openUrl)
        {
            if (String.IsNullOrWhiteSpace(openUrl)) throw new ArgumentException("任务缺少跳转目标。", "openUrl");
            return CreateSessionRequest(session, new JObject { { "open_url", openUrl } });
        }

        // Validate the receipt before applying the inventory and wallet fields from the authoritative response.
        internal static long ApplyCardExpansion(CnHomeState home, long previousCapacity, string response)
        {
            if (!(ParseEnvelope(response).Payload is JObject method) || RequiredInteger(method, "type") != 2 ||
                !(method["user"] is JObject user) || RequiredInteger(user, "userid") != home.UserId ||
                !(home.Wire["user"] is JObject previous))
                throw new FormatException("扩容回包与当前角色不一致。");

            long maximum = RequiredInteger(user, "card_max");
            long count = RequiredInteger(user, "card_num");
            long coin = RequiredInteger(user, "coin");
            long free = RequiredInteger(user, "coin_free");
            if (maximum < previousCapacity || maximum - previousCapacity < CardExpansionAmount || count < 0 ||
                coin < 0 || free < 0 || coin > Int64.MaxValue - free)
                throw new FormatException("服务器未返回有效的扩容结果。");

            home.CardCapacity = maximum;
            home.CardCount = count;
            previous["card_max"] = maximum;
            previous["card_num"] = count;
            previous["coin"] = coin;
            previous["coin_free"] = free;
            return maximum;
        }

        // TeamBattlePastBossShow has its own group and difficulty fields. Preserve publication order and account clear state.
        public static List<CnPastQuestGroup> ParsePastQuestGroups(string content)
        {
            JObject payload = ParseEnvelope(content).Payload as JObject;
            if (!(payload?["0"] is JArray groups)) throw new FormatException("往期副本响应缺少目录。");

            var result = new List<CnPastQuestGroup>();
            var seen = new HashSet<long>();
            foreach (JToken token in groups)
            {
                if (!(token is JObject group) || !(group["13"] is JArray bosses) || bosses.Count == 0)
                    throw new FormatException("往期副本分组格式无效。");

                long id = RequiredInteger(group, "0");
                long period = RequiredInteger(group, "5");
                if (id <= 0 || period <= 0 || !seen.Add(id)) throw new FormatException("往期副本分组编号或期数无效。");
                string name = RequiredString(group, "4");
                var difficulties = new List<CnQuest>(bosses.Count);
                long stageType = OptionalNonNegativeInteger(group, "1") ?? 0;
                foreach (JToken boss in bosses)
                    difficulties.Add(ParseQuestDifficulty(boss, id, name, stageType, "往期副本"));

                int[] rewardCards = ReadPastQuestCards(group["7"]);
                int[] evolutionCards = ReadPastQuestCards(group["8"]);
                int? rewardCard = rewardCards.Length == 0 ? (int?)null : rewardCards[0];
                result.Add(new CnPastQuestGroup
                {
                    Name = name, Period = period, PeriodName = RequiredString(group, "6"),
                    BossType = OptionalNonNegativeInteger(group, "3") ?? 0,
                    RewardCardId = Math.Max(0, rewardCard.GetValueOrDefault()), Difficulties = difficulties,
                    // PC tests the sign bit of cards[0] and only checks evo_cards inside the nonempty cards branch.
                    SearchCardId = rewardCard & Int32.MaxValue,
                    HasCardReward = rewardCard.HasValue && rewardCard.Value >= 0,
                    CanKasirie = rewardCard.HasValue && evolutionCards.Length > 0 && evolutionCards[0] != 0,
                    EvolutionCardIds = OrderPastQuestEvolutionCards(evolutionCards)
                });
            }
            return result;
        }

        // Validate every signed Int32 on the wire. The first value can carry a filter sentinel.
        private static int[] ReadPastQuestCards(JToken field)
        {
            if (field == null || field.Type == JTokenType.Null) return Array.Empty<int>();
            if (!(field is JArray cards)) throw new FormatException("往期副本奖励卡列表无效。");
            var result = new int[cards.Count];
            for (int index = 0; index < cards.Count; index++)
            {
                if (!(cards[index] is JValue value) || value.Type != JTokenType.Integer ||
                    !(value.Value is long id) || id < int.MinValue || id > int.MaxValue)
                    throw new FormatException("往期副本奖励卡编号无效。");
                result[index] = (int)id;
            }
            return result;
        }

        // The original material window lists negative entries first and skips zero. Keep order within each sign.
        private static IReadOnlyList<int> OrderPastQuestEvolutionCards(int[] cards)
        {
            var ordered = new List<int>(cards.Length);
            foreach (int card in cards)
                if (card < 0) ordered.Add(card);
            foreach (int card in cards)
                if (card > 0) ordered.Add(card);
            return ordered;
        }

        // Preserve publication order and evaluate the first-clear reward from the current account's difficulty states.
        internal static IReadOnlyList<CnPastQuestGroup> FilterPastQuestGroups(IReadOnlyList<CnPastQuestGroup> groups, CnPastQuestFilter filter)
        {            switch (filter)
            {
                case CnPastQuestFilter.All: return groups;
                case CnPastQuestFilter.HasCrystalReward: return SelectPastQuestGroups(groups, group => group.Difficulties.Exists(quest => quest.State != 2));
                case CnPastQuestFilter.HasCardReward: return SelectPastQuestGroups(groups, group => group.HasCardReward);
                case CnPastQuestFilter.CanKasirie: return SelectPastQuestGroups(groups, group => group.CanKasirie);
                default: throw new ArgumentOutOfRangeException(nameof(filter));
            }
        }

        // /MissionShow answers with one list state at a time: 0 for rows still in progress, 1 for received rows.
        public static List<CnMission> ParseMissions(string content)
        {
            JObject payload = ParseEnvelope(content).Payload as JObject;
            if (!(payload?["missions"] is JArray rows)) throw new FormatException("每日任务响应缺少任务列表。");
            return ReadMissions(rows);
        }

        // /MissionURLOpen echoes the rows whose navigation state changed.
        public static List<CnMission> ParseMissionUrlOpen(string content)
        {
            JObject payload = ParseEnvelope(content).Payload as JObject;
            if (!(payload?["upd_missions"] is JArray rows)) throw new FormatException("任务跳转响应缺少任务列表。");
            return ReadMissions(rows);
        }

        // /MissionReward answers with the rows it accepted plus the caller's remaining claimable list.
        public static CnMissionReward ParseMissionReward(string content)
        {
            JObject payload = ParseEnvelope(content).Payload as JObject;
            if (!(payload?["reward_missions"] is JArray claimed) || !(payload?["receive_missions"] is JArray remaining))
                throw new FormatException("任务奖励响应缺少领取结果。");
            return new CnMissionReward { Claimed = ReadMissions(claimed), Remaining = ReadMissions(remaining) };
        }

        // The original list item reads tab, state, progress and the challenge URL from these fields only.
        private static List<CnMission> ReadMissions(JArray rows)
        {
            var result = new List<CnMission>(rows.Count);
            var seen = new HashSet<long>();
            foreach (JToken token in rows)
            {
                if (!(token is JObject row)) throw new FormatException("每日任务条目格式无效。");
                long id = RequiredInteger(row, "missionid");
                long tab = RequiredInteger(row, "tab_type");
                long state = RequiredInteger(row, "state");
                if (id <= 0 || !seen.Add(id)) throw new FormatException("每日任务编号无效。");
                if (tab < 0 || tab > 3 || state < 0 || state > 2) throw new FormatException("每日任务页签或状态无效。");
                result.Add(new CnMission
                {
                    Id = id, TabType = tab, State = (int)state,
                    ViewPriority = OptionalNonNegativeInteger(row, "view_prio") ?? 0,
                    Title = RequiredString(row, "title"),
                    Description = OptionalString(row, "description") ?? "",
                    Rewards = row["rewards"] is JArray rewards ? (JArray)rewards.DeepClone() : new JArray(),
                    ProgressShowType = OptionalNonNegativeInteger(row, "progress_show_type") ?? 0,
                    ProgressNow = OptionalNonNegativeInteger(row, "progress_now") ?? 0,
                    ProgressMax = OptionalNonNegativeInteger(row, "progress_max") ?? 0,
                    ClearLimitTime = OptionalNonNegativeInteger(row, "clear_limit_time") ?? 0,
                    OpenUrl = OptionalString(row, "open_url") ?? ""
                });
            }
            return result;
        }

        // Match the PC archive search on period and on the first card's native attribute and role.
        internal static List<CnPastQuestGroup> SearchPastQuestGroups(IReadOnlyList<CnPastQuestGroup> groups, JObject cardTraits,
            string period, int attribute, int role)
        {
            return SelectPastQuestGroups(groups, group =>
            {
                if (!group.SearchCardId.HasValue || (!String.IsNullOrEmpty(period) && group.PeriodName != period)) return false;
                if (attribute < 0 && role < 0) return true;
                int? traits = (int?)cardTraits[group.SearchCardId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)];
                return traits.HasValue && (attribute < 0 || traits.Value / 8 == attribute) &&
                    (role < 0 || traits.Value % 8 == role);
            });
        }

        // Keep the source catalog intact when changing tabs.
        private static List<CnPastQuestGroup> SelectPastQuestGroups(IReadOnlyList<CnPastQuestGroup> groups, Predicate<CnPastQuestGroup> matches)
        {
            var result = new List<CnPastQuestGroup>();
            foreach (CnPastQuestGroup group in groups)
                if (matches(group)) result.Add(group);
            return result;
        }

        // Solo, historical and main-quest difficulties carry the same battle flags and account state.
        private static CnQuest ParseQuestDifficulty(JToken item, long groupId, string groupName, long stageType, string category,
            bool namedFields = false)
        {
            if (!(item is JObject boss)) throw new FormatException("关卡格式无效。");
            return new CnQuest {
                GroupId = groupId, GroupName = groupName, BossId = RequiredInteger(boss, namedFields ? "bossid" : "0"),
                Difficulty = FieldString(boss, namedFields ? "difficulty" : "4"),
                BpCost = RequiredInteger(boss, namedFields ? "bp_use" : "5"),
                // Field 9 / pictid is the boss picture for every directory category.
                PreviewPictureId = OptionalNonNegativeInteger(boss, namedFields ? "pictid" : "9") ?? 0,
                StageType = stageType,
                State = RequiredInteger(boss, namedFields ? "state" : "10"),
                Locked = RequiredInteger(boss, namedFields ? "is_lock" : "26"),
                Category = category, EntryRules = new CnSoloEntryRules(stageType, boss, namedFields),
                Wire = (JObject)boss.DeepClone()
            };
        }

        public static string CreateSoloBattleStartRequest(string sessionKey, long bossId, int arthurType, int deckIndex, JArray partnerDecks)
        {
            return CreateSoloBattleStartRequest(sessionKey, bossId, arthurType, deckIndex, partnerDecks, 0, null);
        }

        internal static string CreateSoloBattleStartRequest(string sessionKey, long bossId, int arthurType, int deckIndex,
            JArray partnerDecks, long admissionTicket, string preparedDigest)
        {
            JObject payload = SoloBattleSelectionPayload(bossId, arthurType, deckIndex, partnerDecks);
            if (admissionTicket > 0) payload["admission_ticket"] = admissionTicket;
            if (preparedDigest != null) payload["prepared_sha256"] = preparedDigest;
            return CreateSessionRequest(sessionKey, payload);
        }

        // Preserve the recovery request and its resource version. The path scopes it to the account and connection.
        internal static string SaveSoloBattleSelection(CnSoloBattleSelection selection, string contentId)
        {
            JObject payload = SoloBattleSelectionPayload(selection.BossId, selection.ArthurType, selection.DeckIndex, selection.Partners);
            if (selection.AdmissionTicket > 0) payload["admission_ticket"] = selection.AdmissionTicket;
            if (contentId != null)
            {
                if (!IsSha256(contentId)) throw new FormatException("战斗资源版本无效。");
                payload["content_id"] = contentId;
            }
            return payload.ToString(Formatting.None);
        }

        // Validate the journal independently of current card inventory, stage rules and session.
        internal static CnSoloBattleSelection LoadSoloBattleSelection(string text, long userId)
        {
            JObject saved;
            try { saved = JObject.Parse(text, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error }); }
            catch (JsonException error) { throw new FormatException("本地战斗编队记录格式无效。", error); }
            JToken content = saved["content_id"];
            JToken ticket = saved["admission_ticket"];
            string contentId = content != null && content.Type == JTokenType.String ? (string)content : null;
            long admissionTicket = ticket == null ? 0 : RequiredInteger(saved, "admission_ticket");
            if (saved.Count != 4 + (content == null ? 0 : 1) + (ticket == null ? 0 : 1) || userId < 1 ||
                (content != null && !IsSha256(contentId)) || (ticket != null && (admissionTicket <= 0 || contentId == null)))
                throw new FormatException("本地战斗编队记录不完整。");
            long bossId = RequiredInteger(saved, "bossid");
            int role = UserInt(saved, "deck_arthur_type"), index = UserInt(saved, "deck_arthur_type_idx");
            var payload = SoloBattleSelectionPayload(bossId, role, index, saved["partner_deck_selects"] as JArray);
            return new CnSoloBattleSelection(userId, bossId, role, index, (JArray)payload["partner_deck_selects"]) {
                ContentId = contentId, AdmissionTicket = admissionTicket
            };
        }

        // Keep on-disk and transport copies in the same validated order and wire shape.
        private static JObject SoloBattleSelectionPayload(long bossId, int arthurType, int deckIndex, JArray partnerDecks)
        {
            if (bossId < 1 || arthurType < 1 || arthurType > 5 || deckIndex < 0 || deckIndex > 127 || partnerDecks == null || partnerDecks.Count > 3)
                throw new ArgumentException("Invalid solo battle selection");
            var partners = new JArray();
            foreach (JToken item in partnerDecks)
            {
                JObject partner = item as JObject;
                if (partner == null || partner.Count != 3 || RequiredInteger(partner, "userid") < 1 ||
                    RequiredInteger(partner, "arthur_type") < 1 || RequiredInteger(partner, "arthur_type") > 4 ||
                    RequiredInteger(partner, "deck_idx") < 0 || RequiredInteger(partner, "deck_idx") > 127)
                    throw new ArgumentException("Invalid partner deck selection");
                partners.Add(partner.DeepClone());
            }
            return new JObject { { "bossid", bossId }, { "deck_arthur_type", arthurType },
                { "deck_arthur_type_idx", deckIndex }, { "partner_deck_selects", partners } };
        }

        public static List<CnSoloPartner> ParseSoloPartners(string content)
        {
            JObject payload = ParseEnvelope(content).Payload as JObject;
            JArray groups = payload == null ? null : payload["arthurs"] as JArray;
            if (groups == null) throw new FormatException("Missing partner groups");
            var result = new List<CnSoloPartner>();
            foreach (JToken item in groups)
            {
                JObject group = item as JObject;
                JArray partners = group == null ? null : group["partners"] as JArray;
                if (partners == null) throw new FormatException("Invalid partner group");
                long role = RequiredInteger(group, "arthur_type");
                if (role < 1 || role > 4) throw new FormatException("Invalid partner profession");
                foreach (JToken token in partners)
                {
                    JObject partner = token as JObject;
                    if (partner == null || RequiredInteger(partner, "arthur_type") != role) throw new FormatException("Partner profession differs from group");
                    long id = RequiredInteger(partner, "userid"), level = RequiredInteger(partner, "lv"), rental = RequiredInteger(partner, "rental_idx");
                    if (id < 1 || level < 0 || rental < 0 || rental > 127) throw new FormatException("Invalid partner identity or deck");
                    result.Add(new CnSoloPartner { UserId = id, ArthurType = role, Name = RequiredString(partner, "name"), Level = level, RentalIndex = rental, Wire = (JObject)partner.DeepClone() });
                }
            }
            return result;
        }

        // The account identity comes from the session. This request only carries the exact deck key.
        public static string CreateSoloPlayerLoadoutRequest(string sessionKey, CnDeck deck)
        {
            if (deck == null || deck.ArthurType < 1 || deck.ArthurType > 5 || deck.Index < 0 || deck.Index > 127)
                throw new ArgumentException("请选择有效的我方卡组。");
            return CreateSessionRequest(sessionKey, new JObject {
                { "deck_arthur_type", deck.ArthurType }, { "deck_arthur_type_idx", deck.Index }
            });
        }

        // Fail closed when the service returns a different owner, role, deck index or malformed battle slots.
        public static CnSoloPlayerLoadout ParseSoloPlayerLoadout(string content, long userId, CnDeck selected)
        {
            JObject payload = ParseEnvelope(content).Payload as JObject;
            if (selected == null) throw new ArgumentNullException("selected");
            return ReadSoloBattleLoadout(payload == null ? null : payload["player_deck"] as JObject,
                userId, selected.ArthurType, selected.Index);
        }

        // Both primary and partner battle projections must match the original account, profession and deck index.
        private static CnSoloPlayerLoadout ReadSoloBattleLoadout(JObject deck, long userId, long role, long index)
        {
            if (deck == null || userId < 1 || RequiredInteger(deck, "userid") != userId ||
                RequiredInteger(deck, "arthur_type") != role || RequiredInteger(deck, "rental_idx") != index)
                throw new FormatException("服务器返回的战斗卡组与当前账号或所选卡组不一致。");
            long hp = UserInt(deck, "hp"), job = UserInt(deck, "job_type");
            if (hp == 0 || job < 1 || job > 5) throw new FormatException("我方战斗参数无效。");
            UserInt(deck, "atkp");
            UserInt(deck, "intp");
            UserInt(deck, "mndp");
            RequiredInteger(deck, "leader_card_idx");
            JArray main = ReadBattleLoadoutSlots(deck, "deck", 10, 10);
            JArray support = ReadBattleLoadoutSlots(deck, "support_deck", 0, 10);
            if (UserInt(deck, "support_card_unlock_slot_num") > support.Count) throw new FormatException("我方支援卡槽位无效。");
            ValidateBattleLoadoutSlots(main, "cardid", true);
            ValidateBattleLoadoutSlots(support, "cardid", false);
            ValidateBattleLoadoutSlots(ReadBattleLoadoutSlots(deck, "sphrs", 3, 3), "sphrid", false);
            ValidateBattleLoadoutSlots(ReadBattleLoadoutSlots(deck, "buddys", 5, 5), "buddyid", false);
            return new CnSoloPlayerLoadout { UserId = userId, ArthurType = role, Index = index, Health = hp,
                Wire = (JObject)deck.DeepClone() };
        }

        // Check the actual CN slot vector lengths before accessing their entries.
        private static JArray ReadBattleLoadoutSlots(JObject deck, string field, int minimum, int maximum)
        {
            var slots = deck[field] as JArray;
            if (slots == null || slots.Count < minimum || slots.Count > maximum)
                throw new FormatException("我方战斗卡组槽位无效：" + field);
            return slots;
        }

        // A zero ID is valid only in optional equipment slots. Real slots must have an instance level.
        private static void ValidateBattleLoadoutSlots(JArray slots, string field, bool required)
        {
            foreach (JToken token in slots)
            {
                var slot = token as JObject;
                if (slot == null) throw new FormatException("我方战斗卡组槽位格式无效。");
                int id = UserInt(slot, field), level = UserInt(slot, "lv");
                if ((id == 0 && (required || level != 0)) || (id != 0 && level == 0))
                    throw new FormatException("我方战斗卡组的装备编号或等级无效。");
                if (field != "cardid") continue;
                UserInt(slot, "love");
                if (UserInt(slot, "fame") > 100 || !(slot["skill_lv"] is JArray) && (slot["skill_lv"] == null || slot["skill_lv"].Type != JTokenType.Null))
                    throw new FormatException("我方战斗卡牌的名声或技能等级无效。");
                var skills = slot["skill_lv"] as JArray;
                if (skills != null && skills.Count > 6) throw new FormatException("我方战斗卡牌的技能等级超出范围。");
                if (skills != null)
                    foreach (JToken skill in skills)
                        if (skill.Type != JTokenType.Integer || (long)skill < 0 || (long)skill > Int32.MaxValue)
                            throw new FormatException("我方战斗卡牌的技能等级无效。");
            }
        }

        // Decode archived original responses and their enemy wave identities.
        public static CnSoloBattleStart ParseSoloBattleStart(string content)
        {
            return ReadSoloBattleStart(ParseEnvelope(content).Payload as JObject);
        }

        internal static CnSoloBattleReport LoadSoloBattleReport(JObject payload, long userId)
        {
            long boss = RequiredInteger(payload, "bossid"), progress = RequiredInteger(payload, "progress"),
                clear = RequiredInteger(payload, "is_clear");
            var logs = payload["input_cmd"] as JArray;
            var bits = payload["enemy_dead_bit"] as JArray;
            if (payload.Count != 5 || boss <= 0 || logs == null || bits == null || logs.Count != bits.Count ||
                logs.Count > 64 || progress < 1 || progress > logs.Count || clear < 0 || clear > 1 ||
                (clear == 1 && progress != logs.Count))
                throw new FormatException("本地战斗结算记录格式无效。");
            for (int i = 0; i < logs.Count; i++)
            {
                if (logs[i].Type != JTokenType.String || bits[i].Type != JTokenType.Integer ||
                    (long)bits[i] < 0 || (long)bits[i] > 127 || (i >= progress && ((string)logs[i] != "" || (long)bits[i] != 0)))
                    throw new FormatException("本地战斗波次结果格式无效。");
            }
            return new CnSoloBattleReport(userId, payload);
        }

        public static CnSoloBattleReceipt ParseSoloBattleReceipt(string content, CnSoloBattleReport report)
        {
            if (report == null) throw new ArgumentNullException("report");
            JObject payload;
            try { payload = ParseEnvelope(content).Payload as JObject; }
            catch (CnProtocolException error)
            {
                if (error.Code != -3207) throw;
                return new CnSoloBattleReceipt(new JObject { { "rejection", error.Message } });
            }
            long clear = RequiredInteger(payload, "is_clear");
            var user = payload["user"] as JObject;
            if (clear != (report.Cleared ? 1 : 0) || RequiredInteger(user, "userid") != report.UserId)
                throw new FormatException("结算回执与本次战斗或角色不一致。");
            var rewards = new JArray();
            foreach (string key in SoloRewardSources)
            {
                JToken entries = payload[key];
                if (entries == null && !report.Cleared) continue; // The server can acknowledge an already absent defeat.
                if (!(entries is JArray)) throw new FormatException("结算回执缺少有效的奖励列表。");
                foreach (JToken entry in entries)
                {
                    var row = entry as JObject;
                    if (key == "fame_rewards" && row != null) row = row["result_reward"] as JObject;
                    var reward = row == null ? null : row["reward"] as JObject;
                    rewards.Add(new JObject {
                        { "type", RequiredInteger(reward, "type") }, { "num", RequiredInteger(reward, "num") },
                        { "reward_typeid", RequiredInteger(reward, "reward_typeid") }, { "source", key }
                    });
                }
            }
            return LoadSoloBattleReceipt(new JObject {
                { "is_clear", clear }, { "bp", RequiredInteger(user, "bp") },
                { "bp_max", RequiredInteger(user, "bp_max") }, { "rewards", rewards }
            });
        }

        internal static CnSoloBattleReceipt LoadSoloBattleReceipt(JObject payload)
        {
            JToken rejection = payload["rejection"];
            if (payload.Count == 1 && rejection != null && rejection.Type == JTokenType.String &&
                !String.IsNullOrWhiteSpace((string)rejection))
                return new CnSoloBattleReceipt(payload);
            long clear = RequiredInteger(payload, "is_clear");
            var rewards = payload["rewards"] as JArray;
            if (payload.Count != 4 || clear < 0 || clear > 1 || RequiredInteger(payload, "bp") < 0 ||
                RequiredInteger(payload, "bp_max") < 0 || rewards == null)
                throw new FormatException("本地战斗结算回执格式无效。");
            foreach (JToken entry in rewards)
            {
                var reward = entry as JObject;
                if (RequiredInteger(reward, "type") < 0 || RequiredInteger(reward, "num") < 1 ||
                    RequiredInteger(reward, "reward_typeid") < 0)
                    throw new FormatException("结算回执包含无效的奖励。");
                // Older on-disk receipts have no source field.
                JToken source = reward["source"];
                if (source != null && (source.Type != JTokenType.String ||
                    Array.IndexOf(SoloRewardSources, (string)source) < 0))
                    throw new FormatException("结算回执包含无效的奖励来源。");
            }
            return new CnSoloBattleReceipt(payload);
        }

        // Both live start and recovery must return the original party and the accepted continue policy.
        public static CnSoloBattleStart ParseSoloBattleStart(string content, CnSoloBattleSelection selection)
        {
            if (selection == null) throw new ArgumentNullException("selection");
            CnSoloBattleStart opening = ParseSoloBattleStart(content);
            JObject payload = opening.Wire;
            var partners = payload["partner_deck"] as JArray;
            var continueAllowed = payload["continue_allowed"];
            if (RequiredInteger(payload, "bossid") != selection.BossId || partners == null ||
                partners.Count != selection.Partners.Count || continueAllowed == null || continueAllowed.Type != JTokenType.Boolean ||
                (selection.AdmissionTicket > 0 && RequiredInteger(payload, "admission_ticket") != selection.AdmissionTicket) ||
                opening.Seed < Int32.MinValue || opening.Seed > UInt32.MaxValue)
                throw new FormatException("战斗开场与原编队不一致。");
            opening.Player = ReadSoloBattleLoadout(payload["player_deck"] as JObject,
                selection.UserId, selection.ArthurType, selection.DeckIndex);
            for (int i = 0; i < partners.Count; i++)
            {
                var expected = (JObject)selection.Partners[i];
                ReadSoloBattleLoadout(partners[i] as JObject, RequiredInteger(expected, "userid"),
                    RequiredInteger(expected, "arthur_type"), RequiredInteger(expected, "deck_idx"));
            }
            opening.ContinueAllowed = (bool)continueAllowed;
            return opening;
        }

        public static CnSoloBattlePreparation ParseSoloBattlePreparation(string response, CnSoloBattleSelection selection)
        {
            CnSoloBattleStart opening = ParseSoloBattleStart(response, selection);
            JToken digest = opening.Wire["prepared_sha256"];
            var cost = opening.Wire["entry_cost"] as JObject;
            if (digest == null || digest.Type != JTokenType.String || !IsSha256((string)digest) || cost == null)
                throw new FormatException("服务器未返回有效的入场预检。");
            int item = UserInt(cost, "item_id"), quantity = UserInt(cost, "item_num");
            long ticket = RequiredInteger(opening.Wire, "admission_ticket");
            if (ticket < 1) throw new FormatException("服务器返回的入场凭证无效。");
            if (quantity > 0 && item == 0) throw new FormatException("服务器返回的入场道具无效。");
            var confirmed = new CnSoloBattleSelection(selection.UserId, selection.BossId,
                selection.ArthurType, selection.DeckIndex, selection.Partners) { AdmissionTicket = ticket };
            return new CnSoloBattlePreparation { Selection = confirmed, Opening = opening, Digest = (string)digest,
                BattlePointCost = UserInt(cost, "bp"), ItemId = item, ItemCost = quantity };
        }

        internal static bool IsSoloOpeningNotFound(string response)
        {
            return MatchesTransportError(response, 404, "matching solo battle opening is unavailable");
        }

        internal static bool IsSoloContinueInsufficient(string response)
        {
            return MatchesTransportError(response, 400, "insufficient crystals for team battle continue");
        }

        private static bool MatchesTransportError(string response, int code, string message)
        {
            if (String.IsNullOrEmpty(response) || response.Length > 1024) return false;
            try
            {
                var rejection = JObject.Parse(response);
                return JToken.DeepEquals(rejection["res_code"], new JValue(code)) &&
                    JToken.DeepEquals(rejection["res_str"], new JValue(message));
            }
            catch (JsonException) { return false; }
        }

        internal static (int Coin, int Free) ReadSoloContinueReceipt(string response)
        {
            var payload = ParseEnvelope(response).Payload as JObject;
            if (payload == null || UserInt(payload, "free_continue_remain") != 0)
                throw new FormatException("服务器未返回有效的续关回执。");
            return (UserInt(payload, "coin"), UserInt(payload, "coin_free"));
        }

        internal static bool IsClosedSoloAdmission(string response, CnSoloBattleSelection selection)
        {
            var payload = ParseEnvelope(response).Payload as JObject;
            if (payload == null) throw new FormatException("服务器返回的入场答复无效。");
            JToken closed = payload["admission_closed"];
            if (closed == null) return false;
            if (!JToken.DeepEquals(closed, new JValue(true)) || selection.AdmissionTicket < 1 ||
                RequiredInteger(payload, "admission_ticket") != selection.AdmissionTicket ||
                RequiredInteger(payload, "bossid") != selection.BossId)
                throw new FormatException("退出入场答复与待恢复的战斗不一致。");
            return true;
        }

        private static bool IsSha256(string value)
        {
            return value != null && Regex.IsMatch(value, @"\A[0-9a-f]{64}\z");
        }

        // Validate common fields shared by archived and current opening responses.
        private static CnSoloBattleStart ReadSoloBattleStart(JObject payload)
        {
            JArray battles = payload == null ? null : payload["battles"] as JArray;
            if (battles == null || battles.Count == 0) throw new FormatException("Battle segments are missing");
            foreach (JToken item in battles)
            {
                JObject battle = item as JObject;
                if (battle == null || RequiredInteger(battle, "enemy_partyid") < 1 || RequiredInteger(battle, "enemy_type") < 0)
                    throw new FormatException("Invalid battle segment");
            }
            long seed = RequiredInteger(payload, "seed"), startTime = RequiredInteger(payload, "start_time"), endTurn = RequiredInteger(payload, "end_turn");
            if (startTime < 1 || endTurn < 0 || endTurn > Int32.MaxValue) throw new FormatException("Invalid battle start configuration");
            return new CnSoloBattleStart { Seed = seed, StartTime = startTime, EndTurn = (int)endTurn,
                Battles = (JArray)battles.DeepClone(), Wire = (JObject)payload.DeepClone() };
        }

        // Projects the partner DTO into the 18-field native UserData layout.
        // Callers still need the corresponding cards, skills and encounter data.
        public static int[] ProjectSoloPartnerUser(CnSoloBattleStart start, int partnerIndex)
        {
            if (start == null || start.Wire == null) throw new ArgumentNullException("start");
            JArray partners = start.Wire["partner_deck"] as JArray;
            if (partners == null || partnerIndex < 0 || partnerIndex >= partners.Count) throw new ArgumentOutOfRangeException("partnerIndex");
            JObject partner = partners[partnerIndex] as JObject;
            JObject avatar = partner == null ? null : partner["avatar"] as JObject;
            JArray parts = avatar == null ? null : avatar["avatar_partsids"] as JArray;
            if (partner == null || avatar == null || parts == null || parts.Count != 7) throw new FormatException("Partner avatar is incomplete.");
            int[] result = new int[18];
            result[0] = UserInt(partner, "userid");
            result[1] = UserInt(partner, "hp"); result[2] = result[1];
            result[3] = UserInt(partner, "atkp"); result[4] = UserInt(partner, "intp"); result[5] = UserInt(partner, "mndp");
            result[6] = UserInt(partner, "job_type"); result[7] = UserInt(partner, "arthur_type");
            result[8] = UserInt(start.Wire, "cost_initial"); result[9] = UserInt(avatar, "costumeid");
            if (result[0] <= 0 || result[1] <= 0 || result[6] < 1 || result[6] > 4 || result[7] < 1 || result[7] > 4)
                throw new FormatException("Partner identity or profession is invalid.");
            for (int i = 0; i < 7; i++)
            {
                if (parts[i].Type != JTokenType.Integer || parts[i].Value<long>() < 0 || parts[i].Value<long>() > Int32.MaxValue)
                    throw new FormatException("Partner avatar part is invalid.");
                result[10+i] = (int)parts[i].Value<long>();
            }
            result[17] = UserInt(start.Wire, "hold_max");
            return result;
        }

        private static int UserInt(JObject source, string key)
        {
            long value = RequiredInteger(source, key);
            if (value < 0 || value > Int32.MaxValue) throw new FormatException("Invalid partner field: " + key);
            return (int)value;
        }

        // The server supplies instance fields, while rarity, love rate, packed
        // skills and profile must come from the matching client master tables.
        public static byte[] ProjectSoloPartnerCard(CnSoloBattleStart start, int partnerIndex, int cardIndex,
            int loveRate, int rarity, int rarityPlus, byte[] normalSkill, byte[] bonusSkill, int[] profile)
        {
            if (start == null || start.Wire == null) throw new ArgumentNullException("start");
            JArray partners = start.Wire["partner_deck"] as JArray;
            if (partners == null || partnerIndex < 0 || partnerIndex >= partners.Count) throw new ArgumentOutOfRangeException("partnerIndex");
            JObject partner = partners[partnerIndex] as JObject;
            JArray cards = partner == null ? null : partner["deck"] as JArray;
            if (cards == null || cardIndex < 0 || cardIndex >= cards.Count) throw new ArgumentOutOfRangeException("cardIndex");
            JObject card = cards[cardIndex] as JObject;
            if (card == null || normalSkill == null || normalSkill.Length != 2436 || bonusSkill == null || bonusSkill.Length != 2436 ||
                profile == null || profile.Length != 15 || loveRate < 0 || rarity < 0 || rarityPlus < 0)
                throw new ArgumentException("完整卡牌主表与技能数据是必需的。");
            if (normalSkill[0] == 0 && normalSkill[1] == 0 && normalSkill[2] == 0 && normalSkill[3] == 0 &&
                bonusSkill[0] == 0 && bonusSkill[1] == 0 && bonusSkill[2] == 0 && bonusSkill[3] == 0)
                throw new ArgumentException("卡牌技能记录缺失。");
            int id = UserInt(card, "cardid"), hp = UserInt(card, "hp"), level = UserInt(card, "lv"), fame = UserInt(card, "fame");
            if (id == 0 || level == 0) throw new FormatException("Invalid partner card identity or level.");
            byte[] result = new byte[4960];
            int[] header = { id, hp, level, fame, loveRate, rarity, rarityPlus };
            for (int i = 0; i < header.Length; i++) WriteInt32(result, i * 4, header[i]);
            Buffer.BlockCopy(normalSkill, 0, result, 28, normalSkill.Length);
            Buffer.BlockCopy(bonusSkill, 0, result, 2464, bonusSkill.Length);
            for (int i = 0; i < profile.Length; i++) WriteInt32(result, 4900 + i * 4, profile[i]);
            return result;
        }

        private static void WriteInt32(byte[] data, int offset, int value)
        {
            unchecked { data[offset] = (byte)value; data[offset+1] = (byte)(value >> 8); data[offset+2] = (byte)(value >> 16); data[offset+3] = (byte)(value >> 24); }
        }

        public static CnCardCollection ParseCardShow(string content)
        {
            JObject payload = ParseEnvelope(content).Payload as JObject;
            JArray cards = payload == null ? null : payload["1"] as JArray;
            JArray decks = payload == null ? null : payload["3"] as JArray;
            if (cards == null || decks == null) throw new FormatException("服务器未返回卡牌或卡组列表。");
            var result = new CnCardCollection { Cards = new Dictionary<long, CnCard>(), Decks = new List<CnDeck>() };
            foreach (JToken token in cards)
            {
                JObject card = token as JObject;
                if (card == null) throw new FormatException("卡牌资料格式无效。");
                long id = RequiredInteger(card, "0"), cardId = RequiredInteger(card, "1"), level = RequiredInteger(card, "2");
                if (id <= 0 || cardId <= 0 || level < 0 || result.Cards.ContainsKey(id)) throw new FormatException("卡牌身份无效或重复。");
                result.Cards.Add(id, new CnCard { UniqueId = id, CardId = cardId, Level = level, Wire = (JObject)card.DeepClone() });
            }
            foreach (JToken token in decks)
            {
                JObject deck = token as JObject;
                if (deck == null) throw new FormatException("卡组资料格式无效。");
                JToken name = deck["8"];
                if (name == null || name.Type != JTokenType.String) throw new FormatException("卡组名称无效。");
                result.Decks.Add(new CnDeck { ArthurType = RequiredInteger(deck, "0"), Index = RequiredInteger(deck, "1"), Name = name.Value<string>(),
                    Cards = IntegerArray(deck, "4"), Support = IntegerArray(deck, "5"), Spheres = IntegerArray(deck, "6"), Buddies = IntegerArray(deck, "7"), Wire = (JObject)deck.DeepClone() });
            }
            return result;
        }

        public static List<CnDeck> SelectSoloDecks(CnCardCollection collection)
        {
            if (collection == null || collection.Decks == null) throw new ArgumentException("缺少卡组资料。");
            var selected = new List<CnDeck>();
            var identities = new HashSet<string>();
            foreach (CnDeck deck in collection.Decks)
            {
                if (deck == null || deck.ArthurType < 1 || deck.ArthurType > 5 || deck.Index < 0 || deck.Index > 127 ||
                    !identities.Add(deck.ArthurType.ToString() + ":" + deck.Index.ToString()))
                    throw new FormatException("服务器卡组身份无效或重复。");
                selected.Add(deck);
            }
            return selected;
        }

        // Validate known ownership and identical card definitions before building the write.
        // Different definitions in the same family and equipment limits are validated by the service.
        public static string CreateDeckSetRequest(string sessionKey, CnDeck deck, long[] cards, IDictionary<long, CnCard> owned = null)
        {
            if (deck == null || deck.Wire == null || cards == null || cards.Length != deck.Cards.Length)
                throw new ArgumentException("卡组草稿无效。");
            var instances = new HashSet<long>();
            var definitions = new HashSet<long>();
            foreach (long card in cards)
            {
                if (card == 0) continue;
                if (card < 0) throw new ArgumentException("主卡组中有无效的卡牌。");
                if (!instances.Add(card)) throw new ArgumentException("同一张卡牌不能重复放入主卡组，请调整后再保存。");
                if (owned == null) continue;
                CnCard ownedCard;
                if (!owned.TryGetValue(card, out ownedCard)) throw new ArgumentException("主卡组中有未持有的卡牌。");
                if (!definitions.Add(ownedCard.CardId)) throw new ArgumentException("同种卡牌不能重复放入主卡组，请调整后再保存。");
            }
            JObject wire = deck.Wire;
            JObject draft = new JObject {
                { "arthur_type", RequiredInteger(wire, "0") }, { "idx", RequiredInteger(wire, "1") },
                { "job_type", RequiredInteger(wire, "2") }, { "leader_card_idx", RequiredInteger(wire, "3") },
                { "card_uniqid", new JArray(cards) }, { "support_card_uniqid", new JArray(deck.Support) },
                { "sphr_uniqid", new JArray(deck.Spheres) }, { "buddy_uniqid", new JArray(deck.Buddies) },
                { "name", deck.Name }, { "is_active", RequiredInteger(wire, "9") },
                { "is_rental", RequiredInteger(wire, "10") }, { "deck_rank", RequiredInteger(wire, "11") }
            };
            return CreateSessionRequest(sessionKey, new JObject { { "decks", new JArray(draft) } });
        }

        private static long[] IntegerArray(JObject value, string key)
        {
            JArray array = value[key] as JArray;
            if (array == null) throw new FormatException("服务器缺少卡组字段：" + key);
            var result = new long[array.Count];
            for (int i = 0; i < array.Count; i++)
            {
                if (array[i].Type != JTokenType.Integer) throw new FormatException("卡组槽位无效。");
                result[i] = array[i].Value<long>();
            }
            return result;
        }

        private static string DescribeHomeBonuses(JObject payload)
        {
            var lines = new List<string>();
            foreach (string kind in new[] { "login_bonus_beginner", "login_bonus_daily", "login_bonus_total" })
            {
                JToken raw = payload[kind];
                if (raw == null || raw.Type == JTokenType.Null) continue;
                JArray entries = raw as JArray;
                if (entries == null || entries.Count == 0 || !(entries[0] is JObject)) throw new FormatException("登录奖励格式无效：" + kind);
                JObject entry = (JObject)entries[0];
                long day = RequiredInteger(entry, "day_num");
                JToken result = entry["reward"];
                if (kind == "login_bonus_beginner")
                {
                    JArray schedule = result as JArray;
                    if (schedule == null || day < 1 || day > schedule.Count) throw new FormatException("新手奖励日期无效。");
                    result = schedule[(int)day - 1];
                }
                JObject item = result == null ? null : result["reward"] as JObject;
                if (item == null) throw new FormatException("登录奖励内容无效。");
                string label = kind == "login_bonus_beginner" ? "新手" : kind == "login_bonus_daily" ? "每日" : "累计";
                lines.Add(label + "第 " + day + " 天：类型 " + RequiredInteger(item, "type") + "，编号 " + RequiredInteger(item, "reward_typeid") + "，数量 " + RequiredInteger(item, "num"));
            }
            return String.Join("\n", lines.ToArray());
        }

        private static long RequiredInteger(JObject value, string name)
        {
            JToken token = value[name];
            if (token == null || token.Type != JTokenType.Integer) throw new FormatException("服务器缺少有效字段：" + name);
            return token.Value<long>();
        }

        private static bool SameOrigin(Uri a, Uri b)
        {
            return a.Scheme == b.Scheme && String.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase) && a.Port == b.Port;
        }

        private static JObject ParseObject(string content)
        {
            if (String.IsNullOrWhiteSpace(content)) throw new FormatException("服务器响应为空。");
            return JObject.Parse(content.TrimStart('\uFEFF'));
        }

        private static string OptionalString(JObject value, string name)
        {
            JToken token = value[name];
            return token != null && token.Type == JTokenType.String ? token.Value<string>() : null;
        }

        private static string RequiredString(JObject value, string name)
        {
            JToken token = value[name];
            if (token == null || token.Type != JTokenType.String || String.IsNullOrWhiteSpace(token.Value<string>()))
                throw new FormatException("服务器缺少字段：" + name);
            return token.Value<string>();
        }

        private static string FieldString(JObject value, string name)
        {
            JToken token = value[name];
            if (token == null || token.Type != JTokenType.String) throw new FormatException("服务器缺少文本字段：" + name);
            return token.Value<string>();
        }

        private static void CheckResult(JObject response)
        {
            JToken token = response["res_code"];
            if (token == null || token.Type != JTokenType.Integer) throw new FormatException("服务器缺少响应状态码。");
            int code = token.Value<int>();
            if (code != 0)
            {
                string message = response["res_str"] == null ? "服务器拒绝请求。" : response["res_str"].Value<string>();
                throw new CnProtocolException(code, String.IsNullOrWhiteSpace(message) ? "服务器拒绝请求。" : message);
            }
        }
    }
}
