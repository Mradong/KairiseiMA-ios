using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Kairisei.Recovery
{
    public sealed partial class OriginalSceneRenderer
    {
        private const string SoloBattleScene = "SoloBattle";
        private const string SoloContinueWindow = "Cmn_WindowContinue";
        private const string HandGroup = "1061268324235159", EnemySet = "1630643969539439", TurnPlate = "1215879266689626";
        private const string PassButton = "1085275382694935", ConfirmButton = "1194081240383615";
        private readonly List<CnBattleCardSelection> soloPicks = new List<CnBattleCardSelection>();
        private readonly Dictionary<string, Texture2D> battlePortraitTextures = new Dictionary<string, Texture2D>(StringComparer.Ordinal);
        private readonly HashSet<string> visibleBattlePortraits = new HashSet<string>(StringComparer.Ordinal);
        private JObject battlePortraitCatalog;
        private CnSoloBattleSession soloBattle;
        private int focusedBattleSlot;

        public void ShowSoloBattle(CnSoloBattleSession session)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            if (!CanOpenWork()) return;
            soloBattle = session;
            soloPicks.Clear();
            focusedBattleSlot = 0;
            CloseDialog();
            RenderSoloBattle();
        }

        private void RenderSoloBattle()
        {
            var source = WorkNodeIndex("BattleUI");
            JObject healthPlate = WorkNodeIndex("TeamBtUI")["1243736805655561"];
            var nodes = new Dictionary<string, JObject>();
            deckActions.Clear();
            workPage = null;
            SyncSoloBattleWorld();
            ClearPartBreakHud();
            if (battleDirection != null)
            {
                CopyWorkNode(source, nodes, PassButton);
                SetWorkAxis(nodes["1703931505913403"], 0, 0);
                nodes[PassButton]["active"] = true;
                string skip = battleDirection[0].Playlist == BattleEntryPlaylist ? "battle-skip-entry" : "battle-skip-skill";
                nodes[PassButton]["deckAction"] = skip;
                deckActions.Add(skip, FinishBattleDirection);
                int retiringMember = battleDirection[battleDirectionIndex].RetiringMember;
                if (retiringMember != 0) CopyWorkNode(source, nodes, EnemySet);
                var directionNodes = new JArray(nodes.Values);
                if (retiringMember != 0)
                {
                    AddCombatantHealth(healthPlate, directionNodes, selecting: false);
                    AddPartBreakHud(directionNodes, healthPlate, retiringMember);
                }
                ShowScene(SoloBattleScene, new JObject { { "name", SoloBattleScene }, { "nodes", directionNodes } });
                if (retiringMember != 0) BindPartBreakHud();
                return;
            }
            foreach (string id in new[] { HandGroup, EnemySet, TurnPlate, "1875609422105747" }) CopyWorkNode(source, nodes, id);
            // Use the neutral TeamBtUI strip for live numbers. The original turn
            // plate has a remaining-turn caption baked into its texture.
            nodes[TurnPlate]["widgets"] = healthPlate["widgets"].DeepClone();
            foreach (string id in new[] { "1884547391421755", "1722951815217645", "1711914853252429" }) SetWorkAxis(nodes[id], 1, 0);
            bool selecting = soloBattle.Phase == CnSoloBattlePhase.Selecting;
            bool complete = soloBattle.Phase == CnSoloBattlePhase.Victory || soloBattle.Phase == CnSoloBattlePhase.Defeat;
            bool awaiting = soloBattle.Phase == CnSoloBattlePhase.AwaitingContinue;
            bool actionable = selecting || complete || awaiting || soloBattle.Phase == CnSoloBattlePhase.NextWave;
            if (actionable)
            {
                bool pass = selecting && soloPicks.Count == 0;
                string button = pass ? PassButton : ConfirmButton;
                CopyWorkNode(source, nodes, button);
                nodes[button]["active"] = true;
                SetWorkAxis(nodes["1703931505913403"], 0, 0);
                nodes[button]["deckAction"] = "battle-submit";
                deckActions.Add("battle-submit", complete ? (Action)owner.SettleOriginalSoloBattle :
                    awaiting ? (Action)owner.ShowSoloContinueDecision : CommitSoloBattle);
                if (!pass)
                {
                    // Battle.prefab's Battle_T_EndBtn_00 sits on the same 1024×2048 atlas as Pass_Buddy.
                    nodes[button]["widgets"][0]["resolved"] = new JObject {
                        { "texture", source[PassButton]["widgets"][0]["resolved"]["texture"] },
                        { "uv", new JArray(419.0 / 1024, (2048 - 396 - 146.0) / 2048, 146.0 / 1024, 146.0 / 2048) }
                    };
                }
            }
            var output = new JArray(nodes.Values);
            int remainingCost = soloBattle.AvailableCost(1) - soloPicks.Sum(pick => soloBattle.Hand(1).First(card => card.Slot == pick.Slot).Cost);
            BattleLabel(output, "battle-cost", "1918264173551851", new Vector2(-170, 0), 19,
                $"费用 {remainingCost}/{soloBattle.AvailableCost(1)}");
            BattleLabel(output, "battle-turn", "1924050743934937", Vector2.zero, 17, $"第 {soloBattle.Turn} 回合");
            string status = soloBattle.Phase switch
            {
                CnSoloBattlePhase.NextWave => "进入下一波",
                CnSoloBattlePhase.Victory => "战斗胜利 · 查看结算",
                CnSoloBattlePhase.Defeat => "战斗失败 · 查看结算",
                CnSoloBattlePhase.AwaitingContinue => "等待续关决定",
                CnSoloBattlePhase.Faulted => "战斗暂停",
                _ => focusedBattleSlot > 0 ? "请选择目标" : $"第 {soloBattle.Wave} 波",
            };
            BattleLabel(output, "battle-status", EnemySet, new Vector2(0, 70), 22, status);
            AddCombatantHealth(healthPlate, output, selecting);
            if (selecting)
                for (int index = 0; index < soloBattle.Hand(1).Count; index++)
                    AddBattleCard(source, output, soloBattle.Hand(1)[index], index, remainingCost);
            ShowScene(SoloBattleScene, new JObject { { "name", SoloBattleScene }, { "nodes", output } });
            if (awaiting) owner.ShowSoloContinueDecision();
        }

        internal void ConfirmSoloContinue(string message, long? crystals, Action pay, Action decline)
        {
            // Older work manifests used the original common confirmation.
            JObject definition = workDefinitions?.OfType<JObject>().FirstOrDefault(item => (string)item["name"] == SoloContinueWindow);
            if (definition == null)
            {
                ShowConfirmation("续关", message, "续关", pay, "不续关", decline);
                return;
            }
            var source = WorkNodeIndex(SoloContinueWindow);
            var nodes = new Dictionary<string, JObject>();
            var labels = new Dictionary<string, string> {
                { "1161607090078389", "是否续关？" },
                { "1977153420339851", "已掉落" },
                { "1705390221481576", DescribeContinueDrops() },
                { "1256069497284392", "放弃续关将失去本场获得的掉落。" },
                { "1632457200066912", message },
                { "1302127217294661", "持有水晶" },
                { "1642988549198181", crystals?.ToString() ?? "—" },
                { "1703437598541787", "续关" },
                { "1243736805655561", "不续关" },
            };
            foreach (string id in labels.Keys.Concat(new[] { "1002669891404536", "1470112387431263", "1313026266067498",
                "1017697238300914", "1969106005120503", "1618682377417806", "1099118695303065" }))
                CopyWorkNode(source, nodes, id);
            foreach (var label in labels)
                nodes[label.Key]["widgets"][0]["text"] = label.Value;
            if (nodes["1730242686860875"]["position"] is JArray panel)
                panel[0] = 0; // The separate leader illustration is not mounted by this renderer.
            SetWorkAxis(nodes["1969106005120503"], 0, 17);
            SetWorkAxis(nodes["1642988549198181"], 0, 39);
            nodes["1618682377417806"]["deckAction"] = "continue-pay";
            nodes["1099118695303065"]["deckAction"] = "continue-decline";
            deckActions["continue-pay"] = () => { CloseDialog(); pay(); };
            deckActions["continue-decline"] = () => { CloseDialog(); decline(); };
            ShowDialog(SoloContinueWindow, new JObject { { "name", SoloContinueWindow }, { "nodes", new JArray(nodes.Values) } });
        }

        private string DescribeContinueDrops()
        {
            string[] drops = soloBattle.EarnedDrops().Select(DescribeSoloReward).ToArray();
            return drops.Length == 0 ? "未掉落任何物品" : String.Join("  ·  ", drops);
        }

        public void ShowSoloSettlement(CnSoloBattleReceipt receipt, Action returnHome)
        {
            if (receipt.Rejection != null)
            {
                ShowConfirmation("结算失败", receipt.Rejection, "回主页", returnHome);
                return;
            }
            if (CanOpenWork() && workDefinitions.OfType<JObject>().Any(scene => (string)scene["name"] == SoloResultScene))
            {
                var result = WorkNodeIndex(SoloResultScene);
                if (result["130"]["widgets"][0]["resolved"] is JObject &&
                    result["386"]["widgets"][0]["resolved"] is JObject)
                {
                    RenderSoloResult(result, receipt, returnHome, 0);
                    return;
                }
            }
            string title = receipt.Cleared ? "战斗胜利" : "战斗失败";
            var lines = new List<string> { $"战斗点 {receipt.BattlePoints}/{receipt.MaximumBattlePoints}" };
            lines.AddRange(receipt.Rewards.Cast<JObject>().Select(reward =>
            {
                string source = SoloResultRewardLabel(reward);
                string description = DescribeSoloReward(reward);
                return source == null ? description : source + " · " + description;
            }));
            ShowSoloSettlementPage(title, lines, 0, returnHome);
        }

        private string DescribeSoloReward(JObject reward)
        {
            long type = (long)reward["type"], id = (long)reward["reward_typeid"];
            string name = type switch
            {
                0 => "经验", 4 => "金币", 6 => WorkCardName(id, WorkCardDefinition(id)),
                8 => $"道具 {id}", 9 => "友情点", 10 => "水晶", 12 => "战斗点",
                13 => WorkCardDefinition(id) is JObject material ? WorkCardName(id, material) : $"堆叠卡牌 {id}",
                15 => $"球 {id}", 19 => $"伙伴 {id}", _ => $"奖励 {type}/{id}"
            };
            return $"{name} × {(long)reward["num"]}";
        }

        private void ShowSoloSettlementPage(string title, List<string> lines, int offset, Action returnHome)
        {
            const int pageSize = 5;
            bool more = offset + pageSize < lines.Count;
            Action proceed = more ? (Action)(() => ShowSoloSettlementPage(title, lines, offset + pageSize, returnHome)) : returnHome;
            ShowConfirmation(title, String.Join("\n", lines.Skip(offset).Take(pageSize)), more ? "下一页" : "回主页", proceed);
        }

        private void AddCombatantHealth(JObject plate, JArray output, bool selecting)
        {
            var party = battlePortraitCatalog?["parties"]?[soloBattle.EnemyPartyId.ToString(CultureInfo.InvariantCulture)] as JArray;
            for (int member = 1; member <= 11; member++)
            {
                long hp = soloBattle.Health(member), maximum = soloBattle.MaximumHealth(member);
                bool ally = member <= 4;
                if (maximum <= 0 || (!ally && hp <= 0)) continue;
                string key = "battle-target-" + member;
                Vector2 center = BattleHealthCenter(member);
                JObject tile = BattleNode(plate, key, EnemySet, center);
                tile["scale"] = new JArray(150, 32, 1);
                if (selecting && focusedBattleSlot > 0 && hp > 0 && (ally || soloBattle.IsTargetable(member)))
                {
                    int target = member;
                    tile["deckAction"] = key;
                    deckActions.Add(key, () => SelectBattleTarget(target));
                }
                int slot = member - 5;
                if (battleWorldRoot == null && party != null && slot >= 0 && slot < party.Count)
                {
                    string picture = ((long)party[slot]).ToString(CultureInfo.InvariantCulture);
                    if (battlePortraitCatalog["portraits"][picture] is JArray portrait)
                        AddBattlePortrait(output, key + "-portrait", center + new Vector2(0, 70), portrait);
                }
                output.Add(tile);
                BattleLabel(output, key + "-hp", EnemySet, center, 15,
                    $"{(ally ? "我方" : "敌方")} {(ally ? member : member - 4)}  {hp}/{maximum}");
            }
        }

        private static Vector2 BattleHealthCenter(int member)
        {
            bool ally = member <= 4;
            float x = ally ? (member - 2.5f) * 156 : ((member - 5) % 4 - 1.5f) * 170;
            float y = ally ? -35 : 144 + 46 * ((member - 5) / 4);
            return new Vector2(x, y);
        }

        private static void AddBattlePortrait(JArray output, string id, Vector2 position, JArray portrait)
        {
            output.Add(new JObject {
                { "id", id }, { "parent", EnemySet }, { "name", "EnemyPortrait" }, { "active", true },
                { "position", new JArray(position.x, position.y, 0) }, { "scale", new JArray(166, 166, 1) },
                { "rotation", new JArray(0, 0, 0, 1) }, { "scripts", new JArray() },
                { "widgets", new JArray(new JObject { { "id", id }, { "kind", "UITexture" },
                    { "enabled", true }, { "depth", -1 }, { "pivot", 4 }, { "color", new JArray(1, 1, 1, 1) },
                    { "battlePortrait", portrait.DeepClone() } }) }
            });
        }

        private Texture2D LoadBattlePortrait(JArray portrait)
        {
            string bundle = (string)portrait[0], address = (string)portrait[1];
            string key = bundle + ":" + address;
            if (!battlePortraitTextures.TryGetValue(key, out Texture2D image))
            {
                image = content.LoadOptional<Texture2D>(bundle, address);
                if (image == null) return null; // Older resource sets omit the original enemy packages.
                battlePortraitTextures.Add(key, image);
            }
            visibleBattlePortraits.Add(key);
            return image;
        }

        private void ReleaseHiddenBattlePortraits()
        {
            foreach (string key in battlePortraitTextures.Keys.Where(key => !visibleBattlePortraits.Contains(key)).ToArray())
            {
                if (battlePortraitTextures[key] != null) Resources.UnloadAsset(battlePortraitTextures[key]);
                battlePortraitTextures.Remove(key);
            }
        }

        private void AddBattleCard(Dictionary<string, JObject> source, JArray output, CnBattleHandCard card, int index, int remainingCost)
        {
            string key = "battle-card-" + card.Slot;
            var center = new Vector2(index * 136, 0);
            JObject frame = BattleNode(source["1566389953100910"], key, HandGroup, center);
            int pickIndex = soloPicks.FindIndex(pick => pick.Slot == card.Slot);
            if (pickIndex >= 0 || (!card.Sealed && card.Cost <= remainingCost))
            {
                frame["deckAction"] = key;
                deckActions.Add(key, () => ToggleBattleCard(card.Slot));
            }
            output.Add(frame);
            JObject definition = WorkCardDefinition(card.CardId);
            string portrait = WorkCardPortrait((long?)definition?["normalPicture"] ?? 0);
            if (portrait != null)
            {
                JObject icon = BattleNode(source["1548862692844868"], key + "-portrait", HandGroup, center);
                icon["widgets"][0]["resolved"] = new JObject { { "texture", portrait }, { "uv", new JArray(0, 0, 1, 1) } };
                output.Add(icon);
            }
            BattleLabel(output, key + "-name", HandGroup, center + new Vector2(0, -75), 12, WorkCardName(card.CardId, definition));
            string cost = pickIndex < 0 ? (card.Sealed ? "封印" : "") : "已选";
            if (pickIndex >= 0 && soloPicks[pickIndex].Target > 0)
            {
                int member = soloPicks[pickIndex].Target;
                cost = member <= 4 ? $"我方 {member}" : $"敌方 {member - 4}";
            }
            if (pickIndex >= 0)
            {
                JObject badge = BattleNode(source["1537582596312083"], key + "-selected", HandGroup, center + new Vector2(0, 31));
                badge["active"] = true;
                output.Add(badge);
            }
            BattleLabel(output, key + "-cost", HandGroup, center + new Vector2(0, 74), 15, $"{cost} {card.Cost}");
        }

        private static JObject BattleNode(JObject template, string id, string parent, Vector2 at)
        {
            var node = (JObject)template.DeepClone();
            node["id"] = id;
            node["parent"] = parent;
            node["position"] = new JArray(at.x, at.y, 0);
            node["enterAnimation"] = null;
            return node;
        }

        private static void BattleLabel(JArray output, string id, string parent, Vector2 at, int size, string text)
        {
            output.Add(new JObject {
                { "id", id }, { "parent", parent }, { "name", "BattleLabel" }, { "active", true },
                { "position", new JArray(at.x, at.y, -2) }, { "scale", new JArray(size, size, 1) },
                { "rotation", new JArray(0, 0, 0, 1) }, { "scripts", new JArray() },
                { "widgets", new JArray(new JObject { { "id", id }, { "kind", "UILabel" }, { "enabled", true },
                    { "depth", 12 }, { "pivot", 4 }, { "color", new JArray(1, 1, 1, 1) }, { "text", text } }) }
            });
        }

        private void ToggleBattleCard(int slot)
        {
            int index = soloPicks.FindIndex(pick => pick.Slot == slot);
            if (index < 0) soloPicks.Add(new CnBattleCardSelection(slot, 0));
            else soloPicks.RemoveAt(index);
            focusedBattleSlot = index < 0 ? slot : (soloPicks.Count == 0 ? 0 : soloPicks[soloPicks.Count - 1].Slot);
            RenderSoloBattle();
        }

        private void SelectBattleTarget(int member)
        {
            int index = soloPicks.FindIndex(pick => pick.Slot == focusedBattleSlot);
            if (index < 0) return;
            soloPicks[index] = new CnBattleCardSelection(focusedBattleSlot, member);
            RenderSoloBattle();
        }

        private void CommitSoloBattle()
        {
            try
            {
                if (soloBattle.Phase == CnSoloBattlePhase.NextWave) soloBattle.AdvanceWave();
                else
                {
                    soloBattle.SubmitSoloTurn(soloPicks.ToArray());
                    TryStartBattleRoundDirection();
                }
                soloPicks.Clear();
                focusedBattleSlot = 0;
                RenderSoloBattle();
            }
            catch (Exception error) when (error is InvalidOperationException || error is System.IO.IOException || error is FormatException)
            {
                ShowWorkError(error.Message, null);
            }
        }
    }
}
