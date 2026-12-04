using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Kairisei.Recovery
{
    // Preserve entry uncertainty and the exact paid-start selection within one service/account scope.
    public sealed class CnEntryJournal
    {
        private const int MaximumSoloSelectionBytes = 4096;
        private const int MaximumSettlementBytes = 16 * 1024 * 1024;
        private readonly string homePath, createPath;
        private readonly long userId;
        public string PendingBattlePath { get; private set; }
        public bool HomeUnconfirmed { get { return File.Exists(homePath); } }
        public bool CreationUnconfirmed { get { return File.Exists(createPath); } }
        private string ReportPath { get { return PendingBattlePath + ".report"; } }
        private string ReceiptPath { get { return PendingBattlePath + ".receipt"; } }
        private string ContinuePath { get { return PendingBattlePath + ".continue"; } }
        public bool HasPendingBattle { get { return File.Exists(PendingBattlePath) || File.Exists(ReportPath) ||
            File.Exists(ReceiptPath) || File.Exists(ContinuePath); } }

        public CnEntryJournal(string persistentDirectory, ServerEndpoint server, long userId)
        {
            if (server == null || userId < 1 || String.IsNullOrWhiteSpace(persistentDirectory))
                throw new ArgumentException("登录记录范围无效。");
            this.userId = userId;
            string scope;
            using (SHA256 hash = SHA256.Create())
                scope = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(server.ToString() + "|" + userId))).Replace("-", "");
            string directory = Path.Combine(persistentDirectory, "RecoveryEntry");
            Directory.CreateDirectory(directory);
            homePath = Path.Combine(directory, scope + ".home-pending");
            createPath = Path.Combine(directory, scope + ".create-pending");
            PendingBattlePath = Path.Combine(directory, scope + ".battle-pending");
        }

        // Write durably before admission. A second attempt must recover the first selection.
        public void BeginSoloOpening(CnSoloBattleSelection selection, string contentId = null)
        {
            if (selection == null || selection.UserId != userId)
                throw new ArgumentException("本地战斗记录与登录账号不一致。", "selection");
            if (HasPendingBattle) throw new InvalidOperationException("请先处理未提交的战斗记录。");
            WriteDurable(PendingBattlePath, CnProtocol.SaveSoloBattleSelection(selection, contentId), MaximumSoloSelectionBytes);
        }

        internal void DiscardClosedSoloAdmission(CnSoloBattleSelection selection)
        {
            CnSoloBattleSelection saved = ReadPendingSoloOpening();
            if (selection == null || selection.AdmissionTicket <= 0 || !selection.SameParty(saved) ||
                selection.AdmissionTicket != saved.AdmissionTicket ||
                File.Exists(PendingBattlePath + ".rounds") || File.Exists(ReportPath) || File.Exists(ReceiptPath) || File.Exists(ContinuePath))
                throw new InvalidOperationException("本地战斗记录需要先恢复。");
            File.Delete(PendingBattlePath);
        }

        private static void WriteDurable(string path, string text, int maximumBytes)
        {
            byte[] data = Encoding.UTF8.GetBytes(text);
            if (data.Length > maximumBytes) throw new FormatException("本地战斗记录超出大小限制。");
            string staged = path + "." + Guid.NewGuid().ToString("N") + ".new";
            try
            {
                using (var file = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(data, 0, data.Length);
                    file.Flush(true);
                }
                File.Move(staged, path);
            }
            finally { if (File.Exists(staged)) File.Delete(staged); }
        }

        // Reopen the original request after app relaunch. An unknown marker still blocks Home.
        public CnSoloBattleSelection ReadPendingSoloOpening()
        {
            if (!File.Exists(PendingBattlePath)) return null;
            var file = new FileInfo(PendingBattlePath);
            if (file.Length == 0 || file.Length > MaximumSoloSelectionBytes)
                throw new FormatException("本地战斗编队记录大小无效。");
            return CnProtocol.LoadSoloBattleSelection(File.ReadAllText(PendingBattlePath, Encoding.UTF8), userId);
        }

        internal JObject ReadPendingSoloContinue() { return ReadSettlementRecord(ContinuePath); }

        internal void BeginSoloContinue(JObject request)
        {
            if (ReadPendingSoloOpening() == null || File.Exists(ReportPath) || File.Exists(ReceiptPath))
                throw new InvalidOperationException("本地缺少待续关的战斗记录。");
            JObject existing = ReadPendingSoloContinue();
            if (existing == null) WriteDurable(ContinuePath, request.ToString(Formatting.None), MaximumSettlementBytes);
            else if (!JToken.DeepEquals(existing, request))
                throw new InvalidOperationException("请先确认上一笔续关。");
        }

        internal void FinishSoloContinue(JObject request)
        {
            if (!JToken.DeepEquals(request, ReadPendingSoloContinue()))
                throw new InvalidOperationException("待确认的续关已变化。");
            File.Delete(ContinuePath);
        }

        public void BeginSoloSettlement(CnSoloBattleReport report)
        {
            CnSoloBattleSelection opening = ReadPendingSoloOpening();
            if (report == null || opening == null || report.UserId != userId || report.BossId != opening.BossId ||
                File.Exists(ReceiptPath) || File.Exists(ContinuePath))
                throw new InvalidOperationException("结算报告与本地待处理战斗不一致。");
            CnProtocol.LoadSoloBattleReport(report.Wire, userId);
            CnSoloBattleReport existing = ReadPendingSoloSettlement();
            if (existing == null) WriteDurable(ReportPath, report.Wire.ToString(Formatting.None), MaximumSettlementBytes);
            else if (!JToken.DeepEquals(existing.Wire, report.Wire))
                throw new InvalidOperationException("已有另一份待处理的战斗结算报告。");
        }

        public CnSoloBattleReport ReadPendingSoloSettlement()
        {
            JObject saved = ReadSettlementRecord(ReportPath);
            return saved == null ? null : CnProtocol.LoadSoloBattleReport(saved, userId);
        }

        public CnSoloBattleReceipt ConfirmSoloSettlement(string response)
        {
            CnSoloBattleReport pending = ReadPendingSoloSettlement();
            if (pending == null) throw new InvalidOperationException("本地缺少待确认的结算报告。");
            CnSoloBattleReceipt receipt = CnProtocol.ParseSoloBattleReceipt(response, pending);
            WriteDurable(ReceiptPath, receipt.Wire.ToString(Formatting.None), MaximumSettlementBytes);
            return receipt;
        }

        public CnSoloBattleReceipt ReadSoloSettlementReceipt()
        {
            JObject saved = ReadSettlementRecord(ReceiptPath);
            return saved == null ? null : CnProtocol.LoadSoloBattleReceipt(saved);
        }

        public void FinishSoloSettlement()
        {
            if (ReadSoloSettlementReceipt() == null) throw new InvalidOperationException("结算结果尚未确认。");
            // Keep the receipt through any interrupted cleanup, including after deleting the report.
            File.Delete(PendingBattlePath + ".rounds");
            File.Delete(PendingBattlePath);
            File.Delete(ReportPath);
            File.Delete(ReceiptPath);
        }

        private static JObject ReadSettlementRecord(string path)
        {
            if (!File.Exists(path)) return null;
            long size = new FileInfo(path).Length;
            if (size == 0 || size > MaximumSettlementBytes) throw new FormatException("本地战斗结算记录大小无效。");
            return JObject.Parse(File.ReadAllText(path, Encoding.UTF8),
                new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
        }

        public bool BeginHome()
        {
            if (HasPendingBattle) throw new InvalidOperationException("请先处理未提交的战斗记录。");
            bool unconfirmed = HomeUnconfirmed;
            Mark(homePath);
            return unconfirmed;
        }

        public void BeginCreate() { Mark(createPath); }
        public void ConfirmHome() { File.Delete(homePath); }
        public void ConfirmCharacterState() { File.Delete(createPath); }

        private static void Mark(string target)
        {
            if (File.Exists(target)) return;
            string staging = target + ".new";
            File.WriteAllText(staging, "pending\n", new UTF8Encoding(false));
            File.Move(staging, target);
        }
    }
}
