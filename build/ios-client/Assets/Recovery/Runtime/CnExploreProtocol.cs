using System;
using Newtonsoft.Json.Linq;

namespace Kairisei.Recovery
{
    // Keep the server's event and reward records intact: displayed events are
    // not the authoritative settlement, which is returned by ExploreEnd.
    public sealed class CnExploreStart
    {
        public long Ap { get; internal set; }
        public long ApMax { get; internal set; }
        public long ApNextSeconds { get; internal set; }
        public long ArthurType { get; internal set; }
        public long LeaderCardId { get; internal set; }
        public long FloorRarity { get; internal set; }
        public JObject Stage { get; internal set; }
        public JObject Avatar { get; internal set; }
        public JArray Events { get; internal set; }
    }

    public sealed class CnExploreSettlement
    {
        public JObject User { get; internal set; }
        public JArray Rewards { get; internal set; }
        public JObject Wire { get; internal set; }
    }

    public static class CnExploreProtocol
    {
        public static string CreateStartRequest(string sessionKey, int arthurType, int deckIndex)
        {
            if (arthurType < 1 || arthurType > 4 || deckIndex < 0 || deckIndex > 127)
                throw new ArgumentException("探索职业或卡组无效。");
            return CnProtocol.CreateSessionRequest(sessionKey, new JObject {
                { "arthur_type", arthurType }, { "deck_idx", deckIndex }
            });
        }

        public static string CreateEndRequest(string sessionKey)
        {
            return CnProtocol.CreateSessionRequest(sessionKey, null);
        }

        public static CnExploreStart ParseStart(string content)
        {
            JObject payload = Payload(content);
            long ap = NonNegative(payload, "ap"), max = NonNegative(payload, "ap_max");
            long role = NonNegative(payload, "arthur_type");
            if (ap > max || role < 1 || role > 4) throw new FormatException("探索体力或职业无效。");
            return new CnExploreStart {
                Ap = ap, ApMax = max, ApNextSeconds = NonNegative(payload, "ap_next_sec"),
                ArthurType = role, LeaderCardId = NonNegative(payload, "leader_cardid"),
                FloorRarity = NonNegative(payload, "floor_rarity"),
                Stage = RequiredObject(payload, "stage"), Avatar = RequiredObject(payload, "avatar"),
                Events = RequiredArray(payload, "events")
            };
        }

        public static CnExploreSettlement ParseEnd(string content)
        {
            JObject payload = Payload(content);
            JObject user = RequiredObject(payload, "user");
            JArray rewards = RequiredArray(payload, "result_rewards");
            foreach (string name in new[] { "deck_cards", "new_cards", "new_stack_cards", "new_items", "new_sphrs", "new_buddys", "unlock_notice" })
                RequiredArray(payload, name);
            long present = NonNegative(payload, "is_result_reward_in_present_box");
            if (present > 1) throw new FormatException("探索奖励礼物箱标记无效。");
            return new CnExploreSettlement { User = user, Rewards = rewards, Wire = payload };
        }

        private static JObject Payload(string content)
        {
            JObject value = CnProtocol.ParseEnvelope(content).Payload as JObject;
            if (value == null) throw new FormatException("探索响应不是对象。");
            return value;
        }

        private static JObject RequiredObject(JObject source, string name)
        {
            JObject value = source[name] as JObject;
            if (value == null) throw new FormatException("探索响应缺少对象 " + name + "。");
            return value;
        }

        private static JArray RequiredArray(JObject source, string name)
        {
            JArray value = source[name] as JArray;
            if (value == null) throw new FormatException("探索响应缺少数组 " + name + "。");
            return value;
        }

        private static long NonNegative(JObject source, string name)
        {
            JToken value = source[name];
            if (value == null || value.Type != JTokenType.Integer) throw new FormatException("探索响应缺少整数 " + name + "。");
            long number = value.Value<long>();
            if (number < 0) throw new FormatException("探索响应整数无效 " + name + "。");
            return number;
        }
    }
}
