using System;
using System.Collections;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace Kairisei.Recovery
{
    public sealed partial class RecoveryBootstrap : MonoBehaviour
    {
        [SerializeField] private string startupLayout;
        [SerializeField] private string startupMotion;
        [SerializeField] private Texture2D[] startupTextures;

        private string address;
        private string status = "输入服务器地址后连接并登录。";
        private string verifiedAddress;
        private bool busy;
        private ServerEndpoint endpoint;
        private CnLogin login;
        private bool presentLogMode;
        private CnConnectState connectState;
        private CnHomeState homeState;
        private CnCardCollection cardCollection;
        private List<CnQuest> quests;
        private List<CnAlchemistGroup> alchemistGroups;
        private List<CnMission> missionRows = new List<CnMission>();
        private int missionTab;
        private bool missionHistory;
        private CnPresentCollection presentCollection = new CnPresentCollection {
            Presents = new List<CnPresentMail>(), Histories = new List<CnPresentMail>()
        };
        private bool showingQuests;
        private Vector2 questScroll;
        private int questIndex;
        private long questBattlePoints;
        private List<List<int>> eventQuestGroups = new List<List<int>>();
        private List<int> eventQuestDifficulties;
        private Action returnFromQuestDifficulties;
        private List<CnSoloPartner> soloPartners;
        private readonly CnSoloPartyDraft soloParty = new CnSoloPartyDraft();
        private CnDeck selectedSoloDeck;
        private CnSoloPlayerLoadout selectedSoloLoadout;
        private bool showingDeck;
        private int deckIndex;
        // Alchemy reuses CardShow2, so the editor is scoped to the ArthurType-5 deck.
        private int deckArthurFilter;
        private Vector2 deckScroll;
        private long[] deckDraft;
        private string deckError;
        private CnDeckSaveRecovery pendingDeckRecovery;
        private string pendingDeckServer;
        private long pendingDeckUserId;
        private List<long> cardChoices;
        private int editSlot;
        private int cardChoice;
        private bool deckDirty;
        private string bonusKey;
        private string bonusNotice = "";
        private Vector2 bonusScroll;
        private string characterName = "";
        private int arthurType = 1;
        private bool serverContentReady;
        private UnityWebRequest pending;
        private Font font;
        private Texture2D partyAtlasTexture;
        private RecoveryAtlas partyAtlas;
        private RecoveryContentLoader content;
        private readonly CnEntryFlow entry = new CnEntryFlow();
        private CnEntryJournal entryJournal;
        private CnSoloBattleSession recoveredSoloBattle;
        private CnPvpStatus pvpStatus;
        private CnPvpMatch pvpMatch;
        private CnCardCollection pvpCollection;
        private int pvpDeckIndex;
        private bool localInitializationFailed;
        private OriginalSceneRenderer originalScene;
        private GUIStyle startupLabel;
        private GUIStyle startupButton;
        public CnEntryStep OriginalEntryStep { get { return entry.Step; } }
        public CnHomeState OriginalHome { get { return homeState; } }
        public bool OriginalBusy { get { return busy; } }
        public string OriginalMessage { get { return status; } }
        public string OriginalCharacterName { get { return characterName; } }
        public int OriginalArthurRole { get { return arthurType; } }
        public string OriginalBonusNotice { get { return bonusNotice; } }
        public bool OriginalCanRetry { get { return entry.CanRetry || localInitializationFailed; } }
        public string OriginalServerAddress { get { return address; } }

        // The native card viewer uses the image origin published by the active login.
        internal Uri OriginalEnlargedCardUri(long pictureId) => login?.EnlargedCardUri(pictureId);

        private void Awake()
        {
            Application.targetFrameRate = 60;
            const string serverKey = "ios-recovery.server";
            const string defaultServer = "http://47.116.51.61:26040";
            address = PlayerPrefs.GetString(serverKey, defaultServer);
            if (String.Equals(address, "http://47.116.51.61:27040", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(address, "http://47.116.51.61:27040/", StringComparison.OrdinalIgnoreCase))
            {
                address = defaultServer;
                PlayerPrefs.SetString(serverKey, address);
                PlayerPrefs.Save();
            }
            font = Resources.Load<Font>("RecoveryChinese");
            if (font == null) font = Resources.Load<Font>("RecoveryFont");
            content = gameObject.AddComponent<RecoveryContentLoader>();
            content.RequiredBundles = new[] { "recovery/ui.dat", OriginalSceneRenderer.BundleName, OriginalNaviModel.BundleName };
            originalScene = gameObject.AddComponent<OriginalSceneRenderer>();
        }

        private IEnumerator Start()
        {
            if (!String.IsNullOrEmpty(startupLayout))
                originalScene.InitializeStartup(content, font, this, startupLayout, startupMotion, startupTextures);
#if UNITY_IOS && !UNITY_EDITOR
            // The first screen is available before any server package has been downloaded.
            status = "连接服务器以下载游戏资源。";
            yield break;
#else
            // A local package is optional for editor fixtures. A clean checkout follows the server path.
            if (Resources.Load<TextAsset>("IosContentManifest") == null)
            {
                status = "连接服务器以下载游戏资源。";
                yield break;
            }
            busy = true;
            status = "正在检查并安装游戏资源…";
            yield return content.Initialize();
            try
            {
                if (!content.Ready) throw new InvalidOperationException(content.Error ?? "资源初始化未完成。");
                LoadPartyAtlas();
                originalScene.Initialize(content, font, this);
                status = "本地资源已就绪，请连接并登录。";
                localInitializationFailed = false;
            }
            catch (Exception error) { localInitializationFailed = true; status = "资源加载失败：" + error.Message; }
            finally { busy = false; }
            // The original title's OnStartLogin action starts the online flow.
#endif
        }

        private void OnGUI()
        {
            if (originalScene.Initialized) return;
            if (startupLabel == null)
            {
                startupLabel = new GUIStyle(GUI.skin.label) { font = font, fontSize = 18, wordWrap = true, alignment = TextAnchor.MiddleCenter };
                startupButton = new GUIStyle(GUI.skin.button) { font = font, fontSize = 18 };
            }
            // The download screen uses IMGUI's top-left origin within the same landscape viewport.
            Rect viewport = OriginalSceneRenderer.LandscapeViewport();
            float scale = viewport.height / 640f;
            if (scale <= 0) return;
            float width = viewport.width / scale;
            Rect panel = new Rect(width * 0.2f, 210, width * 0.6f, 220);
            Matrix4x4 previous = GUI.matrix;
            GUI.matrix = Matrix4x4.TRS(new Vector3(viewport.xMin, Screen.height - viewport.yMax, 0),
                Quaternion.identity, new Vector3(scale, scale, 1));
            GUI.Box(panel, GUIContent.none);
            string message = status;
            if (busy && entry.Step == CnEntryStep.Content && content.TotalBundles > 0)
                message += "\n" + String.Format("已校验 {0:N0} / {1:N0} MB（{2} / {3} 个包）",
                    content.VerifiedBytes / 1000000.0, content.TotalBytes / 1000000.0,
                    content.Installed + content.Reused, content.TotalBundles);
            GUI.Label(new Rect(panel.x + 20, panel.y + 15, panel.width - 40, 132), message, startupLabel);
            bool retry = entry.CanRetry || localInitializationFailed;
            if (!busy && GUI.Button(new Rect(panel.center.x - 60, panel.y + 155, 120, 44), retry ? "重试" : "连接", startupButton))
                BeginFromOriginalTitle();
            GUI.matrix = previous;
        }

        private void OnDestroy()
        {
            StopAllCoroutines();
            if (pending != null) { pending.Abort(); pending.Dispose(); pending = null; }
            ReleaseSoloBattle();
            pvpMatch = null;
            login = null;
        }

        private void LoadPartyAtlas()
        {
            partyAtlasTexture = null; partyAtlas = null;
            try
            {
                Texture2D texture = content.Load<Texture2D>("recovery/ui.dat", "party");
                TextAsset frames = content.Load<TextAsset>("recovery/ui.dat", "party-frames");
                RecoveryAtlas atlas = new RecoveryAtlas(frames.text, texture.width, texture.height);
                for (int role = 1; role <= 4; role++) atlas.Frame("BattleLo_Job0" + role + "_01.png");
                partyAtlasTexture = texture; partyAtlas = atlas;
            }
            catch (Exception error) { Debug.LogWarning("Party atlas unavailable: " + error.Message); }
        }

        private void CheckHealth()
        {
            if (busy) return;
            if (localInitializationFailed) { StartCoroutine(Start()); return; }
            ReleaseSoloBattle();
            entry.BeginHealth(); entryJournal = null;
            login = null;
            connectState = null;
            homeState = null;
            cardCollection = null;
            showingDeck = false;
            quests = null; showingQuests = false;
            ClearSoloFormation();
            bonusKey = null;
            bonusNotice = "";
            serverContentReady = false;
            endpoint = null;
            verifiedAddress = null;
            try { endpoint = ServerEndpoint.Parse(address); }
            catch (Exception error) { EntryFailed(error); return; }
            string requestedAddress = address;
            StartCoroutine(Send("GET", endpoint.Route("/healthz"), null, delegate(string response) {
                int battlePort = CnProtocol.ParseHealth(response);
                verifiedAddress = requestedAddress;
                PlayerPrefs.SetString("ios-recovery.server", endpoint.ToString());
                PlayerPrefs.Save();
                status = "连接成功，正在登录…";
                LoginGuest();
            }, EntryFailed));
        }

        private void LoginGuest()
        {
            if (busy || endpoint == null || verifiedAddress != address) return;
            entry.BeginLogin();
            login = null;
            connectState = null;
            homeState = null;
            cardCollection = null;
            showingDeck = false;
            quests = null; showingQuests = false;
            ClearSoloFormation();
            bonusKey = null;
            bonusNotice = "";
            serverContentReady = false;
            string key;
            using (SHA256 hash = SHA256.Create())
                key = "ios-recovery.guest." + BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(endpoint.ToString()))).Replace("-", "");
            string uuid = PlayerPrefs.GetString(key, "");
            if (String.IsNullOrEmpty(uuid)) uuid = Guid.NewGuid().ToString("D");
            try { uuid = CnProtocol.NormalizeGuestUuid(uuid); }
            catch (Exception error) { EntryFailed(error); return; }
            PlayerPrefs.SetString(key, uuid); PlayerPrefs.Save();
            StartCoroutine(Send("POST", endpoint.Route("/local/client/login"), CnProtocol.CreateLogin(uuid, Application.unityVersion), delegate(string response) {
                entry.ReceiveLogin(response, endpoint);
                login = entry.Login;
                // A relogin can replace the session while keeping the same guest and server.
                if (pendingDeckRecovery != null && (pendingDeckServer != endpoint.ToString() || pendingDeckUserId != login.UserId))
                    pendingDeckRecovery = null;
                entryJournal = new CnEntryJournal(Application.persistentDataPath, endpoint, login.UserId);
                using (SHA256 hash = SHA256.Create())
                    bonusKey = "ios-recovery.bonus." + BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(endpoint.ToString() + "|" + login.UserId))).Replace("-", "");
                bonusNotice = PlayerPrefs.GetString(bonusKey, "");
                status = "登录成功，正在检查游戏资源…";
                StartCoroutine(UpdateServerContent(login));
            }, EntryFailed));
        }

        private IEnumerator UpdateServerContent(CnLogin requestedLogin)
        {
            busy = true;
            status = "正在下载并校验游戏资源…";
            if (originalScene.Initialized) originalScene.Show("Download");
            yield return content.UpdateFromServer(requestedLogin);
            originalScene.CloseResourceProgress();
            serverContentReady = content.Ready && login == requestedLogin;
            string uiError = null;
            bool firstScene = !originalScene.Initialized;
            if (serverContentReady)
            {
                try
                {
                    LoadPartyAtlas();
                    if (firstScene) originalScene.Initialize(content, font, this);
                    else originalScene.RefreshContent();
                    Debug.Log("Recovery server UI loaded: content=" + content.ActiveContentId + ", partyAtlas=" + (partyAtlas != null));
                }
                catch (Exception error) { serverContentReady = false; uiError = error.Message; }
            }
            busy = false;
            if (!serverContentReady) { EntryFailed(new InvalidOperationException("游戏资源加载失败：" + (uiError ?? content.Error))); yield break; }
            entry.ResourcesReady();
            Debug.Log("Recovery entry resources ready: installed=" + content.Installed + ", reused=" + content.Reused);
            // Existing editor scenes without the packaged title still present it after loading.
            if (!firstScene) ReadConnect();
        }

        private void ReadConnect()
        {
            if (busy || login == null || !serverContentReady || verifiedAddress != address) return;
            entry.BeginConnect();
            StartCoroutine(Send("POST", login.Api.Route("/Connect"), CnProtocol.CreateSessionRequest(login.SessionKey, new JObject()), delegate(string response) {
                entry.ReceiveConnect(response);
                connectState = entry.CharacterState;
                if (entryJournal != null) entryJournal.ConfirmCharacterState();
                status = connectState.UserCreated ? "已有角色已确认，可以继续进入主页。" : "请输入名称并选择初始职业，然后创建角色。";
                if(connectState.UserCreated)originalScene.ConfirmHomeEntry();
            }, EntryFailed));
        }

        private void ReadHome()
        {
            if (busy || login == null || connectState == null || !connectState.UserCreated || !serverContentReady || verifiedAddress != address) return;
            if (entryJournal != null && entryJournal.HasPendingBattle)
            {
                RecoverPendingSoloBattle();
                return;
            }
            // HOME-E012: ExploreStart already began the run server-side, so an interrupted
            // exploration settles before HomeShow, like the original Comeback entry.
            if (RecoverPendingExplore()) return;
            CnLogin requestedLogin = login;
            bool previousUnconfirmed;
            try
            {
                if (originalScene == null || !originalScene.CanPresentHome)
                    throw new InvalidOperationException("主页场景资源尚未完整就绪，请先完成资源更新。");
                if (entryJournal == null) throw new InvalidOperationException("登录记录尚未就绪，请重新登录。");
                entry.BeginHome(entryJournal.HasPendingBattle);
                previousUnconfirmed = entryJournal.BeginHome();
            }
            catch (Exception error)
            {
                if (entry.Step == CnEntryStep.PendingBattle)
                {
                    status = error.Message;
                    originalScene.ShowError(status);
                }
                else EntryFailed(error);
                return;
            }
            StartCoroutine(Send("POST", requestedLogin.Api.Route("/HomeShow"), CnProtocol.CreateSessionRequest(requestedLogin.SessionKey, null), delegate(string response) {
                entry.ReceiveHome(response);
                homeState = entry.Home;
                if (previousUnconfirmed)
                {
                    const string uncertain = "上次主页请求结果未确认，奖励可能已发放；本次显示服务器当前状态。";
                    if (!bonusNotice.Contains(uncertain)) bonusNotice = String.IsNullOrEmpty(bonusNotice) ? uncertain : bonusNotice + "\n" + uncertain;
                }
                if (!String.IsNullOrEmpty(homeState.BonusNotice))
                {
                    bonusNotice = String.IsNullOrEmpty(bonusNotice) ? homeState.BonusNotice : bonusNotice + "\n" + homeState.BonusNotice;
                }
                if (!String.IsNullOrEmpty(bonusNotice)) { PlayerPrefs.SetString(bonusKey, bonusNotice); PlayerPrefs.Save(); }
                if(originalScene!=null)originalScene.NotifyHomeUpdated();
                status = "主页已更新。";
                try { entryJournal.ConfirmHome(); }
                catch (Exception) { status = "主页已读取，本地确认记录未能保存。重新登录后请核对奖励。"; }
            }, EntryFailed));
        }

        // HomeShow can clear server battle state. Finish any pending settlement before recovering an opening.
        private void RecoverPendingSoloBattle()
        {
            if (busy || login == null || entryJournal == null || verifiedAddress != address) return;
            try
            {
                entry.BeginBattleRecovery();
                CnSoloBattleReceipt receipt = entryJournal.ReadSoloSettlementReceipt();
                if (receipt != null)
                {
                    ShowSoloReceipt(receipt);
                    return;
                }
                CnSoloBattleReport report = entryJournal.ReadPendingSoloSettlement();
                if (report != null)
                {
                    SubmitSoloReport(report);
                    return;
                }
                if (!originalScene.CanOpenWork()) return;
                CnSoloBattleSelection selection = entryJournal.ReadPendingSoloOpening();
                if (selection == null || selection.UserId != login.UserId)
                    throw new InvalidOperationException("战斗记录与当前登录身份不一致。");
                if (selection.ContentId != null && selection.ContentId != content.ActiveContentId)
                    throw new InvalidOperationException("请切回开战时的资源版本后恢复战斗。");
                if (recoveredSoloBattle != null && recoveredSoloBattle.Phase == CnSoloBattlePhase.Faulted)
                    ReleaseSoloBattle();
                if (recoveredSoloBattle != null)
                {
                    originalScene.ShowSoloBattle(recoveredSoloBattle);
                    return;
                }
                string body = selection.CreateRequest(login.SessionKey);
                StartCoroutine(Send("POST", login.Api.Route("/TeamBattleSoloRecover"), body,
                    response => ShowSoloOpening(response, "已恢复单人战斗。"), error =>
                    {
                        if (selection.AdmissionTicket > 0 && error is CnTransportException transport && transport.SoloOpeningNotFound)
                            originalScene.ConfirmSoloAdmissionExit(() => ResolvePendingSoloAdmission(selection));
                        else SoloRecoveryFailed(error);
                    }));
            }
            catch (Exception error) { SoloRecoveryFailed(error); }
        }

        private void ResolvePendingSoloAdmission(CnSoloBattleSelection selection)
        {
            if (busy || login == null || entryJournal == null || verifiedAddress != address || login.UserId != selection.UserId)
                return;
            try
            {
                CnSoloBattleSelection saved = entryJournal.ReadPendingSoloOpening();
                if (!selection.SameParty(saved) || selection.AdmissionTicket != saved.AdmissionTicket)
                    throw new InvalidOperationException("待恢复的战斗已变化。");
                string body = saved.CreateRequest(login.SessionKey);
                StartCoroutine(Send("POST", login.Api.Route("/TeamBattleSoloResolve"), body, response =>
                {
                    if (!CnProtocol.IsClosedSoloAdmission(response, saved))
                    {
                        ShowSoloOpening(response, "已恢复单人战斗。");
                        return;
                    }
                    entryJournal.DiscardClosedSoloAdmission(saved);
                    entry.ReturnFromClosedBattleAdmission();
                    status = "已结束此次入场等待。";
                    if (homeState == null) ReadHome();
                }, SoloRecoveryFailed));
            }
            catch (Exception error) { SoloRecoveryFailed(error); }
        }

        private void ShowSoloOpening(string response, string message)
        {
            var battle = CnSoloBattleSession.Open(entryJournal, response, content.ActiveContentId, content.CreateRegisteredBattle);
            recoveredSoloBattle = battle;
            try
            {
                JObject pendingContinue = entryJournal.ReadPendingSoloContinue();
                if (pendingContinue != null && battle.HasAppliedContinue(pendingContinue))
                    entryJournal.FinishSoloContinue(pendingContinue);
                originalScene.ShowSoloBattle(battle);
            }
            catch { ReleaseSoloBattle(); throw; }
            status = message;
        }

        internal void ShowSoloContinueDecision()
        {
            if (busy || recoveredSoloBattle == null || recoveredSoloBattle.Phase != CnSoloBattlePhase.AwaitingContinue) return;
            try
            {
                if (entryJournal.ReadPendingSoloContinue() != null)
                {
                    originalScene.ShowWorkError("上一笔续关尚未确认，重试将发送原请求。", SubmitPendingSoloContinue);
                    return;
                }
                JToken user = homeState?.Wire?["user"];
                long? crystals = user?["coin"]?.Type == JTokenType.Integer && user?["coin_free"]?.Type == JTokenType.Integer
                    ? (long)user["coin"] + (long)user["coin_free"] : (long?)null;
                originalScene.ConfirmSoloContinue("消耗 50 水晶恢复战斗？", crystals, () =>
                {
                    try { entryJournal.BeginSoloContinue(recoveredSoloBattle.CreateContinueRequest()); }
                    catch (Exception error) { SoloRecoveryFailed(error); return; }
                    SubmitPendingSoloContinue();
                }, DeclineSoloContinue);
            }
            catch (Exception error) { SoloRecoveryFailed(error); }
        }

        private void SubmitPendingSoloContinue()
        {
            if (busy || login == null || recoveredSoloBattle == null || entryJournal == null || verifiedAddress != address) return;
            try
            {
                JObject request = entryJournal.ReadPendingSoloContinue();
                if (request != null && recoveredSoloBattle.HasAppliedContinue(request))
                {
                    entryJournal.FinishSoloContinue(request);
                    originalScene.ShowSoloBattle(recoveredSoloBattle);
                    return;
                }
                if (request == null || !JToken.DeepEquals(request, recoveredSoloBattle.CreateContinueRequest()))
                    throw new InvalidOperationException("续关请求与暂停的战斗不一致。");
                StartCoroutine(Send("POST", login.Api.Route("/TeamBattleSoloContinue"),
                    CnProtocol.CreateSessionRequest(login.SessionKey, request), response =>
                    {
                        var balance = CnProtocol.ReadSoloContinueReceipt(response);
                        recoveredSoloBattle.ApplyPaidContinue(request);
                        entryJournal.FinishSoloContinue(request);
                        if (homeState?.Wire?["user"] is JObject user)
                        {
                            user["coin"] = balance.Coin;
                            user["coin_free"] = balance.Free;
                        }
                        originalScene.ShowSoloBattle(recoveredSoloBattle);
                    }, error =>
                    {
                        if (error is CnTransportException transport && transport.SoloContinueInsufficientCrystals)
                        {
                            entryJournal.FinishSoloContinue(request);
                            originalScene.ConfirmSoloContinue("水晶不足。", null, ShowSoloContinueDecision, DeclineSoloContinue);
                        }
                        else if (recoveredSoloBattle.Phase == CnSoloBattlePhase.Faulted)
                            SoloRecoveryFailed(error);
                        else WorkReadFailed(error, SubmitPendingSoloContinue);
                    }));
            }
            catch (Exception error) { SoloRecoveryFailed(error); }
        }

        private void DeclineSoloContinue()
        {
            if (busy || recoveredSoloBattle == null) return;
            try
            {
                if (entryJournal.ReadPendingSoloContinue() != null)
                    throw new InvalidOperationException("请先确认上一笔续关。");
                recoveredSoloBattle.DeclineContinue();
                originalScene.ShowSoloBattle(recoveredSoloBattle);
            }
            catch (Exception error) { SoloRecoveryFailed(error); }
        }

        public void SettleOriginalSoloBattle()
        {
            if (busy) return;
            if (entry.CanRetry) { RetryEntry(); return; }
            if (login == null || entryJournal == null || verifiedAddress != address) return;
            if (!entryJournal.HasPendingBattle) { ReadHome(); return; }
            try
            {
                if (recoveredSoloBattle != null && entryJournal.ReadSoloSettlementReceipt() == null)
                    entryJournal.BeginSoloSettlement(recoveredSoloBattle.CreateReport());
                RecoverPendingSoloBattle();
            }
            catch (Exception error)
            {
                status = error.Message;
                originalScene.ShowWorkError(status, SettleOriginalSoloBattle);
            }
        }

        private void SubmitSoloReport(CnSoloBattleReport report)
        {
            StartCoroutine(Send("POST", login.Api.Route("/TeamBattleSoloEnd"), report.CreateRequest(login.SessionKey), response =>
            {
                ShowSoloReceipt(entryJournal.ConfirmSoloSettlement(response));
            }, SoloRecoveryFailed));
        }

        private void ShowSoloReceipt(CnSoloBattleReceipt receipt)
        {
            if (!originalScene.CanPresentHome) throw new InvalidOperationException("主页场景资源尚未完整就绪，请先完成资源更新。");
            originalScene.ShowSoloSettlement(receipt, FinishSoloSettlement);
        }

        private void FinishSoloSettlement()
        {
            if (busy || entryJournal == null) return;
            try
            {
                ReleaseSoloBattle();
                entryJournal.FinishSoloSettlement();
                ReadHome();
            }
            catch (Exception error) { SoloRecoveryFailed(error); }
        }

        private void SoloRecoveryFailed(Exception error)
        {
            if ((error is CnTransportException transport && transport.HttpStatus == 401) ||
                (error is CnProtocolException protocol && protocol.Code == -3208))
            {
                EntryFailed(error);
                return;
            }
            status = error.Message;
            originalScene.ShowWorkError(status, RecoverPendingSoloBattle);
        }

        private void ReleaseSoloBattle()
        {
            recoveredSoloBattle?.Dispose();
            recoveredSoloBattle = null;
        }

        // This callback is bound to the original Home card menu’s deck entry.
        public void OpenOriginalDeck()
        {
            if (busy || login == null || homeState == null || !originalScene.CanOpenWork()) return;
            deckArthurFilter = 0;
            ReadDecks();
        }

        // The alchemy deck is the class-5 deck from the same CardShow2 response.
        internal void OpenOriginalAlchemistDeck()
        {
            if (busy || login == null || homeState == null || !originalScene.CanOpenWork()) return;
            deckArthurFilter = 5;
            ReadDecks();
        }

        // Read the authoritative deck before resuming any edit after a save attempt.
        private void ReadDecks()
        {
            if (busy || login == null || homeState == null || verifiedAddress != address) return;
            CnLogin requestedLogin = login;
            StartCoroutine(Send("POST", requestedLogin.Api.Route("/CardShow2"), CnProtocol.CreateSessionRequest(requestedLogin.SessionKey, new JObject { { "0", 1 } }), delegate(string response) {
                CnCardCollection current = CnProtocol.ParseCardShow(response);
                CnProtocol.SelectSoloDecks(current);
                cardCollection = current;
                int selected = 0;
                if (deckArthurFilter != 0)
                {
                    selected = -1;
                    for (int index = 0; index < current.Decks.Count; index++)
                        if (current.Decks[index].ArthurType == deckArthurFilter) { selected = index; break; }
                    if (selected < 0)
                    {
                        cardCollection = null; originalScene.ShowWorkError("服务器未返回炼金卡组。", null);
                        return;
                    }
                }
                deckIndex = selected; PrepareDeckDraft(); showingDeck = true;
                status = "已读取服务器卡组。";
                if (pendingDeckRecovery != null)
                {
                    int recoveredIndex; long[] recoveredDraft;
                    CnDeckRecoveryResult result = pendingDeckRecovery.Reconcile(cardCollection, out recoveredIndex, out recoveredDraft);
                    pendingDeckRecovery = null;
                    if (deckArthurFilter != 0 && (recoveredIndex < 0 || recoveredIndex >= cardCollection.Decks.Count ||
                        cardCollection.Decks[recoveredIndex].ArthurType != deckArthurFilter))
                        recoveredIndex = deckIndex;
                    if (result == CnDeckRecoveryResult.Saved)
                    {
                        deckIndex = recoveredIndex; PrepareDeckDraft();
                        deckError = "已重新读取，主卡组与上次提交一致。";
                    }
                    else if (result == CnDeckRecoveryResult.RestoreDraft)
                    {
                        deckIndex = recoveredIndex; PrepareDeckDraft(); deckDraft = recoveredDraft; deckDirty = true;
                        deckError = "服务器主卡组未变化，已恢复未保存草稿。";
                    }
                    else deckError = "服务器卡组或库存已变化，请重新编辑。";
                    status = deckError;
                }
                ShowOriginalDeck();
                if (!String.IsNullOrEmpty(deckError)) originalScene.ShowWorkError(deckError, null);
            }, error => WorkReadFailed(error, ReadDecks)));
        }

        // Home opens the battle-mode chapter list. MainQuestShow can clear pending server stage selection.
        internal void OpenOriginalMainQuest()
        {
            if (busy || login == null || homeState == null || verifiedAddress != address) return;
            var capacityBlock = homeState.MainQuestCapacityBlock();
            if (capacityBlock.HasValue)
            {
                var block = capacityBlock.Value;
                originalScene.ShowMainQuestCapacity(block.Kind, block.Count, block.Capacity);
                return;
            }
            if (entryJournal == null || entryJournal.HasPendingBattle)
            {
                originalScene.ShowWorkError("请先处理未提交的战斗记录，再读取关卡。", null);
                return;
            }
            if (!originalScene.CanOpenWork()) return;

            CnLogin requestedLogin = login;
            StartCoroutine(Send("POST", requestedLogin.Api.Route("/MainQuestShow"),
                CnProtocol.CreateSessionRequest(requestedLogin.SessionKey, null), response =>
                {
                    if (login != requestedLogin || verifiedAddress != address) return;
                    var sections = new List<CnMainQuestSection>();
                    foreach (CnMainQuestSection section in CnProtocol.ParseMainQuestSections(response))
                        if (!section.IsReadingOnly) sections.Add(section);
                    questBattlePoints = homeState.Bp;
                    returnFromQuestDifficulties = null;
                    ClearSoloFormation();
                    ShowMainQuestSections(sections, 0);
                }, error => WorkReadFailed(error, OpenOriginalMainQuest)));
        }

        // A locked chapter stays on the same page and uses its server-provided requirement.
        private void ShowMainQuestSections(IReadOnlyList<CnMainQuestSection> sections, int first)
        {
            originalScene.OpenMainQuestSections(sections, first, (section, openedAt) =>
            {
                if (busy) return;
                if (section.Locked != 0)
                {
                    originalScene.ShowMainQuestLock(section.Unlock);
                    return;
                }
                ShowMainQuestGroups(section, 0, () => ShowMainQuestSections(sections, openedAt));
            }, () => originalScene.Show("Home"));
        }

        // Returning from difficulty selection restores the group list and its position.
        private void ShowMainQuestGroups(CnMainQuestSection section, int first, Action back)
        {
            originalScene.OpenMainQuestGroups(section.Groups, first, (group, openedAt) =>
            {
                if (busy || group.Difficulties.Count == 0) return;
                quests = new List<CnQuest>(group.Difficulties);
                eventQuestDifficulties = new List<int>(quests.Count);
                for (int index = 0; index < quests.Count; index++) eventQuestDifficulties.Add(index);
                returnFromQuestDifficulties = () => ShowMainQuestGroups(section, openedAt, back);
                ShowEventDifficulties();
            }, back);
        }

        // The Home menu opens the original event list after the matching scene pack is available.
        public void OpenOriginalQuests()
        {
            if (busy || login == null || homeState == null || !originalScene.CanOpenWork()) return;
            ReadQuests(false);
        }

        // The alchemy directory asks the same solo directory for the alchemist class (5).
        internal void OpenOriginalAlchemistQuests()
        {
            if (busy || login == null || homeState == null || !originalScene.CanOpenWork()) return;
            ReadQuests(true);
        }

        // Listing quests can clear the server stage selection, so protect a pending local battle.
        private void ReadQuests(bool alchemist)
        {
            if (busy || login == null || homeState == null || verifiedAddress != address) return;
            if (entryJournal == null || entryJournal.HasPendingBattle)
            {
                originalScene.ShowWorkError("请先处理未提交的战斗记录，再读取关卡。", null);
                return;
            }
            if (!alchemist && (homeState.ArthurType < 1 || homeState.ArthurType > 5)) { originalScene.ShowWorkError("服务器返回的当前职业无效。", null); return; }
            CnLogin requestedLogin = login;
            int arthurType = alchemist ? 5 : (int)homeState.ArthurType;
            StartCoroutine(Send("POST", requestedLogin.Api.Route("/TeamBattleSoloShow"), CnProtocol.CreateSessionRequest(requestedLogin.SessionKey, new JObject { { "0", arthurType } }), delegate(string response) {
                quests = CnProtocol.ParseSoloQuests(response, out long? points);
                if (alchemist) alchemistGroups = CnProtocol.ParseAlchemistGroups(response);
                questBattlePoints = points ?? homeState.Bp;
                questScroll = Vector2.zero; questIndex = 0; showingQuests = true;
                ClearSoloFormation();
                status = "已读取服务器单人关卡。";
                BindEventQuestGroups();
                // The authored 强敌选择 opens on the 普通 category; the side buttons switch it.
                if (alchemist) ShowAlchemistGroups(); else ShowEventCategory("普通");
            }, error => WorkReadFailed(error, () => ReadQuests(alchemist))));
        }

        // The archive is a read-only catalog request, independent of the current event publication.
        public void OpenOriginalPastQuests()
        {
            if (busy || login == null || homeState == null || verifiedAddress != address || !originalScene.CanOpenWork()) return;
            if (entryJournal == null || entryJournal.HasPendingBattle)
            {
                originalScene.ShowWorkError("请先处理未提交的战斗记录，再读取关卡。", null);
                return;
            }

            CnLogin requestedLogin = login;
            StartCoroutine(Send("POST", requestedLogin.Api.Route("/TeamBattlePastBossShow"),
                CnProtocol.CreateSessionRequest(requestedLogin.SessionKey, null), response =>
                {
                    List<CnPastQuestGroup> groups = CnProtocol.ParsePastQuestGroups(response);
                    questBattlePoints = homeState.Bp;
                    ClearSoloFormation();
                    status = "已读取往期副本。";
                    ShowPastQuestGroups(groups, CnPastQuestFilter.All, 0);
                }, error => WorkReadFailed(error, OpenOriginalPastQuests)));
        }

        private CnHomeState unresolvedCardExpansion;

        // The right button opens the PC quote. A lost result can only be reconciled by reading Home again.
        internal void OpenCardCapacityPurchase()
        {
            if (busy || login == null || verifiedAddress != address || homeState == null) return;
            if (unresolvedCardExpansion == homeState)
            {
                originalScene.ShowWorkError("上次扩容结果未确认。请刷新主页后核对容量。", ReadHome);
                return;
            }
            if (entryJournal == null || entryJournal.HasPendingBattle) return;
            if (CnProtocol.TryQuoteCardExpansion(homeState, out long capacity, out long balance))
                originalScene.ShowCardCapacityPurchase(capacity, balance, () => SubmitCardCapacityPurchase(capacity, balance));
        }

        // Recheck the quote at confirmation. Never automatically send a second CoinUse when a result is uncertain.
        private void SubmitCardCapacityPurchase(long quotedCapacity, long quotedBalance)
        {
            if (busy || login == null || homeState == null || unresolvedCardExpansion == homeState ||
                verifiedAddress != address || entryJournal == null || entryJournal.HasPendingBattle) return;
            if (!CnProtocol.TryQuoteCardExpansion(homeState, out long capacity, out long balance) ||
                capacity != quotedCapacity || balance != quotedBalance || balance < CnProtocol.CardExpansionPrice)
            {
                OpenCardCapacityPurchase();
                return;
            }
            var requestedLogin = login;
            var requestedHome = homeState;
            StartCoroutine(Send("POST", requestedLogin.Api.Route("/CoinUse"), CnProtocol.CreateCardExpansionRequest(requestedLogin.SessionKey),
                response =>
                {
                    if (login != requestedLogin || homeState != requestedHome) return;
                    long maximum = CnProtocol.ApplyCardExpansion(requestedHome, capacity, response);
                    originalScene.ShowCardCapacityResult(maximum);
                }, error =>
                {
                    if (login != requestedLogin || homeState != requestedHome) return;
                    if ((error is CnProtocolException failure && failure.Code == -3208) ||
                        (error is CnTransportException transport && transport.HttpStatus == 401)) { EntryFailed(error); return; }
                    // A malformed or lost receipt can follow a committed charge. Offer only a read to reconcile it.
                    if (!(error is CnProtocolException))
                    {
                        unresolvedCardExpansion = requestedHome;
                        originalScene.ShowWorkError("扩容结果未确认。请刷新主页后核对容量。", ReadHome);
                    }
                    else originalScene.ShowWorkError(error.Message, null);
                }));
        }

        // Keep the selected archive tab and its scroll position when returning from difficulties.
        private void ShowPastQuestGroups(List<CnPastQuestGroup> groups, CnPastQuestFilter filter, int first, CnPastQuestGroup selected = null)
        {
            originalScene.OpenPastQuestGroups(groups, filter, first, (group, selectedFilter, openedAt) =>
            {
                if (busy) return;
                quests = group.Difficulties;
                eventQuestDifficulties = new List<int>(quests.Count);
                for (int index = 0; index < quests.Count; index++) eventQuestDifficulties.Add(index);
                returnFromQuestDifficulties = () => ShowPastQuestGroups(groups, selectedFilter, openedAt, group);
                ShowEventDifficulties();
            }, () =>
            {
                returnFromQuestDifficulties = null;
                originalScene.Show("Home");
            }, selected);
        }

        // Keep event categories distinct even when the server reuses a group ID.
        private void BindEventQuestGroups()
        {
            eventQuestGroups.Clear();
            var groups = new Dictionary<(string, long), List<int>>();
            for (int index = 0; index < quests.Count; index++)
            {
                CnQuest quest = quests[index];
                if (quest.Category == "普通") continue;
                var key = (quest.Category, quest.GroupId);
                if (!groups.TryGetValue(key, out var group))
                {
                    group = new List<int>();
                    groups.Add(key, group);
                    eventQuestGroups.Add(group);
                }
                group.Add(index);
            }
            foreach (List<int> group in eventQuestGroups) group.Sort((a, b) => quests[b].BossId.CompareTo(quests[a].BossId));
        }

        // Readable labels are projected onto the original group tiles, then the selected difficulty tiles.
        private void ShowEventGroups()
        {
            if (eventQuestGroups.Count == 0)
            {
                originalScene.ShowWorkError("服务器当前没有活动副本。", null);
                return;
            }
            originalScene.SetQuestListKind("event");
            originalScene.OpenEventQuestGroups(eventQuestGroups.Count, index =>
            {
                CnQuest entry = quests[eventQuestGroups[index][0]];
                return new Dictionary<string, string> { { "1806657225351454", entry.GroupName } };
            }, index =>
            {
                eventQuestDifficulties = eventQuestGroups[index];
                returnFromQuestDifficulties = ShowEventGroups;
                ShowEventDifficulties();
            }, () => originalScene.Show("Home"),
            () => ShowEventCategory("普通"), () => ShowEventCategory("活动"), () => ShowEventCategory("钥匙"),
            EventFrontPicture(0), index => EventFrontPicture(index));
        }

        // The four side shortcuts switch the same solo directory to that category.
        private void ShowEventCategory(string category)
        {
            var groups = new List<List<int>>();
            var byGroup = new Dictionary<long, List<int>>();
            for (int index = 0; index < quests.Count; index++)
            {
                CnQuest quest = quests[index];
                if (quest.Category != category) continue;
                if (!byGroup.TryGetValue(quest.GroupId, out var group))
                {
                    group = new List<int>();
                    byGroup.Add(quest.GroupId, group);
                    groups.Add(group);
                }
                group.Add(index);
            }
            if (groups.Count == 0)
            {
                originalScene.ShowWorkError("服务器当前没有" + category + "副本。", null);
                return;
            }
            eventQuestGroups = groups;
            ShowEventGroups();
        }

        // The alchemy directory lists the named tower roots returned for class 5. Each tower's
        // floors are read separately through TowerQuestShow when the root is selected.
        private void ShowAlchemistGroups()
        {
            if (alchemistGroups == null || alchemistGroups.Count == 0)
            {
                originalScene.ShowWorkError("服务器当前没有炼金任务。", null);
                return;
            }
            originalScene.SetQuestListKind("alchemist");
            originalScene.OpenAlchemistQuests(alchemistGroups.Count, index =>
            {
                CnAlchemistGroup group = alchemistGroups[index];
                return new Dictionary<string, string> { { "1806657225351454", group.Name } };
            }, index => OpenAlchemistFloors(alchemistGroups[index]), () => originalScene.Show("Home"),
            OpenOriginalAlchemistDeck,
            alchemistGroups[0].PortraitId, index => AlchemistFrontPicture(index));
        }

        private long AlchemistFrontPicture(int index) =>
            alchemistGroups[Math.Min(Math.Max(index, 0), alchemistGroups.Count - 1)].PortraitId;

        private long EventFrontPicture(int index) =>
            eventQuestGroups.Count == 0 ? 0 :
            quests[eventQuestGroups[Math.Min(Math.Max(index, 0), eventQuestGroups.Count - 1)][0]].PreviewPictureId;

        private void OpenAlchemistFloors(CnAlchemistGroup group)
        {
            if (busy || login == null || verifiedAddress != address) return;
            CnLogin requestedLogin = login;
            StartCoroutine(Send("POST", requestedLogin.Api.Route("/TowerQuestShow"),
                CnProtocol.CreateSessionRequest(requestedLogin.SessionKey, new JObject { { "towerid", group.Id } }),
                response =>
                {
                    List<CnQuest> floors = CnProtocol.ParseTowerFloors(response, group.Id, group.Name, group.StageType);
                    if (floors.Count == 0)
                    {
                        originalScene.ShowWorkError("该炼金塔当前没有可挑战楼层。", null);
                        return;
                    }
                    quests = floors;
                    eventQuestDifficulties = new List<int>(floors.Count);
                    for (int index = 0; index < floors.Count; index++) eventQuestDifficulties.Add(index);
                    returnFromQuestDifficulties = ShowAlchemistGroups;
                    originalScene.SetQuestListKind("alchemist");
                    ShowEventDifficulties();
                }, error => WorkReadFailed(error, () => OpenAlchemistFloors(group))));
        }

        private void ShowEventDifficulties()
        {
            CnQuest first = eventQuestDifficulties.Count == 0 ? null : quests[eventQuestDifficulties[0]];
            originalScene.OpenWorkPicker("QuestDifficulties", eventQuestDifficulties.Count, index =>
            {
                CnQuest quest = quests[eventQuestDifficulties[index]];
                return new Dictionary<string, string>
                {
                    { "1066778049879928", quest.Difficulty + (quest.Locked != 0 ? " · 未解锁" : quest.EntryRules.AllowsSolo ? "" : " · 仅多人") },
                    { "1294885792020211", quest.BpCost.ToString() },
                };
            }, index =>
            {
                if (busy) return;
                questIndex = eventQuestDifficulties[index];
                ReadSoloPartners();
            }, () => { if (!busy) returnFromQuestDifficulties?.Invoke(); },
                archivePreview: first?.Category == "往期副本" ? first : null,
                frontArtAt: index => eventQuestDifficulties.Count == 0 ? 0
                    : quests[eventQuestDifficulties[Mathf.Clamp(index, 0, eventQuestDifficulties.Count - 1)]].PreviewPictureId);
        }

        // Apply the exact borrowed deck identity from the server list.
        private void ToggleQuestPartner(int index)
        {
            if (!busy && ToggleSoloDeck(soloPartners[index])) originalScene.RefreshWorkPicker();
        }

        // Reject choices that cannot fit any available slot, retaining the existing formation.
        private bool ToggleSoloDeck(CnSoloPartner candidate)
        {
            if (soloParty.Remove(candidate)) return true;
            try
            {
                soloParty.Add(candidate);
                if (soloParty.CanComplete(quests[questIndex], login.UserId, selectedSoloDeck)) return true;
                soloParty.Remove(candidate);
                throw new InvalidOperationException("该卡组不符合当前队伍的职业或来源要求。");
            }
            catch (InvalidOperationException error) { originalScene.ShowWorkError(error.Message, null); return false; }
        }

        // Reopen the same party after browsing decks. The chosen deck and helpers belong to this stage.
        private void ShowQuestPartners()
        {
            CnSoloEntryRules rules = quests[questIndex].EntryRules;
            var selectedOwnNames = new List<string>();
            for (int index = 0; index < soloParty.Count; index++)
                if (soloParty[index].UserId == login.UserId) selectedOwnNames.Add(soloParty[index].Name);
            string ownCaption = selectedOwnNames.Count == 0 ? "选择自有队友卡组" : "已选自有队友\n" + String.Join("\n", selectedOwnNames);
            originalScene.OpenQuestPartnerPicker(soloPartners.Count, index =>
            {
                CnSoloPartner partner = soloPartners[index];
                return new Dictionary<string, string>
                {
                    { "1771092198208730", partner.Name },
                    { "1649986673806370", (soloParty.Contains(partner) ? "已选  " : "") + "Lv." + partner.Level },
                };
            }, ToggleQuestPartner, () =>
            {
                if (busy) return;
                if (entryJournal.HasPendingBattle) { RecoverPendingSoloBattle(); return; }
                ClearSoloFormation();
                ShowEventDifficulties();
            }, selectedSoloDeck == null ? "选择我方卡组" : "已选卡组\n" + selectedSoloDeck.Name + "\n生命值 " + selectedSoloLoadout.Health,
                () => ReadSoloDecks(false), ownCaption, rules.AllowsPartnerSource(true) ? (Action)(() => ReadSoloDecks(true)) : null,
                PrepareOriginalSoloBattle);
        }

        // A different stage or a return to the stage list invalidates the selected loadout and all partner slots.
        private void ClearSoloFormation()
        {
            soloPartners = null;
            soloParty.Clear();
            selectedSoloDeck = null;
            selectedSoloLoadout = null;
        }

        // Enter the local party editor. Own-deck and player-only stages skip the rental read.
        private void ReadSoloPartners()
        {
            if (busy || login == null || quests == null || questIndex < 0 || questIndex >= quests.Count || verifiedAddress != address) return;
            CnLogin requestedLogin = login;
            CnQuest selected = quests[questIndex];
            string restriction = SoloStageRestriction(selected);
            if (restriction != null)
            {
                originalScene.ShowWorkError(restriction, null);
                return;
            }
            ClearSoloFormation();
            if (!selected.EntryRules.AllowsPartnerSource(false))
            {
                soloPartners = new List<CnSoloPartner>();
                ShowQuestPartners();
                return;
            }
            StartCoroutine(Send("POST", requestedLogin.Api.Route("/TeamBattleSoloPartnerShow"), CnProtocol.CreateSessionRequest(requestedLogin.SessionKey, new JObject { { "bossid", selected.BossId } }), delegate(string response) {
                soloPartners = CnProtocol.ParseSoloPartners(response);
                soloPartners.RemoveAll(partner => partner.UserId == requestedLogin.UserId);
                status = "已读取关卡队友。";
                ShowQuestPartners();
            }, error => WorkReadFailed(error, ReadSoloPartners)));
        }

        // Check cached publication, permissions and the last observed balance without sending battle admission.
        private string SoloStageRestriction(CnQuest selected)
        {
            if (selected.Locked != 0) return "此关卡尚未解锁。";
            if (selected.State < 0 || selected.State > 2 || selected.BpCost < 0) return "此关卡当前无法进入。";
            if (!selected.EntryRules.AllowsSolo) return "此关卡仅支持多人战斗。";
            if (selected.BpCost > questBattlePoints) return "当前战斗点不足。";
            return null;
        }

        // Refresh inventory from the current session before browsing primary or self-partner decks.
        private void ReadSoloDecks(bool forPartner)
        {
            if (busy || login == null || soloPartners == null || verifiedAddress != address) return;
            CnLogin requestedLogin = login;
            StartCoroutine(Send("POST", requestedLogin.Api.Route("/CardShow2"), CnProtocol.CreateSessionRequest(requestedLogin.SessionKey, new JObject { { "0", 1 } }), delegate(string response) {
                CnCardCollection collection = CnProtocol.ParseCardShow(response);
                List<CnDeck> decks = CnProtocol.SelectSoloDecks(collection);
                decks.RemoveAll(deck => !UsableSoloDeck(collection, deck));
                if (selectedSoloDeck != null)
                {
                    CnDeck refreshed = decks.Find(deck => deck.ArthurType == selectedSoloDeck.ArthurType && deck.Index == selectedSoloDeck.Index);
                    if (selectedSoloLoadout.Matches(refreshed, collection)) selectedSoloDeck = refreshed;
                    else { selectedSoloDeck = null; selectedSoloLoadout = null; }
                }
                soloParty.ReconcileOwn(requestedLogin.UserId, decks);
                if (forPartner) decks.RemoveAll(deck => deck.ArthurType > 4);
                else decks.RemoveAll(deck => !quests[questIndex].EntryRules.AllowsPlayer(deck.ArthurType));
                if (decks.Count == 0)
                {
                    ShowQuestPartners();
                    originalScene.ShowWorkError("服务器没有可选择的卡组。", null);
                    return;
                }
                int index = selectedSoloDeck != null ? decks.IndexOf(selectedSoloDeck) : decks.FindIndex(deck => deck.ArthurType == homeState.ArthurType);
                ShowSoloDeck(collection, decks, Math.Max(0, index), forPartner);
            }, error => WorkReadFailed(error, () => ReadSoloDecks(forPartner))));
        }

        // The battle loadout needs ten instantiated main cards. The server falls back to the first card if the leader slot is invalid.
        private static bool UsableSoloDeck(CnCardCollection collection, CnDeck deck)
        {
            if (deck.Cards.Length != 10) return false;
            var definitions = new HashSet<long>();
            foreach (long id in deck.Cards)
                if (!collection.Cards.TryGetValue(id, out CnCard card) || card.Level <= 0 || !definitions.Add(card.CardId)) return false;
            JToken fame = collection.Cards[deck.Cards[deck.LeaderSlot]].Wire?["17"];
            return fame == null || (fame.Type == JTokenType.Integer && (long)fame >= 1 && (long)fame <= 100);
        }

        // Paging is read-only. Confirm either updates the leader or toggles an owned team member.
        private void ShowSoloDeck(CnCardCollection collection, List<CnDeck> decks, int index, bool forPartner)
        {
            CnDeck deck = decks[index];
            var selfPartner = new CnSoloPartner { UserId = login.UserId, ArthurType = deck.ArthurType, RentalIndex = deck.Index, Name = deck.Name };
            string title = forPartner && soloParty.Contains(selfPartner) ? "已选 · " + deck.Name : deck.Name;
            originalScene.ShowQuestDeck(title, deck, collection,
                index > 0 ? (Action)(() => { if (!busy) ShowSoloDeck(collection, decks, index - 1, forPartner); }) : null,
                index + 1 < decks.Count ? (Action)(() => { if (!busy) ShowSoloDeck(collection, decks, index + 1, forPartner); }) : null,
                () =>
                {
                    if (busy) return;
                    if (forPartner)
                    {
                        if (ToggleSoloDeck(selfPartner)) ShowQuestPartners();
                        return;
                    }
                    if (!soloParty.CanComplete(quests[questIndex], login.UserId, deck))
                    {
                        originalScene.ShowWorkError("该队长卡组与已选队友不匹配，请调整编队。", null);
                        return;
                    }
                    ReadSoloPlayerLoadout(collection, deck);
                }, () => { if (!busy) ShowQuestPartners(); });
        }

        // Confirm the primary deck only after the authenticated service validates the exact selection.
        private void ReadSoloPlayerLoadout(CnCardCollection reviewedInventory, CnDeck deck)
        {
            if (busy || login == null || soloPartners == null || verifiedAddress != address) return;
            CnLogin requestedLogin = login;
            string request = CnProtocol.CreateSoloPlayerLoadoutRequest(requestedLogin.SessionKey, deck);
            StartCoroutine(Send("POST", requestedLogin.Api.Route("/TeamBattleSoloPlayerDeckShow"), request, response =>
            {
                CnSoloPlayerLoadout loadout = CnProtocol.ParseSoloPlayerLoadout(response, requestedLogin.UserId, deck);
                if (!loadout.Matches(deck, reviewedInventory))
                {
                    originalScene.ShowWorkError("卡组已变更，请重新读取卡组。", () => ReadSoloDecks(false));
                    return;
                }
                selectedSoloDeck = deck;
                selectedSoloLoadout = loadout;
                ShowQuestPartners();
            }, error =>
            {
                if (error is CnTransportException transport && transport.HttpStatus == 404)
                    originalScene.ShowWorkError("服务器尚未提供我方战斗卡组，请更新测试服务后重试。", () => ReadSoloPlayerLoadout(reviewedInventory, deck));
                else WorkReadFailed(error, () => ReadSoloPlayerLoadout(reviewedInventory, deck));
            }));
        }

        // Confirm the complete formation before asking the service to project its opening.
        private CnSoloBattleSelection ConfirmSelectedSoloBattle()
        {
            if (busy || login == null || soloPartners == null || selectedSoloDeck == null || selectedSoloLoadout == null ||
                selectedSoloLoadout.UserId != login.UserId || verifiedAddress != address ||
                quests == null || questIndex < 0 || questIndex >= quests.Count)
                throw new InvalidOperationException("请先完成副本编队。");
            if (entryJournal == null || entryJournal.HasPendingBattle) throw new InvalidOperationException("请先处理未提交的战斗记录。");
            CnQuest quest = quests[questIndex];
            string restriction = SoloStageRestriction(quest);
            if (restriction != null) throw new InvalidOperationException(restriction);
            return soloParty.Confirm(quest, login.UserId, selectedSoloDeck);
        }

        private void PrepareOriginalSoloBattle()
        {
            if (busy) return;
            if (entry.CanRetry) { RetryEntry(); return; }
            if (entryJournal != null && entryJournal.HasPendingBattle) { RecoverPendingSoloBattle(); return; }
            try
            {
                CnSoloBattleSelection selection = ConfirmSelectedSoloBattle();
                string contentId = content.ActiveContentId;
                if (!serverContentReady || !ContentIntegrity.ValidHash(contentId) || !originalScene.CanPresentHome)
                    throw new InvalidOperationException("请先完成战斗和主页资源更新。");
                CnLogin requestedLogin = login;
                StartCoroutine(Send("POST", requestedLogin.Api.Route("/TeamBattleSoloPrepare"),
                    selection.CreateRequest(requestedLogin.SessionKey), response =>
                {
                    CnSoloBattlePreparation prepared = CnProtocol.ParseSoloBattlePreparation(response, selection);
                    if (!JToken.DeepEquals(prepared.Opening.Player.Wire, selectedSoloLoadout?.Wire))
                    {
                        selectedSoloDeck = null;
                        selectedSoloLoadout = null;
                        ShowQuestPartners();
                        originalScene.ShowWorkError("所选卡组已变化，请重新确认我方卡组。", () => ReadSoloDecks(false));
                        return;
                    }
                    if (prepared.Opening.Wire["score_policy"] is JToken score && score.Type != JTokenType.Null)
                        throw new InvalidOperationException("该关卡的评分结算尚未接通。");
                    using (NativeRegisteredBattle preview = content.CreateRegisteredBattle())
                    {
                        preview.StartSolo(prepared.Opening);
                        preview.Advance(2, null);
                        preview.Advance(3, null);
                    }
                    originalScene.ConfirmSoloBattleEntry(prepared, () => StartPreparedSoloBattle(prepared, requestedLogin, contentId));
                }, error => WorkReadFailed(error, error is CnTransportException ? (Action)PrepareOriginalSoloBattle : null)));
            }
            catch (Exception error)
            {
                WorkReadFailed(error, null);
            }
        }

        private void StartPreparedSoloBattle(CnSoloBattlePreparation prepared, CnLogin requestedLogin, string contentId)
        {
            if (busy) return;
            try
            {
                if (login != requestedLogin || content.ActiveContentId != contentId ||
                    !prepared.Selection.SameParty(ConfirmSelectedSoloBattle()))
                    throw new InvalidOperationException("登录、资源版本或编队已变化，请重新预检。");
                string body = prepared.CreateStartRequest(requestedLogin.SessionKey);
                entry.BeginBattleRecovery();
                entryJournal.BeginSoloOpening(prepared.Selection, contentId);
                StartCoroutine(Send("POST", requestedLogin.Api.Route("/TeamBattleSoloStart"), body,
                    response => ShowSoloOpening(response, "已开始单人战斗。"),
                    SoloRecoveryFailed));
            }
            catch (Exception error)
            {
                if (entryJournal != null && entryJournal.HasPendingBattle)
                    SoloRecoveryFailed(error);
                else
                {
                    if (entry.Step == CnEntryStep.PendingBattle) entry.ReturnFromClosedBattleAdmission();
                    WorkReadFailed(error, PrepareOriginalSoloBattle);
                }
            }
        }

        private void ShowOriginalDeck()
        {
            if (deckDraft == null || deckDraft.Length == 0 || deckDraft.Length > 10)
            {
                originalScene.ShowWorkError("服务器未返回可显示的主卡组。", null);
                return;
            }
            CnDeck deck = cardCollection.Decks[deckIndex];
            int previous = NeighborDeck(-1), next = NeighborDeck(1);
            originalScene.ShowDeckEditor(deck, cardCollection, deckDraft, deckDirty, ShowOwnedDeckInventory,
                previous >= 0 ? (Action)(() => ChangeOriginalDeck(-1)) : null,
                next >= 0 ? (Action)(() => ChangeOriginalDeck(1)) : null,
                deckDirty ? (Action)SaveDeck : null,
                () => LeaveOriginalDeck(() => originalScene.Show("Home")));
        }

        // Skip decks outside the current editor scope (the alchemy entry only lists class 5).
        private int NeighborDeck(int direction)
        {
            for (int index = deckIndex + direction; index >= 0 && index < cardCollection.Decks.Count; index += direction)
                if (deckArthurFilter == 0 || cardCollection.Decks[index].ArthurType == deckArthurFilter) return index;
            return -1;
        }

        // A deck switch and a Home return use the same discard confirmation.
        private void LeaveOriginalDeck(Action leave)
        {
            if (deckDirty) originalScene.ConfirmDeckDiscard(leave);
            else leave();
        }

        private void ChangeOriginalDeck(int direction)
        {
            if (cardCollection == null) return;
            int next = NeighborDeck(direction);
            if (next < 0) return;
            LeaveOriginalDeck(() => { deckIndex = next; PrepareDeckDraft(); ShowOriginalDeck(); });
        }

        private void ShowOwnedDeckInventory(int slot)
        {
            if (deckDraft == null || slot < 0 || slot >= deckDraft.Length) return;
            editSlot = slot;
            originalScene.OpenDeckInventory(cardChoices.Count, index => originalScene.DescribeDeckCard(cardCollection, cardChoices[index]),
                ApplyOwnedDeckCard, ShowOriginalDeck);
        }

        // Moving an already-equipped copy swaps its original slot. Different copies of the
        // same definition are validated by the same rules used for the outgoing write.
        private void ApplyOwnedDeckCard(int index)
        {
            long id = cardChoices[index];
            long[] changed = (long[])deckDraft.Clone();
            int existing = id == 0 ? -1 : Array.IndexOf(changed, id);
            if (existing >= 0) changed[existing] = changed[editSlot];
            changed[editSlot] = id;
            CnDeck deck = cardCollection.Decks[deckIndex];
            try { CnProtocol.CreateDeckSetRequest(login.SessionKey, deck, changed, cardCollection.Cards); }
            catch (Exception error) when (error is FormatException || error is ArgumentException)
            {
                originalScene.ShowWorkError(error.Message, null);
                return;
            }
            deckDraft = changed;
            deckDirty = false;
            for (int slot = 0; slot < changed.Length; slot++) if (changed[slot] != deck.Cards[slot]) { deckDirty = true; break; }
            ShowOriginalDeck();
        }

        private void PrepareDeckDraft()
        {
            deckScroll = Vector2.zero; editSlot = 0; cardChoice = 0; deckDirty = false; deckError = null;
            deckDraft = cardCollection.Decks.Count == 0 ? null : (long[])cardCollection.Decks[deckIndex].Cards.Clone();
            cardChoices = new List<long>(cardCollection.Cards.Keys); cardChoices.Sort(); cardChoices.Insert(0, 0);
        }

        // Snapshot the submitted draft before sending. Recovery always retries a read.
        private void SaveDeck()
        {
            if (busy || login == null || cardCollection == null || deckDraft == null || !deckDirty || verifiedAddress != address) return;
            CnDeck deck = cardCollection.Decks[deckIndex];
            string request;
            try { request = CnProtocol.CreateDeckSetRequest(login.SessionKey, deck, deckDraft, cardCollection.Cards); }
            catch (ArgumentException error) { deckError = status = error.Message; originalScene.ShowWorkError(status, null); return; }
            catch (FormatException error) { deckError = status = error.Message; originalScene.ShowWorkError(status, null); return; }
            pendingDeckRecovery = new CnDeckSaveRecovery(deck, deckDraft);
            pendingDeckServer = endpoint.ToString();
            pendingDeckUserId = login.UserId;
            showingDeck = false; cardCollection = null; deckDraft = null;
            StartCoroutine(Send("POST", login.Api.Route("/CardDeckSet"), request, delegate(string response) {
                CnProtocol.ParseEnvelope(response);
                ReadDecks();
            }, error => WorkReadFailed(error, ReadDecks, "保存结果未确认。请重新读取卡组后检查。")));
        }

        // Expired sessions return to the entry flow. Other failures offer the idempotent read.
        private void WorkReadFailed(Exception error, Action retry, string message = null)
        {
            if ((error is CnTransportException transport && transport.HttpStatus == 401) ||
                (error is CnProtocolException protocol && protocol.Code == -3208))
            {
                EntryFailed(error);
                return;
            }
            status = message ?? error.Message;
            originalScene.ShowWorkError(status, retry);
        }

        private string DeckText()
        {
            if (cardCollection.Decks.Count == 0) return "服务器没有返回卡组。";
            CnDeck deck = cardCollection.Decks[deckIndex];
            var text = new StringBuilder();
            text.AppendLine(deck.Name + "  (" + (deckIndex + 1) + "/" + cardCollection.Decks.Count + ")");
            text.AppendLine("主卡组：");
            for (int i = 0; i < deck.Cards.Length; i++)
            {
                CnCard card;
                long id = deckDraft[i];
                text.Append(i + 1).Append(". ");
                if (id == 0) text.AppendLine("空");
                else if (cardCollection.Cards.TryGetValue(id, out card)) text.Append("卡牌 ").Append(card.CardId).Append("  等级 ").AppendLine(card.Level.ToString());
                else text.Append("未找到卡牌，唯一编号 ").AppendLine(id.ToString());
            }
            text.AppendLine("支援卡组：");
            for (int i = 0; i < deck.Support.Length; i++)
            {
                CnCard card;
                long id = deck.Support[i];
                text.Append(i + 1).Append(". ");
                if (id == 0) text.AppendLine("空");
                else if (cardCollection.Cards.TryGetValue(id, out card)) text.Append("卡牌 ").Append(card.CardId).Append("  等级 ").AppendLine(card.Level.ToString());
                else text.Append("未找到卡牌，唯一编号 ").AppendLine(id.ToString());
            }
            text.AppendLine("球槽唯一编号：" + String.Join(", ", Array.ConvertAll(deck.Spheres, delegate(long id) { return id.ToString(); })));
            text.AppendLine("伙伴槽唯一编号：" + String.Join(", ", Array.ConvertAll(deck.Buddies, delegate(long id) { return id.ToString(); })));
            return text.ToString();
        }

        private void CreateCharacter()
        {
            if (busy || login == null || connectState == null || connectState.UserCreated || !serverContentReady || verifiedAddress != address) return;
            string body;
            try { body = entry.BeginCreate(characterName, arthurType); entryJournal.BeginCreate(); }
            catch (Exception error)
            {
                if (entry.Step == CnEntryStep.Create) EntryFailed(error);
                else
                {
                    status = error is ArgumentException ? "请输入不含空格的角色名称。" : error.Message;
                    originalScene.ShowError(status);
                }
                return;
            }
            CnLogin requestedLogin = login;
            // A timeout can follow a successful server commit: require Connect before another attempt.
            connectState = null;
            StartCoroutine(Send("POST", requestedLogin.Api.Route("/UserCreate"), body, delegate(string response) {
                entry.ReceiveCreated(response);
                ReadConnect();
            }, EntryFailed));
        }

        private void EntryFailed(Exception error)
        {
            entry.Fail(error);
            login = entry.Login;
            if (login == null) { connectState = null; homeState = null; serverContentReady = false; }
            status = entry.CreationMayHaveCommitted ? "创建结果未确认。请重试查询角色状态，确认后再继续。"
                : entry.HomeMayHaveCommitted ? "主页请求未完成，奖励可能已发放。重试会重新查询当前角色状态。"
                : error is CnProtocolException && ((CnProtocolException)error).Code == -3208 ? "登录已失效。请重试登录，将继续使用同一游客身份。"
                : error.Message;
            if(originalScene!=null&&originalScene.Initialized)originalScene.ShowError(status);
        }

        private void RetryEntry()
        {
            if (busy) return;
            if (localInitializationFailed) { StartCoroutine(Start()); return; }
            if (!entry.CanRetry) return;
            switch (entry.PrepareRetry())
            {
                case CnEntryStep.Health: CheckHealth(); break;
                case CnEntryStep.Login: LoginGuest(); break;
                case CnEntryStep.Content: StartCoroutine(UpdateServerContent(login)); break;
                case CnEntryStep.Connect: ReadConnect(); break;
                case CnEntryStep.HomePermission: ReadHome(); break;
            }
        }

        public void BeginFromOriginalTitle()
        {
            if (busy) return;
            if (entry.CanRetry || localInitializationFailed) { RetryEntry(); return; }
            if (login == null) { CheckHealth(); return; }
            if (entry.Step == CnEntryStep.Connect && connectState == null) { ReadConnect(); return; }
            if (connectState != null && connectState.UserCreated) ReadHome();
        }

        public void SelectOriginalArthur(int role)
        {
            if (!busy && entry.Step == CnEntryStep.Character && role >= 1 && role <= 4) arthurType = role;
        }
        public void SetOriginalCharacterName(string value)
        {
            if (busy || entry.Step != CnEntryStep.Character) return;
            characterName = value ?? "";
            if (characterName.Length > 10) characterName = characterName.Substring(0, 10);
        }
        public void CreateOriginalCharacter() { CreateCharacter(); }
        public void EnterOriginalHome() { ReadHome(); }
        public void RetryOriginalEntry() { RetryEntry(); }
        public void AcknowledgeOriginalBonus()
        {
            if(String.IsNullOrEmpty(bonusKey))return;
            PlayerPrefs.DeleteKey(bonusKey);PlayerPrefs.Save();bonusNotice="";
        }

        // P110 is the arena's deck-selection page. It is unlocked by the same
        // HomeShow feature flag that gates the P010 entry; opening it reads the
        // live arena status before showing the original scene.
        public void OpenOriginalArena()
        {
            if (busy || login == null || homeState == null || verifiedAddress != address) return;
            if (homeState.IsFeatureLocked(CnHomeFeature.Arena))
            {
                originalScene.ShowWorkError("竞技场尚未开放。", null);
                return;
            }
            originalScene.Show("PvPUI");
            CnLogin requestedLogin = login;
            StartCoroutine(Send("POST", requestedLogin.Api.Route("/PvpShow"),
                CnPvpProtocol.CreateShowRequest(requestedLogin.SessionKey), response => {
                    pvpStatus = CnPvpProtocol.ParseShow(response);
                    status = "竞技场积分 " + pvpStatus.Points + "，剩余挑战 " + pvpStatus.Challenge + " 次。";
                    originalScene.ShowArenaStatus(pvpStatus, pvpMatch);
                    ReadArenaDecks();
                }, error => PvpReadFailed(error, OpenOriginalArena)));
        }

        // The original PvPUI start button opens the deck board; the selected saved
        // deck's Arthur type is the one submitted to /PvpStart2.
        internal void ShowOriginalArenaDecks()
        {
            if (busy || login == null || homeState == null || verifiedAddress != address) return;
            if (pvpMatch != null) { originalScene.ShowArenaMatch(pvpMatch); return; }
            ReadArenaDecks();
        }

        private void ReadArenaDecks()
        {
            if (busy || login == null || verifiedAddress != address) return;
            CnLogin requestedLogin = login;
            StartCoroutine(Send("POST", requestedLogin.Api.Route("/CardShow2"),
                CnProtocol.CreateSessionRequest(requestedLogin.SessionKey, new JObject { { "0", 1 } }), response => {
                    CnCardCollection current = CnProtocol.ParseCardShow(response);
                    CnProtocol.SelectSoloDecks(current);
                    pvpCollection = current;
                    pvpDeckIndex = Mathf.Clamp(pvpDeckIndex, 0, Mathf.Max(0, current.Decks.Count - 1));
                    status = "已读取服务器卡组。";
                    originalScene.ShowArenaDeck(current, pvpDeckIndex, pvpStatus, pvpMatch);
                }, error => PvpReadFailed(error, ReadArenaDecks)));
        }

        internal void SetOriginalArenaDeckIndex(int index)
        {
            pvpDeckIndex = Mathf.Max(0, index);
        }

        // BtnStartBattle submits all four saved defense decks from CardShow2.
        // A match is not considered settled until /PvpEnd has been accepted.
        internal void StartOriginalArenaBattle(int battleType, int selectedArthurType = 0)
        {
            if (busy || login == null || homeState == null || verifiedAddress != address || pvpMatch != null) return;
            CnLogin requestedLogin = login;
            StartCoroutine(Send("POST", requestedLogin.Api.Route("/CardShow2"),
                CnProtocol.CreateSessionRequest(requestedLogin.SessionKey, new JObject { { "0", 1 } }), response => {
                    CnCardCollection current = CnProtocol.ParseCardShow(response);
                    int arthur = selectedArthurType;
                    if (arthur < 1 || arthur > 4)
                        arthur = (int)(homeState.ArthurType >= 1 && homeState.ArthurType <= 4 ? homeState.ArthurType : 1);
                    string request = CnPvpProtocol.CreateStartRequest(requestedLogin.SessionKey,
                        battleType, arthur, current);
                    StartCoroutine(Send("POST", requestedLogin.Api.Route("/PvpStart2"), request, started => {
                        pvpMatch = CnPvpProtocol.ParseStart(started);
                        status = "已匹配竞技场对手 " + (pvpMatch.EnemyName ?? "未知") + "。";
                        originalScene.ShowArenaMatch(pvpMatch);
                    }, error => PvpReadFailed(error, () => StartOriginalArenaBattle(battleType, selectedArthurType))));
                }, error => PvpReadFailed(error, () => StartOriginalArenaBattle(battleType, selectedArthurType))));
        }

        internal void RetireOriginalArenaBattle()
        {
            if (busy || login == null || pvpMatch == null) return;
            CnLogin requestedLogin = login;
            long battleId = pvpMatch.BattleId;
            StartCoroutine(Send("POST", requestedLogin.Api.Route("/PvpEnd"),
                CnPvpProtocol.CreateRetireRequest(requestedLogin.SessionKey, battleId), response => {
                    CnPvpSettlement settlement = CnPvpProtocol.ParseEnd(response);
                    string opponent = pvpMatch == null ? null : pvpMatch.EnemyName;
                    originalScene.RecordArenaSettlement(settlement, opponent);
                    pvpMatch = null;
                    pvpStatus = new CnPvpStatus {
                        Points = settlement.PointAfter, Challenge = settlement.Challenge,
                        ResetStart = pvpStatus == null ? 0 : pvpStatus.ResetStart,
                        ResetEnd = pvpStatus == null ? 0 : pvpStatus.ResetEnd
                    };
                    status = "竞技场战斗已退出，积分 " + settlement.PointBefore + " → " + settlement.PointAfter + "。";
                    originalScene.ShowArenaStatus(pvpStatus, null);
                }, error => PvpReadFailed(error, RetireOriginalArenaBattle)));
        }

        private void PvpReadFailed(Exception error, Action retry)
        {
            originalScene.ShowWorkError("竞技场：" + error.Message, retry);
        }

        public void OpenOriginalCardDevelopment()
        {
            if (busy || login == null || homeState == null || verifiedAddress != address) return;
            CnLogin requestedLogin = login;
            StartCoroutine(Send("POST", requestedLogin.Api.Route("/CardFameTrainInfo"),
                CnCardDevelopmentProtocol.CreateFameInfoRequest(requestedLogin.SessionKey), response => {
                    if (login != requestedLogin || verifiedAddress != address) return;
                    CnCardFameInfo info = CnCardDevelopmentProtocol.ParseFameInfo(response);
                    originalScene.ShowCardDevelopmentInfo(info);
                    status = "已读取名声培养信息。";
                }, error => WorkReadFailed(error, OpenOriginalCardDevelopment, "名声培养：" + error.Message)));
        }

        public void OpenOriginalProfile()
        {
            if (busy || login == null || homeState == null || verifiedAddress != address) return;
            CnLogin requestedLogin = login;
            StartCoroutine(Send("POST", requestedLogin.Api.Route("/UserProfileShow"),
                CnProfileProtocol.CreateShowRequest(requestedLogin.SessionKey, requestedLogin.UserId), response => {
                    if (login != requestedLogin || verifiedAddress != address) return;
                    CnProfile profile = CnProfileProtocol.ParseShow(response);
                    originalScene.ShowProfile(profile);
                    status = "已读取个人资料。";
                }, error => WorkReadFailed(error, OpenOriginalProfile, "个人资料：" + error.Message)));
        }

        // P013/P014 HOME-E008. PresentBoxShow carries both the inbox and the tombstones shown in
        // 领取记录. Claiming, batch claiming and deleting all refresh the same response so the page
        // never keeps a local guess about server state.
        public void OpenOriginalPresent()
        {
            if (busy || login == null || homeState == null || verifiedAddress != address) return;
            presentLogMode = false;
            ReadPresents();
        }

        internal void ToggleOriginalPresentLog()
        {
            if (busy || login == null || homeState == null || verifiedAddress != address) return;
            presentLogMode = !presentLogMode;
            ShowPresentPage();
        }

        internal void ToggleOriginalPresentFilter(bool unclaimedOnly)
        {
            status = unclaimedOnly ? "邮件筛选：仅未领取。" : "邮件筛选：全部邮件。";
        }

        private void ReadPresents()
        {
            if (busy || login == null || homeState == null || verifiedAddress != address) return;
            CnLogin requestedLogin = login;
            StartCoroutine(Send("POST", requestedLogin.Api.Route("/PresentBoxShow"),
                CnPresentProtocol.CreateShowRequest(requestedLogin.SessionKey), response => {
                    if (login != requestedLogin || verifiedAddress != address) return;
                    presentCollection = CnPresentProtocol.ParseShow(response);
                    status = "已读取 " + presentCollection.Presents.Count + " 封邮件。";
                    ShowPresentPage();
                }, error => WorkReadFailed(error, ReadPresents, "邮件：" + error.Message)));
        }

        private void ShowPresentPage()
        {
            originalScene.OpenPresent(presentCollection, presentLogMode,
                () => originalScene.Show("Home"),
                ReceiveOriginalPresent, ReceiveAllOriginalPresents, DeleteOriginalPresent,
                DeleteAllOriginalPresents, OpenOriginalPresentUrl, ReadPresents);
        }

        private void ReceiveOriginalPresent(long presentId)
        {
            SendPresent("/PresentBoxRecv", CnPresentProtocol.CreateReceiveRequest(login.SessionKey, presentId),
                "领取邮件", CnPresentProtocol.ParseReceive);
        }

        private void ReceiveAllOriginalPresents()
        {
            var types = new List<int> { 0, 1, 2 };
            SendPresent("/PresentBoxMultiRecv2",
                CnPresentProtocol.CreateReceiveAllRequest(login.SessionKey, types, false),
                "批量领取邮件", CnPresentProtocol.ParseReceive);
        }

        private void DeleteOriginalPresent(long presentId)
        {
            SendPresent("/PresentBoxDelete", CnPresentProtocol.CreateDeleteRequest(login.SessionKey, presentId),
                "删除邮件", CnPresentProtocol.ParseDelete);
        }

        private void DeleteAllOriginalPresents()
        {
            SendPresent("/PresentBoxDelete", CnPresentProtocol.CreateDeleteRequest(login.SessionKey, 0),
                "批量删除邮件", CnPresentProtocol.ParseDelete);
        }

        private void SendPresent(string route, string body, string action, Func<string, CnPresentReceiveResult> parser)
        {
            if (busy || login == null || homeState == null || verifiedAddress != address) return;
            CnLogin requestedLogin = login;
            StartCoroutine(Send("POST", requestedLogin.Api.Route(route), body, response => {
                if (login != requestedLogin || verifiedAddress != address) return;
                CnPresentReceiveResult result = parser(response);
                if (result.FailedIds.Count > 0)
                    originalScene.ShowWorkError(action + "失败：" + result.FailedIds.Count + " 封邮件未能处理。", ReadPresents);
                else
                    ReadPresents();
            }, error => WorkReadFailed(error, ReadPresents, action + "：" + error.Message)));
        }

        private void OpenOriginalPresentUrl(bool hasUrl)
        {
            if (!hasUrl) return;
            originalScene.ShowWorkError("邮件附带链接的跳转目标尚未核实。", null);
        }

        // P016 每日任务. The page reads /MissionShow twice: the live list and the already-received
        // history behind the 领取记录 side button. Claiming posts /MissionReward and reloads both.
        public void OpenOriginalMissions()
        {
            if (busy || login == null || homeState == null || verifiedAddress != address) return;
            missionTab = 0;
            missionHistory = false;
            ReadMissions();
        }

        internal void ToggleOriginalMissionHistory()
        {
            if (busy || login == null || homeState == null || verifiedAddress != address) return;
            missionHistory = !missionHistory;
            ReadMissions();
        }

        internal void ShowOriginalMissionDetail(int index)
        {
            CnMission mission = originalScene.MissionAt(index);
            if (mission == null) return;
            originalScene.ShowMissionDetail(mission);
        }

        private void ReadMissions()
        {
            if (busy || login == null || homeState == null || verifiedAddress != address) return;
            CnLogin requestedLogin = login;
            bool history = missionHistory;
            StartCoroutine(Send("POST", requestedLogin.Api.Route("/MissionShow"),
                CnProtocol.CreateMissionShowRequest(requestedLogin.SessionKey, history), response => {
                    if (login != requestedLogin || verifiedAddress != address) return;
                    List<CnMission> rows = CnProtocol.ParseMissions(response);
                    missionRows = rows;
                    status = rows.Count == 0 ? "没有可显示的任务。" : "已读取 " + rows.Count + " 个任务。";
                    ShowMissionPage();
                }, error => WorkReadFailed(error, ReadMissions, "每日任务：" + error.Message)));
        }

        private void ShowMissionPage()
        {
            originalScene.OpenMissions(missionRows, missionTab, missionHistory, 0,
                () => originalScene.Show("Home"),
                ReceiveOriginalMissionAll,
                index => ReceiveOriginalMission(index),
                index => ShowOriginalMissionDetail(index),
                index => ChallengeOriginalMission(index),
                OpenOriginalPresent,
                () => originalScene.ShowWorkError("活动任务的跳转目标尚未核实，PC 2.0.4 该按钮没有可用的回调。", null),
                ReadMissions);
        }

        private void ReceiveOriginalMission(int index)
        {
            CnMission mission = originalScene.MissionAt(index);
            if (mission == null) return;
            SendMissionReward(new List<long> { mission.Id });
        }

        private void ReceiveOriginalMissionAll()
        {
            List<CnMission> claimable = originalScene.ClaimableMissions();
            if (claimable.Count == 0)
            {
                originalScene.ShowWorkError("当前没有可领取的任务奖励。", null);
                return;
            }
            var ids = new List<long>();
            foreach (CnMission mission in claimable) ids.Add(mission.Id);
            SendMissionReward(ids);
        }

        private void SendMissionReward(List<long> missionIds)
        {
            if (busy || login == null || homeState == null || verifiedAddress != address) return;
            CnLogin requestedLogin = login;
            StartCoroutine(Send("POST", requestedLogin.Api.Route("/MissionReward"),
                CnProtocol.CreateMissionRewardRequest(requestedLogin.SessionKey, missionIds), response => {
                    if (login != requestedLogin || verifiedAddress != address) return;
                    CnMissionReward received = CnProtocol.ParseMissionReward(response);
                    status = "已领取 " + received.Claimed.Count + " 个任务奖励，奖励已发送至邮件。";
                    originalScene.ShowMissionRewardResult(received, ReadMissions);
                }, error => WorkReadFailed(error, () => SendMissionReward(missionIds), "任务奖励：" + error.Message)));
        }

        private void ChallengeOriginalMission(int index)
        {
            CnMission mission = originalScene.MissionAt(index);
            if (mission == null) return;
            if (String.IsNullOrEmpty(mission.OpenUrl))
            {
                originalScene.ShowWorkError("该任务没有可执行的跳转目标。", null);
                return;
            }
            ChallengeOriginalMissionUrl(mission.OpenUrl);
        }

        internal void ChallengeOriginalMissionUrl(string openUrl)
        {
            if (String.IsNullOrEmpty(openUrl)) return;
            if (busy || login == null || verifiedAddress != address) return;
            CnLogin requestedLogin = login;
            StartCoroutine(Send("POST", requestedLogin.Api.Route("/MissionURLOpen"),
                CnProtocol.CreateMissionUrlOpenRequest(requestedLogin.SessionKey, openUrl), response => {
                    if (login != requestedLogin || verifiedAddress != address) return;
                    List<CnMission> updated = CnProtocol.ParseMissionUrlOpen(response);
                    if (updated.Count > 0) missionRows = updated;
                    OpenMissionTarget(openUrl);
                }, error => WorkReadFailed(error, () => ChallengeOriginalMissionUrl(openUrl), "任务跳转：" + error.Message)));
        }

        // Only destinations the restored client can actually open are followed; anything else is
        // reported instead of pretending the mission was completed.
        private void OpenMissionTarget(string openUrl)
        {
            switch (openUrl)
            {
                case "mainquest":
                    OpenOriginalMainQuest();
                    break;
                case "quest":
                case "teambattle":
                    OpenOriginalQuests();
                    break;
                case "deck":
                    OpenOriginalDeck();
                    break;
                default:
                    originalScene.ShowWorkError("任务跳转目标「" + openUrl + "」尚未恢复。", ReadMissions);
                    break;
            }
        }

        private IEnumerator Send(string method, Uri uri, string body, Action<string> receive, Action<Exception> failed = null)
        {
            if (busy) yield break;
            busy = true;
            status = "正在连接服务器…";
            using (UnityWebRequest request = new UnityWebRequest(uri.AbsoluteUri, method))
            {
                pending = request;
                request.downloadHandler = new DownloadHandlerBuffer();
                request.timeout = 20;
                request.redirectLimit = 0;
                if (body != null)
                {
                    request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body));
                    request.SetRequestHeader("Content-Type", "application/json; charset=utf-8");
                }
                yield return request.SendWebRequest();
                Exception failure = null;
                string response = null;
                try
                {
                    if (request.result != UnityWebRequest.Result.Success)
                    {
                        string text = request.downloadHandler.text;
                        if (request.responseCode == 400 && text != null && text.Contains("no content for the requested platform"))
                            throw new InvalidOperationException("服务器尚未提供与此 Unity 版本匹配的 iOS 资源，需要先构建并配置 iOS 资源包。");
                        bool openingNotFound = request.responseCode == 404 &&
                            uri.AbsolutePath.EndsWith("/TeamBattleSoloRecover", StringComparison.Ordinal) &&
                            CnProtocol.IsSoloOpeningNotFound(text);
                        bool insufficientContinue = request.responseCode == 400 &&
                            uri.AbsolutePath.EndsWith("/TeamBattleSoloContinue", StringComparison.Ordinal) &&
                            CnProtocol.IsSoloContinueInsufficient(text);
                        throw new CnTransportException(request.responseCode, "连接失败（HTTP " + request.responseCode + "）：" + request.error,
                            openingNotFound, insufficientContinue);
                    }
                    if (request.downloadHandler.data.Length > 4 * 1024 * 1024) throw new FormatException("验证响应超过大小限制。");
                    response = request.downloadHandler.text;
                }
                catch (Exception error) { failure = error; }
                finally { if (pending == request) { pending = null; busy = false; } }
                try
                {
                    if (failure == null) receive(response);
                    else if (failed != null) failed(failure);
                    else status = failure.Message;
                }
                catch (Exception error) { status = error.Message; if (failed != null) failed(error); }
            }
        }
    }
}
