using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace Kairisei.Recovery
{
    // The CN gacha pages use /GachaShow, /GachaPlay2, /GachaLineupShow2 and /GachaOddsShow.
    // Every gacha field is carried by its CN numeric slot; nothing is inferred that the
    // server did not send.
    public sealed class CnGacha
    {
        public long Id { get; internal set; }
        public string Name { get; internal set; }
        public string BuyMessage { get; internal set; }
        public string SubMessage { get; internal set; }
        public long CategoryNum { get; internal set; }
        public long OrderNum { get; internal set; }
        public long GroupId { get; internal set; }
        public long GachaType { get; internal set; }
        public long ArthurType { get; internal set; }
        public long PayType { get; internal set; }
        public long PayTypeId { get; internal set; }
        public long Price { get; internal set; }
        public long CardNum { get; internal set; }
        public long CardNumMax { get; internal set; }
        public long PlayCount { get; internal set; }
        public long PlayCountOneDay { get; internal set; }
        public long PlayCountMax { get; internal set; }
        public long PlayCountOneDayMax { get; internal set; }
        public long UserSelectMax { get; internal set; }
        public bool StepUpPrice { get; internal set; }
        public bool DailyFirst { get; internal set; }
        public string ImageLargeUrl { get; internal set; }
        public string ImageSmallUrl { get; internal set; }
        public string InfoUrl { get; internal set; }
        public long EndTime { get; internal set; }
        public bool OddsView { get; internal set; }
        public long StepUpCount { get; internal set; }
        public bool LastStep { get; internal set; }
        public JObject Wire { get; internal set; }

        // The original scene shows a payment icon per pay type. Only the types the
        // server actually charges are labelled.
        public string PayLabel
        {
            get
            {
                switch (PayType)
                {
                    case 2: return "友情点";
                    case 3: return "水晶";
                    case 4: return "道具";
                    case 6: return "付费水晶";
                    default: return "未知货币";
                }
            }
        }
    }

    public sealed class CnGachaGroup
    {
        public long GroupId { get; internal set; }
        public IReadOnlyList<CnGacha> Gachas { get; internal set; }
    }

    public sealed class CnGachaCategory
    {
        public long CategoryNum { get; internal set; }
        public long PictId { get; internal set; }
        public IReadOnlyList<CnGachaGroup> Groups { get; internal set; }
        // The exported atlas has no per-category artwork, so the button falls back to
        // the published category number until that atlas is restored.
        public string Label { get { return "卡池分类 " + CategoryNum.ToString(CultureInfo.InvariantCulture); } }
    }

    // Balances the gacha page prints. GachaShow and GachaPlay2 both return this block.
    public sealed class CnGachaWallet
    {
        public long Coin { get; internal set; }
        public long CoinFree { get; internal set; }
        public long FriendPoint { get; internal set; }
        public long Gold { get; internal set; }
        public JObject Wire { get; internal set; }
        public long Crystals { get { return Coin + CoinFree; } }

        internal void CopyFrom(CnGachaWallet other)
        {
            if (other == null) return;
            Coin = other.Coin;
            CoinFree = other.CoinFree;
            FriendPoint = other.FriendPoint;
            Gold = other.Gold;
            Wire = other.Wire;
        }
    }

    public sealed class CnGachaCatalog
    {
        public IReadOnlyList<CnGachaCategory> Categories { get; internal set; }
        public CnGachaWallet Wallet { get; internal set; }
        public JObject Wire { get; internal set; }

        public IEnumerable<CnGacha> All { get { return Categories.SelectMany(category => category.Groups).SelectMany(group => group.Gachas); } }

        public CnGacha Find(long gachaId)
        {
            foreach (CnGacha gacha in All) if (gacha.Id == gachaId) return gacha;
            return null;
        }
    }

    public sealed class CnGachaReward
    {
        public long Type { get; internal set; }
        public long Num { get; internal set; }
        public long RewardTypeId { get; internal set; }
        public long CardLevel { get; internal set; }
        public long CardFame { get; internal set; }
        public bool IsNew { get; internal set; }
        public JObject Wire { get; internal set; }
    }

    public sealed class CnGachaDrawResult
    {
        public IReadOnlyList<CnGachaReward> Rewards { get; internal set; }
        public IReadOnlyList<CnGachaReward> GiftDirect { get; internal set; }
        public IReadOnlyList<CnGachaReward> GiftPresent { get; internal set; }
        public CnGachaWallet Wallet { get; internal set; }
        public JObject Wire { get; internal set; }
    }

    public sealed class CnGachaLineupEntry
    {
        public CnGachaReward Prize { get; internal set; }
        public bool IsNew { get; internal set; }
    }

    public sealed class CnGachaLineup
    {
        public long GachaId { get; internal set; }
        public IReadOnlyList<CnGachaLineupEntry> Entries { get; internal set; }
        public JObject Wire { get; internal set; }
    }

    public static class CnGachaProtocol
    {
        // GACHA_SHOW_TYPE: 0 is the catalogue the navigation page opens with.
        public static string CreateShowRequest(string sessionKey)
        {
            return CnProtocol.CreateSessionRequest(sessionKey, new JObject { { "0", 0 } });
        }

        // GachaPlay2 takes gachaid, pay_type, gacha_hash, select_lineup_list and popupid.
        // pay_type must repeat the published gacha's own payment type.
        public static string CreatePlayRequest(string sessionKey, CnGacha gacha, string gachaHash,
            IEnumerable<CnGachaReward> selectLineup, long popupId)
        {
            if (gacha == null) throw new ArgumentException("缺少卡池。", "gacha");
            if (String.IsNullOrEmpty(gachaHash)) throw new ArgumentException("缺少抽取校验串。", "gachaHash");
            var lineup = new JArray();
            if (selectLineup != null)
                foreach (CnGachaReward reward in selectLineup)
                {
                    if (reward == null) continue;
                    lineup.Add(new JArray { reward.Type, reward.Num, reward.RewardTypeId,
                        reward.CardLevel, reward.CardFame, 0, new JArray() });
                }
            return CnProtocol.CreateSessionRequest(sessionKey, new JObject {
                { "0", gacha.Id }, { "1", gacha.PayType }, { "2", gachaHash },
                { "3", lineup }, { "4", popupId }
            });
        }

        public static string CreateLineupRequest(string sessionKey, long gachaId, long popupId)
        {
            if (gachaId < 1) throw new ArgumentException("卡池编号无效。", "gachaId");
            return CnProtocol.CreateSessionRequest(sessionKey, new JObject {
                { "gachaids", new JArray(gachaId) }, { "popupid", popupId }
            });
        }

        public static string CreateOddsRequest(string sessionKey, long gachaId, long popupId)
        {
            if (gachaId < 1) throw new ArgumentException("卡池编号无效。", "gachaId");
            return CnProtocol.CreateSessionRequest(sessionKey, new JObject {
                { "gachaid", gachaId }, { "popupid", popupId }
            });
        }

        public static CnGachaCatalog ParseShow(string content)
        {
            JObject payload = Payload(content, "扭蛋");
            var gachas = new List<CnGacha>();
            if (payload["1"] is JArray rows)
                foreach (JToken row in rows)
                    if (row is JObject wire) gachas.Add(ParseGacha(wire));
            var pictures = new Dictionary<long, long>();
            if (payload["0"] is JArray categoryRows)
                foreach (JToken row in categoryRows)
                {
                    if (!(row is JObject wire)) continue;
                    long number = NonNegative(wire, "0");
                    if (number <= 0 || pictures.ContainsKey(number)) continue;
                    pictures[number] = NonNegative(wire, "1");
                }
            var categories = new List<CnGachaCategory>();
            foreach (IGrouping<long, CnGacha> byCategory in gachas.GroupBy(gacha => gacha.CategoryNum))
            {
                var groups = new List<CnGachaGroup>();
                foreach (IGrouping<long, CnGacha> group in byCategory.GroupBy(gacha => gacha.GroupId)
                    .OrderBy(group => group.Min(gacha => gacha.OrderNum)))
                    groups.Add(new CnGachaGroup {
                        GroupId = group.Key,
                        Gachas = group.OrderBy(gacha => gacha.OrderNum).ThenBy(gacha => gacha.CardNum).ToList()
                    });
                long pictId;
                categories.Add(new CnGachaCategory {
                    CategoryNum = byCategory.Key, PictId = pictures.TryGetValue(byCategory.Key, out pictId) ? pictId : 0,
                    Groups = groups
                });
            }
            categories.Sort((left, right) => left.CategoryNum.CompareTo(right.CategoryNum));
            return new CnGachaCatalog {
                Categories = categories, Wallet = ParseWallet(payload["3"]), Wire = (JObject)payload.DeepClone()
            };
        }

        public static CnGachaDrawResult ParsePlay(string content)
        {
            JObject payload = Payload(content, "扭蛋");
            return new CnGachaDrawResult {
                Rewards = ParseRewards(payload["10"]),
                GiftDirect = ParseRewardList(payload["8"]),
                GiftPresent = ParseRewardList(payload["9"]),
                Wallet = ParseWallet(payload["5"]),
                Wire = (JObject)payload.DeepClone()
            };
        }

        public static CnGachaLineup ParseLineup(string content)
        {
            JObject payload = Payload(content, "扭蛋");
            long gachaId = 0;
            var entries = new List<CnGachaLineupEntry>();
            if (payload["gachas"] is JArray gachas && gachas.Count > 0 && gachas[0] is JObject first)
            {
                gachaId = NonNegative(first, "gachaid");
                if (first["gacha_lineup_list"] is JArray list)
                    foreach (JToken row in list)
                        if (row is JObject wire && wire["prize"] is JObject prize)
                            entries.Add(new CnGachaLineupEntry {
                                Prize = ParseReward(prize), IsNew = NonNegative(wire, "is_new") > 0
                            });
            }
            return new CnGachaLineup {
                GachaId = gachaId, Entries = entries, Wire = (JObject)payload.DeepClone()
            };
        }

        // GachaOddsShow returns the published odds message plus one block per lineup stage.
        public static string ParseOdds(string content)
        {
            JObject payload = Payload(content, "扭蛋");
            var lines = new List<string>();
            string message = Text(payload, "odds_msg");
            if (!String.IsNullOrEmpty(message)) lines.Add(message);
            if (payload["lineup_infos"] is JArray infos)
                foreach (JToken row in infos)
                {
                    if (!(row is JObject wire)) continue;
                    string name = Text(wire, "lineup_name");
                    long selectNum = NonNegative(wire, "select_num");
                    lines.Add(name + "（抽取 " + selectNum.ToString(CultureInfo.InvariantCulture) + " 张）");
                }
            return String.Join("\n", lines.ToArray());
        }

        private static CnGacha ParseGacha(JObject wire)
        {
            long id = NonNegative(wire, "0");
            if (id <= 0) throw new FormatException("卡池缺少有效编号。");
            return new CnGacha {
                Id = id, Name = Text(wire, "1"), BuyMessage = Text(wire, "2"), SubMessage = Text(wire, "3"),
                CategoryNum = NonNegative(wire, "4"), OrderNum = NonNegative(wire, "5"), GroupId = NonNegative(wire, "6"),
                GachaType = NonNegative(wire, "7"), ArthurType = NonNegative(wire, "8"),
                PayType = NonNegative(wire, "9"), PayTypeId = NonNegative(wire, "10"), Price = NonNegative(wire, "11"),
                CardNum = NonNegative(wire, "12"), CardNumMax = NonNegative(wire, "13"),
                PlayCount = NonNegative(wire, "14"), PlayCountOneDay = NonNegative(wire, "16"),
                PlayCountMax = NonNegative(wire, "17"), PlayCountOneDayMax = NonNegative(wire, "18"),
                UserSelectMax = NonNegative(wire, "19"), StepUpPrice = NonNegative(wire, "20") > 0,
                DailyFirst = NonNegative(wire, "21") > 0,
                ImageLargeUrl = Text(wire, "22"), ImageSmallUrl = Text(wire, "23"), InfoUrl = Text(wire, "24"),
                EndTime = NonNegative(wire, "25"), OddsView = NonNegative(wire, "29") > 0,
                StepUpCount = NonNegative(wire, "30"), LastStep = NonNegative(wire, "31") > 0,
                Wire = (JObject)wire.DeepClone()
            };
        }

        private static IReadOnlyList<CnGachaReward> ParseRewards(JToken token)
        {
            var result = new List<CnGachaReward>();
            if (!(token is JArray rows)) return result;
            foreach (JToken row in rows)
            {
                if (!(row is JObject wire) || !(wire["0"] is JObject prize)) continue;
                CnGachaReward reward = ParseReward(prize);
                reward.IsNew = NonNegative(wire, "2") > 0;
                result.Add(reward);
            }
            return result;
        }

        private static IReadOnlyList<CnGachaReward> ParseRewardList(JToken token)
        {
            var result = new List<CnGachaReward>();
            if (!(token is JArray rows)) return result;
            foreach (JToken row in rows)
                if (row is JObject wire) result.Add(ParseReward(wire));
            return result;
        }

        private static CnGachaReward ParseReward(JObject wire)
        {
            return new CnGachaReward {
                Type = NonNegative(wire, "0"), Num = NonNegative(wire, "1"), RewardTypeId = NonNegative(wire, "2"),
                CardLevel = NonNegative(wire, "3"), CardFame = NonNegative(wire, "4"),
                Wire = (JObject)wire.DeepClone()
            };
        }

        private static CnGachaWallet ParseWallet(JToken token)
        {
            if (!(token is JObject wire)) return new CnGachaWallet();
            return new CnGachaWallet {
                Coin = NonNegative(wire, "35"), CoinFree = NonNegative(wire, "36"),
                FriendPoint = NonNegative(wire, "34"), Gold = NonNegative(wire, "33"),
                Wire = (JObject)wire.DeepClone()
            };
        }

        private static JObject Payload(string content, string label)
        {
            JObject payload = CnProtocol.ParseEnvelope(content).Payload as JObject;
            if (payload == null) throw new FormatException(label + "响应格式无效。");
            return payload;
        }

        private static long NonNegative(JObject value, string key)
        {
            JToken token = value?[key];
            if (token == null || token.Type == JTokenType.Null) return 0;
            if (token.Type != JTokenType.Integer) throw new FormatException("扭蛋字段无效：" + key);
            long number = token.Value<long>();
            if (number < 0) throw new FormatException("扭蛋字段无效：" + key);
            return number;
        }

        private static string Text(JObject value, string key)
        {
            JToken token = value?[key];
            if (token == null || token.Type == JTokenType.Null) return "";
            if (token.Type != JTokenType.String) throw new FormatException("扭蛋字段无效：" + key);
            return (string)token;
        }
    }
}
