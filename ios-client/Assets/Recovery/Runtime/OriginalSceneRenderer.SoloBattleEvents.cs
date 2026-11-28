using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace Kairisei.Recovery
{
    public sealed partial class OriginalSceneRenderer
    {
        private readonly struct BattleDirectionEvent
        {
            public readonly float Time, Duration, Shake;
            public readonly Color MapTint;
            public readonly bool ChangesMap;

            public BattleDirectionEvent(float time, float duration, float shake, Color mapTint, bool changesMap)
            {
                Time = time;
                Duration = duration;
                Shake = shake;
                MapTint = mapTint;
                ChangesMap = changesMap;
            }
        }

        private static readonly int BattleMapColor = Shader.PropertyToID("_Color");
        private readonly System.Random battleShakeRandom = new System.Random();
        private MaterialPropertyBlock battleMapProperties;
        private Renderer[] battleMapRenderers;
        private Renderer battleShadowRenderer;
        private Color battleMapTint = Color.white, battleTintFrom, battleTintTo;
        private float battleTintStart, battleTintDuration, battleShakeStart, battleShakeDuration, battleShakeStrength;
        private float battleShotStart;
        private int nextBattleEvent;

        private void BindBattleDirectionEvents(BattleShot shot, string name)
        {
            var clip = battleEnemy.GetComponent<Animation>()?.GetClip(name);
            if (clip == null) throw new InvalidDataException("Missing original Chimera event track: " + name);
            var events = new List<BattleDirectionEvent>();
            foreach (AnimationEvent cue in clip.events)
            {
                if (cue.functionName == "ChangeMapRGB")
                {
                    string[] values = cue.stringParameter.Split('/');
                    if (values.Length != 5) throw new InvalidDataException("Invalid Chimera map tint: " + name);
                    Color color = new Color(BattleEventNumber(values[0]), BattleEventNumber(values[1]),
                        BattleEventNumber(values[2]), BattleEventNumber(values[3])) / 255f;
                    events.Add(new BattleDirectionEvent(cue.time, BattleEventNumber(values[4]), 0, color, true));
                }
                else if (cue.functionName == "CameraShake")
                {
                    string[] values = cue.stringParameter.Split('/');
                    if (values.Length != 2) throw new InvalidDataException("Invalid Chimera camera shake: " + name);
                    events.Add(new BattleDirectionEvent(cue.time, BattleEventNumber(values[1]),
                        BattleEventNumber(values[0]), default, false));
                }
            }
            shot.EventLength = clip.length;
            shot.Events = events.ToArray();
        }

        private static float BattleEventNumber(string value)
        {
            if (!Single.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float number) ||
                !(number >= 0) || Single.IsInfinity(number))
                throw new InvalidDataException("Invalid Chimera event parameter: " + value);
            return number;
        }

        private void BindBattleMapTint(GameObject stage)
        {
            battleMapRenderers = stage.GetComponentsInChildren<Renderer>();
            battleShadowRenderer = battleEnemyMotion.transform.Find("chr_shadow")?.GetComponentInChildren<Renderer>();
            battleMapProperties ??= new MaterialPropertyBlock();
            if (battleShadowRenderer != null) SetBattleMapColor(battleShadowRenderer, new Color(0.25f, 0.25f, 0.25f, 1));
        }

        private void SampleBattleEvents(BattleShot shot, float time)
        {
            var events = shot.Events;
            while (events != null && nextBattleEvent < events.Length && events[nextBattleEvent].Time <= time)
            {
                BattleDirectionEvent cue = events[nextBattleEvent++];
                float start = battleShotStart + cue.Time;
                if (cue.ChangesMap)
                {
                    battleTintFrom = BattleTintAt(start);
                    battleTintTo = cue.MapTint;
                    battleTintStart = start;
                    battleTintDuration = cue.Duration;
                    if (cue.Duration == 0) SetBattleMapTint(cue.MapTint);
                }
                else
                {
                    battleShakeStart = start;
                    battleShakeDuration = cue.Duration;
                    battleShakeStrength = cue.Shake;
                }
            }
            SetBattleMapTint(BattleTintAt(battleShotStart + time));
        }

        private Color BattleTintAt(float time)
        {
            return battleTintDuration > 0
                ? Color.Lerp(battleTintFrom, battleTintTo, (time - battleTintStart) / battleTintDuration)
                : battleMapTint;
        }

        private void SetBattleMapTint(Color color)
        {
            if (color.Equals(battleMapTint)) return;
            battleMapTint = color;
            foreach (Renderer renderer in battleMapRenderers) SetBattleMapColor(renderer, color);
            if (battleShadowRenderer != null)
                SetBattleMapColor(battleShadowRenderer, color * new Color(0.25f, 0.25f, 0.25f, 1));
        }

        private void SetBattleMapColor(Renderer renderer, Color color)
        {
            renderer.GetPropertyBlock(battleMapProperties);
            battleMapProperties.SetColor(BattleMapColor, color);
            renderer.SetPropertyBlock(battleMapProperties);
        }

        private void ApplyBattleCameraShake(Transform camera)
        {
            // The original uses a random direction around the forward axis and tapers the second half.
            float remaining = battleShakeStart + battleShakeDuration - (battleShotStart + battleDirectionTime);
            if (battleShakeDuration <= 0 || remaining <= 0) return;
            float strength = battleShakeStrength * Mathf.Clamp01(2 * remaining / battleShakeDuration);
            var axis = Quaternion.AngleAxis((float)battleShakeRandom.NextDouble() * 360, camera.forward);
            camera.rotation = Quaternion.LookRotation(camera.forward + axis * camera.up * strength);
        }
    }
}
