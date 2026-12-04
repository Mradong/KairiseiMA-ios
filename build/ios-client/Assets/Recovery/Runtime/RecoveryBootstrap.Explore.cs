using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Kairisei.Recovery
{
    // P030 HOME-E012. The original entry is not a static page: Menu_ExploreItem.onClickExplore
    // sends ExploreStart when AP is above zero and switches to the Explore run scene, which ends
    // in ExploreEnd and the result page. The server freezes the dropped rewards at ExploreStart,
    // so a run that was interrupted before its result arrived is settled, not replayed.
    public sealed partial class RecoveryBootstrap
    {
        private CnExploreJournal exploreJournal;
        private bool exploreSettling;

        private CnExploreJournal ExploreJournal
        {
            get
            {
                if (exploreJournal == null && login != null)
                    exploreJournal = new CnExploreJournal(Application.persistentDataPath,
                        address == null ? "" : address.ToString(), login.UserId);
                return exploreJournal;
            }
        }

        public void OpenOriginalExplore()
        {
            if (busy || login == null || homeState == null || verifiedAddress != address) return;
            CnExploreJournal journal = ExploreJournal;
            if (journal != null && journal.HasPending) { RecoverExploreSettlement(journal); return; }
            if (homeState.Ap <= 0)
            {
                // The original opens Cmn_WindowItemUse(AP_HEAL) here; that window is not part of
                // the recovered scene set yet, so the condition is reported instead of guessed.
                originalScene.ShowWorkError("探索体力不足，原版的体力恢复道具窗口尚未恢复。", null);
                return;
            }
            ReadExploreDecks();
        }

        // ExploreStart selects a saved deck of the player's Arthur type; the server takes the
        // deck index from CardShow2 rather than from a locally invented default.
        private void ReadExploreDecks()
        {
            if (busy || login == null || homeState == null || verifiedAddress != address) return;
            CnLogin requestedLogin = login;
            StartCoroutine(Send("POST", requestedLogin.Api.Route("/CardShow2"),
                CnProtocol.CreateSessionRequest(requestedLogin.SessionKey, new JObject { { "0", 1 } }), response =>
                {
                    CnCardCollection collection = CnProtocol.ParseCardShow(response);
                    List<CnDeck> decks = CnProtocol.SelectSoloDecks(collection);
                    int role = (int)(homeState.ArthurType >= 1 && homeState.ArthurType <= 4 ? homeState.ArthurType : 0);
                    CnDeck deck = decks.Find(item => item.ArthurType == role) ?? decks.Find(item => item.ArthurType >= 1 && item.ArthurType <= 4);
                    if (deck == null)
                    {
                        originalScene.ShowWorkError("服务器没有可用的探索卡组。", OpenOriginalExplore);
                        return;
                    }
                    StartExplore((int)deck.ArthurType, (int)deck.Index);
                }, error => originalScene.ShowWorkError("探索：" + error.Message, OpenOriginalExplore)));
        }

        private void StartExplore(int arthurType, long deckIndex)
        {
            if (busy || login == null || verifiedAddress != address) return;
            if (deckIndex < 0 || deckIndex > 127)
            {
                originalScene.ShowWorkError("服务器返回的探索卡组编号无效。", OpenOriginalExplore);
                return;
            }
            CnLogin requestedLogin = login;
            CnExploreJournal journal;
            try { journal = ExploreJournal; journal.BeginOpening(arthurType, (int)deckIndex); }
            catch (Exception error) { originalScene.ShowWorkError("探索记录：" + error.Message, null); return; }
            StartCoroutine(Send("POST", requestedLogin.Api.Route("/ExploreStart"),
                CnExploreProtocol.CreateStartRequest(requestedLogin.SessionKey, arthurType, (int)deckIndex), response =>
                {
                    CnExploreRun run = CnExploreRun.Open(CnExploreProtocol.ParseStart(response));
                    journal.ConfirmStarted(run.StageName);
                    status = "探索开始，剩余体力 " + run.Start.Ap + "。";
                    originalScene.ShowExploreRun(run, SettleExplore);
                    RefreshHomeAfterExplore();
                }, error =>
                {
                    bool answered = ExploreAnswered(error);
                    if (CnExplorePolicy.AfterStartFailure(answered) == CnExploreRecovery.RecoverSettlement)
                        RecoverExploreSettlement(journal);
                    else
                    {
                        SafeClear(journal);
                        originalScene.ShowWorkError("探索：" + error.Message, OpenOriginalExplore);
                    }
                }));
        }

        // ExploreEnd settles what BeginExplore froze. The response is the only authoritative
        // result, so the resume record is cleared only after it has been parsed.
        private void SettleExplore()
        {
            if (busy || login == null || verifiedAddress != address || exploreSettling) return;
            CnExploreJournal journal = ExploreJournal;
            if (journal == null || !journal.HasPending) return;
            CnLogin requestedLogin = login;
            exploreSettling = true;
            originalScene.ShowExploreStatus("探索结束，正在结算。");
            StartCoroutine(Send("POST", requestedLogin.Api.Route("/ExploreEnd"),
                CnExploreProtocol.CreateEndRequest(requestedLogin.SessionKey), response =>
                {
                    exploreSettling = false;
                    CnExploreSettlement settlement = CnExploreProtocol.ParseEnd(response);
                    SafeClear(journal);
                    long ap = (long?)settlement.User["ap"] ?? Math.Max(0, homeState == null ? 0 : homeState.Ap);
                    status = "探索结算完成，剩余体力 " + ap + "。";
                    originalScene.ShowExploreSettlement(settlement, ap, OpenOriginalExplore, () => originalScene.Show("Home"));
                    RefreshHomeAfterExplore();
                }, error =>
                {
                    exploreSettling = false;
                    // The record stays: the server keeps the committed result and returns it again.
                    Debug.LogError("E012 explore settlement failed: " + error);
                    originalScene.ShowWorkError("探索结算未确认：" + error.Message, SettleExplore);
                }));
        }

        internal bool HasPendingExplore { get { CnExploreJournal journal = ExploreJournal; return journal != null && journal.HasPending; } }

        // Called before Home is read, matching Comeback's S_EXPLORE branch: an interrupted run is
        // settled immediately instead of resuming its animation.
        internal bool RecoverPendingExplore()
        {
            CnExploreJournal journal = ExploreJournal;
            if (journal == null || !journal.HasPending) return false;
            RecoverExploreSettlement(journal);
            return true;
        }

        private void RecoverExploreSettlement(CnExploreJournal journal)
        {
            if (busy || login == null || verifiedAddress != address) return;
            CnExploreResume pending;
            try { pending = journal.Pending(); }
            catch (Exception error) { originalScene.ShowWorkError("探索记录：" + error.Message, null); return; }
            if (pending == null) return;
            CnLogin requestedLogin = login;
            originalScene.ShowExploreStatus("正在结算上次未完成的探索。");
            StartCoroutine(Send("POST", requestedLogin.Api.Route("/ExploreEnd"),
                CnExploreProtocol.CreateEndRequest(requestedLogin.SessionKey), response =>
                {
                    CnExploreSettlement settlement = CnExploreProtocol.ParseEnd(response);
                    SafeClear(journal);
                    long ap = (long?)settlement.User["ap"] ?? 0;
                    status = "上次探索已结算，剩余体力 " + ap + "。";
                    originalScene.ShowExploreSettlement(settlement, ap, OpenOriginalExplore, () => originalScene.Show("Home"));
                }, error => originalScene.ShowWorkError("上次探索尚未结算：" + error.Message, () => RecoverExploreSettlement(journal))));
        }

        // The settlement response carries the user row; HomeShow still refreshes the counters, AP
        // and capacity so the home page never keeps a locally guessed value.
        private void RefreshHomeAfterExplore()
        {
            if (homeState == null || busy) return;
            ReadHome();
        }

        private static bool ExploreAnswered(Exception error)
        {
            if (error is CnProtocolException) return true;
            if (error is CnTransportException transport) return transport.HttpStatus > 0;
            return false;
        }

        private static void SafeClear(CnExploreJournal journal)
        {
            try { journal.Clear(); } catch (Exception) { }
        }
    }
}
