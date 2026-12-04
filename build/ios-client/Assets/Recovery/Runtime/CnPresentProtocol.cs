using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace Kairisei.Recovery
{
    // The CN mail box uses /PresentBoxShow, /PresentBoxRecv, /PresentBoxMultiRecv2
    // and /PresentBoxDelete. Reward payloads are carried exactly as returned; the
    // mail box never infers rewards that the server did not send.
    public sealed class CnPresentReward
    {
        public long Type { get; internal set; }
        public long Num { get; internal set; }
        public long RewardTypeId { get; internal set; }
        public long CardLevel { get; internal set; }
        public long CardFame { get; internal set; }
        public JObject Wire { get; internal set; }
    }

    public sealed class CnPresentMail
    {
        public long PresentId { get; internal set; }
        public long AddElapsedSec { get; internal set; }
        public long LimitTime { get; internal set; }
        public long Reason { get; internal set; }
        public long State { get; internal set; }
        public string Title { get; internal set; }
        public string Comment { get; internal set; }
        public string Url { get; internal set; }
        public IReadOnlyList<CnPresentReward> Rewards { get; internal set; }
        public JObject Wire { get; internal set; }

        // PRESENT_BOX_STATE.ALREADY keeps the row in the box until Delete.
        public bool Claimed { get { return State != 0; } }
        // PRESENT_BOX_REASON.GM_NOT_DELETE mail survives every delete request.
        public bool Deletable { get { return Claimed && Reason != 19; } }
        public bool HasUrl { get { return !String.IsNullOrEmpty(Url); } }
        public CnPresentReward PrimaryReward { get { return Rewards.Count > 0 ? Rewards[0] : null; } }
    }

    public sealed class CnPresentCollection
    {
        public IReadOnlyList<CnPresentMail> Presents { get; internal set; }
        public IReadOnlyList<CnPresentMail> Histories { get; internal set; }
        // Original client header shows the box capacity of 500 rows.
        public const int BoxCapacity = 500;
    }

    public sealed class CnPresentReceiveResult
    {
        public IReadOnlyList<long> PresentIds { get; internal set; }
        public IReadOnlyList<long> FailedIds { get; internal set; }
        public JObject Wire { get; internal set; }
    }

    public static class CnPresentProtocol
    {
        public static string CreateShowRequest(string sessionKey)
        {
            return CnProtocol.CreateSessionRequest(sessionKey, new JObject());
        }

        public static string CreateReceiveRequest(string sessionKey, long presentId)
        {
            if (presentId < 1) throw new ArgumentException("礼物编号无效。", "presentId");
            return CnProtocol.CreateSessionRequest(sessionKey, new JObject { { "presentid", presentId } });
        }

        // PRESENT_BOX_RECV_TYPE: CARD=0, ITEM_TODAY=1, OTHER=2. The native dialog
        // asks about crystals before sending; the caller decides is_coin_recv.
        public static string CreateReceiveAllRequest(string sessionKey, IEnumerable<int> receiveTypes, bool receiveCoin)
        {
            if (receiveTypes == null) throw new ArgumentException("缺少领取类型。", "receiveTypes");
            var types = new JArray();
            int count = 0;
            foreach (int receiveType in receiveTypes)
            {
                if (receiveType < 0 || receiveType > 2) throw new ArgumentException("领取类型无效。", "receiveTypes");
                types.Add(receiveType);
                count++;
            }
            if (count == 0) throw new ArgumentException("缺少领取类型。", "receiveTypes");
            return CnProtocol.CreateSessionRequest(sessionKey, new JObject {
                { "is_coin_recv", receiveCoin ? 1 : 0 }, { "receive_types", types }
            });
        }

        // presentid 0 deletes every claimed row, which is the native 一键删除 path.
        public static string CreateDeleteRequest(string sessionKey, long presentId)
        {
            if (presentId < 0) throw new ArgumentException("礼物编号无效。", "presentId");
            return CnProtocol.CreateSessionRequest(sessionKey, new JObject { { "presentid", presentId } });
        }

        public static CnPresentCollection ParseShow(string content)
        {
            JObject payload = Payload(content);
            try
            {
                return new CnPresentCollection {
                    Presents = ParseList(payload["presents"]), Histories = ParseList(payload["histories"])
                };
            }
            catch (Exception error)
            {
                throw new FormatException("邮件箱数据无效：" + error.Message);
            }
        }

        public static CnPresentReceiveResult ParseReceive(string content)
        {
            JObject payload = Payload(content);
            return new CnPresentReceiveResult {
                PresentIds = ParseIds(payload["presentid"]), FailedIds = ParseIds(payload["failed_presentid"]),
                Wire = (JObject)payload.DeepClone()
            };
        }

        public static CnPresentReceiveResult ParseDelete(string content)
        {
            return ParseReceive(content);
        }

        private static IReadOnlyList<CnPresentMail> ParseList(JToken token)
        {
            var result = new List<CnPresentMail>();
            JArray rows = token as JArray;
            if (rows == null) return result;
            foreach (JToken row in rows)
            {
                JObject wire = row as JObject;
                if (wire == null) continue;
                JToken id = wire["presentid"];
                if (id == null || id.Type != JTokenType.Integer || id.Value<long>() < 1)
                    throw new FormatException("邮件缺少有效编号。");
                var rewards = new List<CnPresentReward>();
                for (int index = 0; index < 4; index++)
                {
                    JToken slot = wire[index == 0 ? "reward" : "reward" + (index - 1)];
                    JObject reward = slot as JObject;
                    if (reward == null) continue;
                    AddReward(rewards, reward);
                }
                result.Add(new CnPresentMail {
                    PresentId = id.Value<long>(), AddElapsedSec = NonNegative(wire, "add_elapsed_sec"),
                    LimitTime = NonNegative(wire, "limit_tm"), Reason = NonNegative(wire, "reason"),
                    State = Integer(wire, "state"), Title = Text(wire, "title"), Comment = Text(wire, "comment"),
                    Url = Text(wire, "url"), Rewards = rewards, Wire = (JObject)wire.DeepClone()
                });
            }
            return result;
        }

        // reward0..2 are concrete zero objects in the CN DTO, so only positive
        // quantities become visible reward slots.
        private static void AddReward(List<CnPresentReward> rewards, JObject reward)
        {
            if (reward == null) return;
            long num = NonNegative(reward, "num");
            long type = NonNegative(reward, "type");
            if (num <= 0 || (type == 0 && NonNegative(reward, "reward_typeid") == 0)) return;
            rewards.Add(new CnPresentReward {
                Type = type, Num = num, RewardTypeId = NonNegative(reward, "reward_typeid"),
                CardLevel = NonNegative(reward, "card_lv"), CardFame = NonNegative(reward, "card_fame"),
                Wire = (JObject)reward.DeepClone()
            });
        }

        private static IReadOnlyList<long> ParseIds(JToken token)
        {
            var result = new List<long>();
            JArray rows = token as JArray;
            if (rows == null) return result;
            foreach (JToken row in rows)
                if (row.Type == JTokenType.Integer && row.Value<long>() > 0) result.Add(row.Value<long>());
            return result;
        }

        private static JObject Payload(string content)
        {
            JObject payload = CnProtocol.ParseEnvelope(content).Payload as JObject;
            if (payload == null) throw new FormatException("邮件箱响应格式无效。");
            return payload;
        }

        private static long NonNegative(JObject value, string key)
        {
            JToken token = value?[key];
            if (token == null) return 0;
            if (token.Type != JTokenType.Integer) throw new FormatException("邮件字段无效：" + key);
            long number = token.Value<long>();
            if (number < 0) throw new FormatException("邮件字段无效：" + key);
            return number;
        }

        private static long Integer(JObject value, string key)
        {
            JToken token = value?[key];
            if (token == null) return 0;
            if (token.Type != JTokenType.Integer) throw new FormatException("邮件字段无效：" + key);
            return token.Value<long>();
        }

        private static string Text(JObject value, string key)
        {
            JToken token = value?[key];
            if (token == null || token.Type == JTokenType.Null) return "";
            if (token.Type != JTokenType.String) throw new FormatException("邮件字段无效：" + key);
            return (string)token;
        }
    }
}
