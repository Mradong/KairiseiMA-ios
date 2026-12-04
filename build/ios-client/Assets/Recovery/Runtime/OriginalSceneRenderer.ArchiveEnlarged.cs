using System;
using System.Collections;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace Kairisei.Recovery
{
    public sealed partial class OriginalSceneRenderer
    {
        private const string ArchiveEnlargedRoot = "1148353818683595";
        private const string ArchiveEnlargedArt = "1016852445014956";
        private const string ArchiveEnlargedFilter = "1932862749439555";
        private const string ArchiveEnlargedMask = "1832474124979885";
        private const long EnlargedImageLimit = 32L * 1024 * 1024;
        private const float EnlargedTapSeconds = 0.5f;
        private const float EnlargedDragSeconds = 0.1f;
        private const float EnlargedDragDistance = 0.2f * DesignHeight / 2;
        private const float EnlargedMaxScale = 3;
        private UnityWebRequest archiveEnlargedRequest;
        private Coroutine archiveEnlargedDownload;
        private Texture2D archiveEnlargedTexture;
        private Widget archiveEnlargedWidget;
        private Transform archiveEnlargedWindow, archiveEnlargedFilter;
        private Vector2 archiveEnlargedStart, archiveEnlargedLast, archiveEnlargedPan;
        private float archiveEnlargedDownTime, archiveEnlargedScale, archiveEnlargedPinchStart, archiveEnlargedScaleStart;
        private int? archiveEnlargedPointer;
        private bool archiveEnlargedMoved, archiveEnlargedClosing;
        private long archiveDetailCard;

        // The original viewer layers a gesture surface and filter over the open detail window.
        private static void PrepareArchiveEnlarged(System.Collections.Generic.Dictionary<string, JObject> nodes)
        {
            nodes[ArchiveEnlargedRoot]["active"] = false;
            nodes[ArchiveEnlargedFilter]["active"] = false;
            nodes[ArchiveEnlargedArt]["widgets"][0]["archiveEnlargedTexture"] = true;
            nodes[ArchiveEnlargedArt]["widgets"][0]["depth"] = 62;
            nodes[ArchiveEnlargedMask]["widgets"][0]["depth"] = 61;
        }

        // Open the CDN image for the same unowned card. Use the native chr51 route even when a chr60 preview exists.
        private void OpenArchiveEnlarged()
        {
            if (currentDialog != ArchiveCardDetail || archiveEnlargedWidget == null || archiveEnlargedRequest != null ||
                dialogMotions.Count != 0 || archiveEnlargedWindow.gameObject.activeSelf) return;

            long picture = (long?)WorkCardDefinition(archiveDetailCard)?["normalPicture"] ?? 0;
            Uri uri = owner.OriginalEnlargedCardUri(picture);
            if (uri == null) { ShowArchiveEnlargedError(); return; }
            if (archiveEnlargedTexture != null) { ShowArchiveEnlarged(); return; }

            archiveEnlargedRequest = UnityWebRequest.Get(uri.AbsoluteUri);
            archiveEnlargedRequest.timeout = 15;
            archiveEnlargedRequest.redirectLimit = 0;
            archiveEnlargedDownload = StartCoroutine(LoadArchiveEnlarged());
        }

        // A failure keeps the user's card and archive return action. No session data is included in this request.
        private IEnumerator LoadArchiveEnlarged()
        {
            UnityWebRequest request = archiveEnlargedRequest;
            var download = request.SendWebRequest();
            while (!download.isDone && request.downloadedBytes <= EnlargedImageLimit) yield return null;
            byte[] bytes = download.isDone && request.result == UnityWebRequest.Result.Success &&
                request.downloadedBytes <= EnlargedImageLimit ? request.downloadHandler.data : null;
            if (!download.isDone) request.Abort();
            request.Dispose();
            archiveEnlargedRequest = null;
            archiveEnlargedDownload = null;
            if (!IsArchiveEnlargedPng(bytes)) { ShowArchiveEnlargedError(); yield break; }
            var image = new Texture2D(2, 2) { wrapMode = TextureWrapMode.Clamp };
            if (!ImageConversion.LoadImage(image, bytes, true))
            {
                Destroy(image);
                ShowArchiveEnlargedError();
                yield break;
            }
            archiveEnlargedTexture = image;
            ShowArchiveEnlarged();
        }

        // Check PNG identity and dimensions before passing the server image to Unity's decoder.
        private static bool IsArchiveEnlargedPng(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 24 || bytes[0] != 137 || bytes[1] != 80 || bytes[2] != 78 ||
                bytes[3] != 71 || bytes[4] != 13 || bytes[5] != 10 || bytes[6] != 26 || bytes[7] != 10 ||
                bytes[12] != 73 || bytes[13] != 72 || bytes[14] != 68 || bytes[15] != 82) return false;
            uint width = (uint)(bytes[16] << 24 | bytes[17] << 16 | bytes[18] << 8 | bytes[19]);
            uint height = (uint)(bytes[20] << 24 | bytes[21] << 16 | bytes[22] << 8 | bytes[23]);
            return width > 0 && width <= 8192 && height > 0 && height <= 8192;
        }

        // Acknowledge the image error and reopen the same detail with its original Back destination.
        private void ShowArchiveEnlargedError()
        {
            long card = archiveDetailCard;
            Action afterClose = archiveDetailBackAction;
            Action reopen = () => ShowArchiveCardDetail(card, afterClose);
            ShowConfirmation("提示", "无法加载卡牌大图。", "确定", reopen, "返回", reopen);
        }

        // Apply the original opening fades to the filter and image without rebuilding the detail under them.
        private void ShowArchiveEnlarged()
        {
            archiveEnlargedWidget.Renderer.sharedMaterial.mainTexture = archiveEnlargedTexture;
            archiveEnlargedPan = Vector2.zero;
            archiveEnlargedScale = 1;
            archiveEnlargedWindow.gameObject.SetActive(true);
            archiveEnlargedFilter.gameObject.SetActive(true);
            FitArchiveEnlarged();
            dialogMotions.Add(StartMotion("Cmn_Fade_In_00_1", archiveEnlargedFilter));
            dialogMotions.Add(StartMotion("Cmn_Fade_In_00_1", archiveEnlargedWindow));
        }

        // Fit into the safe viewport, keep the illustration's aspect and bound movement to its enlarged overflow.
        private void FitArchiveEnlarged()
        {
            if (archiveEnlargedTexture == null || archiveEnlargedWindow == null || !archiveEnlargedWindow.gameObject.activeSelf) return;
            float width = DesignHeight * sceneCamera.aspect;
            float aspect = (float)archiveEnlargedTexture.width / archiveEnlargedTexture.height;
            float height = Mathf.Min(DesignHeight, width / aspect) * archiveEnlargedScale;
            var size = new Vector2(height * aspect, height);
            var slack = Vector2.Max(Vector2.zero, (size - new Vector2(width, DesignHeight)) / 2);
            archiveEnlargedPan.x = Mathf.Clamp(archiveEnlargedPan.x, -slack.x, slack.x);
            archiveEnlargedPan.y = Mathf.Clamp(archiveEnlargedPan.y, -slack.y, slack.y);
            Transform art = archiveEnlargedWidget.Object.transform;
            art.localScale = new Vector3(size.x, size.y, 1);
            art.localPosition = archiveEnlargedPan;
        }

        // Follow the original click duration and movement gates. A long press or a drag does not close the viewer.
        private void HandleArchiveEnlargedPointer(int pointer, TouchPhase phase, Vector2 screen, float now)
        {
            if (dialogMotions.Count != 0 || archiveEnlargedClosing) return;
            if (phase == TouchPhase.Began)
            {
                if (!sceneViewport.Contains(screen) || !WidgetContains(archiveEnlargedWidget, sceneCamera.ScreenPointToRay(screen))) return;
                archiveEnlargedPointer = pointer;
                archiveEnlargedStart = archiveEnlargedLast = screen;
                archiveEnlargedDownTime = now;
                archiveEnlargedMoved = false;
                return;
            }
            if (archiveEnlargedPointer != pointer) return;
            float units = DesignHeight / sceneViewport.height;
            archiveEnlargedMoved |= (screen - archiveEnlargedStart).sqrMagnitude * units * units >=
                EnlargedDragDistance * EnlargedDragDistance;
            if (phase == TouchPhase.Moved && now - archiveEnlargedDownTime >= EnlargedDragSeconds)
            {
                archiveEnlargedPan += (screen - archiveEnlargedLast) * units;
                FitArchiveEnlarged();
            }
            archiveEnlargedLast = screen;
            if (phase != TouchPhase.Ended && phase != TouchPhase.Canceled) return;
            archiveEnlargedPointer = null;
            if (phase == TouchPhase.Ended && !archiveEnlargedMoved && now - archiveEnlargedDownTime < EnlargedTapSeconds)
                CloseArchiveEnlarged();
        }

        // The native viewer consumes input above CardInfo and handles a 1× to 3× two-finger zoom.
        private bool HandleArchiveEnlargedInput()
        {
            if (archiveEnlargedWindow == null || !archiveEnlargedWindow.gameObject.activeSelf) return false;
            if (dialogMotions.Count != 0 || archiveEnlargedClosing) return true;
            if (Input.touchCount >= 2)
            {
                Touch first = Input.GetTouch(0), second = Input.GetTouch(1);
                float distance = Vector2.Distance(first.position, second.position);
                archiveEnlargedPointer = null;
                if (first.phase == TouchPhase.Ended || first.phase == TouchPhase.Canceled ||
                    second.phase == TouchPhase.Ended || second.phase == TouchPhase.Canceled)
                    archiveEnlargedPinchStart = 0;
                else if (distance > 0 && archiveEnlargedPinchStart == 0)
                {
                    archiveEnlargedPinchStart = distance;
                    archiveEnlargedScaleStart = archiveEnlargedScale;
                }
                else if (archiveEnlargedPinchStart > 0)
                {
                    archiveEnlargedScale = Mathf.Clamp(archiveEnlargedScaleStart * distance / archiveEnlargedPinchStart, 1, EnlargedMaxScale);
                    FitArchiveEnlarged();
                }
                return true;
            }
            archiveEnlargedPinchStart = 0;
            if (Input.touchCount == 1)
            {
                Touch touch = Input.GetTouch(0);
                HandleArchiveEnlargedPointer(touch.fingerId, touch.phase, touch.position, Time.unscaledTime);
            }
            else
            {
                TouchPhase phase = Input.GetMouseButtonDown(0) ? TouchPhase.Began : Input.GetMouseButtonUp(0) ? TouchPhase.Ended :
                    Input.GetMouseButton(0) ? TouchPhase.Moved : TouchPhase.Canceled;
                HandleArchiveEnlargedPointer(-1, phase, Input.mousePosition, Time.unscaledTime);
            }
            return true;
        }

        // Fade back to the existing card detail, keeping its state and prior archive position intact.
        private void CloseArchiveEnlarged()
        {
            archiveEnlargedClosing = true;
            archiveEnlargedPointer = null;
            archiveEnlargedPinchStart = 0;
            dialogMotions.Add(StartMotion("Cmn_Fade_Out_00_1", archiveEnlargedWindow));
            dialogMotions.Add(StartMotion("Cmn_Fade_Out_00_1", archiveEnlargedFilter));
        }

        // Hide the child surfaces only when the final animation frame has been drawn.
        private void FinishArchiveEnlargedClose()
        {
            if (!archiveEnlargedClosing || dialogMotions.Count != 0) return;
            archiveEnlargedClosing = false;
            archiveEnlargedWindow.gameObject.SetActive(false);
            archiveEnlargedFilter.gameObject.SetActive(false);
        }

        // Closing CardInfo also cancels a pending request and frees any separately decoded pixels.
        private void ReleaseArchiveEnlarged()
        {
            if (archiveEnlargedDownload != null) StopCoroutine(archiveEnlargedDownload);
            if (archiveEnlargedRequest != null)
            {
                if (!archiveEnlargedRequest.isDone) archiveEnlargedRequest.Abort();
                archiveEnlargedRequest.Dispose();
            }
            if (archiveEnlargedTexture != null) Destroy(archiveEnlargedTexture);
            archiveEnlargedDownload = null;
            archiveEnlargedRequest = null;
            archiveEnlargedTexture = null;
            archiveEnlargedWidget = null;
            archiveEnlargedWindow = archiveEnlargedFilter = null;
            archiveEnlargedPointer = null;
            archiveEnlargedPinchStart = 0;
            archiveEnlargedClosing = false;
        }
    }
}
