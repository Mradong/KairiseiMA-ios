using System;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace Kairisei.Recovery
{
    public sealed partial class OriginalSceneRenderer
    {
        private const long ChimeraParty = 30020102;
        private const int BattleWorldLayer = 28;
        private const string ChimeraModelBundle = "main_c/chr/chr_emt_00201_mdl.dat";
        private const string ChimeraPlacementBundle = "main_c/text_placement.dat";
        private const string ChimeraStageBundle = "main_c/map/map_stage_02000.dat";
        private const string ChimeraModelAddress = "assets/resources/01_character_assets/enemy/emt_002/prefab/emt_00201_pack.prefab";
        private const string ChimeraPlacementAddress = "assets/resources/text/placement/placement_emt_002.txt";
        private const string ChimeraStageAddress = "assets/resources/02_map_assets/stage/stage_02000/sb_02000.prefab";
        private GameObject battleWorldRoot;
        private Camera battleWorldCamera;
        private CnSoloBattleSession battleWorldSession;
        private int battleWorldWave;
        private string battleWorldContentId;
        private BattlePlacement battlePlacement;

        private struct BattleView
        {
            public Vector3 Position, Target;
            public float FieldOfView, NearClip;

            public bool IsValid => Target != Position && FieldOfView > 0 && FieldOfView < 179 && NearClip > 0;
        }

        private struct BattlePlacement
        {
            public Vector3 Root, Enemy;
            public BattleView All, Target;

            public static BattlePlacement Read(string text)
            {
                var placement = new BattlePlacement();
                bool hasRoot = false, hasEnemy = false;
                using (var reader = new StringReader(text))
                {
                    for (string line = reader.ReadLine(); line != null; line = reader.ReadLine())
                    {
                        string[] row = line.Split(',');
                        switch (row[0])
                        {
                            case "Root" when !hasRoot && row.Length == 4:
                                placement.Root = Coordinates(row, 1);
                                hasRoot = true;
                                break;
                            case "Enemy" when !hasEnemy && row.Length == 4:
                                placement.Enemy = Coordinates(row, 1);
                                hasEnemy = true;
                                break;
                            case "Camera" when row.Length == 11 && row[1] == "0":
                                placement.All = ReadView(row);
                                break;
                            case "Camera" when row.Length == 11 && row[1] == "1":
                                placement.Target = ReadView(row);
                                break;
                        }
                    }
                }
                if (!hasRoot || !hasEnemy || !placement.All.IsValid)
                    throw new InvalidDataException("Invalid original Chimera battle placement.");
                return placement;
            }

            private static BattleView ReadView(string[] row)
            {
                return new BattleView {
                    Position = Coordinates(row, 2), Target = Coordinates(row, 5),
                    FieldOfView = Number(row[8]), NearClip = Number(row[9])
                };
            }


        private static Vector3 Coordinates(string[] row, int start)
            {
                return new Vector3(Number(row[start]), Number(row[start + 1]), Number(row[start + 2]));
            }

            private static float Number(string value)
            {
                if (!Single.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float number) ||
                    Single.IsNaN(number) || Single.IsInfinity(number))
                    throw new InvalidDataException("Invalid coordinate or camera value in original Chimera battle placement.");
                return number;
            }
        }

        private void SyncSoloBattleWorld()
        {
            if (battleWorldSession == soloBattle && battleWorldWave == soloBattle.Wave &&
                battleWorldContentId == content.ActiveContentId) return;
            bool enteredNextWave = battleWorldSession == soloBattle && battleWorldWave != soloBattle.Wave;
            ClearSoloBattleWorld();
            battleWorldSession = soloBattle;
            battleWorldWave = soloBattle.Wave;
            battleWorldContentId = content.ActiveContentId;
            if (soloBattle.EnemyPartyId != ChimeraParty) return;

            try
            {
                GameObject model = content.LoadOptional<GameObject>(ChimeraModelBundle, ChimeraModelAddress);
                TextAsset placement = content.LoadOptional<TextAsset>(ChimeraPlacementBundle, ChimeraPlacementAddress);
                GameObject stage = content.LoadOptional<GameObject>(ChimeraStageBundle, ChimeraStageAddress);
                if (model == null || placement == null || stage == null)
                    throw new InvalidDataException("Original Chimera model, placement or stage is unavailable in the current content.");
                battlePlacement = BattlePlacement.Read(placement.text);

                battleWorldRoot = new GameObject("OriginalSoloBattleWorld");
                battleWorldRoot.transform.SetParent(transform, false);
                GameObject enemy = Instantiate(model, battleWorldRoot.transform, false);
                enemy.name = model.name;
                enemy.transform.localPosition = battlePlacement.Root + battlePlacement.Enemy;
                Vector3 facing = -battlePlacement.Enemy;
                facing.y = 0;
                if (facing != Vector3.zero) enemy.transform.localRotation = Quaternion.LookRotation(facing);
                battleEnemy = enemy.transform;
                battleEnemyMotion = battleEnemy.Find("emt_00201/emt_00201_model")?.GetComponent<Animation>();
                if (battleEnemyMotion == null || battleEnemyMotion.GetClip(BattleIdleAnimation) == null)
                    throw new InvalidDataException("Original Chimera model has no idle animation.");
                PlayBattleIdle();
                BindBattleMapTint(Instantiate(stage, battleWorldRoot.transform, false));

                var cameraObject = new GameObject("OriginalBattleCamera");
                cameraObject.transform.SetParent(battleWorldRoot.transform, false);
                battleWorldCamera = cameraObject.AddComponent<Camera>();
                battleWorldCamera.clearFlags = CameraClearFlags.SolidColor;
                battleWorldCamera.backgroundColor = Color.black;
                battleWorldCamera.cullingMask = 1 << BattleWorldLayer;
                battleWorldCamera.depth = sceneCamera.depth - 1;
                SetCameraViewport(battleWorldCamera);
                SetBattleView(battlePlacement.All);

                foreach (Transform part in battleWorldRoot.GetComponentsInChildren<Transform>(true))
                    part.gameObject.layer = BattleWorldLayer;
                if (soloBattle.Phase == CnSoloBattlePhase.Selecting && (enteredNextWave || !soloBattle.HasRecordedAction))
                    TryStartBattleEntry();
            }
            catch (InvalidDataException error)
            {
                Debug.LogWarning("Battle " + ChimeraParty + ": " + error.Message);
                DestroySoloBattleWorldRoot();
            }
        }

        private void UpdateSoloBattleCamera()
        {
            if (battleWorldCamera == null) return;
            AnimationCurve lens = battleDirection == null ? null : battleDirection[battleDirectionIndex].FieldOfView;
            float authoredFov = lens?.Evaluate(battleDirectionTime) ?? battleView.FieldOfView;
            battleWorldCamera.fieldOfView = Mathf.Clamp(authoredFov * (4f / 3f) / battleWorldCamera.aspect, 1, 179);
        }

        private void DestroySoloBattleWorldRoot()
        {
            if (battleWorldRoot != null)
            {
                battleWorldRoot.SetActive(false);
                Destroy(battleWorldRoot);
            }
            battleWorldRoot = null;
            battleWorldCamera = null;
            if (battleSound != null) battleSound.Stop();
            battleSound = null;
            battleDirection = null;
            battleEffects.Clear();
            ClearPartBreakHud();
            battleMapRenderers = null;
            battleShadowRenderer = null;
            battleMapTint = Color.white;
            battleEnemy = null;
            battleEnemyMotion = null;
        }

        private void ClearSoloBattleWorld()
        {
            DestroySoloBattleWorldRoot();
            battleWorldSession = null;
            battleWorldContentId = null;
        }
    }
}
