using System;
using Newtonsoft.Json.Linq;

namespace Kairisei.Recovery
{
    // CardFameTrainInfo's CN route forwards the named response without a card projection.
    public sealed class CnCardFameInfo
    {
        public long UniqueId { get; internal set; }
        public long BeginTime { get; internal set; }
        public long RemainingSeconds { get; internal set; }
        public long Fame { get; internal set; }
        public long SecondsPerFame { get; internal set; }
        public long CoinPerHour { get; internal set; }
        public string HelpUrl { get; internal set; }
    }

    public static class CnCardDevelopmentProtocol
    {
        public static string CreateFameInfoRequest(string sessionKey)
        {
            return CnProtocol.CreateSessionRequest(sessionKey, null);
        }

        public static CnCardFameInfo ParseFameInfo(string response)
        {
            JObject payload = CnProtocol.ParseEnvelope(response).Payload as JObject;
            if (payload == null) throw new FormatException("名声培养信息响应无效。");
            JToken url = payload["url"];
            if (url == null || url.Type != JTokenType.String)
                throw new FormatException("名声培养信息缺少帮助地址。");
            return new CnCardFameInfo {
                UniqueId = Number(payload, "uniqid"), BeginTime = Number(payload, "begin_tm"),
                RemainingSeconds = Number(payload, "remain_tm"), Fame = Number(payload, "fame"),
                SecondsPerFame = Number(payload, "time_every_fame"), CoinPerHour = Number(payload, "coin_every_hour"),
                HelpUrl = url.Value<string>()
            };
        }

        private static long Number(JObject payload, string key)
        {
            JToken value = payload[key];
            if (value == null || value.Type != JTokenType.Integer || value.Value<long>() < 0)
                throw new FormatException("名声培养信息缺少有效数值：" + key);
            return value.Value<long>();
        }
    }
}
