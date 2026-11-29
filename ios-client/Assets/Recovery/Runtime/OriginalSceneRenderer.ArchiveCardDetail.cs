using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Kairisei.Recovery
{
    public sealed partial class OriginalSceneRenderer
    {
        private const string ArchiveCardDetail = "CardDetail";
        private const string ArchiveDetailBack = "1947810564538834";
        private const float ArchiveRewardHoldTime = 0.3f;
        private const float ArchiveRewardMoveLimit = 5;
        private JObject archiveCardDetailDefinition;
        private HashSet<string> detailPreviousPortraits;
        private long archiveRewardPressCard;
        private float archiveRewardPressedAt;

        // Older bundles can still open the archive without the common detail scene.
        private void PrepareArchiveCardDetail()
        {
            archiveCardDetailDefinition = ((JArray)layout["definitions"]).OfType<JObject>()
                .FirstOrDefault(scene => (string)scene["name"] == ArchiveCardDetail && scene["cardDetailCards"] is JObject &&
                    scene["cardDetailLevelDigit"] is JObject);
        }

        // The picture number is shared by multiple card IDs in the published archive.
        private JObject ArchiveDetailPortraits(long cardId)
        {
            long picture = (long?)WorkCardDefinition(cardId)?["normalPicture"] ?? 0;
            return battlePortraitCatalog?["archiveCardDetails"]?["portraits"]?[picture.ToString(CultureInfo.InvariantCulture)] as JObject;
        }

        // A hit is valid only when the released resources identify both preview textures.
        private bool CanOpenArchiveCardDetail(long cardId)
        {
            return archiveCardDetailDefinition?["cardDetailCards"]?[cardId.ToString(CultureInfo.InvariantCulture)] != null &&
                ArchiveDetailPortraits(cardId) is JObject portraits && portraits["10"] is JArray && portraits["20"] is JArray;
        }

        // Bind the original card viewer to the archive's unowned, level-one preview.
        private void ShowArchiveCardDetail(long cardId, Action afterClose)
        {
            if (!CanOpenArchiveCardDetail(cardId)) return;
            string key = cardId.ToString(CultureInfo.InvariantCulture);
            JToken entry = archiveCardDetailDefinition["cardDetailCards"][key];
            JObject portraits = ArchiveDetailPortraits(cardId);
            var definition = (JObject)archiveCardDetailDefinition.DeepClone();
            definition.Remove("cardDetailCards");
            var nodes = (JArray)definition["nodes"];
            var byId = nodes.OfType<JObject>().ToDictionary(node => (string)node["id"]);
            JObject status = (JObject)definition["cardDetailBindings"]["m_status"]["fields"];

            // ShowDialog supplies the NGUI root scale. The inner prefab must use design units.
            JObject uiRoot = byId["1730242686860875"];
            uiRoot["scale"] = new JArray(1, 1, 1);
            uiRoot["position"] = new JArray(0, 0, 0);

            JObject background = (JObject)byId["1587765826080250"]["widgets"][0];
            background["workPreviewTexture"] = battlePortraitCatalog["archiveCardDetails"]["background"].DeepClone();
            background["workPreviewCover"] = true;
            background["depth"] = -30;
            PrepareArchiveEnlarged(byId);
            JObject face = byId[(string)status["m_status_grp.card_img"]["node"]];
            face["widgets"][0]["workPreviewTexture"] = portraits["20"].DeepClone();
            AddArchiveDetailCardFace(nodes, byId["1407886329842316"], entry, (JArray)portraits["10"]);

            // Replace editor sample values with the actual preview inputs and published base row.
            SetArchiveDetailLabel(byId, status, "m_status_grp.lvmax_lbl", entry["maxLevel"]);
            SetArchiveDetailLabel(byId, status, "m_status_grp.fame_lbl", new JValue(1));
            SetArchiveDetailLabel(byId, status, "m_status_grp.cost_lbl", entry["cost"]);
            JObject level = (JObject)byId["1806657225351454"]["widgets"][0];
            level["frame"] = "Num_110_1";
            level["resolved"] = definition["cardDetailLevelDigit"].DeepClone();
            byId["1704330047573733"]["active"] = false;
            byId["1007513189690300"]["active"] = false;
            byId["1601984538237284"]["widgets"][0]["text"] = "0";
            byId[(string)status["m_status_grp.exp_bar"]["node"]]["active"] = false;
            byId[(string)status["m_skill_grp2.skill_obj2"]["node"]]["active"] = false;
            byId["1132299442727904"]["active"] = false;
            byId["1325787665662832"]["active"] = false;
            byId["1574190619683098"]["active"] = false;
            byId["1534704304255049"]["active"] = false;
            byId["1416529295595857"]["active"] = false;
            SetArchiveDetailLabel(byId, status, "m_passive_param_grp.hp_lbl", entry["levelOne"]["hp"]);
            SetArchiveDetailLabel(byId, status, "m_passive_param_grp.atk_lbl", entry["levelOne"]["physicalDamage"]);
            SetArchiveDetailLabel(byId, status, "m_passive_param_grp.int_lbl", entry["levelOne"]["magicDamage"]);
            SetArchiveDetailLabel(byId, status, "m_passive_param_grp.mnd_lbl", entry["levelOne"]["recovery"]);

            JObject back = byId[ArchiveDetailBack];
            var hit = (JObject)((JArray)back["colliders"]).Single(collider => (bool)collider["enabled"]);
            Vector3 center = Vector(hit["center"]), size = Vector(hit["size"]);
            // Preserve the original button and move its collision area inside the safe bottom-right anchor.
            back["position"][0] = -size.x / 2 - center.x;
            back["position"][1] = size.y / 2 - center.y;
            AddArchiveHit(back, "cardDetailBack");
            back.Remove("archiveSearchAction");
            back["archiveDetailBack"] = true;
            back["hitBox"] = hit.DeepClone();
            byId["1133854062310043"]["enterAnimation"] = new JObject {
                { "source", "Cmn_Std_In02_00_9.anim" }
            };
            byId["1099118695303065"]["active"] = true;
            foreach (JObject mask in nodes.OfType<JObject>().Where(node => (string)node["parent"] == "1099118695303065"))
                foreach (JObject widget in (JArray)mask["widgets"]) widget["depth"] = 40;

            detailPreviousPortraits = new HashSet<string>(visibleBattlePortraits, StringComparer.Ordinal);
            ShowDialog(ArchiveCardDetail, definition);
            archiveDetailBackAction = afterClose;
            archiveDetailCard = cardId;
            archiveEnlargedWindow = objects[ArchiveCardDetail + ":" + ArchiveEnlargedRoot].transform;
            archiveEnlargedFilter = objects[ArchiveCardDetail + ":" + ArchiveEnlargedFilter].transform;
            archiveEnlargedWidget = widgets.Skip(firstDialogWidget).SingleOrDefault(widget =>
                (bool?)widget.Data["archiveEnlargedTexture"] == true);
        }

        private Action archiveDetailBackAction;

        // Use the original Card10_00 texture and text transforms at the CardInfo card attachment.
        private static void AddArchiveDetailCardFace(JArray nodes, JObject attach, JToken entry, JArray portrait)
        {
            string parent = (string)attach["id"];
            JObject picture = DetailCardFaceNode(attach, "detail-card-face", parent, 0, 0, 400, 560);
            picture["widgets"] = new JArray(new JObject {
                { "id", "detail-card-face-texture" }, { "kind", "UITexture" }, { "enabled", true },
                { "pivot", 4 }, { "depth", -4 }, { "color", new JArray(1, 1, 1, 1) },
                { "workPreviewTexture", portrait.DeepClone() }
            });
            nodes.Add(picture);
            AddArchiveDetailCardLabel(nodes, attach, parent, "detail-card-name", (string)entry["name"], 0, -250.2f, 28, 28, 364);
            AddArchiveDetailCardLabel(nodes, attach, parent, "detail-card-title", (string)entry["title"], 4, -216.1f, 24, 23, 144);
        }

        // A generated child inherits the authored attachment transform but not the attachment's components.
        private static JObject DetailCardFaceNode(JObject attach, string id, string parent, float x, float y, float w, float h)
        {
            JObject node = CopyCardArt(attach, id, parent, new Vector2(x, y));
            node["name"] = id;
            node["scale"] = new JArray(w, h, 1);
            node["position"][2] = 0;
            node["scripts"] = new JArray();
            return node;
        }

        // Feed verified text to the common glyph renderer at the original card-face positions.
        private static void AddArchiveDetailCardLabel(JArray nodes, JObject attach, string parent, string id,
            string value, float x, float y, float width, float height, float maxWidth)
        {
            JObject label = DetailCardFaceNode(attach, id, parent, x, y, width, height);
            label["widgets"] = new JArray(new JObject {
                { "id", id+"-label" }, { "kind", "UILabel" }, { "enabled", true }, { "pivot", 4 },
                { "depth", 9 }, { "color", new JArray(1, 1, 1, 1) }, { "maxLineWidth", maxWidth }, { "text", value }
            });
            nodes.Add(label);
        }

        // Resolve status labels through the original serialized controller fields.
        private static void SetArchiveDetailLabel(Dictionary<string, JObject> nodes, JObject status, string field, JToken value)
        {
            JObject bound = (JObject)status[field];
            JObject node = nodes[(string)bound["node"]];
            var widget = (JObject)((JArray)node["widgets"]).Single(item => (string)item["id"] == (string)bound["component"]);
            widget["text"] = (string)value;
            // The native status panel paints these values over their decorated plates.
            if (field == "m_status_grp.fame_lbl" || field == "m_status_grp.cost_lbl") widget["depth"] = 16;
        }

        // Back stays non-interactive throughout opening and starts the exported close motion on its own targets.
        private bool BindArchiveCardDetail(Widget widget)
        {
            if ((string)widget.Node["id"] == "detail-card-face")
            {
                widget.Click = OpenArchiveEnlarged;
                return true;
            }
            if ((bool?)widget.Node["archiveDetailBack"] != true) return false;
            Vector3 center = Vector(widget.Node["hitBox"]["center"]), size = Vector(widget.Node["hitBox"]["size"]);
            widget.HitBounds = new Rect(center.x - size.x / 2, center.y - size.y / 2, size.x, size.y);
            widget.Click = CloseArchiveCardDetail;
            return true;
        }

        // The common dialog completion returns to the previous archive surface once all clips have settled.
        private void CloseArchiveCardDetail()
        {
            if (currentDialog != ArchiveCardDetail || archiveAfterClose != null || dialogMotions.Count != 0) return;
            archiveAfterClose = archiveDetailBackAction ?? (() => { });
            foreach (JObject motion in (JArray)archiveCardDetailDefinition["detailCloseClips"])
            {
                string owner = (string)motion["owner"];
                GameObject node = objects[ArchiveCardDetail + ":" + (string)((JArray)archiveCardDetailDefinition["nodes"])
                    .Single(item => (string)item["name"] == owner)["id"]];
                if (node.activeInHierarchy)
                    dialogMotions.Add(StartMotion(Path.GetFileNameWithoutExtension((string)motion["source"]), node.transform));
            }
        }

        // Release the pictures loaded for a detail while retaining the archive preview's own pictures.
        private void ReleaseArchiveCardDetail()
        {
            ReleaseArchiveEnlarged();
            archiveDetailCard = 0;
            archiveDetailBackAction = null;
            if (detailPreviousPortraits == null) return;
            visibleBattlePortraits.IntersectWith(detailPreviousPortraits);
            detailPreviousPortraits = null;
            ReleaseHiddenBattlePortraits();
        }

        // Find the original reward image under the pointer without giving it the row's click action.
        private long ArchiveRewardAt(Vector2 screen)
        {
            if (currentScene != PastQuestGroups || !sceneViewport.Contains(screen)) return 0;
            Ray ray = sceneCamera.ScreenPointToRay(screen);
            foreach (Widget widget in widgets)
                if ((long?)widget.Node["archiveRewardCardId"] is long card && WidgetContains(widget, ray))
                    return card;
            return 0;
        }
    }
}
