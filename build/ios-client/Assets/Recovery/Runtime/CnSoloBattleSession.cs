using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Kairisei.Recovery
{
    public enum CnSoloBattlePhase { Selecting, AwaitingContinue, NextWave, Victory, Defeat, Faulted }

    public struct CnBattleCardSelection
    {
        public readonly int Slot, Target;
        public CnBattleCardSelection(int slot, int target) { Slot = slot; Target = target; }
    }

    public sealed class CnBattleHandCard
    {
        public int Slot { get; internal set; }
        public long CardId { get; internal set; }
        public int Cost { get; internal set; }
        public bool Sealed { get; internal set; }
        public bool Trapped { get; internal set; }
    }

    internal enum CnEnemyCueKind { Skill, Charge, PartBreak }

    internal readonly struct CnEnemyCue
    {
        public readonly CnEnemyCueKind Kind;
        public readonly int Member, RoleId;

        public CnEnemyCue(CnEnemyCueKind kind, int member, int roleId = 0)
        {
            Kind = kind;
            Member = member;
            RoleId = roleId;
        }
    }

    // Selected formations already have an account-scoped pending-entry marker.
    // This session owns the native context and projects its commands for battle presentation.
    public sealed class CnSoloBattleSession : IDisposable
    {
        private const int PartySize = 4, LastTarget = 11, MaxCardsToPlay = 5;
        private enum Operation { Turn = 2, Choose = 3, Play = 4, AllyAttack = 5, Enemy = 6, AllyChalice = 8, EnemyChalice = 9, PartnerPlay = 10, Retire = 11, Continue = 13, ContinueSnapshot = 14 }
        private static readonly Operation[] TurnResolution = { Operation.AllyAttack, Operation.AllyChalice, Operation.Enemy, Operation.EnemyChalice };
        private enum ResultCommand
        {
            Turn = 1, End = 2, Health = 3, Parameters = 6, ContinueWait = 10, Cost = 12, Target = 13,
            CostBlock = 14, CardIdentity = 23, CardCost = 27, CardState = 29,
            Skill = 50, Charge = 74, PartsBreak = 80, EnemyBreak = 81, Retire = 82, ResumeEnemy = 106
        }
        private readonly NativeRegisteredBattle battle;
        private readonly CnSoloRoundJournal journal;
        private readonly int waveCount;
        private readonly CnSoloBattleSelection selection;
        private readonly int[] enemyDeadBits;
        private readonly JArray openingWaves;
        private readonly long[] health = new long[LastTarget + 1], maximumHealth = new long[LastTarget + 1];
        private readonly int[] costs = new int[PartySize + 1], costBlocks = new int[PartySize + 1];
        private readonly bool[] retired = new bool[PartySize + 1], targets = new bool[LastTarget + 1];
        private readonly Dictionary<int, long>[] cardIds = new Dictionary<int, long>[PartySize + 1];
        private readonly List<CnBattleHandCard>[] hands = new List<CnBattleHandCard>[PartySize + 1];
        private readonly List<string> completedWaveJournals = new List<string>();
        private readonly List<string> transcript = new List<string>();
        private readonly List<CnEnemyCue> enemyCues = new List<CnEnemyCue>();
        private bool disposed;
        private int end;
        private Operation pausedAfter;
        private string lastPaidContinue;
        public CnSoloBattlePhase Phase { get; private set; }
        internal bool HasRecordedAction => journal.Records.Count > 1;
        public int Wave { get; private set; }
        public long EnemyPartyId => (long)openingWaves[Wave - 1]["enemy_partyid"];
        public int Turn { get; private set; }
        public int TurnLimit { get; private set; }
        public IReadOnlyList<string> LastResults { get { return transcript.AsReadOnly(); } }
        internal IReadOnlyList<CnEnemyCue> LastEnemyCues => enemyCues;

        public static CnSoloBattleSession Open(CnEntryJournal entry, string openingResponse, string contentId, Func<NativeRegisteredBattle> createBattle)
        {
            if (entry == null) throw new ArgumentNullException("entry");
            if (createBattle == null) throw new ArgumentNullException("createBattle");
            CnSoloBattleSelection selection = entry.ReadPendingSoloOpening();
            if (selection == null) throw new InvalidOperationException("本地缺少待恢复的战斗编队。");
            if (selection.ContentId != null && selection.ContentId != contentId)
                throw new InvalidDataException("待恢复战斗使用了不同的资源版本。");
            CnSoloBattleStart opening = CnProtocol.ParseSoloBattleStart(openingResponse, selection);
            return new CnSoloBattleSession(createBattle(), opening, selection, contentId, entry.PendingBattlePath + ".rounds");
        }

        private CnSoloBattleSession(NativeRegisteredBattle battle, CnSoloBattleStart opening,
            CnSoloBattleSelection selection, string contentId, string path)
        {
            if (battle == null) throw new ArgumentNullException("battle");
            this.battle = battle;
            try
            {
                if (!ContentIntegrity.ValidHash(contentId)) throw new InvalidDataException("战斗资源版本无效。");
                waveCount = opening.Battles.Count;
                this.selection = selection;
                openingWaves = opening.Battles;
                enemyDeadBits = new int[waveCount];
                for (int member = 1; member <= PartySize; member++)
                {
                    cardIds[member] = new Dictionary<int, long>();
                    hands[member] = new List<CnBattleHandCard>();
                }
                Wave = 1;
                TurnLimit = opening.EndTurn;
                Apply(battle.StartSolo(opening));
                PrepareSelection();
                journal = new CnSoloRoundJournal(path, new JObject {
                    { "version", 1 }, { "contentId", contentId },
                    { "openingSha256", Hash(Canonical(opening.Wire).ToString(Formatting.None)) },
                    { "initialResultSha256", ResultHash() }
                });
                Restore();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public long Health(int member) { return health[member]; }
        public long MaximumHealth(int member) { return maximumHealth[member]; }
        public bool IsRetired(int member) { return retired[member]; }
        // The native target flags can outlive a defeated enemy at a wave boundary.
        public bool IsTargetable(int member) { return targets[member] && health[member] > 0; }
        public int AvailableCost(int member) { return Math.Max(0, costs[member] - costBlocks[member]); }
        public IReadOnlyList<CnBattleHandCard> Hand(int member) { return hands[member].AsReadOnly(); }

        internal IEnumerable<JObject> EarnedDrops()
        {
            for (int wave = 0; wave < Wave; wave++)
                foreach (JObject group in (JArray)openingWaves[wave]["drop"])
                    if ((enemyDeadBits[wave] & (1 << (int)group["enemy_idx"])) != 0)
                        foreach (JObject reward in (JArray)group["drops"])
                            yield return reward;
        }

        public IReadOnlyList<string> ReadWaveInputLogs()
        {
            if (disposed || Phase == CnSoloBattlePhase.Faulted) throw new InvalidOperationException("战斗记录尚未就绪。");
            return completedWaveJournals.Concat(new[] { battle.InputJournal() }).ToArray();
        }

        public CnSoloBattleReport CreateReport()
        {
            if (disposed || (Phase != CnSoloBattlePhase.Victory && Phase != CnSoloBattlePhase.Defeat))
                throw new InvalidOperationException("战斗尚未结束。");
            var logs = ReadWaveInputLogs().Concat(Enumerable.Repeat("", waveCount - Wave));
            return new CnSoloBattleReport(selection.UserId, new JObject {
                { "bossid", selection.BossId }, { "progress", Wave },
                { "is_clear", Phase == CnSoloBattlePhase.Victory ? 1 : 0 },
                { "input_cmd", new JArray(logs) }, { "enemy_dead_bit", new JArray(enemyDeadBits) }
            });
        }

        internal JObject CreateContinueRequest()
        {
            RequirePhase(CnSoloBattlePhase.AwaitingContinue);
            return new JObject {
                { "pay_type", 3 }, { "progress", Wave },
                { "input_cmd", new JArray(ReadWaveInputLogs().Concat(Enumerable.Repeat("", waveCount - Wave))) },
                { "enemy_dead_bit", new JArray(enemyDeadBits) }
            };
        }

        internal bool HasAppliedContinue(JObject request)
        {
            return lastPaidContinue != null && lastPaidContinue == ContinueHash(request);
        }

        internal void ApplyPaidContinue(JObject request)
        {
            Execute(new JObject { { "paidContinue", ContinueHash(request) } });
        }

        internal void DeclineContinue()
        {
            Execute(new JObject { { "declineContinue", true } });
        }

        private static string ContinueHash(JObject request) { return Hash(Canonical(request).ToString(Formatting.None)); }

        // Each living member supplies a selection or explicitly passes with an empty list.
        public void SubmitTurn(params CnBattleCardSelection[][] selections)
        {
            RequirePhase(CnSoloBattlePhase.Selecting);
            if (selections == null || selections.Length != PartySize || selections.Any(cards => cards == null))
                throw new ArgumentException("必须为四个编队位置提供选牌结果。", "selections");
            var turn = new JArray(selections.Select(cards => new JArray(cards.Select(card => new JArray(card.Slot, card.Target)))));
            Execute(new JObject { { "turn", turn } });
        }

        public void AdvanceWave()
        {
            RequirePhase(CnSoloBattlePhase.NextWave);
            Execute(new JObject { { "nextWave", true } });
        }

        // Member 1 is the player's deck. The native program picks for living partners.
        public void SubmitSoloTurn(params CnBattleCardSelection[] selection)
        {
            RequirePhase(CnSoloBattlePhase.Selecting);
            if (selection == null) throw new ArgumentNullException("selection");
            Execute(new JObject { { "soloTurn", new JArray(selection.Select(card => new JArray(card.Slot, card.Target))) } });
        }

        private void RequirePhase(CnSoloBattlePhase phase)
        {
            if (disposed || Phase != phase) throw new InvalidOperationException("当前战斗阶段不能执行此操作。");
        }

        private void Execute(JObject action)
        {
            string[] commands = ValidateAction(action);
            try
            {
                journal.Append(action);
                RunAction(action, commands);
                journal.Append(new JObject { { "resultSha256", ResultHash() } });
            }
            catch
            {
                Phase = CnSoloBattlePhase.Faulted;
                throw;
            }
        }

        private void Restore()
        {
            for (int index = 1; index < journal.Records.Count; index += 2)
            {
                JObject action = journal.Records[index];
                RunAction(action, ValidateAction(action));
                string hash = ResultHash();
                if (index + 1 == journal.Records.Count)
                {
                    journal.Append(new JObject { { "resultSha256", hash } });
                    return;
                }
                JObject result = journal.Records[index + 1];
                if (result.Count != 1 || (string)result["resultSha256"] != hash)
                    throw new InvalidDataException("战斗回合重放与已保存的结果不同。");
            }
        }

        // Validate the entire selection before adding an intent or altering the native battle.
        private string[] ValidateAction(JObject action)
        {
            JToken paid = action["paidContinue"], decline = action["declineContinue"];
            if (action.Count == 1 && (paid != null || decline != null))
            {
                RequirePhase(CnSoloBattlePhase.AwaitingContinue);
                if (paid != null && paid.Type == JTokenType.String && (string)paid == ContinueHash(CreateContinueRequest()) ||
                    decline != null && decline.Type == JTokenType.Boolean && (bool)decline)
                    return null;
                throw new InvalidDataException("续关记录与暂停时的战斗不一致。");
            }
            JToken nextWave = action["nextWave"];
            if (action.Count == 1 && nextWave != null && nextWave.Type == JTokenType.Boolean && (bool)nextWave)
            {
                RequirePhase(CnSoloBattlePhase.NextWave);
                return null;
            }
            RequirePhase(CnSoloBattlePhase.Selecting);
            var solo = action["soloTurn"] as JArray;
            var turn = solo == null ? action["turn"] as JArray : new JArray { solo };
            if (action.Count != 1 || turn == null || turn.Count != (solo == null ? PartySize : 1))
                throw new InvalidDataException("战斗选牌记录格式无效。");
            var commands = new string[PartySize + 1];
            for (int member = 1; member <= turn.Count; member++)
            {
                var selection = turn[member - 1] as JArray;
                if (selection == null || selection.Count > MaxCardsToPlay) throw new InvalidDataException("选牌数超出范围。");
                if (retired[member] || health[member] <= 0)
                {
                    if (selection.Count != 0) throw new InvalidDataException("退场或倒下的成员无法选牌。");
                    continue;
                }
                var slots = new int[MaxCardsToPlay];
                var chosenTargets = new int[MaxCardsToPlay];
                var used = new HashSet<int>();
                int totalCost = 0;
                for (int index = 0; index < selection.Count; index++)
                {
                    var pick = selection[index] as JArray;
                    if (pick == null || pick.Count != 2 || pick.Any(field => field.Type != JTokenType.Integer))
                        throw new InvalidDataException("选牌记录格式无效。");
                    int slot = (int)pick[0], target = (int)pick[1];
                    var card = hands[member].Find(item => item.Slot == slot);
                    if (card == null || card.Sealed || !used.Add(slot) || target < 0 || target > LastTarget ||
                        target > PartySize && !IsTargetable(target))
                        throw new InvalidDataException("选择的卡牌或目标当前不可用。");
                    totalCost += card.Cost;
                    slots[index] = slot;
                    chosenTargets[index] = target;
                }
                if (totalCost > AvailableCost(member)) throw new InvalidDataException("所选卡牌超出当前费用。");
                var command = new JObject { { "member_type", member } };
                if (selection.Count > 0)
                {
                    command["card_types"] = new JArray(slots);
                    command["targets"] = new JArray(chosenTargets);
                }
                commands[member] = command.ToString(Formatting.None);
            }
            return commands;
        }

        private void RunAction(JObject action, string[] commands)
        {
            transcript.Clear();
            enemyCues.Clear();
            JToken paid = action["paidContinue"];
            if (paid != null || action["declineContinue"] != null)
            {
                ResumeContinue((string)paid);
                return;
            }
            if (commands == null)
            {
                completedWaveJournals.Add(battle.InputJournal());
                Array.Clear(health, PartySize + 1, LastTarget - PartySize);
                Array.Clear(maximumHealth, PartySize + 1, LastTarget - PartySize);
                Wave++;
                end = 0;
                Apply(battle.NextSoloWave());
            }
            else
            {
                for (int member = 1; member <= PartySize && CanStep(); member++)
                {
                    if (commands[member] != null) Step(Operation.Play, commands[member]);
                    else if (action["soloTurn"] != null && member > 1 && health[member] > 0 && !retired[member])
                        Step(Operation.PartnerPlay, MemberCommand(member));
                }
                FinishTurn(0);
                return;
            }
            PrepareSelection();
        }

        private void FinishTurn(int start)
        {
            for (int index = start; index < TurnResolution.Length && CanStep(); index++)
                Step(TurnResolution[index]);
            RetireKnockedOutMembers();
            PrepareSelection();
        }

        private void ResumeContinue(string payment)
        {
            Operation resumeAfter = pausedAfter;
            Phase = CnSoloBattlePhase.Selecting;
            if (payment != null)
            {
                int member = Enumerable.Range(1, PartySize).First(index => !retired[index] && maximumHealth[index] > 0);
                Step(Operation.Continue, MemberCommand(member));
                Step(Operation.ContinueSnapshot);
                lastPaidContinue = payment;
            }
            else RetireKnockedOutMembers();
            if (resumeAfter == Operation.Turn)
            {
                if (CanStep()) Step(Operation.Choose);
            }
            else
            {
                int phaseIndex = Array.IndexOf(TurnResolution, resumeAfter);
                if (phaseIndex < 0) throw new InvalidDataException("续关前的战斗阶段无效。");
                FinishTurn(phaseIndex + 1);
            }
        }

        private bool CanStep() { return end == 0 && Phase != CnSoloBattlePhase.AwaitingContinue; }

        private void PrepareSelection()
        {
            if (!CanStep()) return;
            Phase = CnSoloBattlePhase.Selecting;
            for (int member = 1; member <= PartySize; member++) hands[member].Clear();
            Array.Clear(targets, 0, targets.Length);
            Step(Operation.Turn);
            RetireKnockedOutMembers();
            if (CanStep()) Step(Operation.Choose);
        }

        private void RetireKnockedOutMembers()
        {
            for (int member = 1; member <= PartySize && CanStep(); member++)
                if (health[member] <= 0 && !retired[member])
                    Step(Operation.Retire, MemberCommand(member));
        }

        private static string MemberCommand(int member) { return new JObject { { "member_type", member } }.ToString(Formatting.None); }

        private void Step(Operation operation, string input = null)
        {
            Apply(battle.Advance((int)operation, input));
            if (Phase == CnSoloBattlePhase.AwaitingContinue) pausedAfter = operation;
        }

        private void Apply(string result)
        {
            transcript.Add(result);
            foreach (string row in result.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] cells = row.Split(',');
                switch ((ResultCommand)Int(cells, 0))
                {
                    case ResultCommand.Turn:
                        Turn = Int(cells, 1);
                        break;
                    case ResultCommand.End:
                        end = Int(cells, 1);
                        if (end == 1) Phase = Wave < waveCount ? CnSoloBattlePhase.NextWave : CnSoloBattlePhase.Victory;
                        else if (end == 2) Phase = CnSoloBattlePhase.Defeat;
                        else throw new InvalidDataException("战斗返回了尚未接入的结束状态：" + end);
                        break;
                    case ResultCommand.Health:
                        maximumHealth[Int(cells, 1)] = Long(cells, 2);
                        health[Int(cells, 1)] = Long(cells, 3);
                        break;
                    case ResultCommand.Parameters:
                        health[Int(cells, 1)] = Long(cells, 2);
                        maximumHealth[Int(cells, 1)] = Long(cells, 3);
                        break;
                    case ResultCommand.ContinueWait:
                        Phase = CnSoloBattlePhase.AwaitingContinue;
                        break;
                    case ResultCommand.Cost:
                        costs[Int(cells, 1)] = Int(cells, 2);
                        break;
                    case ResultCommand.CostBlock:
                        costBlocks[Int(cells, 1)] = Int(cells, 2);
                        break;
                    case ResultCommand.Target:
                        targets[Int(cells, 1)] = Int(cells, 2) == 1;
                        break;
                    case ResultCommand.CardIdentity:
                        cardIds[Int(cells, 1)][Int(cells, 2)] = Long(cells, 3);
                        break;
                    case ResultCommand.CardCost:
                        int member = Int(cells, 1), slot = Int(cells, 2);
                        CnBattleHandCard card = hands[member].Find(item => item.Slot == slot);
                        if (card == null)
                        {
                            long cardId;
                            cardIds[member].TryGetValue(slot, out cardId);
                            card = new CnBattleHandCard { Slot = slot, CardId = cardId };
                            hands[member].Add(card);
                        }
                        card.Cost = Int(cells, 3);
                        break;
                    case ResultCommand.CardState:
                        CnBattleHandCard hand = hands[Int(cells, 1)].Find(item => item.Slot == Int(cells, 2));
                        if (hand != null)
                        {
                            int flags = Int(cells, 3);
                            hand.Sealed = (flags & 1) != 0;
                            hand.Trapped = (flags & 2) != 0;
                        }
                        break;
                    case ResultCommand.Retire:
                        retired[Int(cells, 1)] = true;
                        break;
                    case ResultCommand.Skill when cells.Length > 6 && Int(cells, 1) > PartySize:
                        enemyCues.Add(new CnEnemyCue(CnEnemyCueKind.Skill, Int(cells, 1), Int(cells, 6)));
                        break;
                    case ResultCommand.Charge when cells.Length > 3 && Int(cells, 1) > PartySize:
                        enemyCues.Add(new CnEnemyCue(CnEnemyCueKind.Charge, Int(cells, 1), Int(cells, 3)));
                        break;
                    case ResultCommand.PartsBreak:
                        enemyCues.Add(new CnEnemyCue(CnEnemyCueKind.PartBreak, Int(cells, 1)));
                        goto case ResultCommand.EnemyBreak;
                    case ResultCommand.EnemyBreak:
                        SetEnemyDeadBit(Int(cells, 1), Int(cells, 5) != 0);
                        break;
                    case ResultCommand.ResumeEnemy:
                        SetEnemyDeadBit(Int(cells, 1), Int(cells, 7) != 0);
                        break;
                }
            }
        }

        // BattlePluginMgr reports the flag in break/resume commands by enemy slot.
        private void SetEnemyDeadBit(int member, bool credit)
        {
            if (member <= PartySize || member > LastTarget)
                throw new InvalidDataException("战斗返回无效的敌方位置。");
            int mask = 1 << (member - PartySize - 1);
            if (credit) enemyDeadBits[Wave - 1] |= mask;
            else enemyDeadBits[Wave - 1] &= ~mask;
        }

        private static long Long(string[] cells, int index) { return Int64.Parse(cells[index], CultureInfo.InvariantCulture); }
        private static int Int(string[] cells, int index) { return checked((int)Long(cells, index)); }
        private static string Hash(string value) { return ContentIntegrity.Hash(Encoding.UTF8.GetBytes(value)); }
        private string ResultHash()
        {
            return Hash(new JArray(new JArray(transcript), battle.InputJournal()).ToString(Formatting.None));
        }

        private static JToken Canonical(JToken token)
        {
            var fields = token as JObject;
            if (fields != null)
                return new JObject(fields.Properties().OrderBy(field => field.Name, StringComparer.Ordinal)
                    .Select(field => new JProperty(field.Name, Canonical(field.Value))));
            var list = token as JArray;
            return list != null ? new JArray(list.Select(Canonical)) : token.DeepClone();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (journal != null) journal.Dispose();
            battle.Dispose();
        }
    }
}
