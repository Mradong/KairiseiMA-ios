using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Kairisei.Recovery
{
    public sealed partial class OriginalSceneRenderer
    {
        private const string SoloResultScene = "Result";
        private const int ResultRewardsPerPage = 4;

        private void RenderSoloResult(Dictionary<string, JObject> source, CnSoloBattleReceipt receipt, Action returnHome, int firstReward)
        {
            var nodes = new Dictionary<string, JObject>();
            foreach (string id in new[] {
                "130",             // Bg_Result00
                "52", "288",       // ClearInfoSet
                "472", "422",      // Gold
                "380", "248",      // EXP
                "532", "107", "439", "356", "141", // Battle points
                "124",             // Reward list
                "386",             // NextBtn
            })
                CopyWorkNode(source, nodes, id);

            JObject background = (JObject)nodes["130"]["widgets"][0];
            JArray nativeSize = (JArray)background["resolved"]["imageSize"];
            float ratio = (float)nativeSize[0] / (float)nativeSize[1];
            float width = Mathf.Max(640 * sceneCamera.aspect, 640 * ratio);
            nodes["130"]["scale"] = new JArray(width, width / ratio, 1);
            background["depth"] = -40;

            SetWorkAxis(nodes["456"], 0, 0);
            SetWorkAxis(nodes["436"], 0, 0);
            SetWorkAxis(nodes["95"], 0, 0);
            nodes["386"]["position"] = new JArray(0, 27, 0);
            nodes["386"]["scale"] = new JArray(165, 78, 1);
            nodes["386"]["widgets"][0]["pivot"] = 4;
            nodes["386"]["deckAction"] = "result-next";

            var rewards = receipt.Rewards.Cast<JObject>().ToArray();
            nodes["52"]["widgets"][0]["text"] = receipt.Cleared ? "战斗胜利" : "战斗失败";
            nodes["422"]["widgets"][0]["text"] = "+" + SumResultReward(rewards, 4);
            nodes["248"]["widgets"][0]["text"] = "+" + SumResultReward(rewards, 0);
            nodes["107"]["widgets"][0]["text"] = "+" + SumResultReward(rewards, 12);
            nodes["439"]["widgets"][0]["text"] = $"{receipt.BattlePoints}/{receipt.MaximumBattlePoints}";
            float bpFraction = receipt.MaximumBattlePoints > 0
                ? Mathf.Clamp01((float)receipt.BattlePoints / receipt.MaximumBattlePoints) : 0;
            nodes["141"]["scale"][0] = 390 * bpFraction;
            nodes["141"]["active"] = bpFraction > 0;

            // The exported list item is parked offscreen. Move its authored
            // card base and label cells into the visible item list.
            nodes["124"]["parent"] = "403";
            nodes["124"]["position"] = new JArray(205, 120, 0);
            var tileTemplate = source["91"];
            var output = new JArray(nodes.Values);
            BattleLabel(output, "result-rewards", "124", new Vector2(0, 30), 26, "结算奖励");
            if (rewards.Length == 0)
                BattleLabel(output, "result-empty", "124", new Vector2(0, -28), 23, "无奖励");
            int shown = Math.Min(ResultRewardsPerPage, rewards.Length - firstReward);
            for (int index = 0; index < shown; index++)
            {
                string slot = "result-reward-" + index;
                int y = -24 - index * 57;
                JObject reward = rewards[firstReward + index];
                if (IsSoloCardReward(reward))
                {
                    JObject card = WorkCardDefinition((long)reward["reward_typeid"]);
                    string portrait = WorkCardPortrait((long?)card?["normalPicture"] ?? 0);
                    if (portrait != null)
                    {
                        var at = new Vector2(-138, y);
                        JObject tile = BattleNode(tileTemplate, slot, "124", at);
                        tile["scale"] = new JArray(46, 46, 1);
                        output.Add(tile);
                        JObject image = BattleNode(tileTemplate, slot + "-portrait", "124", at);
                        image["scale"] = new JArray(41, 41, 1);
                        image["widgets"][0]["depth"] = 2;
                        image["widgets"][0]["resolved"] = new JObject { { "texture", portrait }, { "uv", new JArray(0, 0, 1, 1) } };
                        output.Add(image);
                    }
                }
                string sourceLabel = SoloResultRewardLabel(reward);
                if (sourceLabel != null)
                    BattleLabel(output, slot + "-source", "124", new Vector2(16, y + 13), 15, sourceLabel);
                BattleLabel(output, slot + "-caption", "124", new Vector2(16, sourceLabel == null ? y : y - 10),
                    22, DescribeSoloReward(reward));
            }

            int next = firstReward + shown;
            deckActions.Clear();
            deckActions["result-next"] = next < rewards.Length
                ? (Action)(() => RenderSoloResult(source, receipt, returnHome, next))
                : returnHome;
            workPage = null;
            CloseDialog();
            ShowScene(SoloResultScene, new JObject { { "name", SoloResultScene }, { "nodes", output } });
        }

        private static long SumResultReward(IEnumerable<JObject> rewards, long type)
        {
            return rewards.Where(reward => (long)reward["type"] == type).Sum(reward => (long)reward["num"]);
        }

        private static bool IsSoloCardReward(JObject reward)
        {
            long type = (long)reward["type"];
            return type == 6 || type == 13;
        }

        private static string SoloResultRewardLabel(JObject reward)
        {
            string source = (string)reward["source"];
            if (source == CnProtocol.SoloFirstClearRewards) return "首次通关奖励";
            if (source == CnProtocol.SoloResultRewards && IsSoloCardReward(reward)) return "战斗掉落";
            return null;
        }
    }
}
