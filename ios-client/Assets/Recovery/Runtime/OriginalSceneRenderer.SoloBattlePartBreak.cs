using System;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Kairisei.Recovery
{
    public sealed partial class OriginalSceneRenderer
    {
        private const string PartBreakGauge = "battle-part-break-gauge";
        private const string PartBreakSign = "battle-part-break-sign";
        private const float PartBreakDuration = 1.5f;
        private Action<float> partBreakGaugeOpacity, partBreakSignOpacity;
        private Transform partBreakSignTransform;

        // PC 2.0.4 Battle_EnHp_Out_00 and Battle_CrushSign_Disp_00.
        private static class PartBreakMotion
        {
            public static readonly AnimationCurve Gauge = new AnimationCurve(
                new Keyframe(0, 1), new Keyframe(0.16666667f, 1), new Keyframe(0.6666666f, 0));
            public static readonly AnimationCurve Sign = new AnimationCurve(
                new Keyframe(0, 0, 6, 6), new Keyframe(0.16666667f, 1),
                new Keyframe(0.8333333f, 1, 0, -5.9999995f), new Keyframe(1, 0));
            public static readonly AnimationCurve Scale = new AnimationCurve(
                new Keyframe(0, 0, 11, 11), new Keyframe(0.1f, 1.1f), new Keyframe(0.16666667f, 1));
        }

        private void AddPartBreakHud(JArray nodes, JObject healthPlate, int member)
        {
            Vector2 center = BattleHealthCenter(member);
            var gauge = BattleNode(healthPlate, PartBreakGauge, EnemySet, center);
            gauge["scale"] = new JArray(150, 32, 1);
            nodes.Add(gauge);
            BattleLabel(nodes, PartBreakGauge + "-hp", PartBreakGauge, Vector2.zero, 15,
                $"敌方 {member - 4}  0/{soloBattle.MaximumHealth(member)}");
            nodes.Last["scale"] = new JArray(15f / 150, 15f / 32, 1);

            nodes.Add(new JObject {
                { "id", PartBreakSign }, { "parent", EnemySet }, { "name", "Battle_CrushSign" }, { "active", true },
                { "position", new JArray(0, 32, -190) }, { "scale", new JArray(1, 1, 1) },
                { "rotation", new JArray(0, 0, 0, 1) }, { "scripts", new JArray() }, { "widgets", new JArray() }
            });
            nodes.Add(new JObject {
                { "id", PartBreakSign + "-belt" }, { "parent", PartBreakSign }, { "name", "BeltBase" }, { "active", true },
                { "position", new JArray(0, 0, 55) }, { "scale", new JArray(950, 76, 1) },
                { "rotation", new JArray(0, 0, 0, 1) }, { "scripts", new JArray() },
                { "widgets", new JArray(new JObject {
                    { "id", PartBreakSign + "-belt" }, { "kind", "UISprite" }, { "enabled", true },
                    { "depth", 40 }, { "pivot", 4 }, { "spriteType", 1 }, { "color", new JArray(1, 1, 1, 1) },
                    { "resolved", new JObject {
                        // The installed work bundle includes this edition of the ExploreBt atlas.
                        { "texture", "original-71b8d000dd592c6f" },
                        { "uv", new JArray(0, (1024 - 362 - 80) / 1024f, 270 / 512f, 80 / 1024f) },
                        { "outer", new JArray(0, 362, 270, 80) }, { "inner", new JArray(135, 362, 5, 80) }
                    } }
                }) }
            });
            // Pinned enemy.csv rows 30020132–30020134.
            string part = member == 6 ? "火焰奇美拉之腕" : member == 7 ? "火焰奇美拉之右翼" : "火焰奇美拉之左翼";
            BattleLabel(nodes, PartBreakSign + "-name", PartBreakSign, new Vector2(0, 22), 38, part + " 破坏！");
            JToken label = nodes.Last["widgets"][0];
            label["depth"] = 41;
            label["pivot"] = 1;
            label["color"] = new JArray(235f / 255, 235f / 255, 235f / 255, 1);
        }

        private void BindPartBreakHud()
        {
            partBreakGaugeOpacity = BindOpacity(objects[SoloBattleScene + ":" + PartBreakGauge].transform);
            partBreakSignTransform = objects[SoloBattleScene + ":" + PartBreakSign].transform;
            partBreakSignOpacity = BindOpacity(partBreakSignTransform);
            SamplePartBreakHud();
        }

        private void SamplePartBreakHud()
        {
            partBreakGaugeOpacity?.Invoke(PartBreakMotion.Gauge.Evaluate(battleDirectionTime));
            if (partBreakSignTransform == null) return;
            // The original script holds the sign after the first 0.5s.
            float signTime = Mathf.Min(0.5f, battleDirectionTime);
            partBreakSignTransform.localScale = new Vector3(1, PartBreakMotion.Scale.Evaluate(signTime), 1);
            partBreakSignOpacity?.Invoke(PartBreakMotion.Sign.Evaluate(signTime));
        }

        private void ClearPartBreakHud()
        {
            partBreakGaugeOpacity = null;
            partBreakSignOpacity = null;
            partBreakSignTransform = null;
        }
    }
}
