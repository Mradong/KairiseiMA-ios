using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Kairisei.Recovery
{
    public enum CnExploreStepKind { Empty, Symbol, Treasure }

    // One authored Explore event. The server rolls the dropped rewards at ExploreStart and
    // settles exactly those rows, so the display order must follow the same grouping.
    public sealed class CnExploreStep
    {
        public CnExploreStepKind Kind { get; internal set; }
        public long Rare { get; internal set; }
        public long TalkCardId { get; internal set; }
        public JArray Rewards { get; internal set; }

        internal static List<CnExploreStep> Read(JArray events)
        {
            var steps = new List<CnExploreStep>();
            foreach (JToken token in events)
            {
                JObject group = token as JObject;
                if (group == null) throw new FormatException("探索事件不是对象。");
                JArray boxes = OptionalArray(group, "treasureboxes");
                JArray symbols = OptionalArray(group, "symbols");
                if (boxes.Count == 0 && symbols.Count == 0)
                {
                    steps.Add(new CnExploreStep { Kind = CnExploreStepKind.Empty, Rewards = new JArray() });
                    continue;
                }
                foreach (JToken box in boxes) steps.Add(Read(box, CnExploreStepKind.Treasure));
                foreach (JToken symbol in symbols) steps.Add(Read(symbol, CnExploreStepKind.Symbol));
            }
            return steps;
        }

        private static CnExploreStep Read(JToken token, CnExploreStepKind kind)
        {
            JObject row = token as JObject;
            if (row == null) throw new FormatException("探索事件条目不是对象。");
            return new CnExploreStep {
                Kind = kind, Rare = Integer(row, "is_rare"), TalkCardId = Integer(row, "talk_cardid"),
                Rewards = ReadRewards(row)
            };
        }

        private static JArray ReadRewards(JObject row)
        {
            JArray rewards = OptionalArray(row, "reward");
            foreach (JToken token in rewards)
            {
                JObject reward = token as JObject;
                if (reward == null) throw new FormatException("探索奖励不是对象。");
                long type = Integer(reward, "type"), num = Integer(reward, "num");
                if (type < 0 || type > 19 || num <= 0) throw new FormatException("探索奖励数值无效。");
            }
            return rewards;
        }

        private static JArray OptionalArray(JObject source, string name)
        {
            JToken token = source[name];
            if (token == null) return new JArray();
            JArray value = token as JArray;
            if (value == null) throw new FormatException("探索事件缺少数组 " + name + "。");
            return value;
        }

        private static long Integer(JObject source, string name)
        {
            JToken token = source[name];
            if (token == null) return 0;
            if (token.Type != JTokenType.Integer) throw new FormatException("探索事件整数无效 " + name + "。");
            return token.Value<long>();
        }
    }

    // A started run. Progress is display-only: the server froze the rewards at ExploreStart, so
    // the client never re-submits rewards — ExploreEnd settles what BeginExplore accepted.
    public sealed class CnExploreRun
    {
        public CnExploreStart Start { get; private set; }
        public IReadOnlyList<CnExploreStep> Steps { get; private set; }
        public int Next { get; private set; }
        public bool Complete { get { return Next >= Steps.Count; } }
        public CnExploreStep Current { get { return Complete ? null : Steps[Next]; } }

        public static CnExploreRun Open(CnExploreStart start)
        {
            if (start == null) throw new ArgumentNullException("start");
            return new CnExploreRun { Start = start, Steps = CnExploreStep.Read(start.Events).AsReadOnly() };
        }

        public bool Advance()
        {
            if (Complete) return false;
            Next++;
            return !Complete;
        }

        public string StageName
        {
            get
            {
                JToken name = Start.Stage["stage_name"];
                return name != null && name.Type == JTokenType.String ? (string)name : "";
            }
        }
    }

    // What the client knows locally about a run the server may have already started.
    public sealed class CnExploreResume
    {
        public long UserId { get; internal set; }
        public int ArthurType { get; internal set; }
        public int DeckIndex { get; internal set; }
        public bool Started { get; internal set; }
        public string StageName { get; internal set; }
    }

    // A start removes AP and freezes the dropped rewards, so the resume record must exist before
    // the request leaves the device and may only be cleared after the server confirms an outcome.
    public sealed class CnExploreJournal
    {
        private const int MaximumRecordBytes = 4096;
        private readonly string path;
        private readonly long userId;

        public CnExploreJournal(string persistentDirectory, string scopeKey, long userId)
        {
            if (String.IsNullOrWhiteSpace(persistentDirectory) || String.IsNullOrWhiteSpace(scopeKey) || userId < 1)
                throw new ArgumentException("探索记录范围无效。");
            this.userId = userId;
            string scope;
            using (SHA256 hash = SHA256.Create())
                scope = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(scopeKey + "|" + userId))).Replace("-", "");
            string directory = Path.Combine(persistentDirectory, "RecoveryExplore");
            Directory.CreateDirectory(directory);
            path = Path.Combine(directory, scope + ".explore-pending");
        }

        public bool HasPending { get { return File.Exists(path); } }

        public void BeginOpening(int arthurType, int deckIndex)
        {
            if (arthurType < 1 || arthurType > 4 || deckIndex < 0 || deckIndex > 127)
                throw new ArgumentException("探索选择无效。");
            if (HasPending) throw new InvalidOperationException("请先处理未结算的探索记录。");
            Write(new JObject { { "userid", userId }, { "arthur_type", arthurType },
                { "deck_idx", deckIndex }, { "started", false }, { "stage_name", "" } });
        }

        public void ConfirmStarted(string stageName)
        {
            CnExploreResume pending = Pending();
            Write(new JObject { { "userid", userId }, { "arthur_type", pending.ArthurType },
                { "deck_idx", pending.DeckIndex }, { "started", true }, { "stage_name", stageName ?? "" } });
        }

        public CnExploreResume Pending()
        {
            if (!File.Exists(path)) return null;
            var file = new FileInfo(path);
            if (file.Length == 0 || file.Length > MaximumRecordBytes) throw new FormatException("探索记录大小无效。");
            JObject record = JObject.Parse(File.ReadAllText(path, Encoding.UTF8));
            if ((long?)record["userid"] != userId) throw new InvalidOperationException("探索记录与当前登录身份不一致。");
            long role = (long?)record["arthur_type"] ?? 0, deck = (long?)record["deck_idx"] ?? -1;
            if (role < 1 || role > 4 || deck < 0 || deck > 127) throw new FormatException("探索记录的选择无效。");
            return new CnExploreResume {
                UserId = userId, ArthurType = (int)role, DeckIndex = (int)deck,
                Started = (bool?)record["started"] == true, StageName = (string)record["stage_name"] ?? ""
            };
        }

        public void Clear()
        {
            if (File.Exists(path)) File.Delete(path);
        }

        private void Write(JObject record)
        {
            byte[] data = Encoding.UTF8.GetBytes(record.ToString(Formatting.None));
            if (data.Length > MaximumRecordBytes) throw new FormatException("探索记录超出大小限制。");
            string staged = path + "." + Guid.NewGuid().ToString("N") + ".new";
            try
            {
                using (var file = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(data, 0, data.Length);
                    file.Flush(true);
                }
                // Confirming a start replaces the opening record, so the target can already exist.
                if (!File.Exists(path)) File.Move(staged, path);
                else
                {
                    try { File.Replace(staged, path, null); }
                    catch (PlatformNotSupportedException) { File.Delete(path); File.Move(staged, path); }
                }
            }
            finally { if (File.Exists(staged)) File.Delete(staged); }
        }
    }

    // Explains what to do after a failed protocol step. The native client deleted its resume
    // record without reading res_code; that is deliberately not copied here.
    public enum CnExploreRecovery { None, ReportError, RecoverSettlement, RetrySettlement }

    public static class CnExplorePolicy
    {
        public static CnExploreRecovery AfterStartFailure(bool serverAnswered)
        {
            // A trusted refusal clears the resume record; an unconfirmed request may have begun a
            // run server-side, so its settlement has to be collected instead of retried blindly.
            return serverAnswered ? CnExploreRecovery.ReportError : CnExploreRecovery.RecoverSettlement;
        }

        public static CnExploreRecovery AfterEndFailure(bool serverAnswered)
        {
            // The server keeps the last committed result and returns it again, so a refusal still
            // leaves the settlement recoverable and must never discard the resume record.
            return serverAnswered ? CnExploreRecovery.ReportError : CnExploreRecovery.RetrySettlement;
        }

        public static bool CanRetry(long ap) { return ap > 0; }
    }
}
