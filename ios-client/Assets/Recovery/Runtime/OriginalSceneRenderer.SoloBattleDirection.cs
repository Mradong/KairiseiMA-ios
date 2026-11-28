using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Kairisei.Recovery
{
    public sealed partial class OriginalSceneRenderer
    {
        private const string ChimeraActionBundle = "main_c/chr/chr_emt_00201_txt.dat";
        private const string ChimeraAnimationBundle = "main_n/chr/chr_emt_002_anm.dat";
        private const string ChimeraActionPath = "assets/resources/text/action/emt_00201/";
        private const string ChimeraAnimationPath = "assets/resources/01_character_assets/enemy/emt_002/";
        private const string BattleIdleAnimation = "mot_0000_wait";
        private const string BattleEntryPlaylist = "enemy_entry";

        private Transform battleEnemy;
        private Animation battleEnemyMotion;
        private BattleShot[] battleDirection;
        private int battleDirectionIndex;
        private float battleDirectionTime;
        private Quaternion battleCameraBaseRotation;
        private BattleView battleView;

        private sealed class BattleShot
        {
            public AnimationClip Motion;
            public AnimationClip Camera;
            public AnimationCurve FieldOfView;
            public BattleView View;
            public string Playlist;
            public int RoleId, RetiringMember;
            public float EventLength;
            public BattleDirectionEvent[] Events;
            public float Length => RetiringMember != 0 ? PartBreakDuration
                : Mathf.Max(EventLength, Camera == null ? Motion.length : Mathf.Max(Motion.length, Camera.length));
        }

        private void TryStartBattleEntry()
        {
            StartBattleDirection(ReadChimeraPlaylist(BattleEntryPlaylist, 0));
        }

        private void TryStartBattleRoundDirection()
        {
            if (battleEnemyMotion == null || battleWorldSession != soloBattle || battleWorldWave != soloBattle.Wave) return;
            var shots = new List<BattleShot>();
            foreach (CnEnemyCue cue in soloBattle.LastEnemyCues)
            {
                if (cue.Kind == CnEnemyCueKind.PartBreak)
                {
                    if (cue.Member >= 6 && cue.Member <= 8)
                    {
                        AudioClip clip = LoadBattleSound(BattlePartBreakSound);
                        shots.Add(new BattleShot { RetiringMember = cue.Member, View = battlePlacement.All,
                            Events = clip == null ? null : new[] { new BattleDirectionEvent(0, clip) } });
                    }
                    continue;
                }
                string playlist = ChimeraSkillPlaylist(cue);
                if (playlist != null) shots.AddRange(ReadChimeraPlaylist(playlist, cue.RoleId));
            }
            StartBattleDirection(shots);
        }

        // PC 2.0.4 skill_role_enemy.csv, playlist_name and charge_playlist_name
        // for the six skill roles used by enemy party 30020102.
        private static string ChimeraSkillPlaylist(CnEnemyCue cue)
        {
            bool charge = cue.Kind == CnEnemyCueKind.Charge;
            switch (cue.RoleId)
            {
                case 30201211: return charge ? null : "enemy_skill0";
                case 30201212: return charge ? "enemy_skill_sp_set" : "enemy_skill_sp1";
                case 30201221: return charge ? null : "enemy_a_skill0";
                case 30201222: return charge ? "enemy_a_skill_sp_set" : "enemy_a_skill_sp0";
                case 30201231: return charge ? "enemy_b_skill_sp_set" : "enemy_b_skill_sp0";
                case 30201241: return charge ? "enemy_c_skill_sp_set" : "enemy_c_skill_sp0";
                default: return null;
            }
        }

        private List<BattleShot> ReadChimeraPlaylist(string playlist, int roleId)
        {
            try
            {
                TextAsset list = content.LoadOptional<TextAsset>(ChimeraActionBundle,
                    ChimeraActionPath + "playlist/" + playlist + ".txt");
                var shots = new List<BattleShot>();
                if (list == null) return shots;

                using (var reader = new StringReader(list.text))
                {
                    for (string name = reader.ReadLine(); name != null; name = reader.ReadLine())
                    {
                        name = name.Trim();
                        if (name.Length == 0 || name.StartsWith("#,", StringComparison.Ordinal)) continue;
                        var shot = ReadBattleShot(name);
                        shot.Playlist = playlist;
                        shot.RoleId = roleId;
                        shots.Add(shot);
                    }
                }
                if (shots.Count == 0) throw new InvalidDataException("The original Chimera playlist is empty: " + playlist);
                return shots;
            }
            catch (InvalidDataException error)
            {
                Debug.LogWarning("Battle " + ChimeraParty + " direction: " + error.Message);
                return new List<BattleShot>();
            }
        }

        private BattleShot ReadBattleShot(string name)
        {
            if (!BattleAssetKey(name)) throw new InvalidDataException("Invalid Chimera action name: " + name);
            TextAsset script = content.Load<TextAsset>(ChimeraActionBundle, ChimeraActionPath + "actionlist/" + name + ".txt");
            string motion = null, events = null;
            string[] camera = null;
            using (var reader = new StringReader(script.text))
            {
                for (string line = reader.ReadLine(); line != null; line = reader.ReadLine())
                {
                    string[] row = line.Split(',');
                    if (row[0] == "Enemy" && row.Length == 5)
                    {
                        motion = row[2];
                        events = row[3];
                    }
                    if (row[0] == "Camera" && row.Length == 6) camera = row;
                }
            }
            if (!BattleAssetKey(motion) || !BattleAssetKey(events) || camera == null)
                throw new InvalidDataException("Invalid Chimera action script: " + name);

            var shot = new BattleShot { Motion = LoadChimeraClip("motion", motion) };
            BindBattleDirectionEvents(shot, events);
            switch (camera[1])
            {
                case "Animation" when camera[4] == "Enemy" && BattleAssetKey(camera[2]) && BattleAssetKey(camera[3]):
                    shot.Camera = LoadChimeraClip("camera", camera[2]);
                    shot.FieldOfView = ReadChimeraFieldOfView(camera[3]);
                    break;
                case "All" when camera[4] == "Root":
                    shot.View = battlePlacement.All;
                    break;
                case "Target" when camera[4] == "Root" && battlePlacement.Target.IsValid:
                    shot.View = battlePlacement.Target;
                    break;
                default:
                    throw new InvalidDataException("Unsupported Chimera action camera: " + name);
            }
            return shot;
        }

        private AnimationClip LoadChimeraClip(string kind, string name)
        {
            AnimationClip clip = kind == "motion" && name == BattleIdleAnimation
                ? battleEnemyMotion.GetClip(name)
                : content.Load<AnimationClip>(ChimeraAnimationBundle, ChimeraAnimationPath + kind + "/" + name + ".anim");
            if (clip.length <= 0) throw new InvalidDataException("Empty Chimera animation: " + name);
            return clip;
        }

        private static bool BattleAssetKey(string name)
        {
            if (String.IsNullOrEmpty(name)) return false;
            foreach (char character in name)
                if (!(character >= 'a' && character <= 'z') && !(character >= '0' && character <= '9') && character != '_')
                    return false;
            return true;
        }

        // Values and Hermite tangents from the original camera_event clips.
        // Their field_of_view binding belongs to the legacy camera MonoBehaviour.
        private static AnimationCurve ReadChimeraFieldOfView(string name)
        {
            switch (name)
            {
                case "cm_event_0010_entry_0":
                    return new AnimationCurve(new Keyframe(0, 100, 0, 0), new Keyframe(2, 25, -37.5f, -37.5f));
                case "cm_event_0010_entry_1":
                    return AnimationCurve.Constant(0, 2.13333344f, 60);
                case "cm_event_0010_entry_2":
                    return new AnimationCurve(new Keyframe(0, 20, 0, 0),
                        new Keyframe(0.966666639f, 34, 10.0778732f, 10.0778732f),
                        new Keyframe(1.13333333f, 35, 0, 28.8586769f),
                        new Keyframe(1.4f, 40, 9.173645f, 9.173645f),
                        new Keyframe(2.63333344f, 45, 0, 0), new Keyframe(2.8f, 45, 0, 0));
                case "cm_event_0220_skill_sp0_0":
                    return new AnimationCurve(new Keyframe(0, 20, 0, 0), new Keyframe(1, 20, 0, 95.86913f),
                        new Keyframe(1.26666665f, 44, 9.123464f, 9.123464f), new Keyframe(1.66666663f, 45, 0, 0),
                        new Keyframe(2.66666675f, 44, -2.25f, -2.25f), new Keyframe(3.66666675f, 40.5f, -2.37500024f, -2.37500024f),
                        new Keyframe(4.0666666f, 40, 0, 25.31961f), new Keyframe(4.133333f, 43.5f, 90.597374f, 90.597374f),
                        new Keyframe(4.2f, 65, 28.0088959f, 28.0088959f), new Keyframe(4.5333333f, 68, 0, 0),
                        new Keyframe(7.33333349f, 68, 0, 0));
                case "cm_event_0320_a_skill_sp0_0":
                    return new AnimationCurve(new Keyframe(0, 15, 0, 0), new Keyframe(1, 20, 14.0641956f, 14.0641956f),
                        new Keyframe(1.33333337f, 30, 0, 0), new Keyframe(2.66666675f, 30, 0, 439.665558f),
                        new Keyframe(2.76666665f, 45, 0, 0), new Keyframe(3.2f, 45, 0, 0));
                case "cm_event_0420_b_skill_sp0_0":
                case "cm_event_0520_c_skill_sp0_0":
                    return AnimationCurve.Constant(0, 2.66666675f, 40);
                case "cm_event_0420_b_skill_sp0_1":
                    return new AnimationCurve(new Keyframe(0, 65, 0, 0), new Keyframe(0.9f, 65, 0, 33.4075127f),
                        new Keyframe(1.3f, 70, 0, 0), new Keyframe(2.63333344f, 70, 0, 0));
                case "cm_event_0520_c_skill_sp0_1":
                    return new AnimationCurve(new Keyframe(0, 60, 0, 0), new Keyframe(0.9f, 60, 0, 76.9448f),
                        new Keyframe(1.3f, 70, 0, 0), new Keyframe(2.63333344f, 70, 0, 0));
                default:
                    throw new InvalidDataException("Unknown Chimera camera event: " + name);
            }
        }

        private void StartBattleDirection(List<BattleShot> shots)
        {
            if (shots.Count == 0) return;
            battleDirection = shots.ToArray();
            battleDirectionIndex = 0;
            battleDirectionTime = 0;
            battleShotStart = 0;
            battleTintDuration = 0;
            battleShakeDuration = 0;
            ConfigureBattleShot();
            SampleBattleDirection();
        }

        private void ConfigureBattleShot()
        {
            BattleShot shot = battleDirection[battleDirectionIndex];
            nextBattleEvent = 0;
            if (shot.RetiringMember != 0) PlayBattleIdle();
            else battleEnemyMotion.Stop();
            if (shot.Camera == null)
            {
                SetBattleView(shot.View);
                return;
            }
            battleWorldCamera.transform.SetParent(battleEnemy, false);
            battleCameraBaseRotation = Quaternion.identity;
            battleWorldCamera.nearClipPlane = 0.05f;
        }

        private void TickBattleDirection()
        {
            if (battleDirection == null) return;
            battleDirectionTime += Time.deltaTime;
            while (battleDirectionTime >= battleDirection[battleDirectionIndex].Length)
            {
                BattleShot previous = battleDirection[battleDirectionIndex];
                SampleBattleEvents(previous, previous.Length);
                battleShotStart += previous.Length;
                battleDirectionTime -= previous.Length;
                if (++battleDirectionIndex == battleDirection.Length)
                {
                    FinishBattleDirection();
                    return;
                }
                ConfigureBattleShot();
                if (previous.RetiringMember != 0 || battleDirection[battleDirectionIndex].RetiringMember != 0)
                    RenderSoloBattle();
            }
            SampleBattleDirection();
        }

        private void SampleBattleDirection()
        {
            BattleShot shot = battleDirection[battleDirectionIndex];
            SampleBattleEvents(shot, battleDirectionTime);
            if (shot.RetiringMember != 0)
            {
                SamplePartBreakHud();
                return;
            }
            shot.Motion.SampleAnimation(battleEnemyMotion.gameObject, Mathf.Min(battleDirectionTime, shot.Motion.length));
            Transform camera = battleWorldCamera.transform;
            camera.localRotation = battleCameraBaseRotation;
            if (shot.Camera != null)
                shot.Camera.SampleAnimation(camera.gameObject, Mathf.Min(battleDirectionTime, shot.Camera.length));
            battleCameraBaseRotation = camera.localRotation;
            ApplyBattleCameraShake(camera);
            UpdateSoloBattleCamera();
        }

        private void SkipBattleDirection()
        {
            if (battleSound != null) battleSound.Stop();
            FinishBattleDirection();
        }

        private void FinishBattleDirection()
        {
            if (battleDirection == null) return;
            battleDirection = null;
            ClearBattleEffects();
            SetBattleMapTint(Color.white);
            SetBattleView(battlePlacement.All);
            PlayBattleIdle();
            RenderSoloBattle();
        }

        private void PlayBattleIdle()
        {
            battleEnemyMotion[BattleIdleAnimation].wrapMode = WrapMode.Loop;
            battleEnemyMotion.Play(BattleIdleAnimation);
            battleEnemyMotion.Sample();
        }

        private void SetBattleView(BattleView view)
        {
            battleView = view;
            Transform camera = battleWorldCamera.transform;
            camera.SetParent(battleWorldRoot.transform, false);
            camera.localPosition = battlePlacement.Root + view.Position;
            camera.localRotation = Quaternion.LookRotation(view.Target - view.Position);
            battleCameraBaseRotation = camera.localRotation;
            battleWorldCamera.nearClipPlane = view.NearClip;
            UpdateSoloBattleCamera();
        }
    }
}
