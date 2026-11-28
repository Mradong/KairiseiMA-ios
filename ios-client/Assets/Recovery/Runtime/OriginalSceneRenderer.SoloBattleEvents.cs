using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace Kairisei.Recovery
{
    public sealed partial class OriginalSceneRenderer
    {
        internal const string BattleAudioBundle = "recovery/battle-audio.dat";
        private const int BattlePartBreakSound = 1048000;
        private enum BattleEventKind { Shake, Tint, Effect, Sound }

        private readonly struct BattleDirectionEvent
        {
            public readonly BattleEventKind Kind;
            public readonly float Time, Duration, Shake;
            public readonly Color MapTint;
            public readonly GameObject Effect;
            public readonly AudioClip Sound;
            public readonly Transform Anchor;
            public readonly bool FollowAnchor;

            public BattleDirectionEvent(BattleEventKind kind, float time, float duration, float shake, Color mapTint) : this()
            {
                Kind = kind;
                Time = time;
                Duration = duration;
                Shake = shake;
                MapTint = mapTint;
            }

            public BattleDirectionEvent(float time, GameObject effect, Transform anchor, bool followAnchor) : this()
            {
                Kind = BattleEventKind.Effect;
                Time = time;
                Effect = effect;
                Anchor = anchor;
                FollowAnchor = followAnchor;
            }

            public BattleDirectionEvent(float time, AudioClip sound) : this()
            {
                Kind = BattleEventKind.Sound;
                Time = time;
                Sound = sound;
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
        private readonly List<GameObject> battleEffects = new List<GameObject>();
        private AudioSource battleSound;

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
                    events.Add(new BattleDirectionEvent(BattleEventKind.Tint, cue.time, BattleEventNumber(values[4]), 0, color));
                }
                else if (cue.functionName == "CameraShake")
                {
                    string[] values = cue.stringParameter.Split('/');
                    if (values.Length != 2) throw new InvalidDataException("Invalid Chimera camera shake: " + name);
                    events.Add(new BattleDirectionEvent(BattleEventKind.Shake, cue.time, BattleEventNumber(values[1]),
                        BattleEventNumber(values[0]), default));
                }
                else if (cue.functionName == "CreateEffect" || cue.functionName == "CreateNodeEffect")
                {
                    BattleDirectionEvent? effect = ReadBattleEffect(cue);
                    if (effect.HasValue) events.Add(effect.Value);
                }
                else if (cue.functionName == "PlaySE" && LoadBattleSound(cue.intParameter) is AudioClip sound)
                    events.Add(new BattleDirectionEvent(cue.time, sound));
            }
            shot.EventLength = clip.length;
            shot.Events = events.ToArray();
        }

        private AudioClip LoadBattleSound(int id)
        {
            if (id <= 0) return null;
            try
            {
                return content.LoadOptional<AudioClip>(BattleAudioBundle, "se-" + id.ToString(CultureInfo.InvariantCulture));
            }
            catch (InvalidDataException error)
            {
                Debug.LogWarning("Original battle sound " + id + ": " + error.Message);
                return null;
            }
        }

        private void PlayBattleSound(AudioClip clip)
        {
            float volume = Mathf.Clamp01(PlayerPrefs.GetFloat("SEVolume", 1));
            if (clip == null || volume == 0) return;
            if (battleSound == null)
            {
                GameObject source = battleWorldCamera.gameObject;
                if (FindFirstObjectByType<AudioListener>() == null) source.AddComponent<AudioListener>();
                battleSound = source.AddComponent<AudioSource>();
                battleSound.playOnAwake = false;
                battleSound.spatialBlend = 0;
            }
            battleSound.PlayOneShot(clip, volume);
        }

        private BattleDirectionEvent? ReadBattleEffect(AnimationEvent cue)
        {
            string[] values = cue.stringParameter.Split('/');
            string name = values[values.Length - 1].Trim().ToLowerInvariant();
            if (values.Length > 2 || !BattleAssetKey(name)) return null;
            // The generic EnemySkillSet cue uses an EeL script-driven effect.
            if (!name.StartsWith("ef_btl_3d_emt002", StringComparison.Ordinal)) return null;

            try
            {
                GameObject prefab = content.LoadOptional<GameObject>("effect/prefabs/prefab_btl_3d_emt002.dat",
                    "assets/resources/04_effect_assets/prefab/btl/3d/" + name + ".prefab");
                if (prefab != null)
                {
                    if (prefab.GetComponentInChildren<Renderer>(true) == null) return null;
                    Transform anchor = battleEnemy;
                    if (values.Length == 2)
                        foreach (Transform node in battleEnemy.GetComponentsInChildren<Transform>(true))
                            if (node.name == values[0])
                            {
                                anchor = node;
                                break;
                            }
                    return new BattleDirectionEvent(cue.time, prefab, anchor, cue.functionName == "CreateNodeEffect");
                }
                Debug.LogWarning("Original Chimera effect was not found: " + name);
            }
            catch (InvalidDataException error)
            {
                Debug.LogWarning("Original Chimera effect " + name + ": " + error.Message);
            }
            return null;
        }

        private void SpawnBattleEffect(BattleShot shot, BattleDirectionEvent cue)
        {
            // Sample the emitter pose at the authored cue even when a frame crosses the cue.
            shot.Motion.SampleAnimation(battleEnemyMotion.gameObject, Mathf.Min(cue.Time, shot.Motion.length));
            Transform parent = cue.FollowAnchor ? cue.Anchor : battleWorldRoot.transform;
            GameObject instance = Instantiate(cue.Effect, cue.Anchor.position, cue.Anchor.rotation, parent);
            foreach (Transform node in instance.GetComponentsInChildren<Transform>(true))
                node.gameObject.layer = BattleWorldLayer;
            battleEffects.Add(instance);
        }

        private void ClearBattleEffects()
        {
            foreach (GameObject effect in battleEffects)
                if (effect != null)
                {
                    effect.SetActive(false);
                    Destroy(effect);
                }
            battleEffects.Clear();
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
                switch (cue.Kind)
                {
                    case BattleEventKind.Tint:
                        battleTintFrom = BattleTintAt(start);
                        battleTintTo = cue.MapTint;
                        battleTintStart = start;
                        battleTintDuration = cue.Duration;
                        if (cue.Duration == 0) SetBattleMapTint(cue.MapTint);
                        break;
                    case BattleEventKind.Shake:
                        battleShakeStart = start;
                        battleShakeDuration = cue.Duration;
                        battleShakeStrength = cue.Shake;
                        break;
                    case BattleEventKind.Effect:
                        SpawnBattleEffect(shot, cue);
                        break;
                    case BattleEventKind.Sound:
                        PlayBattleSound(cue.Sound);
                        break;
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
