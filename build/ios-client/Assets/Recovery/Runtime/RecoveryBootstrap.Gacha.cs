using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Kairisei.Recovery
{
    /// <summary>
    /// Drives the restored Gacha scene: reads the catalog, selects a category/group,
    /// confirms a draw, plays it and reports the result.
    /// </summary>
    public sealed partial class RecoveryBootstrap
    {
        private CnGachaCatalog gachaCatalog;
        private long gachaPendingId;
        private bool gachaDrawing;

        public void OpenOriginalGacha(long gachaId)
        {
            if (busy || login == null || homeState == null || verifiedAddress != address) return;
            gachaPendingId = gachaId;
            ReadGacha();
        }

        private void ReadGacha()
        {
            if (busy || login == null || homeState == null || verifiedAddress != address) return;
            CnLogin requestedLogin = login;
            StartCoroutine(Send(
                "POST",
                requestedLogin.Api.Route("/GachaShow"),
                CnGachaProtocol.CreateShowRequest(requestedLogin.SessionKey),
                response =>
                {
                    if (login != requestedLogin || verifiedAddress != address) return;
                    gachaCatalog = CnGachaProtocol.ParseShow(response);
                    int count = 0;
                    foreach (CnGachaCategory category in gachaCatalog.Categories) count += category.Groups.Count;
                    status = "已读取 " + count.ToString(CultureInfo.InvariantCulture) + " 组扭蛋卡池。";
                    ShowGachaPage();
                },
                error => WorkReadFailed(error, ReadGacha, "扭蛋：" + error.Message)));
        }

        private void ShowGachaPage()
        {
            if (gachaCatalog == null)
            {
                ReadGacha();
                return;
            }

            originalScene.OpenGacha(
                gachaCatalog,
                () => originalScene.Show("Home"),
                PlayOriginalGacha,
                ShowOriginalGachaLineup,
                ShowOriginalGachaOdds,
                () => originalScene.Show("Shop"),
                ReadGacha);

            if (gachaPendingId > 0)
            {
                CnGacha gacha = gachaCatalog.Find(gachaPendingId);
                gachaPendingId = 0;
                if (gacha != null) SelectGachaCategory(gacha.CategoryNum);
            }
        }

        private void SelectGachaCategory(long categoryNum)
        {
            if (gachaCatalog == null) return;
            for (int index = 0; index < gachaCatalog.Categories.Count; index++)
            {
                if (gachaCatalog.Categories[index].CategoryNum != categoryNum) continue;
                originalScene.SelectGachaCategory(index);
                return;
            }
        }

        private void PlayOriginalGacha(CnGacha gacha)
        {
            if (gacha == null) return;
            if (busy || gachaDrawing || login == null || homeState == null || verifiedAddress != address) return;
            string price = gacha.Price.ToString(CultureInfo.InvariantCulture) + " " + gacha.PayLabel;
            string message = (string.IsNullOrEmpty(gacha.BuyMessage)
                    ? "消耗 " + price + " 抽取 " + gacha.CardNum.ToString(CultureInfo.InvariantCulture) + " 次吗？"
                    : gacha.BuyMessage)
                + "\n消耗：" + price
                + "\n抽取：" + gacha.CardNum.ToString(CultureInfo.InvariantCulture) + " 张";
            originalScene.ShowGachaConfirmation(gacha.Name, message, () => SendGachaPlay(gacha));
        }

        private void SendGachaPlay(CnGacha gacha)
        {
            if (busy || login == null || homeState == null || verifiedAddress != address) return;
            CnLogin requestedLogin = login;
            gachaDrawing = true;
            StartCoroutine(Send(
                "POST",
                requestedLogin.Api.Route("/GachaPlay2"),
                CnGachaProtocol.CreatePlayRequest(requestedLogin.SessionKey, gacha, GachaHash(requestedLogin), null, 0),
                response =>
                {
                    gachaDrawing = false;
                    if (login != requestedLogin || verifiedAddress != address) return;
                    CnGachaDrawResult result = CnGachaProtocol.ParsePlay(response);
                    if (gachaCatalog != null && result.Wallet != null) gachaCatalog.Wallet.CopyFrom(result.Wallet);
                    status = "扭蛋结果：" + result.Rewards.Count.ToString(CultureInfo.InvariantCulture) + " 项奖励。";
                    originalScene.ShowGachaResult(gacha, result, ReadGacha);
                },
                error =>
                {
                    gachaDrawing = false;
                    WorkReadFailed(error, () => PlayOriginalGacha(gacha), "扭蛋：" + error.Message);
                }));
        }

        private void ShowOriginalGachaLineup(CnGacha gacha)
        {
            if (gacha == null) return;
            if (busy || login == null || homeState == null || verifiedAddress != address) return;
            CnLogin requestedLogin = login;
            StartCoroutine(Send(
                "POST",
                requestedLogin.Api.Route("/GachaLineupShow2"),
                CnGachaProtocol.CreateLineupRequest(requestedLogin.SessionKey, gacha.Id, 0),
                response =>
                {
                    if (login != requestedLogin || verifiedAddress != address) return;
                    CnGachaLineup lineup = CnGachaProtocol.ParseLineup(response);
                    originalScene.ShowGachaLineup(gacha, lineup);
                },
                error => WorkReadFailed(error, () => ShowOriginalGachaLineup(gacha), "扭蛋阵容：" + error.Message)));
        }

        private void ShowOriginalGachaOdds()
        {
            CnGacha gacha = originalScene.SelectedGacha();
            if (gacha == null) return;
            if (busy || login == null || homeState == null || verifiedAddress != address) return;
            CnLogin requestedLogin = login;
            StartCoroutine(Send(
                "POST",
                requestedLogin.Api.Route("/GachaOddsShow"),
                CnGachaProtocol.CreateOddsRequest(requestedLogin.SessionKey, gacha.Id, 0),
                response =>
                {
                    if (login != requestedLogin || verifiedAddress != address) return;
                    string odds = CnGachaProtocol.ParseOdds(response);
                    originalScene.ShowGachaOdds(gacha, odds);
                },
                error => WorkReadFailed(error, ShowOriginalGachaOdds, "扭蛋概率：" + error.Message)));
        }

        private static string GachaHash(CnLogin value)
        {
            using (SHA1 sha1 = SHA1.Create())
            {
                byte[] digest = sha1.ComputeHash(Encoding.UTF8.GetBytes(
                    value.UserId.ToString(CultureInfo.InvariantCulture) + "R-.m(NjG8!-v"));
                return Convert.ToBase64String(digest);
            }
        }
    }
}
