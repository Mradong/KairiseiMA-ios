using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace Kairisei.Recovery
{
    // The modern arena uses the server's /PvpShow, /PvpStart2 and /PvpEnd contract.
    // It deliberately carries only authoritative data returned by those endpoints.
    public sealed class CnPvpStatus
    {
        public long Points { get; internal set; }
        public long Challenge { get; internal set; }
        public long ResetStart { get; internal set; }
        public long ResetEnd { get; internal set; }
    }

    public sealed class CnPvpMatch
    {
        public long BattleId { get; internal set; }
        public long FieldId { get; internal set; }
        public long GimmickId { get; internal set; }
        public long CostInitial { get; internal set; }
        public long BurstGaugeInitial { get; internal set; }
        public long TurnMax { get; internal set; }
        public long Seed { get; internal set; }
        public long PointBefore { get; internal set; }
        public long PointAfter { get; internal set; }
        public long Challenge { get; internal set; }
        public long Result { get; internal set; }
        public string EnemyName { get; internal set; }
        public long EnemyPoints { get; internal set; }
        public JObject Wire { get; internal set; }
    }

    public sealed class CnPvpSettlement
    {
        public long PointBefore { get; internal set; }
        public long PointAfter { get; internal set; }
        public long Challenge { get; internal set; }
        public long Result { get; internal set; }
    }

    public static class CnPvpProtocol
    {
        public static string CreateShowRequest(string sessionKey)
        {
            return CnProtocol.CreateSessionRequest(sessionKey, new JObject());
        }

        // A defense set is the complete, unmodified authoritative deck. The server
        // validates all four Arthur types and every slot, so no partial draft is sent.
        public static string CreateStartRequest(string sessionKey, int battleType, int selectedArthurType, CnCardCollection collection)
        {
            if (battleType < 0 || battleType > 1 || selectedArthurType < 1 || selectedArthurType > 4)
                throw new ArgumentException("竞技模式或所选角色无效。");
            if (collection == null || collection.Decks == null) throw new ArgumentException("缺少服务器卡组资料。");
            var selected = new Dictionary<int, CnDeck>();
            foreach (CnDeck deck in collection.Decks)
            {
                if (deck == null || deck.ArthurType < 1 || deck.ArthurType > 4 || deck.Index < 0 || deck.Index > 127) continue;
                if (deck.Cards == null || deck.Support == null || deck.Spheres == null || deck.Buddies == null || deck.Wire == null) continue;
                int role = (int)deck.ArthurType;
                if (!selected.ContainsKey(role)) selected[role] = deck;
            }
            if (selected.Count != 4) throw new InvalidOperationException("需要四套已保存的 1～4 号职业防守卡组才能进入竞技场。");
            var decks = new JArray();
            for (int role = 1; role <= 4; role++)
            {
                CnDeck deck = selected[role];
                JObject wire = deck.Wire;
                decks.Add(new JObject {
                    { "arthur_type", Required(wire, "0") }, { "job_type", Required(wire, "2") },
                    { "deck_idx", deck.Index }, { "leader_card_idx", Required(wire, "3") },
                    { "card_uniqid", new JArray(deck.Cards) }, { "support_card_uniqid", new JArray(deck.Support) },
                    { "sphr_uniqid", new JArray(deck.Spheres) }, { "buddy_uniqid", new JArray(deck.Buddies) }
                });
            }
            return CnProtocol.CreateSessionRequest(sessionKey, new JObject {
                { "type", battleType }, { "select_arthur_type", selectedArthurType }, { "pvp_my_deck", decks }
            });
        }

        public static string CreateEndRequest(string sessionKey, long battleId, bool win, string startCommand)
        {
            if (battleId < 1 || String.IsNullOrWhiteSpace(startCommand))
                throw new ArgumentException("竞技场战斗记录或起始操作无效。");
            return CnProtocol.CreateSessionRequest(sessionKey, new JObject {
                { "btluid", battleId }, { "is_win", win ? 1 : 0 }, { "is_retire", 0 },
                { "input_cmd", new JArray(startCommand) }
            });
        }

        public static string CreateRetireRequest(string sessionKey, long battleId)
        {
            if (battleId < 1) throw new ArgumentException("竞技场战斗记录无效。");
            return CnProtocol.CreateSessionRequest(sessionKey, new JObject {
                { "btluid", battleId }, { "is_win", 0 }, { "is_retire", 1 }, { "input_cmd", new JArray() }
            });
        }

        public static CnPvpStatus ParseShow(string content)
        {
            JObject payload = Payload(content);
            return new CnPvpStatus {
                Points = NonNegative(payload, "pvp_point"), Challenge = NonNegative(payload, "challenge"),
                ResetStart = Optional(payload, "pvp_reset", "start_time"), ResetEnd = Optional(payload, "pvp_reset", "end_time")
            };
        }

        public static CnPvpMatch ParseStart(string content)
        {
            JObject payload = Payload(content);
            JObject enemy = payload["enemy_info"] as JObject;
            return new CnPvpMatch {
                BattleId = NonNegative(payload, "btluid"), FieldId = NonNegative(payload, "fieldid"),
                GimmickId = NonNegative(payload, "gimmickid"), CostInitial = NonNegative(payload, "cost_initial"),
                BurstGaugeInitial = NonNegative(payload, "burst_gauge_initial"), TurnMax = NonNegative(payload, "turn_max"),
                Seed = NonNegative(payload, "seed"), PointBefore = NonNegative(payload, "bf_pvp_point"),
                PointAfter = NonNegative(payload, "af_pvp_point"), Challenge = NonNegative(payload, "challenge"),
                Result = NonNegative(payload, "result"), EnemyName = enemy?["name"]?.Type == JTokenType.String ? (string)enemy["name"] : null,
                EnemyPoints = enemy == null ? 0 : Optional(enemy, "pvp_point"), Wire = (JObject)payload.DeepClone()
            };
        }

        public static CnPvpSettlement ParseEnd(string content)
        {
            JObject payload = Payload(content);
            return new CnPvpSettlement {
                PointBefore = NonNegative(payload, "bf_pvp_point"), PointAfter = NonNegative(payload, "af_pvp_point"),
                Challenge = NonNegative(payload, "challenge"), Result = NonNegative(payload, "result")
            };
        }

        // The first native battle command is a comma-separated row of 22 int32
        // fields; the PVP start opcode is 23. This only encodes a valid opening,
        // it does not simulate turns or claim a completed battle.
        public static string PvpStartCommand(int seed)
        {
            string[] fields = new string[22];
            for (int i = 0; i < fields.Length; i++) fields[i] = "0";
            fields[1] = "23";
            fields[2] = seed.ToString();
            return String.Join(",", fields);
        }

        private static JObject Payload(string content)
        {
            JObject payload = CnProtocol.ParseEnvelope(content).Payload as JObject;
            if (payload == null) throw new FormatException("竞技场响应格式无效。");
            return payload;
        }

        private static long Required(JObject value, string key)
        {
            JToken token = value?[key];
            if (token == null || token.Type != JTokenType.Integer) throw new FormatException("卡组缺少字段：" + key);
            return token.Value<long>();
        }

        private static long NonNegative(JObject value, string key)
        {
            long number = Required(value, key);
            if (number < 0) throw new FormatException("竞技场响应字段无效：" + key);
            return number;
        }

        private static long Optional(JObject value, string key)
        {
            JToken token = value?[key];
            return token != null && token.Type == JTokenType.Integer && token.Value<long>() >= 0 ? token.Value<long>() : 0;
        }

        private static long Optional(JObject value, string parent, string key)
        {
            return Optional(value?[parent] as JObject, key);
        }
    }
}
