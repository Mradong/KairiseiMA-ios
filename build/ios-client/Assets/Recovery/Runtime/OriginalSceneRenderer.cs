using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace Kairisei.Recovery
{
    // Rebuilds the recorded NGUI scene hierarchy, rather than arranging a new screen.
    // Missing model/background dependencies keep home unavailable; there is no dashboard fallback.
    public sealed partial class OriginalSceneRenderer : MonoBehaviour
    {
        public const string BundleName = "recovery/scenes.dat";
        private JObject layout;
        private JObject motionData;
        private RecoveryContentLoader content;
        private RecoveryBootstrap owner;
        private const float DesignHeight = 640f;
        private const float MinimumDesignWidth = 1140f;
        private Camera sceneCamera;
        private Rect sceneViewport;
        private readonly List<(Transform Item, float WidthFactor)> sceneAnchors = new List<(Transform, float)>();
        private readonly List<(Transform Item, float WidthFactor)> dialogAnchors = new List<(Transform, float)>();
        private Shader spriteShader;
        private Font originalFont;
        private GameObject sceneRoot;
        private string currentScene;
        private readonly Dictionary<string, Texture2D> textures = new Dictionary<string, Texture2D>();
        private readonly Dictionary<string, Texture2D> startupTextures = new Dictionary<string, Texture2D>(StringComparer.Ordinal);
        private readonly List<Widget> widgets = new List<Widget>();
        private readonly Dictionary<string, GameObject> objects = new Dictionary<string, GameObject>();
        private TouchScreenKeyboard nameKeyboard;
        private Camera worldCamera;
        private GameObject worldRoot;
        private OriginalNaviModel navi;
        private GameObject titleArtwork;
        private GameObject titlePrompt;
        private GameObject titleConnecting;
        private Transform titleHitTarget;
        private Vector3 titleHitCenter, titleHitSize;
        private bool titleWaiting;
        private float titleWaitingSince;
        private OriginalSceneMotion titleMotion;
        private Transform menuClipPanel, menuButtons, menuLeftArrow, menuRightArrow;
        private Rect menuClip, menuWorldClip;
        private float menuScrollMin, menuScrollMax;
        private bool draggingMenu;
        private bool menuDragged;
        private Vector2 menuTouchStart;
        private int menuTouchId;
        private static readonly int ClipRectId = Shader.PropertyToID("_ClipRect");
        private MaterialPropertyBlock menuClipProperties;
        private readonly List<OriginalSceneMotion> sceneMotions = new List<OriginalSceneMotion>();
        private readonly List<OriginalSceneMotion> dialogMotions = new List<OriginalSceneMotion>();
        private readonly List<OriginalSceneMotion> menuMotions = new List<OriginalSceneMotion>();
        private readonly List<MenuPanel> homeMenuPanels = new List<MenuPanel>();
        private readonly Dictionary<string, MenuTab> menuSubgroups = new Dictionary<string, MenuTab>();
        private MenuTab selectedMenuTab;
        private JObject menuBindings;
        private readonly Dictionary<Transform, Vector2> menuBarDesign = new Dictionary<Transform, Vector2>();
        private bool menuOpen;
        private float menuBarAspect;
        private const float HomeBannerInterval = 5.5f;
        private const int HomeBannerMaxBytes = 2 * 1024 * 1024;
        private readonly List<byte[]> homeBannerImages = new List<byte[]>();
        // Home banner tap targets, parallel to homeBannerImages (service open_url per row).
        private readonly List<string> homeBannerTargets = new List<string>();
        private CnHomeState bannerHome;
        private CnHomeState objectiveHome;
        private Widget homeBanner;
        private GameObject homeBannerItem;
        private Texture2D homeBannerTexture;
        private int homeBannerIndex;
        private float homeBannerAdvanceAt;
        private int? homeBannerTouch;
        private Vector2 homeBannerTouchStart;
        private IEnumerator homeBannerLoading;
        private UnityWebRequest homeBannerRequest;
        private GameObject dialogRoot;
        private string currentDialog;
        private readonly List<(Transform Item, float AuthoredWidth)> dialogBackdrops = new List<(Transform, float)>();
        private int firstDialogWidget, firstDialogMesh, firstDialogMaterial;
        private Action dialogAction, dialogCancelAction;
        private string dialogTitle;
        private string dialogBody;
        private string dialogAcceptLabel, dialogCancelLabel;
        private CnCardCollection arenaCollection;
        private readonly List<CnDeck> arenaDecks = new List<CnDeck>();
        private int arenaDeckIndex;
        private CnPvpStatus arenaStatus;
        private CnPvpSettlement arenaLastSettlement;
        private string arenaLastOpponent;
        private bool displayedBonus;
        private bool homeResourcesReady;
        private bool rebuildingFont;
        private readonly List<Mesh> ownedMeshes=new List<Mesh>();
        private readonly List<Material> ownedMaterials=new List<Material>();
        public bool CanPresentHome { get { return Initialized && homeResourcesReady; } }
        public bool Initialized { get; private set; }

        private sealed class Widget
        {
            public GameObject Object;
            public JObject Data;
            public JObject Node;
            public GlyphLabel Label;
            public int Depth;
            public Action Click;
            public MeshRenderer Renderer;
            public Color SourceColor;
            public Mesh ImageMesh;
            public Color[] Tint;
            public string DisplayedFrame;
            public float BarFill = -1;
            public Rect? HitBounds;
        }

        private sealed class MenuPanel
        {
            public GameObject Object;
            public string EnterClip;
        }

        private sealed class MenuTab
        {
            public Widget Button;
            public string Header = "主页";
            public readonly List<MenuPanel> Panels = new List<MenuPanel>();
        }

        private sealed class GlyphLabel
        {
            public Font Font;
            public Mesh Mesh;
            public Color Color;
            public int Pivot;
            public float MaxWidth;
            public int AccentStart = Int32.MaxValue;
            public Color AccentColor;
            private string value = "";
            public string text { get { return value; } set { if (this.value == value) return; this.value = value ?? ""; Render(); } }
            public void Render()
            {
                // NGUI labels use font atlas glyphs on a mesh, not a replacement TextMesh component.
                string visible = Regex.Replace(value, @"\[(?:[a-fA-F0-9]{6}|[a-fA-F0-9]{8}|-)\]", "").Replace("\r\n", "\n").Replace('\r','\n');
                Font.RequestCharactersInTexture(visible,64,FontStyle.Normal);
                var vertices = new List<Vector3>(); var uv = new List<Vector2>(); var triangles = new List<int>(); var colors = new List<Color>();
                var lineWidths = new List<float>();
                var lineStarts = new List<int> { 0 };
                float x = 0, y = 0, minY = 0, maxY = 0;
                for (int index = 0; index < visible.Length; index++)
                {
                    char character = visible[index];
                    bool newline = character == '\n';
                    CharacterInfo info = default;
                    if (!newline && !Font.GetCharacterInfo(character, out info, 64, FontStyle.Normal)) continue;
                    if (newline || (x > 0 && MaxWidth > 0 && x + info.advance / 64f > MaxWidth))
                    {
                        lineWidths.Add(x);
                        lineStarts.Add(vertices.Count);
                        x = 0;
                        y -= 1.2f;
                        if (newline || character == ' ') continue;
                    }
                    int start = vertices.Count;
                    float left = x + info.minX/64f, right = x + info.maxX/64f, bottom = y + info.minY/64f, top = y + info.maxY/64f;
                    vertices.Add(new Vector3(left,bottom,0)); vertices.Add(new Vector3(right,bottom,0)); vertices.Add(new Vector3(left,top,0)); vertices.Add(new Vector3(right,top,0));
                    uv.Add(info.uvBottomLeft); uv.Add(info.uvBottomRight); uv.Add(info.uvTopLeft); uv.Add(info.uvTopRight);
                    Color tint = index >= AccentStart ? Color * AccentColor : Color;
                    triangles.AddRange(new[] {start,start+2,start+1,start+2,start+3,start+1}); colors.AddRange(new[] {tint,tint,tint,tint});
                    x += info.advance/64f; minY = Mathf.Min(minY,bottom); maxY = Mathf.Max(maxY,top);
                }
                lineWidths.Add(x);
                lineStarts.Add(vertices.Count);
                Vector2 pivot = OriginalSceneRenderer.Pivot(Pivot);
                float vertical = -minY - (maxY - minY) * pivot.y;
                for (int line = 0; line < lineWidths.Count; line++)
                {
                    var offset = new Vector3(-lineWidths[line] * pivot.x, vertical, 0);
                    for (int i = lineStarts[line]; i < lineStarts[line + 1]; i++) vertices[i] += offset;
                }
                Mesh.Clear(); Mesh.SetVertices(vertices); Mesh.SetUVs(0,uv); Mesh.SetTriangles(triangles,0); Mesh.SetColors(colors); Mesh.RecalculateBounds();
            }
        }

        public void Initialize(RecoveryContentLoader loader, Font font, RecoveryBootstrap controller)
        {
            Initialized = false;
            content = loader; originalFont = font; owner = controller;
            RefreshContent();
            PresentTitle();
        }

        internal void InitializeStartup(RecoveryContentLoader loader, Font font, RecoveryBootstrap controller,
            string startupLayout, string startupMotion, Texture2D[] images)
        {
            content = loader;
            originalFont = font;
            owner = controller;
            layout = JObject.Parse(startupLayout);
            ReadTitleMotion(JObject.Parse(startupMotion));
            foreach (Texture2D image in images) startupTextures.Add(image.name, image);
            PresentTitle();
        }

        private void PresentTitle()
        {
            spriteShader = Resources.Load<Shader>("OriginalSceneUI");
            if (spriteShader == null) throw new InvalidOperationException("原场景界面着色器缺失。");
            if (sceneCamera == null)
            {
                menuClipProperties = new MaterialPropertyBlock();
                GameObject cameraObject = new GameObject("OriginalSceneCamera");
                cameraObject.transform.SetParent(transform, false);
                sceneCamera = cameraObject.AddComponent<Camera>();
                sceneCamera.orthographic = true;
                sceneCamera.orthographicSize = 1;
                sceneCamera.transform.localPosition = new Vector3(0, 0, -100);
                sceneCamera.clearFlags = CameraClearFlags.Depth;
                sceneCamera.depth = 50;
                sceneCamera.cullingMask = 1 << 29;
                Font.textureRebuilt += RebuildFont;
            }
            RefreshSceneViewport();
            currentScene = null;
            Show("Title");
            Initialized = true;
        }

        // Keep the full authored layout inside the usable screen. Narrow screens gain top and bottom margins.
        internal static Rect FitLandscapeViewport(Rect screen, Rect safeArea)
        {
            Rect viewport = Rect.MinMaxRect(Mathf.Max(screen.xMin, safeArea.xMin), Mathf.Max(screen.yMin, safeArea.yMin),
                Mathf.Min(screen.xMax, safeArea.xMax), Mathf.Min(screen.yMax, safeArea.yMax));
            if (viewport.width <= 0 || viewport.height <= 0) viewport = screen;
            float height = Mathf.Min(viewport.height, viewport.width * DesignHeight / MinimumDesignWidth);
            return new Rect(viewport.xMin, viewport.center.y - height / 2f, viewport.width, height);
        }

        // Unity reports the safe area from the bottom-left, matching camera and touch coordinates.
        internal static Rect LandscapeViewport()
        {
            return FitLandscapeViewport(new Rect(0, 0, Screen.width, Screen.height), Screen.safeArea);
        }

        // Keep world and UI cameras on the same pixels so their rendering and hit tests agree.
        private void SetCameraViewport(Camera camera)
        {
            if (camera == null) return;
            camera.pixelRect = sceneViewport;
            camera.aspect = sceneViewport.width / sceneViewport.height;
        }

        // Reposition the authored anchors and release gestures opened against the previous viewport.
        private void RefreshSceneViewport()
        {
            Rect viewport = LandscapeViewport();
            if (viewport == sceneViewport || viewport.height <= 0) return;
            float previousAspect = sceneCamera.aspect;
            sceneViewport = viewport;
            SetCameraViewport(sceneCamera);
            SetCameraViewport(worldCamera);
            SetCameraViewport(battleWorldCamera);
            float widthChange = DesignHeight * (sceneCamera.aspect - previousAspect);
            MoveHorizontalAnchors(sceneAnchors, widthChange);
            MoveHorizontalAnchors(dialogAnchors, widthChange);
            FitDialogBackdrops();
            archiveEnlargedPointer = null;
            archiveEnlargedPinchStart = 0;
            FitArchiveEnlarged();
            foreach (Widget widget in widgets)
                if ((bool?)widget.Data["workPreviewCover"] == true) FitArchivePreviewBackground(widget);
            draggingMenu = false;
            workFinger = null;
            archivePickerFinger = null;
            materialPointer = null;
            homeBannerTouch = null;
        }

        // Keep the authored modal backdrop over the fitted safe viewport after each aspect change.
        private void FitDialogBackdrops()
        {
            float width = DesignHeight * sceneCamera.aspect;
            foreach (var backdrop in dialogBackdrops)
            {
                Vector3 scale = backdrop.Item.localScale;
                scale.x = Mathf.Max(backdrop.AuthoredWidth, width);
                backdrop.Item.localScale = scale;
            }
        }

        // Apply only the width-dependent part of the original anchor, preserving its current offset.
        private static void MoveHorizontalAnchors(List<(Transform Item, float WidthFactor)> anchors, float widthChange)
        {
            foreach (var anchor in anchors)
                anchor.Item.localPosition += Vector3.right * (anchor.WidthFactor * widthChange);
        }

        public void RefreshContent()
        {
            ClearSoloBattleWorld();
            homeResourcesReady = false;
            JObject updated = JObject.Parse(content.Load<TextAsset>(BundleName, "originalscenes").text);
            if ((int?)updated["schemaVersion"] != 1 || !(updated["definitions"] is JArray definitions) ||
                !(updated["textures"] is JArray sceneTextures)) throw new FormatException("原场景布局数据无效。");
            if ((bool?)updated["originalSceneResourcesPrepared"] != true) throw new InvalidOperationException("主页原场景资源尚未准备完成。");

            var required = new HashSet<string> { "Title", "IntroSlPl", "Home", "Menu", "Confirm" };
            foreach (JObject scene in definitions)
                if (scene["nodes"] is JArray nodes && nodes.Count > 0) required.Remove((string)scene["name"]);
            if (required.Count != 0) throw new InvalidOperationException("缺少原场景：" + String.Join("、", required));
            foreach (JObject texture in sceneTextures) content.Load<Texture2D>(BundleName, (string)texture["key"]);
            OriginalNaviModel.ValidateContent(content);
            ReadTitleMotion(JObject.Parse(content.Load<TextAsset>(BundleName, "originalscenemotion").text));

            textures.Clear();
            workDefinitions = null;
            workCards = null;
            workCardPictures.Clear();
            cardIconBundles.Clear();
            visibleCardIcons.Clear();
            ReleaseHiddenCardIcons();
            battlePortraitCatalog = null;
            visibleBattlePortraits.Clear();
            ReleaseHiddenBattlePortraits();
            layout = updated;
            homeResourcesReady = true;
        }

        private void ReadTitleMotion(JObject motion)
        {
            if ((int?)motion["schemaVersion"] != 1 || !(motion["titleHitBox"] is JObject hitBox))
                throw new FormatException("原场景动画数据无效。");
            titleHitCenter = Vector(hitBox["center"]);
            titleHitSize = Vector(hitBox["size"]);
            motionData = motion;
        }

        public void Show(string name)
        {
            if (layout == null) return;
            if (name == "Confirm" || name == "ServerList" || name == "Message" || name == "Download")
            {
                ShowDialog(name);
                return;
            }
            CloseDialog();
            if (currentScene == name) return;
            if (name == "Home" && !CanPresentHome) throw new InvalidOperationException("主页背景与导航角色资源尚未完整就绪。");
            ShowScene(name, Definition(name));
        }

        private void ShowScene(string name, JObject definition)
        {
            ResetDeckStatusPopup();
            if (name != SoloBattleScene) ClearSoloBattleWorld();
            ClearHomeBanners();
            ReleaseGachaBanner();
            objectiveHome = null;
            homeBanner = null;
            homeBannerItem = null;
            if (sceneRoot != null) { sceneRoot.SetActive(false); Destroy(sceneRoot); }
            if (worldRoot != null) { worldRoot.SetActive(false); Destroy(worldRoot); worldRoot = null; }
            worldCamera = null;
            navi = null;
            ReleaseObjects(ownedMeshes, 0);
            ReleaseObjects(ownedMaterials, 0);
            sceneMotions.Clear();
            sceneAnchors.Clear();
            menuMotions.Clear();
            homeMenuPanels.Clear();
            menuSubgroups.Clear();
            selectedMenuTab = null;
            menuBindings = null;
            menuBarDesign.Clear();
            menuBarAspect = 0;
            menuOpen = true;
            titleArtwork = titlePrompt = titleConnecting = null;
            titleHitTarget = null;
            titleMotion = null;
            menuClipPanel = menuButtons = menuLeftArrow = menuRightArrow = null;
            menuWorldClip = default;
            draggingMenu = false;
            objects.Clear(); widgets.Clear();
            sceneRoot = new GameObject("Restored_" + name); sceneRoot.transform.SetParent(transform, false);
            currentScene = name;
            visibleCardIcons.Clear();
            visibleBattlePortraits.Clear();
            try { Build(definition, sceneRoot.transform); }
            finally
            {
                ReleaseHiddenCardIcons();
                ReleaseHiddenBattlePortraits();
            }
            if (name == DeckEditor) BindDeckStatusPopup();
            // The standalone Option window prefab is authored without a UI Root, so unlike
            // the scene prefabs it carries no 2/640 design-pixel scale of its own.
            if (name == "Option_Window")
            {
                sceneRoot.transform.localScale = Vector3.one * (2f / 640f);
                SelectOptionTab(0);
            }
            // PVPCN prefabs are authored like standalone windows without a UIRoot;
            // their 640-design-pixel coordinates need the same normalization.
            if (name == "PVPCN_RankWindow" || name == "PVPCN_RecentResultWindow")
                sceneRoot.transform.localScale = Vector3.one * (2f / 640f);
            if (name == "Home")
            {
                BuildHomeWorld(definition);
                Build(Definition("Menu"), sceneRoot.transform);
            }
        }

        private JObject Definition(string name)
        {
            foreach (JObject item in (JArray)layout["definitions"])
                if ((string)item["name"] == name) return item;
            throw new InvalidOperationException("缺少原场景：" + name);
        }

        private static void ReleaseObjects<T>(List<T> items, int first) where T : UnityEngine.Object
        {
            for (int i = first; i < items.Count; i++) Destroy(items[i]);
            items.RemoveRange(first, items.Count - first);
        }

        private void ShowDialog(string name, JObject definition = null)
        {
            CloseDialog();
            currentDialog = name;
            firstDialogWidget = widgets.Count;
            firstDialogMesh = ownedMeshes.Count;
            firstDialogMaterial = ownedMaterials.Count;
            dialogRoot = new GameObject("Restored_" + name);
            dialogRoot.transform.SetParent(transform, false);
            dialogRoot.transform.localScale = Vector3.one * (2f / 640f);
            Build(definition ?? Definition(name), dialogRoot.transform);
        }

        private void CloseDialog()
        {
            if (dialogRoot == null) return;
            dialogRoot.SetActive(false);
            Destroy(dialogRoot);
            dialogRoot = null;
            if (currentDialog == ArchiveCardDetail) ReleaseArchiveCardDetail();
            currentDialog = null;
            capacityClosing = false;
            capacityClosed = null;
            archiveAfterClose = null;
            archivePickerFinger = null;
            confirmCardExpansion = null;
            dialogMotions.Clear();
            dialogAnchors.Clear();
            dialogBackdrops.Clear();
            widgets.RemoveRange(firstDialogWidget, widgets.Count - firstDialogWidget);
            ReleaseObjects(ownedMeshes, firstDialogMesh);
            ReleaseObjects(ownedMaterials, firstDialogMaterial);
            ReleaseArchiveMaterial();
        }

        internal void CloseResourceProgress()
        {
            if (currentDialog == "Download") CloseDialog();
        }

        private void Build(JObject definition, Transform parent)
        {
            string scene = (string)definition["name"];
            bool isDialog = dialogRoot != null && dialogRoot.transform == parent;
            int firstWidget = widgets.Count;
            var localObjects = new Dictionary<string, GameObject>();
            foreach (JObject node in (JArray)definition["nodes"])
            {
                string id = (string)node["id"];
                GameObject item = new GameObject((string)node["name"]); item.layer = 29;
                localObjects.Add(id, item); objects[scene + ":" + id] = item;
            }
            foreach (JObject node in (JArray)definition["nodes"])
            {
                GameObject item = localObjects[(string)node["id"]];
                string parentId = (string)node["parent"];
                item.transform.SetParent(parentId == null ? parent : localObjects[parentId].transform, false);
                item.transform.localPosition = Vector(node["position"]);
                item.transform.localScale = Vector(node["scale"]);
                JArray rotation = (JArray)node["rotation"];
                item.transform.localRotation = new Quaternion((float)rotation[0], (float)rotation[1], (float)rotation[2], (float)rotation[3]);
                item.SetActive((bool)node["active"]);
                foreach (JObject script in (JArray)node["scripts"])
                {
                    string type = (string)script["type"];
                    // Exported NGUI prefabs park UIRoot at y=-10000 while they
                    // are templates. The original UIRoot component restores it
                    // when instantiated; this reconstruction has to do that
                    // explicitly or the whole authored interface stays offscreen.
                    if (type == "UIRoot")
                    {
                        Vector3 position = item.transform.localPosition;
                        item.transform.localPosition = new Vector3(position.x, 0, position.z);
                    }
                    if ((string)script["method"] == "changeSDKID") item.SetActive(false);
                    // The original game opens these templates only when it has
                    // a corresponding status, notice, or banner to display.
                    if (type == "Menu_StatusInfoPopup" || type == "HomeMessageWindow" ||
                        type == "BannerListItem" || type == "Menu_Pop" || type == "Menu_Pop_Special")
                        item.SetActive(false);
                }
                if (scene == "Menu" && (item.name == "Menu_Filter" || item.name == "Label_Message2"))
                    item.SetActive(false);
                if (scene == "IntroSlPl" && (item.name == "IntroSlPl_Download" || item.name == "Label_Illust" ||
                    item.name == "Label_Cv" || item.name == "Label_Info" || item.name == "Voice" ||
                    item.name == "Cv" || item.name == "Illust"))
                    item.SetActive(false);
                if (scene == "Title")
                {
                    if (item.name == "Anniversary_Chara") titleArtwork = item;
                    if (item.name == "Title_Btn03") titlePrompt = item;
                    if (item.name == "Title_Connect") titleConnecting = item;
                    if ((string)node["id"] == (string)motionData["titleHitBox"]["node"]) titleHitTarget = item.transform;
                }
                if (node["anchor"] is JObject)
                {
                    int side = (int)node["anchor"]["side"];
                    JArray pixels = (JArray)node["anchor"]["pixels"], relative = (JArray)node["anchor"]["relative"];
                    Vector3 position = item.transform.localPosition;
                    int[] horizontal={-1,-1,-1,0,1,1,1,0,0},vertical={-1,0,1,1,1,0,-1,-1,0};
                    float widthFactor = horizontal[side] / 2f + (float)relative[0];
                    position.x = (float)pixels[0] + widthFactor * DesignHeight * sceneCamera.aspect;
                    position.y = vertical[side] * DesignHeight / 2 + (float)pixels[1] + (float)relative[1] * DesignHeight;
                    item.transform.localPosition = position;
                    if (widthFactor != 0) (isDialog ? dialogAnchors : sceneAnchors).Add((item.transform, widthFactor));
                }
                foreach (JObject data in (JArray)node["widgets"])
                {
                    if (!(bool)data["enabled"]) continue;
                    var widget = new Widget { Object = item, Node = node, Data = data, Depth = (int)data["depth"] + (isDialog ? 1000 : 0),SourceColor=ColorValue(data["color"]) };
                    // Some original slots have a collider and no visible background when occupied.
                    if ((string)data["kind"] == "UIHitArea")
                    {
                        widgets.Add(widget);
                        continue;
                    }
                    if ((string)data["kind"] == "UILabel") BuildLabel(widget);
                    else
                    {
                        JObject source = data["resolved"] as JObject;
                        string frame = (string)data["frame"];
                        if (source == null && scene == "Menu" && !String.IsNullOrEmpty(frame))
                            source = (JObject)motionData["menuSprites"][frame];
                        if (scene == SoloBattleScene && data["battlePortrait"] is JArray portrait)
                        {
                            Texture2D image = LoadBattlePortrait(portrait);
                            if (image == null) continue;
                            var scale = item.transform.localScale;
                            scale.x *= Mathf.Min(1, (float)image.width / image.height);
                            scale.y *= Mathf.Min(1, (float)image.height / image.width);
                            item.transform.localScale = scale;
                            BuildImage(widget, new JObject { { "uv", new JArray(0, 0, 1, 1) } }, image);
                        }
                        else if ((bool?)data["archiveEnlargedTexture"] == true)
                            BuildImage(widget, new JObject { { "uv", new JArray(0, 0, 1, 1) } }, texture: null);
                        else if (data["workPreviewTexture"] is JArray preview)
                        {
                            Texture2D image = LoadBattlePortrait(preview);
                            if (image == null) continue;
                            if ((bool?)data["workPreviewCover"] == true) FitArchivePreviewBackground(widget);
                            BuildImage(widget, new JObject { { "uv", new JArray(0, 0, 1, 1) } }, image);
                        }
                        else if (source != null)
                            BuildImage(widget, source, (bool?)data["workCardIcon"] == true || (bool?)data["workBundle"] == true ||
                                (IsWorkScene(scene) && (bool?)source["sceneBundle"] != true) ? WorkBundleName : BundleName);
                        else if (scene == "Menu" && item.name == "Dmy_Title" && item.transform.parent.name == "Menu_Title")
                        {
                            // The original Menu_Title binds Title.Home (020) by address at runtime.
                            const string bundle = "main_c/image/image_title.dat";
                            const string address = "assets/resources/05_image_assets/title/title_020.png";
                            Texture2D title = content.LoadOptional<Texture2D>(bundle, address);
                            if (title == null) continue;
                            BuildImage(widget, new JObject { ["uv"] = new JArray(0, 0, 1, 1) }, title);
                        }
                        else if (scene == "Menu" && (string)data["kind"] == "UITexture" &&
                            item.name.TrimEnd('\r') == "Dmy_Banner" && item.transform.parent.name == "Menu_Banner")
                        {
                            homeBanner = widget;
                            homeBannerItem = item.transform.parent.parent.gameObject;
                            BuildImage(widget, new JObject { { "uv", new JArray(0, 0, 1, 1) } }, texture: null);
                        }
                        else continue;
                    }
                    widgets.Add(widget);
                }
            }
            if (scene == "Menu")
            {
                menuBindings = definition["bindings"] as JObject;
                if (homeBanner != null) homeBanner.Object.transform.parent.Find("Label")?.gameObject.SetActive(false);
                ConfigureMenuClip(definition, localObjects);
                ConfigureMenuSubgroups(definition, localObjects);
                BindCentralSquareAvailability();
                FitMenuBar();
            }
            if (isDialog)
            {
                foreach (GameObject item in localObjects.Values)
                    if (item.name == "Black" && (item.transform.parent.name == "Anm_Fade" || scene == SoloContinueWindow ||
                        scene == ArchiveCardDetail && item.transform.parent.name == "CardInfo_Filter"))
                        dialogBackdrops.Add((item.transform, item.transform.localScale.x));
                FitDialogBackdrops();
            }
            if (scene == "IntroSlPl") SelectRole(0);
            if (scene == "Title")
            {
                FitTitleArtwork();
                StartTitleMotion(false);
            }
            foreach (JObject node in (JArray)definition["nodes"])
            {
                GameObject item = localObjects[(string)node["id"]];
                if (item.activeInHierarchy && item.name != "Menu_SwipeMark")
                    PlayEnter(node, item, isDialog ? dialogMotions : sceneMotions);
            }
            for (int i = firstWidget; i < widgets.Count; i++) BindAction(widgets[i], definition);
        }

        private void PlayEnter(JObject node, GameObject item, List<OriginalSceneMotion> motions)
        {
            JObject animation = node["enterAnimation"] as JObject;
            string source = (string)animation?["source"];
            if (!String.IsNullOrEmpty(source))
                motions.Add(StartMotion(System.IO.Path.GetFileNameWithoutExtension(source), item.transform));
        }

        private OriginalSceneMotion StartMotion(string name, Transform origin)
        {
            JObject clip = (JObject)motionData["clips"][name];
            if (clip == null) throw new InvalidOperationException("缺少原场景动画：" + name);
            float now = Time.unscaledTime;
            var motion = new OriginalSceneMotion(clip, origin, now, BindOpacity);
            motion.Sample(now);
            return motion;
        }

        private Action<float> BindOpacity(Transform target)
        {
            var affected = widgets.FindAll(widget => widget.Renderer != null &&
                (widget.Object.transform == target || widget.Object.transform.IsChildOf(target)));
            return alpha =>
            {
                foreach (Widget widget in affected)
                {
                    Color tint = widget.SourceColor;
                    tint.a *= alpha;
                    if (widget.Label != null) widget.Label.Color = tint;
                    Mesh mesh = widget.Label == null ? widget.ImageMesh : widget.Label.Mesh;
                    if (widget.Tint == null || widget.Tint.Length != mesh.vertexCount) widget.Tint = new Color[mesh.vertexCount];
                    for (int i = 0; i < widget.Tint.Length; i++) widget.Tint[i] = tint;
                    mesh.colors = widget.Tint;
                }
            };
        }

        private static void UpdateMotions(List<OriginalSceneMotion> motions)
        {
            for (int i = motions.Count - 1; i >= 0; i--)
                if (!motions[i].Sample(Time.unscaledTime)) motions.RemoveAt(i);
        }

        private void ConfigureMenuClip(JObject definition, Dictionary<string, GameObject> page)
        {
            foreach (JObject node in (JArray)definition["nodes"])
            {
                GameObject item = page[(string)node["id"]];
                if (item.name == "Menu_MenuBar" || item.name == "Menu_Status" || item.name == "Menu_Title" || item.name == "Menu_MainBtn")
                {
                    // The work HUD copies these nodes without enter clips so captures stay settled.
                    string file = (string)(node["enterAnimation"] as JObject)?["source"];
                    if (!String.IsNullOrEmpty(file))
                        homeMenuPanels.Add(new MenuPanel { Object = item, EnterClip = System.IO.Path.GetFileNameWithoutExtension(file) });
                }
                if (item.transform.parent.name == "Menu_MenuBar")
                    menuBarDesign[item.transform] = new Vector2(item.transform.localPosition.x, item.transform.localScale.x);
                switch (item.name)
                {
                    case "Right Anchor":
                        foreach (Transform panel in item.transform)
                            if (panel.name.StartsWith("Menu_", StringComparison.Ordinal))
                                panel.gameObject.SetActive(false);
                        break;
                    case "MainBtns":
                        JArray range = (JArray)node["panel"]["range"];
                        menuClip = new Rect((float)range[0] - (float)range[2] / 2, (float)range[1] - (float)range[3] / 2, (float)range[2], (float)range[3]);
                        menuClipPanel = item.transform;
                        break;
                    case "Btns": menuButtons = item.transform; break;
                    case "Anim_SwipeMark_Left": menuLeftArrow = item.transform; break;
                    case "Anim_SwipeMark_Right": menuRightArrow = item.transform; break;
                }
            }
            // A sub-scene projects only the status bar and menu button, without the main menu bar.
            if (menuButtons == null) return;
            ApplyMainMenuOrder();
            float first = Single.PositiveInfinity, last = Single.NegativeInfinity;
            foreach (Transform button in menuButtons)
            {
                if (!button.gameObject.activeSelf) continue;
                first = Mathf.Min(first, button.localPosition.x);
                last = Mathf.Max(last, button.localPosition.x);
            }
            const float iconHalfWidth = 80; // The authored Menu_MainBtn base sprites are 160 px wide.
            const float edgePadding = 14; // Matches Menu_ItemMgr's initial mMaxX for the first item.
            menuScrollMax = menuClip.xMin - first + iconHalfWidth + edgePadding;
            menuScrollMin = Mathf.Min(menuScrollMax, menuClip.xMax - last - iconHalfWidth - edgePadding);
            ScrollMenu(menuScrollMax - menuButtons.localPosition.x);
        }

        private void ApplyMainMenuOrder()
        {
            // Menu_ItemMgr lays out Menu.prefab's m_items in order. Some serialized
            // transforms share a slot before that initialization runs.
            string[] order = { "MainBtn_Home", "MainBtn_Battle", "MainBtn_Arthur", "MainBtn_Card", "MainBtn_Shop",
                "MainBtn_Gacha", "MainBtn_AllCards", "MainBtn_Friend", "MainBtn_Story", "MainBtn_Elf", "MainBtn_Settings" };
            Transform first = menuButtons.Find(order[0]);
            Transform second = menuButtons.Find(order[1]);
            if (first == null || second == null) return;
            float origin = first.localPosition.x;
            float spacing = second.localPosition.x - origin;
            for (int i = 0; i < order.Length; i++)
            {
                Transform button = menuButtons.Find(order[i]);
                if (button == null) continue;
                Vector3 position = button.localPosition;
                position.x = origin + i * spacing;
                button.localPosition = position;
            }
        }

        private void ConfigureMenuSubgroups(JObject definition, Dictionary<string, GameObject> page)
        {
            var clips = new Dictionary<string, string>();
            foreach (JObject node in (JArray)definition["nodes"])
            {
                string source = (string)(node["enterAnimation"] as JObject)?["source"];
                if (!String.IsNullOrEmpty(source)) clips.Add((string)node["id"], System.IO.Path.GetFileNameWithoutExtension(source));
            }
            foreach (JObject subgroup in (JArray)definition["menuSubgroups"])
            {
                string ownerId = (string)subgroup["owner"];
                Transform ownerButton = page[ownerId].transform;
                // Most tabs keep their sprite on a child named "base"; the collection and
                // story buttons use AllCardsBtn/StoryBtn, so fall back to the owner's own
                // sprite child or nothing would ever highlight.
                Widget highlight = null;
                Transform baseSprite = ownerButton.Find("base");
                if (baseSprite != null) highlight = widgets.Find(widget => widget.Object.transform == baseSprite && widget.ImageMesh != null);
                if (highlight == null)
                    highlight = widgets.Find(widget => widget.Object.transform.parent == ownerButton && widget.ImageMesh != null);
                var tab = new MenuTab { Button = highlight };
                string type = (string)subgroup["type"];
                // PC 2.0.4 keeps the quest hint on the activity tabs. Collection,
                // friend and story instead show the original generic menu prompt.
                if (type == "Menu_AllCardsItem" || type == "Menu_FriendItem" || type == "Menu_StoryItem")
                    tab.Header = "メニューを選択してください";
                else
                    tab.Header = "请选择副本参与战斗吧";
                JArray groups = (JArray)subgroup["groups"];
                // Home and Battle each define a common group followed by their top page.
                int count = type == "Menu_HomeItem" || type == "Menu_BattleItem" ? Math.Min(groups.Count, 2) : groups.Count;
                for (int i = 0; i < count; i++)
                {
                    string id = (string)groups[i];
                    GameObject item = page[id];
                    tab.Panels.Add(new MenuPanel { Object = item, EnterClip = clips[id] });
                }
                menuSubgroups.Add(ownerId, tab);
                if (type == "Menu_HomeItem") selectedMenuTab = tab;
            }
            if (selectedMenuTab == null) return;
            SetMenuHighlight(selectedMenuTab, true);
            foreach (MenuPanel panel in selectedMenuTab.Panels) panel.Object.SetActive(true);
        }

        private void SetMenuHighlight(MenuTab tab, bool selected)
        {
            if (tab.Button == null) return;
            string frame = (string)tab.Button.Data["frame"];
            if (String.IsNullOrEmpty(frame) || !frame.EndsWith("_00", StringComparison.Ordinal)) return;
            JObject activeSprite = motionData["menuSprites"][frame.Substring(0, frame.Length - 2) + "01"] as JObject;
            if (activeSprite == null) return;
            JArray uv = (JArray)(selected ? activeSprite["uv"] : tab.Button.Data["resolved"]["uv"]);
            SetSpriteUv(tab.Button.ImageMesh, uv);
        }

        private void FitMenuBar()
        {
            float aspect = sceneCamera.aspect;
            if (menuBarDesign.Count == 0 || Mathf.Approximately(aspect, menuBarAspect)) return;
            menuBarAspect = aspect;
            float extra = Mathf.Max(-400, DesignHeight * aspect - MinimumDesignWidth);
            foreach (var entry in menuBarDesign)
            {
                Transform part = entry.Key;
                Vector3 position = part.localPosition, scale = part.localScale;
                position.x = entry.Value.x;
                scale.x = entry.Value.y;
                switch (part.name)
                {
                    case "MenuBase1": position.x -= extra / 2; break;
                    case "MenuBase3": position.x += extra / 2; break;
                    case "MenuBase2":
                    case "MenuBase4": scale.x += extra; break;
                }
                part.localPosition = position;
                part.localScale = scale;
            }
        }

        private void ToggleHomeMenu()
        {
            if (currentScene != "Home" || menuMotions.Count != 0 || sceneMotions.Count != 0) return;
            menuOpen = !menuOpen;
            AnimateMenuPanels(homeMenuPanels, menuOpen);
            AnimateMenuPanels(selectedMenuTab.Panels, menuOpen);
        }

        private void SelectHomeMenu(MenuTab tab)
        {
            if (!menuOpen || menuMotions.Count != 0 || sceneMotions.Count != 0 || selectedMenuTab == tab) return;
            foreach (MenuPanel panel in selectedMenuTab.Panels) panel.Object.SetActive(false);
            SetMenuHighlight(selectedMenuTab, false);
            selectedMenuTab = tab;
            SetMenuHighlight(tab, true);
            AnimateMenuPanels(tab.Panels, true);
        }

        private void AnimateMenuPanels(List<MenuPanel> panels, bool open)
        {
            foreach (MenuPanel panel in panels)
            {
                panel.Object.SetActive(true);
                string clip = open ? panel.EnterClip : panel.EnterClip.Replace("_In", "_Out");
                menuMotions.Add(StartMotion(clip, panel.Object.transform));
            }
        }

        private void UpdateHomeMenu()
        {
            bool moving = menuMotions.Count != 0;
            UpdateMotions(menuMotions);
            if (moving && menuMotions.Count == 0 && !menuOpen)
            {
                foreach (MenuPanel panel in homeMenuPanels) panel.Object.SetActive(false);
                foreach (MenuPanel panel in selectedMenuTab.Panels) panel.Object.SetActive(false);
            }
            FitMenuBar();
            UpdateMenuClip();
        }

        private void ScrollMenu(float delta)
        {
            Vector3 position = menuButtons.localPosition;
            position.x = Mathf.Clamp(position.x + delta, menuScrollMin, menuScrollMax);
            menuButtons.localPosition = position;
            SetMenuArrow(menuLeftArrow, "SwipeMark_Left", position.x < menuScrollMax);
            SetMenuArrow(menuRightArrow, "SwipeMark_Right", position.x > menuScrollMin);
        }

        private static void SetMenuArrow(Transform arrow, string name, bool enabled)
        {
            arrow.Find(name).gameObject.SetActive(enabled);
            arrow.Find(name + "_Disable").gameObject.SetActive(!enabled);
        }

        private void UpdateMenuClip()
        {
            if (menuClipPanel == null) return;
            Vector3 min = menuClipPanel.TransformPoint(menuClip.min);
            Vector3 max = menuClipPanel.TransformPoint(menuClip.max);
            Rect bounds = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
            if (bounds == menuWorldClip) return;
            menuWorldClip = bounds;
            menuClipProperties.SetVector(ClipRectId, new Vector4(min.x, min.y, max.x, max.y));
            foreach (Widget widget in widgets)
                if (widget.ImageMesh != null && widget.Object.transform.IsChildOf(menuClipPanel))
                    widget.Renderer.SetPropertyBlock(menuClipProperties);
        }

        private void BuildImage(Widget widget, JObject source, string bundle = BundleName)
        {
            string key = (string)source["texture"];
            if (bundle == WorkBundleName && cardIconBundles.TryGetValue(key, out string iconBundle))
            {
                BuildImage(widget, source, LoadCardIcon(iconBundle, key));
                return;
            }
            Texture2D texture;
            string cacheKey = bundle + ":" + key;
            if (!textures.TryGetValue(cacheKey, out texture))
            {
                if (homeResourcesReady || bundle != BundleName || !startupTextures.TryGetValue(key, out texture))
                    texture = content.Load<Texture2D>(bundle, key);
                textures.Add(cacheKey, texture);
            }
            BuildImage(widget, source, texture);
        }

        private void BuildImage(Widget widget, JObject source, Texture2D texture)
        {
            JArray uv = (JArray)source["uv"];
            Vector2 pivot = Pivot((int)widget.Data["pivot"]);
            var mesh = new Mesh();
            ownedMeshes.Add(mesh);
            float x = (float)uv[0], y = (float)uv[1], w = (float)uv[2], h = (float)uv[3];
            if ((int?)widget.Data["spriteType"] == 1 && source["outer"] is JArray && source["inner"] is JArray)
                BuildSlicedImageMesh(mesh, pivot, widget.Object.transform.localScale, source, x, y, w, h, ColorValue(widget.Data["color"]));
            else
            {
                mesh.vertices = new[] { new Vector3(-pivot.x,-pivot.y,0), new Vector3(1-pivot.x,-pivot.y,0), new Vector3(-pivot.x,1-pivot.y,0), new Vector3(1-pivot.x,1-pivot.y,0) };
                mesh.uv = new[] { new Vector2(x,y),new Vector2(x+w,y),new Vector2(x,y+h),new Vector2(x+w,y+h) };
                mesh.triangles = new[] { 0,2,1,2,3,1 };
                Color color = ColorValue(widget.Data["color"]); mesh.colors = new[] { color,color,color,color };
                mesh.RecalculateBounds();
            }
            GameObject image = new GameObject("OriginalSprite_" + (string)widget.Data["id"]); image.layer = 29;
            image.transform.SetParent(widget.Object.transform, false);
            image.AddComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer renderer = image.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = new Material(spriteShader) { mainTexture = texture };
            ownedMaterials.Add(renderer.sharedMaterial);
            renderer.sortingOrder = widget.Depth;
            widget.Renderer=renderer;
            widget.ImageMesh=mesh;
        }

        private void UpdateHomeBanners()
        {
            if (homeBanner == null) return;
            if (owner.OriginalHome != bannerHome)
            {
                ClearHomeBanners();
                bannerHome = owner.OriginalHome;
                if (bannerHome?.Wire?["banners"] is JArray rows && rows.Count > 0)
                {
                    homeBannerLoading = LoadHomeBanners(rows);
                    StartCoroutine(homeBannerLoading);
                }
            }
            float now = Time.unscaledTime;
            if (!homeBannerItem.activeInHierarchy || dialogRoot != null) homeBannerTouch = null;
            if (!homeBannerItem.activeInHierarchy || dialogRoot != null || homeBannerTouch.HasValue)
                homeBannerAdvanceAt = now + HomeBannerInterval;
            if (homeBannerImages.Count < 2 || now < homeBannerAdvanceAt) return;
            AdvanceHomeBanner(1);
        }

        private void AdvanceHomeBanner(int direction)
        {
            if (homeBannerImages.Count < 2) return;
            int next = (homeBannerIndex + direction + homeBannerImages.Count) % homeBannerImages.Count;
            if (ShowHomeBanner(homeBannerImages[next])) homeBannerIndex = next;
            else
            {
                homeBannerImages.RemoveAt(next);
                if (next < homeBannerTargets.Count) homeBannerTargets.RemoveAt(next);
                if (next < homeBannerIndex) homeBannerIndex--;
            }
            homeBannerAdvanceAt = Time.unscaledTime + HomeBannerInterval;
        }

        private bool HandleHomeBannerTouch(int finger, TouchPhase phase, Vector2 position)
        {
            if (phase == TouchPhase.Began && sceneViewport.Contains(position) && HomeBannerContains(sceneCamera.ScreenPointToRay(position)))
            {
                homeBannerTouch = finger;
                homeBannerTouchStart = position;
            }
            if (homeBannerTouch != finger) return false;
            if (phase == TouchPhase.Ended || phase == TouchPhase.Canceled)
            {
                homeBannerTouch = null;
                Vector2 offset = (position - homeBannerTouchStart) * (DesignHeight / sceneViewport.height);
                if (phase == TouchPhase.Ended)
                {
                    if (Mathf.Abs(offset.x) >= 24 && Mathf.Abs(offset.x) > Mathf.Abs(offset.y))
                        AdvanceHomeBanner(offset.x < 0 ? 1 : -1);
                    else if (offset.magnitude < 24)
                        ActivateHomeBanner();
                }
            }
            return true;
        }

        // HOME-E005: PC Banner.OnClick hands the row's open_url to CommandExecutor. The gacha
        // command is the same downstream as the first-level gacha entry (P060); the ranking and
        // notice-web commands still have no recovered destination, so they acknowledge the tap.
        private void ActivateHomeBanner()
        {
            if (homeBannerIndex < 0 || homeBannerIndex >= homeBannerTargets.Count) return;
            string target = homeBannerTargets[homeBannerIndex];
            if (string.IsNullOrEmpty(target) || target == "none") return;
            if (target.StartsWith("gacha:", StringComparison.Ordinal))
            {
                long gachaId = 0;
                long.TryParse(target.Substring("gacha:".Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out gachaId);
                owner.OpenOriginalGacha(gachaId);
                return;
            }
            if (target.StartsWith("boss_score_rank:", StringComparison.Ordinal))
            {
                ShowPendingEntry("Boss 分数排行");
                return;
            }
            if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                target.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                ShowPendingEntry("公告网页");
                return;
            }
            ShowPendingEntry("横幅目标");
        }

        private bool HomeBannerContains(Ray ray)
        {
            if (homeBannerItem == null || !homeBannerItem.activeInHierarchy || dialogRoot != null) return false;
            Transform slot = homeBanner.Object.transform;
            if (!new Plane(slot.forward, slot.position).Raycast(ray, out float distance)) return false;
            Vector3 local = slot.InverseTransformPoint(ray.GetPoint(distance));
            return Mathf.Abs(local.x) <= 0.5f && Mathf.Abs(local.y) <= 0.5f;
        }

        private IEnumerator LoadHomeBanners(JArray rows)
        {
            // HOME1 is the authored carousel above the Home shortcuts.
            foreach (JToken item in rows)
            {
                if (item is not JObject row || row["home_banner_type"]?.Type != JTokenType.Integer ||
                    (long)row["home_banner_type"] != 12 || row["image_url"]?.Type != JTokenType.String) continue;
                if (!Uri.TryCreate((string)row["image_url"], UriKind.Absolute, out Uri image) ||
                    (image.Scheme != Uri.UriSchemeHttp && image.Scheme != Uri.UriSchemeHttps) || image.UserInfo.Length != 0) continue;

                homeBannerRequest = UnityWebRequest.Get(image.AbsoluteUri);
                homeBannerRequest.timeout = 10;
                homeBannerRequest.redirectLimit = 0;
                var download = homeBannerRequest.SendWebRequest();
                while (!download.isDone && homeBannerRequest.downloadedBytes <= HomeBannerMaxBytes) yield return null;
                byte[] bytes = null;
                if (download.isDone && homeBannerRequest.result == UnityWebRequest.Result.Success &&
                    homeBannerRequest.downloadedBytes <= HomeBannerMaxBytes) bytes = homeBannerRequest.downloadHandler.data;
                ReleaseHomeBannerRequest();
                if (bytes == null || bytes.Length == 0) continue;
                if (homeBannerImages.Count == 0 && !ShowHomeBanner(bytes)) continue;
                homeBannerImages.Add(bytes);
                // HOME-E005: keep the row's PC click command next to its image. Only rows whose
                // cover actually loaded become tappable, so a failed cover never opens a page.
                homeBannerTargets.Add(row["open_url"]?.Type == JTokenType.String ? (string)row["open_url"] : null);
                // This is also the maximum number of covers published by the service.
                if (homeBannerImages.Count == 20) break;
            }
            homeBannerLoading = null;
        }

        private bool ShowHomeBanner(byte[] bytes)
        {
            var next = new Texture2D(2, 2) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            if (!ImageConversion.LoadImage(next, bytes, true))
            {
                Destroy(next);
                return false;
            }
            homeBanner.Renderer.sharedMaterial.mainTexture = next;
            if (homeBannerTexture != null) Destroy(homeBannerTexture);
            homeBannerTexture = next;
            homeBannerItem.SetActive(true);
            homeBannerAdvanceAt = Time.unscaledTime + HomeBannerInterval;
            return true;
        }

        private void ClearHomeBanners()
        {
            if (homeBannerLoading != null) StopCoroutine(homeBannerLoading);
            homeBannerLoading = null;
            ReleaseHomeBannerRequest();
            if (homeBannerItem != null)
            {
                homeBannerItem.SetActive(false);
                homeBanner.Renderer.sharedMaterial.mainTexture = null;
            }
            if (homeBannerTexture != null) Destroy(homeBannerTexture);
            homeBannerTexture = null;
            homeBannerImages.Clear();
            homeBannerTargets.Clear();
            homeBannerIndex = 0;
            homeBannerTouch = null;
            bannerHome = null;
        }

        private void ReleaseHomeBannerRequest()
        {
            if (homeBannerRequest == null) return;
            if (!homeBannerRequest.isDone) homeBannerRequest.Abort();
            homeBannerRequest.Dispose();
            homeBannerRequest = null;
        }

        private void BuildLabel(Widget widget)
        {
            GameObject label = new GameObject("OriginalLabel_" + (string)widget.Data["id"]); label.layer = 29;
            label.transform.SetParent(widget.Object.transform, false);
            var mesh = new Mesh(); label.AddComponent<MeshFilter>().sharedMesh = mesh;
            ownedMeshes.Add(mesh);
            MeshRenderer renderer = label.AddComponent<MeshRenderer>(); renderer.sharedMaterial = originalFont.material; renderer.sortingOrder = widget.Depth;
            float glyphWidth = Mathf.Abs(widget.Object.transform.localScale.x);
            var text = new GlyphLabel {Font=originalFont,Mesh=mesh,Color=widget.SourceColor,Pivot=(int)widget.Data["pivot"],
                MaxWidth=glyphWidth > 0 ? ((float?)widget.Data["maxLineWidth"] ?? 0) / glyphWidth : 0};
            if ((int?)widget.Data["yellowFrom"] is int yellowFrom)
            {
                text.AccentStart = yellowFrom;
                text.AccentColor = UnityEngine.Color.yellow;
            }
            text.text = (string)widget.Data["text"] ?? "";
            widget.Label = text;
            widget.Renderer=renderer;
        }

        private void BindAction(Widget widget, JObject definition)
        {
            string scene = (string)definition["name"];
            if (BindCapacityAction(widget, scene) || BindPastQuestTab(widget) || BindArchiveMaterial(widget) || BindArchiveSearch(widget) || BindArchiveCardDetail(widget) || BindMissionAction(widget) || BindPresentAction(widget, definition) || BindGachaAction(widget, definition)) return;
            JObject node = widget.Node;
            if ((string)node["deckAction"] is string deckAction) { widget.Click = deckActions[deckAction]; return; }
            if (FindWorkAction(node, definition) is string workAction && workActions.TryGetValue(workAction, out Action workClick))
            { widget.Click = workClick; return; }
            if ((scene == "PVPCN_RankWindow" || scene == "PVPCN_RecentResultWindow") &&
                (string)node["id"] == "1099118695303065")
            { widget.Click = () => Show("PvPUI"); return; }
            if ((bool?)node["workBack"] == true) { widget.Click = workBack; return; }
            if ((int?)node["workIndex"] is int workIndex) { widget.Click = () => workSelect(workIndex); return; }
            while (node != null)
            {
                foreach (JObject script in (JArray)node["scripts"])
                {
                    string method = (string)script["method"];
                    int role = (int?)script["role"] ?? 0;
                    if (method == "showServerListWindow") widget.Click = delegate { Show("ServerList"); };
                    if ((string)script["type"] == "IntroSlPlChr" && role >= 1 && role <= 4)
                    {
                        if (motionData["roleHitBoxes"]?[(string)widget.Node["id"]] is JObject authored)
                        {
                            Vector3 center = Vector(authored["center"]);
                            Vector3 size = Vector(authored["size"]);
                            widget.HitBounds = new Rect(center.x - size.x / 2, center.y - size.y / 2, size.x, size.y);
                            int choice = role;
                            widget.Click = () =>
                            {
                                if (owner.OriginalEntryStep != CnEntryStep.Character) return;
                                owner.SelectOriginalArthur(choice);
                                SelectRole(choice);
                            };
                        }
                    }
                    if (method == "OnClickOK") widget.Click = ShowNameInput;
                    if (scene == "Menu" && method == "OnLeftButton") widget.Click = () => ScrollMenu(648);
                    if (scene == "Menu" && method == "OnRightButton") widget.Click = () => ScrollMenu(-648);
                    if (scene == "Menu" && method == "onClick_Menu") widget.Click = ToggleHomeMenu;
                    if (scene == "Menu" && method == "onClickQuestMain") widget.Click = owner.OpenOriginalMainQuest;
                    if (scene == "Menu" && method == "onClickQuestEvent") widget.Click = () => OpenHomeFeature(CnHomeFeature.EventQuest, owner.OpenOriginalQuests);
                    if (scene == "Menu" && method == "onClickPastBoss") widget.Click = owner.OpenOriginalPastQuests;
                    if (scene == "Menu" && method == "onClickAlchemistBattle") widget.Click = owner.OpenOriginalAlchemistQuests;
                    if (scene == "Menu" && method == "onClickDeck") widget.Click = () => OpenHomeFeature(CnHomeFeature.CardDeck, owner.OpenOriginalDeck);
                    if (scene == "Menu" && method == "onClickMain" && menuSubgroups.TryGetValue((string)node["id"], out var tab))
                        widget.Click = () => SelectHomeMenu(tab);
                    // P012 second-level menu items. Each callback keeps its own destination so the
                    // same method name in a different subgroup is not collapsed into one action.
                    if (scene == "PvPUI")
                    {
                        string arenaNode = (string)node["id"];
                        if (method == "onClickStartBattle") widget.Click = () => owner.ShowOriginalArenaDecks();
                        if (method == "onClickRecentResult") widget.Click = ShowArenaRecent;
                        if (method == "onClickShowRank") widget.Click = ShowArenaRank;
                    }
                    if (scene == "PVPCN_RankWindow" || scene == "PVPCN_RecentResultWindow")
                    {
                        if (method == "OnClickClose") widget.Click = () => Show("PvPUI");
                        if (method == "onClickHelp") widget.Click = () => ShowArenaResourceGap("竞技场帮助");
                    }
                    if (scene == "Menu")
                    {
                        string submenuNode = (string)node["id"];
                        // AllCards -> P070/P071 card collection.
                        if (submenuNode == "1232720755092366" && method == "onClickCardCl") widget.Click = () => Show("CardCl");
                        // Friend -> P081 friend list, P082 search window, invite scene is not in the
                        // recovered 2.0.4 scene set yet.
                        if (submenuNode == "1024252914577434" && method == "onClickFriend") widget.Click = () => Show("Friend");
                        // Legacy Menu.OpenFriendSearchWindow() creates Cmn_WindowSearch01 over the menu.
                        if (submenuNode == "1095816830470745" && method == "onClickFriendSearch") widget.Click = () => ShowDialog("Cmn_WindowSearch01");
                        if (submenuNode == "1012617856089587" && method == "onClickFriendInvite") widget.Click = () => ShowPendingEntry("好友邀请");
                        // Story -> the original scene IDs: 50 StoryMenu (main chapter selector),
                        // 10 StMainSlCN, 11 StSubSl. Story itself is the playback overlay.
                        if (submenuNode == "1325787665662832" && method == "onClickMainStory") widget.Click = () => Show("StoryMenu");
                        if (submenuNode == "1016852445014956" && method == "onClickSubStory") widget.Click = () => Show("StSubSl");
                        if (submenuNode == "1197515695889172" && method == "onClickMainStoryCN") widget.Click = () => Show("StMainSlCN");
                        // PC 2.0.4 has no separate StSubSlCN scene; both sub-story entries use StSubSl.
                        if (submenuNode == "1446691751160785" && method == "onClickSubStoryCN") widget.Click = () => Show("StSubSl");
                        if (submenuNode == "1527248355756736" && method == "onClickRona") widget.Click = () => ShowPendingEntry("Rona 小游戏");
                        // Arthur/Explore subgroup -> profile, explore and avatar destinations.
                        // Player information is its own scene; ProfileBG only supplies its backdrop.
                        if (submenuNode == "1998495239010246" && method == "onClickProfile") widget.Click = owner.OpenOriginalProfile;
                        // HOME-E012: the original sends ExploreStart here; the run scene alone is
                        // not an entry page.
                        if (submenuNode == "1346445019804701" && method == "onClickExplore") widget.Click = owner.OpenOriginalExplore;
                        if (submenuNode == "1094283985748868" && method == "onClickAvatar") widget.Click = () => Show("AvatarShop");
                        // Knight subgroup -> deck editor, level-up, sell, evolution and development.
                        // Legacy routes these to scene IDs 15/17/21/18/20.
                        if (submenuNode == "1911451331743778" && method == "onClickDeck") widget.Click = () => OpenHomeFeature(CnHomeFeature.CardDeck, owner.OpenOriginalDeck);
                        if (submenuNode == "1952854571839949" && method == "onClickExp") widget.Click = () => Show("Fusion");
                        if (submenuNode == "1964675957374274" && method == "onClickSell") widget.Click = () => Show("CardSell");
                        if (submenuNode == "1126508818681447" && method == "onClickEvo") widget.Click = () => Show("FusionEv");
                        if (submenuNode == "1616761771223058" && method == "onClickDev") widget.Click = owner.OpenOriginalCardDevelopment;
                        // Shop subgroup -> the already-exported inventory/shop destinations.
                        if (submenuNode == "1387228018655110" && method == "onClickCardExpansion") widget.Click = owner.OpenCardCapacityPurchase;
                        if (submenuNode == "1559203567323380" && method == "onClickCrystalShop") widget.Click = () => Show("Shop");
                        if (submenuNode == "1500050402096248" && method == "onClickItemShop") widget.Click = () => Show("Shop");
                        if (submenuNode == "1085134620244786" && method == "onClickItemInventory") widget.Click = () => Show("ItemInve");
                        if (submenuNode == "1825818419884204" && method == "onClickMonthCard") widget.Click = () => ShowDialog("MonthCard_Window");
                        if (submenuNode == "1951712121405908" && method == "onClickCardExchange") widget.Click = () => Show("CardExchange");
                        // Settings entry: the original Option_Window is not part of the recovered
                        // scene set yet; acknowledge the tap instead of silently dropping it.
                        if (submenuNode == "1924050743934937" && method == "onClickOption") widget.Click = () => Show("Option_Window");
                    }
                    // Central-square first-level entries: real scene transitions to the authored pages.
                    if (scene == "Menu")
                    {
                        string entryId = (string)node["id"];
                        // Only first-level Home entries are bound here; same-callback nodes inside
                        // the battle/card subgroups keep their own semantics.
                        if (entryId == "1290791091168379" && method == "onClickPresent") widget.Click = owner.OpenOriginalPresent;
                        if (entryId == "1869737159367836" && method == "onClickMission") widget.Click = () => owner.OpenOriginalMissions();
                        if (entryId == "1370485308309611" && method == "onClickNotice") widget.Click = () => Show("EventPage");
                        if (entryId == "1543023241981873" && method == "onClickArena")
                            widget.Click = () => owner.OpenOriginalArena();
                        if (entryId == "1581786255902400" && method == "onClickElf") widget.Click = () => Show("AvatarShop");
                        if (entryId == "1574304967836189" && method == "onClickCardNum") widget.Click = () => Show("ItemInve");
                        if (entryId == "1574190619683098" && method == "onClickCurrentBossCoin") widget.Click = () => ShowPendingEntry("召唤石");
                        if (entryId == "1924050743934937" && method == "onClickOption") widget.Click = () => Show("Option_Window");
                        if (entryId == "1900271049623953" && method == "onClickMain") widget.Click = () => owner.OpenOriginalGacha(0);
                    }
                    // StMainSl's exported Back controls use ButtonEvents without a serialized
                    // callback name. Their stable PC 2.0.4 node IDs still identify both exits.
                    if ((scene == "StMainSl" || scene == "StMainSlCN") &&
                        (((string)node["id"] == "37") || ((string)node["id"] == "39")))
                        widget.Click = () => Show("Home");
                    // P100 settings closes through its own authored window button.
                    if (scene == "Option_Window" && method == "OnCloseButton")
                        widget.Click = () => Show("Home");
                    // The Option prefab keeps all three Tag groups active; its tab buttons must
                    // switch which authored page is shown.
                    if (scene == "Option_Window")
                    {
                        int optionTab = Array.IndexOf(OptionTabButtons, (string)node["id"]);
                        if (optionTab >= 0) widget.Click = () => SelectOptionTab(optionTab);
                    }
                    // Back buttons on those pages return to the central square.
                    if (Array.IndexOf(CentralSquarePages, scene) >= 0 &&
                        (method == "OnBackButton" || method == "OnBackHomeButton" || method == "onClickBackButton" ||
                         method == "OnClikReturn" || method == "OnHomeBackButton" || method == "onClickBack" ||
                         method == "OnBackHome" || method == "OnBackBtn" ||
                         // CardSell/CardDev author their home exits as OnHomeButton/OnHome.
                         method == "OnHomeButton" || method == "OnHome"))
                        widget.Click = () => Show("Home");
                    // CardExchange and Fusion author their back sprites without a serialized
                    // callback name; their stable PC 2.0.4 node IDs still identify the exit.
                    // CardExchange 14/91 and Fusion 15 / FusionEv 262 are the UIButton nodes.
                    if (scene == "CardExchange" && ((string)node["id"] == "14" || (string)node["id"] == "91"))
                        widget.Click = () => Show("Home");
                    if ((scene == "Fusion" || scene == "FusionEv") &&
                        (((string)node["id"] == "15") || ((string)node["id"] == "262")))
                        widget.Click = () => Show("Home");
                    // Both shop windows close through their own authored cancel button.
                    if (scene == "MonthCard_Window" && (string)node["id"] == "1703437598541787")
                        widget.Click = CloseDialog;
                    if (scene == "Cmn_WindowSearch01" && method == "onClickClose")
                        widget.Click = CloseDialog;
                    if(method=="OnClick"&&(string)script["type"]=="UIButtonMessage"&&widget.Object.name=="Back")widget.Click=delegate{SelectRole(0);};
                    if ((string)script["type"] == "UIInput") widget.Click = OpenNameInput;
                    if(method=="OnCenterButton")widget.Click=owner.CreateOriginalCharacter;
                }
                string objectName=(string)node["name"];
                if(scene=="Confirm"&&(objectName=="Btn01"||objectName=="Btn02"))
                {
                    bool accept=objectName=="Btn01";
                    widget.Click=delegate { Action action=accept?dialogAction:dialogCancelAction;dialogAction=null;dialogCancelAction=null;CloseDialog();if(action!=null)action(); };
                }
                string parent = (string)node["parent"];
                node = null;
                if (parent != null) foreach (JObject candidate in (JArray)definition["nodes"]) if ((string)candidate["id"] == parent) node = candidate;
            }
            string name = widget.Object.name;
            if (scene == "ServerList" && name == "Btn01")
                widget.Click = delegate { CloseDialog(); owner.BeginFromOriginalTitle(); };
        }

        private void OpenNameInput() { nameKeyboard = TouchScreenKeyboard.Open(owner.OriginalCharacterName, TouchScreenKeyboardType.Default); }

        private void Update()
        {
            if (!Initialized) return;
            RefreshSceneViewport();
            if (nameKeyboard != null && nameKeyboard.status == TouchScreenKeyboard.Status.Done)
            {
                owner.SetOriginalCharacterName(nameKeyboard.text); nameKeyboard = null;
            }
            if (dialogRoot == null && owner.OriginalEntryStep == CnEntryStep.Character && currentScene != "IntroSlPl") Show("IntroSlPl");
            if (dialogRoot == null && owner.OriginalHome != null && CanPresentHome && currentScene != "Home" &&
                currentScene != "PVPCN_RankWindow" && currentScene != "PVPCN_RecentResultWindow" && !IsPinnedScene(currentScene)) Show("Home");
            if (dialogRoot == null && owner.OriginalHome == null && IsWorkScene(currentScene) &&
                currentScene != SoloBattleScene && currentScene != SoloResultScene) Show("Title");
            UpdateMotions(sceneMotions);
            UpdateMotions(dialogMotions);
            UpdateDeckStatusPopupMotion();
            FinishArchiveEnlargedClose();
            UpdateArchiveMaterialClip();
            if (capacityClosing && dialogMotions.Count == 0)
            {
                Action afterClose = capacityClosed;
                CloseDialog();
                afterClose?.Invoke();
            }
            if (archiveAfterClose != null && dialogMotions.Count == 0)
            {
                Action afterClose = archiveAfterClose;
                CloseDialog();
                afterClose();
            }
            if ((currentDialog == CapacityDialog || currentDialog == CapacityPurchaseDialog) && Input.GetKeyDown(KeyCode.Escape))
                CloseCapacityDialog();
            if (currentScene == "Home")
            {
                UpdateHomeMenu();
                UpdateHomeBanners();
            }
            if (currentScene == "Home" && sceneMotions.Count == 0 && dialogRoot == null && !displayedBonus && !String.IsNullOrEmpty(owner.OriginalBonusNotice))
            {
                displayedBonus = true;
                ShowConfirmation("登录奖励", owner.OriginalBonusNotice, "确定", owner.AcknowledgeOriginalBonus);
            }
            if (currentScene == "Home" && sceneMotions.Count == 0 && dialogRoot == null && !owner.OriginalBusy)
                UpdateHomeObjective();
            if (currentScene == "Title")
            {
                FitTitleArtwork();
                bool waiting = dialogRoot == null && (owner.OriginalBusy || (titleWaiting && Time.unscaledTime - titleWaitingSince < 0.25f));
                if (titleWaiting != waiting) StartTitleMotion(waiting);
                titleMotion.Sample(Time.unscaledTime);
            }
            if (worldCamera != null) worldCamera.fieldOfView = 45f * (4f / 3f) / worldCamera.aspect;
            TickBattleDirection();
            UpdateSoloBattleCamera();
            for (int i = 0; i < widgets.Count; i++)
            {
                Widget widget = widgets[i];
                bool dialogWidget = dialogRoot != null && i >= firstDialogWidget;
                if (!dialogWidget && currentScene == "Home" && owner.OriginalHome != null && widget.ImageMesh != null)
                    BindHomeSprite(widget);
                if (widget.Label == null) continue;
                if (widget.Object.name == "Label_Input01") widget.Label.text = owner.OriginalCharacterName;
                if(widget.Object.name=="Label_PreInput")widget.Object.SetActive(String.IsNullOrEmpty(owner.OriginalCharacterName));
                if (widget.Label.text.StartsWith("Ver.",StringComparison.Ordinal)) widget.Label.text = "Ver." + Application.version;
                if(dialogWidget && currentDialog=="Confirm")
                {
                    if(widget.Object.name=="Label_Text")widget.Label.text=dialogBody??"";
                    if(widget.Object.name=="Label_Title")widget.Label.text=dialogTitle;
                    if(widget.Object.name=="Label_01")widget.Label.text=dialogAcceptLabel;
                    if(widget.Object.name=="Label_02")widget.Label.text=dialogCancelLabel;
                }
                if(dialogWidget && currentDialog=="ServerList")
                {
                    if(widget.Object.name=="Label_IP"||widget.Object.name=="Label_NowServer")widget.Label.text=owner.OriginalServerAddress;
                    if(widget.Object.name=="Label_Name")widget.Label.text="游戏服务器";
                    if(widget.Object.name=="Label_Vers")widget.Label.text=Application.version;
                }
                if (dialogWidget && currentDialog == "Download" && widget.Object.name == "Label_Text")
                    widget.Label.text = content.TotalBytes > 0
                        ? $"{content.VerifiedBytes / (double)content.TotalBytes:P0}"
                        : owner.OriginalMessage;
                if(!dialogWidget && currentScene=="Home"&&owner.OriginalHome!=null)BindHomeLabel(widget);
            }
            if (HandleDeckStatusPopupInput() || owner.OriginalBusy || HandleArchiveEnlargedInput()) return;
            bool pressed = Input.GetMouseButtonDown(0);
            Vector2 screen = Input.mousePosition;
            if (Input.touchCount > 0)
            {
                Touch touch = Input.GetTouch(0);
                pressed = touch.phase == TouchPhase.Began;
                screen = touch.position;
                if (HandleArchiveMaterialPointer(touch.fingerId, touch.phase, screen)) return;
                if (HandleArchivePickerTouch(touch)) return;
                if (HandleWorkTouch(touch.fingerId, touch.phase, screen)) return;
                if (HandleHomeBannerTouch(touch.fingerId, touch.phase, screen)) return;
                if (pressed && sceneViewport.Contains(screen) && menuOpen && menuClipPanel != null && dialogRoot == null)
                {
                    draggingMenu = MenuContains(sceneCamera.ScreenPointToRay(screen));
                    menuTouchId = touch.fingerId;
                    menuTouchStart = touch.position;
                    menuDragged = false;
                }
                if (draggingMenu && touch.fingerId == menuTouchId && dialogRoot == null)
                {
                    if (touch.phase == TouchPhase.Moved)
                    {
                        float pixelsToDesign = DesignHeight / sceneViewport.height;
                        float offset = (touch.position.x - menuTouchStart.x) * pixelsToDesign;
                        if (menuDragged || Mathf.Abs(offset) >= 12)
                        {
                            ScrollMenu(menuDragged ? touch.deltaPosition.x * pixelsToDesign : offset);
                            menuDragged = true;
                        }
                    }
                    if (touch.phase == TouchPhase.Ended && !menuDragged)
                        HandlePress(sceneCamera.ScreenPointToRay(screen), screen);
                    if (touch.phase == TouchPhase.Ended || touch.phase == TouchPhase.Canceled) draggingMenu = false;
                    return;
                }
            }
            if (materialPanel != null && Input.touchCount == 0)
            {
                ScrollArchiveMaterial(screen, Input.mouseScrollDelta.y);
                if (pressed && HandleArchiveMaterialPointer(-1, TouchPhase.Began, screen)) return;
                if (Input.GetMouseButtonUp(0) && HandleArchiveMaterialPointer(-1, TouchPhase.Ended, screen)) return;
                if (Input.GetMouseButton(0) && HandleArchiveMaterialPointer(-1, TouchPhase.Moved, screen)) return;
            }
            if (Input.touchCount == 0 && (workFinger == -1 || (pressed && dialogRoot == null && ArchiveRewardAt(screen) != 0)))
            {
                TouchPhase phase = pressed ? TouchPhase.Began : Input.GetMouseButtonUp(0) ? TouchPhase.Ended :
                    Input.GetMouseButton(0) ? TouchPhase.Stationary : TouchPhase.Canceled;
                if (HandleWorkTouch(-1, phase, screen)) return;
            }
            if (currentDialog == ArchivePicker && Input.mouseScrollDelta.y != 0 && ArchivePickerContains(screen))
                SetArchivePickerIndex(archivePickerIndex + (Input.mouseScrollDelta.y > 0 ? -1 : 1));
            if (sceneViewport.Contains(screen) && dialogRoot == null && currentScene == workPage &&
                Input.mouseScrollDelta.y != 0 && WorkRowAt(sceneCamera.ScreenPointToRay(screen)))
                ScrollWork(Input.mouseScrollDelta.y > 0 ? -1 : 1);
            // The Mission picker pages its authored row window instead of clipping a long list.
            if (sceneViewport.Contains(screen) && dialogRoot == null && currentScene == MissionScene &&
                Input.mouseScrollDelta.y != 0)
                ScrollMissions(Input.mouseScrollDelta.y > 0 ? -1 : 1);
            if (pressed) HandlePress(sceneCamera.ScreenPointToRay(screen), screen);
        }

        private void HandlePress(Ray ray, Vector2 screen)
        {
            if (!sceneViewport.Contains(screen)) return;
            Widget hit = null;
            for (int i = dialogRoot == null ? 0 : firstDialogWidget; i < widgets.Count; i++)
            {
                Widget widget = widgets[i];
                if (widget.Click == null || !WidgetContains(widget, ray)) continue;
                if (menuClipPanel != null && widget.Object.transform.IsChildOf(menuClipPanel) && !MenuContains(ray)) continue;
                if (hit == null || widget.Depth > hit.Depth) hit = widget;
            }
            if (hit != null) { hit.Click(); return; }
            if (currentDialog == CapacityDialog) HandleCapacityBackdrop(ray);
            if (dialogRoot != null) return;
            if (currentScene == "Title" && IsTitlePress(ray))
            {
                if (titleWaiting) return;
                StartTitleMotion(true);
                owner.BeginFromOriginalTitle();
            }
            else if (currentScene == "Home" && navi != null && !MenuContains(ray) && !HomeBannerContains(ray))
                navi.TryPlayTouch(worldCamera.ScreenPointToRay(screen));
        }

        // Authored widget geometry is the shared hit area for taps and scroll initiation.
        private static bool WidgetContains(Widget widget, Ray ray)
        {
            if (!widget.Object.activeInHierarchy) return false;
            Plane plane = new Plane(widget.Object.transform.forward, widget.Object.transform.position);
            if (!plane.Raycast(ray, out float distance)) return false;
            Vector3 point = widget.Object.transform.InverseTransformPoint(ray.GetPoint(distance));
            Vector2 pivot = Pivot((int)widget.Data["pivot"]);
            Rect bounds = widget.HitBounds ?? new Rect(-pivot.x, -pivot.y, 1, 1);
            return bounds.Contains(point);
        }

        private bool MenuContains(Ray ray)
        {
            return menuClipPanel != null && new Plane(Vector3.forward, menuClipPanel.position).Raycast(ray, out float distance) && menuWorldClip.Contains(ray.GetPoint(distance));
        }

        private bool IsTitlePress(Ray ray)
        {
            if (titleHitTarget == null) return false;
            Vector3 center = titleHitTarget.TransformPoint(titleHitCenter);
            if (!new Plane(titleHitTarget.forward, center).Raycast(ray, out float distance)) return false;
            Vector3 local = titleHitTarget.InverseTransformPoint(ray.GetPoint(distance)) - titleHitCenter;
            return Mathf.Abs(local.x) <= Mathf.Max(titleHitSize.x, 640 * sceneCamera.aspect) / 2f && Mathf.Abs(local.y) <= titleHitSize.y / 2f;
        }

        private void StartTitleMotion(bool waiting)
        {
            titleWaiting = waiting;
            titleWaitingSince = Time.unscaledTime;
            titlePrompt.SetActive(!waiting);
            titleConnecting.SetActive(waiting);
            titleMotion = waiting
                ? StartMotion("Title_Connect_Loop_00", titleConnecting.transform)
                : StartMotion("Title_TS_Loop_00", titleHitTarget);
        }

        private void SelectRole(int role)
        {
            if(currentScene!="IntroSlPl")return;
            foreach(JObject scene in (JArray)layout["definitions"])
            {
                if((string)scene["name"]!="IntroSlPl")continue;
                foreach(JObject node in (JArray)scene["nodes"])
                    foreach(JObject script in (JArray)node["scripts"])
                        if((string)script["type"]=="IntroSlPlChr")
                        {
                            GameObject item;if(objects.TryGetValue("IntroSlPl:"+(string)node["id"],out item))item.SetActive(role==0||(int)script["role"]==role);
                        }
                        else if((string)script["type"]=="IntroSlPlSideBtn"||(string)script["type"]=="IntroSlPlBackBtn"||(string)script["type"]=="IntroSlPlInfo")
                        {
                            GameObject item;
                            if (objects.TryGetValue("IntroSlPl:" + (string)node["id"], out item))
                            {
                                bool opening = role != 0 && !item.activeSelf;
                                item.SetActive(role != 0);
                                if (opening) PlayEnter(node, item, sceneMotions);
                            }
                        }
                        else if((string)script["type"]=="IntroSlPlInfoChrDetail"||(string)script["type"]=="IntroSlPlInfoChr"||(string)script["type"]=="CmnInputWindow")
                        {
                            GameObject item;if(objects.TryGetValue("IntroSlPl:"+(string)node["id"],out item))item.SetActive(false);
                        }
            }
            if (role != 0)
                foreach (Widget widget in widgets)
                    if ((string)widget.Data["frame"] == "IntroSlPl_Name01" && widget.Object.name == "Dmy_Name")
                        ApplyAtlasFrame(widget, "roleName", "IntroSlPl_Name" + role.ToString("D2"));
        }

        private void ShowNameInput()
        {
            foreach(JObject scene in (JArray)layout["definitions"])
                if((string)scene["name"]=="IntroSlPl")foreach(JObject node in (JArray)scene["nodes"])
                    foreach(JObject script in (JArray)node["scripts"])
                        if((string)script["type"]=="CmnInputWindow")
                        {
                            GameObject item;
                            if (objects.TryGetValue("IntroSlPl:" + (string)node["id"], out item))
                            {
                                item.SetActive(true);
                                PlayEnter(node, item, sceneMotions);
                            }
                        }
            OpenNameInput();
        }

        public void ConfirmHomeEntry()
        {
            ShowConfirmation("确认", "进入主页会读取角色状态、领取可用登录奖励，并结束服务器残留的单人开场。", "继续", owner.EnterOriginalHome);
        }
        public void NotifyHomeUpdated()
        {
            displayedBonus = false;
            if (currentScene == "Home") BindCentralSquareAvailability();
            if (currentScene == SoloBattleScene || currentScene == SoloResultScene)
            {
                soloBattle = null;
                Show("Home");
            }
        }
        public void ShowError(string message)
        {
            if (currentDialog == "Confirm" && dialogBody == message) return;
            bool retry = owner.OriginalCanRetry;
            ShowConfirmation("提示", message, retry ? "重试" : "确定", retry ? (Action)owner.RetryOriginalEntry : null);
        }

        // The caller supplies the read to retry; the entry retry state remains independent.
        public void ShowWorkError(string message, Action retry)
        {
            ShowConfirmation("提示", message, retry == null ? "确定" : "重试", retry);
        }

        // P110 is the original arena deck-selection scene. The selected saved deck
        // determines the Arthur type sent to /PvpStart2; all four saved decks are
        // still submitted as the player's defense decks.
        public void ShowArenaDeck(CnCardCollection collection, int index, CnPvpStatus status, CnPvpMatch match)
        {
            if (!CanOpenWork())
            {
                ShowArenaResourceGap("卡组选择");
                return;
            }
            arenaCollection = collection;
            arenaDecks.Clear();
            if (collection != null)
                foreach (CnDeck deck in collection.Decks)
                    if (deck.ArthurType >= 1 && deck.ArthurType <= 4) arenaDecks.Add(deck);
            if (arenaDecks.Count == 0)
            {
                ShowArenaResourceGap("卡组选择");
                return;
            }
            arenaDeckIndex = Mathf.Clamp(index, 0, arenaDecks.Count - 1);
            arenaStatus = status;
            CloseDialog();
            RenderArenaDeck(status, match, true);
        }

        private void RenderArenaDeck(CnPvpStatus status, CnPvpMatch match, bool announce)
        {
            CnDeck deck = arenaDecks[arenaDeckIndex];
            owner.SetOriginalArenaDeckIndex(arenaDeckIndex);
            ShowDeckBoard(QuestDeck, deck.Name, arenaCollection, deck.Cards, null,
                () => { arenaDeckIndex = (arenaDeckIndex + arenaDecks.Count - 1) % arenaDecks.Count; RenderArenaDeck(status, match, false); },
                () => { arenaDeckIndex = (arenaDeckIndex + 1) % arenaDecks.Count; RenderArenaDeck(status, match, false); },
                () => owner.StartOriginalArenaBattle(0, (int)deck.ArthurType),
                () => Show("PvPUI"),
                deck.LeaderSlot, deck.ArthurType,
                (source, nodes) => {
                    AddDeckStatus(source, nodes, deck, arenaCollection, deck.Cards, false);
                    AddDeckButton(source, nodes, "1663898806329775", "1045646810609841", "edit", () => owner.OpenOriginalDeck());
                });
            if (announce && status != null) ShowArenaStatus(status, match);
        }

        public void ShowArenaStatus(CnPvpStatus status, CnPvpMatch match)
        {
            ShowArenaStatus(status, match, null, "确定");
        }

        public void ShowArenaStatus(CnPvpStatus status, CnPvpMatch match, Action accept, string acceptLabel)
        {
            if (currentScene != "PvPUI" && currentScene != QuestDeck && currentScene != "PVPCN_RankWindow") return;
            if (status != null) arenaStatus = status;
            string message = status == null
                ? "竞技场状态暂未读取。"
                : "积分 " + status.Points + "；每日挑战 " + status.Challenge + " 次；重置 " + status.ResetStart + "–" + status.ResetEnd + "。";
            if (match != null) message += "\n正在对阵 " + (match.EnemyName ?? "未知") + "（积分 " + match.EnemyPoints + "）。";
            ShowConfirmation("卡组选择", message, acceptLabel, accept);
        }

        // The original PvPUI start button opens the deck board, matching the
        // captured PC 2.0.4 P110 state (deck selection, not a battle scene).
        public void ShowArenaRank()
        {
            Show("PVPCN_RankWindow");
            BindArenaWindowClose();
        }

        // The exported PVPCN close sprite has no script of its own; the click message
        // lives on a parent without a renderer, so bind the visible child explicitly.
        private void BindArenaWindowClose()
        {
            foreach (Widget widget in widgets)
            {
                string id = (string)widget.Node["id"];
                if (id == "1099118695303065" || id == "1884547391421755")
                    widget.Click = () => Show("PvPUI");
            }
        }

        public void RecordArenaSettlement(CnPvpSettlement settlement, string opponent)
        {
            arenaLastSettlement = settlement;
            arenaLastOpponent = opponent;
        }

        public void ShowArenaRecent()
        {
            Show("PVPCN_RecentResultWindow");
            SetSceneObjectActive("1025901758691103", false);
            string line = arenaLastSettlement == null
                ? "本次会话尚未完成竞技场战斗"
                : "最近一战 vs " + (arenaLastOpponent ?? "未知") + "；积分 " +
                  arenaLastSettlement.PointBefore + " → " + arenaLastSettlement.PointAfter;
            SetSceneLabel("1017697238300914", line);
            BindArenaWindowClose();
        }

        public void ShowCardDevelopmentInfo(CnCardFameInfo info)
        {
            if (info == null) throw new ArgumentNullException(nameof(info));
            Show("CardDev");
            SetSceneLabel("45", info.UniqueId == 0 ? "请选择要养成的卡牌" :
                "培养中的卡牌：" + info.UniqueId + "\n剩余时间：" + info.RemainingSeconds + "秒");
            // These authored placeholder values have no selected card or inventory data yet.
            foreach (string id in new[] { "7", "40", "49", "78", "93", "104", "109", "114", "115", "117", "122" })
                SetSceneLabel(id, "");
        }

        public void ShowProfile(CnProfile profile)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            Show("Profile");
            SetSceneLabel("1719342369648492", profile.Name);
            SetSceneLabel("1397768327470545", profile.Level.ToString());
            SetSceneLabel("1726790013014859", profile.Comment);
            SetSceneLabel("1711914853252429", profile.Hp.ToString());
            SetSceneLabel("1918264173551851", profile.Attack.ToString());
            SetSceneLabel("1946936116752871", profile.Magic.ToString());
            SetSceneLabel("1587397909062814", profile.Mind.ToString());
            // These labels require additional game data, not the profile response alone.
            SetSceneLabel("1642988549198181", "");
            SetSceneLabel("1107629493147155", "");
            SetSceneLabel("1924050743934937", "");
            SetSceneLabel("1215879266689626", "");
            SetSceneLabel("1302127217294661", "");
            SetSceneLabel("1969106005120503", "");
            SetSceneLabel("1634108722742392", profile.PvpPoint.ToString());
            SetSceneObjectActive("1243736805655561", false);
            SetSceneObjectActive("1470112387431263", false);
            SetSceneObjectActive("1672306508523268", false);
            SetSceneObjectActive("1621510681728303", false);
        }

        private void SetSceneObjectActive(string id, bool active)
        {
            foreach (Widget widget in widgets)
            {
                if ((string)widget.Node["id"] != id && (string)widget.Data["id"] != id) continue;
                if (widget.Object != null) widget.Object.SetActive(active);
                return;
            }
        }


        private void SetSceneLabel(string id, string text)
        {
            for (int index = 0; index < widgets.Count; index++)
            {
                Widget widget = widgets[index];
                if (((string)widget.Data["id"] != id && (string)widget.Node["id"] != id) || widget.Label == null) continue;
                widget.Label.text = text;
                return;
            }
        }

        // A live battle requires the native PVP opening path, which is not yet
        // exposed by the Unity bridge. Keep the authoritative match and expose an
        // explicit retirement rather than fabricating a win.
        public void ShowArenaMatch(CnPvpMatch match)
        {
            if (match == null) return;
            ShowConfirmation("竞技场对阵", "已匹配 " + (match.EnemyName ?? "未知") + "。当前客户端尚无 PVP 战斗场景；可退出本次匹配。",
                "退出匹配", owner.RetireOriginalArenaBattle, "返回", null);
        }

        internal void ShowArenaResourceGap(string name)
        {
            ShowConfirmation("竞技场", "原版的" + name + "窗口未包含在已恢复的场景资源中，入口已核对但功能暂不可用。", "确定", null);
        }

        // Confirm before discarding server-deck edits that have not been submitted.
        public void ConfirmDeckDiscard(Action discard)
        {
            ShowConfirmation("卡组", "当前卡组有未保存的修改，确定放弃修改？", "放弃", discard);
        }

        private void ShowConfirmation(string title, string message, string acceptLabel, Action action,
            string cancelLabel = "返回", Action cancel = null)
        {
            dialogTitle = title;
            dialogBody = message;
            dialogAcceptLabel = acceptLabel;
            dialogAction = action;
            dialogCancelLabel = cancelLabel;
            dialogCancelAction = cancel;
            Show("Confirm");
        }
        private void FitTitleArtwork()
        {
            if (titleArtwork == null) return;
            const float artworkAspect = 16f / 9f; // TitleArtworkLayout.backgroundAspect in Title.unity.
            float height = 640 * Mathf.Max(1, sceneCamera.aspect / artworkAspect);
            titleArtwork.transform.localScale = new Vector3(height * artworkAspect, height, 1);
        }
        private void BuildHomeWorld(JObject definition)
        {
            worldRoot = new GameObject("OriginalHomeWorld");
            worldRoot.transform.SetParent(transform, false);
            GameObject background = Instantiate(content.Load<GameObject>(OriginalNaviModel.BundleName, "home-background-01000"), worldRoot.transform, false);
            foreach (Transform part in background.GetComponentsInChildren<Transform>(true)) part.gameObject.layer = 28;
            GameObject cameraObject = HomeObject(definition, "Main Camera");
            cameraObject.transform.SetParent(worldRoot.transform, false);
            worldCamera = cameraObject.AddComponent<Camera>();
            worldCamera.clearFlags = CameraClearFlags.SolidColor;
            worldCamera.backgroundColor = Color.black;
            worldCamera.cullingMask = 1 << 28;
            worldCamera.depth = 1;
            SetCameraViewport(worldCamera);
            worldCamera.fieldOfView = 45f * (4f / 3f) / worldCamera.aspect;
            HomeObject(definition, "Anm_Live2D").transform.SetParent(worldRoot.transform, false);
            GameObject canvas = HomeObject(definition, "Live2D_Canvas_1024");
            canvas.layer = 28;
            navi = canvas.AddComponent<OriginalNaviModel>();
            navi.Initialize(content, worldCamera);
        }

        private GameObject HomeObject(JObject definition, string name)
        {
            foreach (JObject node in (JArray)definition["nodes"])
                if ((string)node["name"] == name) return objects["Home:" + (string)node["id"]];
            throw new InvalidOperationException("缺少主页场景对象：" + name);
        }
        // Bind the published objective to the authored navigator window once the Home entry and reward dialog are settled.
        private void UpdateHomeObjective()
        {
            CnHomeState home = owner.OriginalHome;
            if (home == objectiveHome) return;
            CnHomeObjective previous = objectiveHome?.CurrentObjective;
            objectiveHome = home;
            CnHomeObjective objective = home?.CurrentObjective;
            if (!objects.TryGetValue("Home:4", out GameObject window) ||
                !objects.TryGetValue("Home:2", out GameObject text))
                return;

            if (objective == null)
            {
                window.SetActive(false);
                return;
            }
            Widget label = widgets.Find(widget => widget.Object == text && widget.Label != null);
            if (label == null) return;
            label.Label.text = String.IsNullOrWhiteSpace(objective.Description) ? objective.Title : objective.Description;
            if (window.activeSelf && previous?.Id == objective.Id) return;
            window.SetActive(true);
            sceneMotions.Add(StartMotion("Home_Window_In_00", window.transform));
        }

        // Apply the actual account status to the original Home objects before their enter animation.
        private void BindCentralSquareAvailability()
        {
            CnHomeState home = owner.OriginalHome;
            if (home == null) return;
            SetHomeObjectActive("1574304967836189", home.CardCount.HasValue && home.CardCapacity.HasValue);
            SetHomeObjectActive("1574190619683098", home.BossCoinCount.HasValue);
            // First argument is the authored lock-badge child, second is the button sprite that
            // dims while locked. Passing the button art id as the badge switched the button off
            // whenever the feature was unlocked, so every entry here names its own Lock node.
            BindHomeLock("home-arena-lock", "1754026925822528", home.IsFeatureLocked(CnHomeFeature.Arena));
            BindHomeLock("home-mission-lock", "1894225446638996", home.IsFeatureLocked(CnHomeFeature.Mission));
            BindHomeLock("home-deck-lock", "1105912343260855", home.IsFeatureLocked(CnHomeFeature.CardDeck));
            BindHomeLock("home-card-fusion-lock", "1573076885614623", home.IsFeatureLocked(CnHomeFeature.CardFusion));
            BindHomeLock("home-card-sell-lock", "1350408777337066", home.IsFeatureLocked(CnHomeFeature.CardSell));
            BindHomeLock("home-card-evolution-lock", "1231676679060417", home.IsFeatureLocked(CnHomeFeature.CardEvolution));
            BindHomeLock("home-event-quest-lock", "1133854062310043", home.IsFeatureLocked(CnHomeFeature.EventQuest));
            SetHomeObjectActive("1041608817324026", !home.IsFeatureLocked(CnHomeFeature.Mission) && home.MissionRewardReady);
            SetHomeObjectActive("1020314340478216", !home.IsFeatureLocked(CnHomeFeature.Arena) && home.ArenaPoints.HasValue);
        }

        private void BindHomeLock(string badgeId, string buttonId, bool locked)
        {
            SetHomeObjectActive(badgeId, locked);
            ApplyHomeButtonColor(buttonId, locked);
        }

        // P100 settings: authored tab buttons (left to right), their Tag page containers, and the
        // content child each page shows. The tab button lives inside its own page, so pages stay
        // active and only their content child is toggled (matching the PC 2.0.4 tab bar).
        private static readonly string[] OptionTabButtons = { "1534704304255049", "1187454977326620", "1258471659221418" };
        private static readonly string[] OptionTabPages = { "1220653531496868", "1964469411310401", "1232094423628703" };
        private static readonly string[] OptionTabContents = { "1841364053301648", "1208575754630950", "1592460329389196" };

        private void SelectOptionTab(int index)
        {
            for (int i = 0; i < OptionTabPages.Length; i++)
                if (objects.TryGetValue("Option_Window:" + OptionTabPages[i], out GameObject page))
                    page.SetActive(true);
            for (int i = 0; i < OptionTabContents.Length; i++)
                if (objects.TryGetValue("Option_Window:" + OptionTabContents[i], out GameObject content))
                    content.SetActive(i == index);
            for (int i = 0; i < OptionTabButtons.Length; i++)
            {
                if (!objects.TryGetValue("Option_Window:" + OptionTabButtons[i], out GameObject button)) continue;
                Widget tab = widgets.Find(candidate => candidate.Object == button && candidate.ImageMesh != null);
                if (tab == null) continue;
                // The selected tab keeps its gold authored tint; the other two use the disabled tone.
                const float disabled = 170f / 255f;
                tab.SourceColor = i == index ? ColorValue(tab.Data["color"]) : new Color(disabled, disabled, disabled, tab.SourceColor.a);
                BindOpacity(button.transform)(1);
            }
        }

        // The export gives each optional, account-bound Home decoration a stable object ID.
        private void SetHomeObjectActive(string id, bool active)
        {
            if (objects.TryGetValue("Menu:" + id, out GameObject item)) item.SetActive(active);
        }

        // The original UIButton disabled tint is 96/255. Keep it as the source for opacity animation.
        private void ApplyHomeButtonColor(string id, bool locked)
        {
            if (!objects.TryGetValue("Menu:" + id, out GameObject item)) return;
            Widget widget = widgets.Find(candidate => candidate.Object == item && candidate.ImageMesh != null);
            if (widget == null) return;
            const float component = 96f / 255f;
            widget.SourceColor = locked ? new Color(component, component, component, widget.SourceColor.a) : ColorValue(widget.Data["color"]);
            BindOpacity(item.transform)(1);
        }

        // Recheck current account permissions on taps, including when Home has just been refreshed.
        private void OpenHomeFeature(CnHomeFeature feature, Action action)
        {
            if (owner.OriginalHome?.IsFeatureLocked(feature) == false) action();
        }

        // The destination scene for these first-level Home entries is not part of the recovered
        // scene set yet. Acknowledge the tap with the original dialog instead of dropping input.
        private void ShowPendingEntry(string label)
        {
            ShowConfirmation(label, label + "页面尚未恢复，目标待核实。", "确定", null);
        }

        private void BindHomeLabel(Widget widget)
        {
            CnHomeState home=owner.OriginalHome;
            if(menuBindings!=null)
            {
                string id=(string)widget.Data["id"];
                if(id==(string)menuBindings["m_name_label"])widget.Label.text=home.Name;
                if(id==(string)menuBindings["m_bp_now_label"])widget.Label.text=home.Bp.ToString();
                if(id==(string)menuBindings["m_bp_max_label"])widget.Label.text=home.BpMax.ToString();
                if(id==(string)menuBindings["m_ap_label"])widget.Label.text=home.Ap+"/"+home.ApMax;
                if(id==(string)menuBindings["m_bp_label"])widget.Label.text=home.Bp+"/"+home.BpMax;
                if(id==(string)menuBindings["m_menu_crystal_label"] || id==(string)menuBindings["m_coin_label"])
                {
                    long? coin = (long?)home.Wire["user"]["coin"], free = (long?)home.Wire["user"]["coin_free"];
                    widget.Label.text = (coin + free)?.ToString() ?? "";
                }
            }
            switch(widget.Object.name)
            {
                case "Label_Message": widget.Label.text = selectedMenuTab?.Header ?? "主页"; break;
                case "Label_BpTime":
                    long? seconds = (long?)home.Wire["user"]["bp_next_sec"];
                    widget.Label.text = home.Bp < home.BpMax && seconds >= 0 ? String.Format("{0}:{1:D2}", seconds / 60, seconds % 60) : "";
                    break;
                case "CardNum":
                    widget.Label.text = home.CardCount.HasValue && home.CardCapacity.HasValue ?
                        $"{home.CardCount}/{home.CardCapacity}" : "";
                    break;
                case "BossCoinCount": widget.Label.text = home.BossCoinCount?.ToString() ?? ""; break;
                case "BadgeLabel":
                    if ((string)widget.Node["id"] == "1020314340478216")
                    {
                        widget.Label.text = home.ArenaPoints?.ToString() ?? "";
                        // The export keeps the serialized depth (0) below the arena button sprite (2).
                        // The original runtime raises the rank label above its button before drawing.
                        if (widget.Renderer != null && widget.Renderer.sortingOrder < 4) widget.Renderer.sortingOrder = 4;
                    }
                    break;
                case "Label_NumBp":widget.Label.text=home.Bp.ToString();break;
                case "Label_NumBpMax":widget.Label.text=home.BpMax.ToString();break;
                case "Label_NumKey":widget.Label.text=((long?)home.Wire["medal_num"])?.ToString() ?? "";break;
                case "Label_Name":widget.Label.text=home.Name;break;
                case "Label_NumGold":widget.Label.text=home.Gold.ToString();break;
            }
        }
        private void BindHomeSprite(Widget widget)
        {
            CnHomeState home = owner.OriginalHome;
            string frame = (string)widget.Data["frame"];
            if (frame == "Menu_BpBar") SetHomeBar(widget, home.Bp, home.BpMax);
            // The exported Menu HUD names the exp fill sprite Menu_Exp; older exports used Menu_ExpBar.
            else if (frame == "Menu_ExpBar" || frame == "Menu_Exp")
            {
                double progress = (long?)home.Wire["user"]["now_lv_exp"] ?? 0;
                double remaining = (long?)home.Wire["user"]["next_lv_exp"] ?? 0;
                SetHomeBar(widget, progress, progress + remaining);
            }
            else if (frame == "Menu_Point_00" || frame == "Menu_Point_01")
            {
                string name = widget.Object.name;
                if (name == "Dmy_Ap1" || name == "Dmy_Ap2" || name == "Dmy_Ap3")
                {
                    int point = name[name.Length - 1] - '0';
                    ApplyAtlasFrame(widget, "homeAp", point <= Math.Min(home.Ap, home.ApMax) ? "Menu_Point_01" : "Menu_Point_00");
                }
            }
            if (widget.Object.transform.parent.name != "Num_Lv") return;
            long level = home.Level;
            int place = widget.Object.name == "Num_1" ? 1 : widget.Object.name == "Num_2" ? 10 : 100;
            ApplyAtlasFrame(widget, "level", "Num_600_" + (level / place % 10));
        }

        private void SetHomeBar(Widget widget, double current, double maximum)
        {
            float fill = maximum > 0 ? Mathf.Clamp01((float)(current / maximum)) : 0;
            if (widget.BarFill == fill) return;
            widget.BarFill = fill;
            widget.Renderer.transform.localScale = new Vector3(fill, 1, 1);
            SetSpriteUv(widget.ImageMesh, (JArray)widget.Data["resolved"]["uv"], fill);
        }

        private void ApplyAtlasFrame(Widget widget, string atlas, string frame)
        {
            if (widget.DisplayedFrame == frame) return;
            SetSpriteUv(widget.ImageMesh, (JArray)motionData["atlases"][atlas]["frames"][frame]);
            widget.DisplayedFrame = frame;
        }

        private static void SetSpriteUv(Mesh mesh, JArray uv, float fill = 1)
        {
            float x = (float)uv[0], y = (float)uv[1], w = (float)uv[2] * fill, h = (float)uv[3];
            mesh.uv = new[] { new Vector2(x, y), new Vector2(x + w, y), new Vector2(x, y + h), new Vector2(x + w, y + h) };
        }
        private void RebuildFont(Font rebuilt)
        {
            if(rebuilt!=originalFont||rebuildingFont)return;rebuildingFont=true;
            try{foreach(Widget widget in widgets)if(widget.Label!=null)widget.Label.Render();}finally{rebuildingFont=false;}
        }
        private static void BuildSlicedImageMesh(Mesh mesh, Vector2 pivot, Vector3 objectScale, JObject source, float u, float v, float widthUv, float heightUv, Color color)
        {
            JArray outer=(JArray)source["outer"],inner=(JArray)source["inner"];
            float outerWidth=(float)outer[2],outerHeight=(float)outer[3];
            float left=(float)inner[0]-(float)outer[0],right=(float)outer[0]+outerWidth-(float)inner[0]-(float)inner[2];
            float top=(float)inner[1]-(float)outer[1],bottom=(float)outer[1]+outerHeight-(float)inner[1]-(float)inner[3];
            float targetWidth=Mathf.Max(0.0001f,Mathf.Abs(objectScale.x)),targetHeight=Mathf.Max(0.0001f,Mathf.Abs(objectScale.y));
            float horizontalScale=left+right>targetWidth?targetWidth/(left+right):1;
            float verticalScale=top+bottom>targetHeight?targetHeight/(top+bottom):1;
            float[] xs={-pivot.x,-pivot.x+left*horizontalScale/targetWidth,1-pivot.x-right*horizontalScale/targetWidth,1-pivot.x};
            float[] ys={-pivot.y,-pivot.y+bottom*verticalScale/targetHeight,1-pivot.y-top*verticalScale/targetHeight,1-pivot.y};
            float[] us={u,u+widthUv*left/outerWidth,u+widthUv*(outerWidth-right)/outerWidth,u+widthUv};
            float[] vs={v,v+heightUv*bottom/outerHeight,v+heightUv*(outerHeight-top)/outerHeight,v+heightUv};
            var vertices=new Vector3[16];var texcoords=new Vector2[16];var colors=new Color[16];var triangles=new int[54];
            for(int row=0;row<4;row++)for(int column=0;column<4;column++)
            {
                int index=row*4+column;vertices[index]=new Vector3(xs[column],ys[row],0);texcoords[index]=new Vector2(us[column],vs[row]);colors[index]=color;
            }
            int triangle=0;
            for(int row=0;row<3;row++)for(int column=0;column<3;column++)
            {
                int lower=row*4+column;triangles[triangle++]=lower;triangles[triangle++]=lower+4;triangles[triangle++]=lower+1;
                triangles[triangle++]=lower+4;triangles[triangle++]=lower+5;triangles[triangle++]=lower+1;
            }
            mesh.vertices=vertices;mesh.uv=texcoords;mesh.colors=colors;mesh.triangles=triangles;mesh.RecalculateBounds();
        }
        private void OnDestroy()
        {
            ReleaseArchiveEnlarged();
            ClearSoloBattleWorld();
            ClearHomeBanners();
            visibleBattlePortraits.Clear();
            ReleaseHiddenBattlePortraits();
            Font.textureRebuilt -= RebuildFont;
            if (sceneRoot != null) Destroy(sceneRoot);
            if (worldRoot != null) Destroy(worldRoot);
            if (dialogRoot != null) Destroy(dialogRoot);
            ReleaseObjects(ownedMeshes, 0);
            ReleaseObjects(ownedMaterials, 0);
        }
        private static Vector3 Vector(JToken values) { return new Vector3((float)values[0],(float)values[1],(float)values[2]); }
        private static Vector2 Pivot(int value) { return new Vector2((value % 3)*0.5f,1-(value/3)*0.5f); }
        private static Color ColorValue(JToken value) { return new Color((float)value[0],(float)value[1],(float)value[2],(float)value[3]); }
    }
}
