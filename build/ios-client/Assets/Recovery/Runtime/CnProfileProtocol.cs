using System;
using Newtonsoft.Json.Linq;

namespace Kairisei.Recovery
{
    // UserProfileShow returns another player's profile as well as the current user's.
    // Keep the authoritative deck values for subsequent portrait/rank integration.
    public sealed class CnProfile
    {
        public string Name { get; internal set; }
        public string Comment { get; internal set; }
        public long Level { get; internal set; }
        public long Hp { get; internal set; }
        public long Attack { get; internal set; }
        public long Magic { get; internal set; }
        public long Mind { get; internal set; }
        public JObject Deck { get; internal set; }
        public JToken HonorIds { get; internal set; }
        public long PvpPoint { get; internal set; }
        public long FriendState { get; internal set; }
    }

    public static class CnProfileProtocol
    {
        public static string CreateShowRequest(string sessionKey, long userId)
        {
            if (userId <= 0) throw new ArgumentException("玩家编号无效。", "userId");
            return CnProtocol.CreateSessionRequest(sessionKey, new JObject { { "userid", userId } });
        }

        public static CnProfile ParseShow(string response)
        {
            JObject payload = CnProtocol.ParseEnvelope(response).Payload as JObject;
            JObject profile = payload?["profile"] as JObject;
            JObject deck = profile?["deck"] as JObject;
            if (profile == null || deck == null) throw new FormatException("个人资料响应缺少资料或卡组。");
            foreach (string key in new[] { "arthur_type", "is_burst", "job_type", "deck_rank", "leader_cardid", "leader_card_lv", "leader_card_fame" })
                Number(deck, key);
            JToken honors = profile["deck_honorids"];
            if (honors != null && honors.Type != JTokenType.Null && honors.Type != JTokenType.Array)
                throw new FormatException("个人资料称号格式无效。");
            if (honors is JArray ids)
                foreach (JToken id in ids)
                    if (id.Type != JTokenType.Integer || id.Value<long>() < 0) throw new FormatException("个人资料称号编号无效。");
            return new CnProfile {
                Name = Text(profile, "name"), Comment = Text(profile, "comment"), Level = Number(profile, "lv"),
                Hp = Number(profile, "hp"), Attack = Number(profile, "atkp"), Magic = Number(profile, "intp"),
                Mind = Number(profile, "mndp"), PvpPoint = Number(profile, "pvp_point"), FriendState = Number(profile, "friend_state"),
                Deck = (JObject)deck.DeepClone(), HonorIds = honors?.DeepClone()
            };
        }

        private static string Text(JObject data, string key)
        {
            JToken value = data[key];
            if (value == null || value.Type != JTokenType.String) throw new FormatException("个人资料缺少文本字段：" + key);
            return value.Value<string>();
        }

        private static long Number(JObject data, string key)
        {
            JToken value = data[key];
            if (value == null || value.Type != JTokenType.Integer || value.Value<long>() < 0)
                throw new FormatException("个人资料缺少有效数值：" + key);
            return value.Value<long>();
        }
    }
}
