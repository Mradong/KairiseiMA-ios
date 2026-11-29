using System;
using System.IO;
using System.Net.Http;
using System.Text;
using Newtonsoft.Json.Linq;
using Kairisei.Recovery;

public static class CnProtocolTests
{
    private static int checks;
    private const string Session = "recovery-session-0123456789";

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception("FAIL: " + name);
        checks++;
    }

    private static void Reject(Action action, string name)
    {
        try { action(); }
        catch (FormatException) { checks++; return; }
        catch (ArgumentException) { checks++; return; }
        throw new Exception("FAIL: accepted " + name);
    }

    private static JObject LoginBody(string origin)
    {
        return new JObject { { "res_code", 0 }, { "sess_key", Session }, { "userid", 1337 },
            { "api_url", origin + "/" }, { "version_url", origin + "/local/content/iOS/6000.3.26f1/current/" } };
    }

    // 用隔离服首页回包复验当前目标、新目标及无效条目，所有变体仅在内存中修改。
    private static void HomeObjectiveChecks(string fixture)
    {
        string response = File.ReadAllText(fixture);
        JObject payload = (JObject)CnProtocol.ParseEnvelope(response).Payload;
        long userId = (long)payload["user"]["userid"];
        CnHomeObjective published = CnProtocol.ParseHome(response, userId).CurrentObjective;
        Check(published != null && published.Id == 1013 && published.Title == "最初的一步" &&
            published.Description == "通关副本『最初的一步』", "published HomeShow objective");

        // 保留原回包的公共头和通知。每次用同一个实际业务解析器读取变更后的目录。
        string[] lines = response.TrimStart('\uFEFF').Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
        CnHomeObjective ReadObjective()
        {
            lines[1] = payload.ToString(Newtonsoft.Json.Formatting.None);
            return CnProtocol.ParseHome(String.Join("\n", lines), userId).CurrentObjective;
        }

        var group = (JObject)payload["quests"][0];
        var first = (JObject)group["new_quest"][0];
        var ongoing = (JObject)first.DeepClone();
        ongoing["questid"] = 1014;
        ((JArray)payload["quests"]).Add(new JObject { ["now_quest"] = new JArray(ongoing) });
        Check(ReadObjective().Id == 1014, "ongoing objective in a later group takes precedence");

        group["clear_quest"] = new JArray(first.DeepClone());
        group["new_quest"] = new JArray();
        ((JArray)payload["quests"]).RemoveAt(1);
        Check(ReadObjective() == null, "completed-only directory removes guidance");

        var oversized = (JObject)first.DeepClone();
        oversized["questid"] = JToken.Parse("9223372036854775808");
        var noTitle = (JObject)first.DeepClone();
        noTitle["title"] = " ";
        var titleOnly = (JObject)first.DeepClone();
        titleOnly.Remove("description");
        group["now_quest"] = new JArray(oversized, noTitle, titleOnly);
        group["clear_quest"] = new JArray();
        CnHomeObjective recovered = ReadObjective();
        Check(recovered.Id == 1013 && recovered.Description == null, "malformed entries precede valid title-only objective");

        payload["quests"] = new JObject();
        Check(ReadObjective() == null, "malformed objective directory");
        payload.Remove("quests");
        Check(ReadObjective() == null, "older HomeShow without objective directory");
    }

    // 用具备混合章节、纯阅读章节和空目录的主线回包验证原版分类及存档字段。
    private static void MainQuestChecks()
    {
        JObject Group(int id, JArray bosses, JArray stories)
        {
            return new JObject {
                ["boss_groupid"] = id, ["name"] = "试炼", ["stage_type"] = 21, ["pictid"] = 321,
                ["main_quest_achievement_num"] = 1, ["main_quest_achievement_max"] = 3,
                ["bosses"] = bosses, ["stories"] = stories
            };
        }

        JObject Section(int id, int locked, params JObject[] groups)
        {
            return new JObject {
                ["sectionid"] = id, ["title"] = "章节" + id, ["is_lock"] = locked,
                ["bg_pictid"] = 123, ["icon_pictid"] = 23, ["boss_groups"] = new JArray(groups),
                ["unlock"] = new JObject { ["story_title"] = "开端" }
            };
        }

        var first = new JObject {
            ["bossid"] = 30020102, ["difficulty"] = "初级", ["bp_use"] = 1, ["state"] = 2,
            ["is_only_my_deck"] = 1, ["is_lock"] = 0
        };
        var limited = (JObject)first.DeepClone();
        limited["bossid"] = 30010102;
        limited["start_rule"] = 3;
        limited["is_lock"] = 1;
        var story = new JObject { ["story_teambattleid"] = 850003, ["talkid"] = 540016, ["is_lock"] = 0, ["state_flag"] = 2 };
        var battle = Section(21, 0, Group(8, new JArray(), new JArray(story)), Group(3, new JArray(first, limited), new JArray()));
        var reading = Section(51, 1, Group(61, new JArray(), new JArray(story.DeepClone())));
        var empty = Section(31, 0);
        var payload = new JObject { ["sections"] = new JArray(battle, reading, empty) };
        string Envelope() { return "{\"res_code\":0}\n" + payload.ToString(Newtonsoft.Json.Formatting.None) + "\n"; }
        var sections = CnProtocol.ParseMainQuestSections(Envelope());
        Check(sections.Count == 3 && sections[0].Id == 21 && sections[1].Id == 51 && sections[2].Id == 31, "main quest preserves section order");
        Check(!sections[0].IsReadingOnly && sections[1].IsReadingOnly && !sections[2].IsReadingOnly, "battle and empty sections stay in the original battle mode");
        Check(sections[1].Locked == 1 && (string)sections[1].Unlock["story_title"] == "开端" &&
            sections[1].BackgroundId == 123 && sections[1].IconId == 23, "main quest retains chapter lock, original art and requirement");
        var group = sections[0].Groups[1];
        Check(sections[0].Groups[0].Id == 8 && group.Id == 3 && group.PortraitId == 321 &&
            group.Completed == 1 && group.Total == 3, "main quest preserves original group order and account achievement");
        Check(group.Difficulties.Count == 2 && group.Difficulties[0].BossId == 30020102 && group.Difficulties[0].BpCost == 1 &&
            group.Difficulties[0].State == 2 && !group.Difficulties[0].EntryRules.AllowsPartnerSource(false), "main quest reuses solo admission with named fields");
        Check(group.Difficulties[1].Locked == 1 && !group.Difficulties[1].EntryRules.AllowsSolo &&
            group.Difficulties[1].BossId == 30010102, "main quest keeps locked and multi-only state in publication order");
        Check((long)sections[1].Groups[0].Stories[0]["talkid"] == 540016 &&
            (long)sections[1].Groups[0].Stories[0]["state_flag"] == 2, "main quest retains story identity and reading progress");
        payload["sections"] = new JArray();
        Check(CnProtocol.ParseMainQuestSections(Envelope()).Count == 0, "empty main quest publication");
        payload.Remove("sections");
        Reject(() => CnProtocol.ParseMainQuestSections(Envelope()), "missing main quest directory");
    }

    // 用首页角色数据核对 PC 容量检查的顺序、临界值与旧回包缺字段的行为。
    private static void MainQuestCapacityChecks(string fixture)
    {
        string[] lines = File.ReadAllText(fixture).TrimStart('\uFEFF').Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
        var payload = JObject.Parse(lines[1]);
        var user = (JObject)payload["user"];
        long userId = (long)user["userid"];
        CnHomeState ReadHome()
        {
            lines[1] = payload.ToString(Newtonsoft.Json.Formatting.None);
            return CnProtocol.ParseHome(String.Join("\n", lines), userId);
        }

        user["card_num"] = 100;
        user["card_max"] = 100;
        user["sphr_num"] = 501;
        user["sphr_max"] = 500;
        user["buddy_num"] = 40;
        user["buddy_max"] = 40;
        var block = ReadHome().MainQuestCapacityBlock();
        Check(block?.Kind == CnInventoryKind.Card && block.Value.Count == 100 && block.Value.Capacity == 100, "full card inventory wins priority");
        user["card_num"] = 99;
        block = ReadHome().MainQuestCapacityBlock();
        Check(block?.Kind == CnInventoryKind.Sphere && block.Value.Count == 501 && block.Value.Capacity == 500, "full sphere inventory takes second priority");
        user.Remove("sphr_max");
        Check(ReadHome().MainQuestCapacityBlock()?.Kind == CnInventoryKind.Buddy, "unknown capacity does not mask a known full buddy inventory");
        user["buddy_num"] = 39;
        Check(!ReadHome().MainQuestCapacityBlock().HasValue, "inventory below capacity and missing legacy pair");
    }

    private static void UnitChecks()
    {
        Check(ServerEndpoint.Parse("game.example.com").BaseUri.Port == 26040, "default game port");
        Check(ServerEndpoint.Parse("game.example.com:80").BaseUri.Port == 80, "explicit port 80 preserved");
        Check(ServerEndpoint.Parse("http://game.example.com").BaseUri.Port == 80, "explicit HTTP default");
        Check(ServerEndpoint.Parse("https://game.example.com").BaseUri.Port == 443, "HTTPS default");
        Check(ServerEndpoint.Parse("[::1]").BaseUri.Port == 26040, "IPv6 game port");
        Check(ServerEndpoint.Parse("[::1]:26042").BaseUri.Port == 26042, "IPv6 explicit port");
        Check(ServerEndpoint.Parse("  game.example.com:26040/  ").BaseUri.Port == 26040, "trim surrounding space");
        foreach (string bad in new[] { "", "::1", "file:///tmp/game", "http://user:password@game.example.com/", "game.example.com/path", "game.example.com?x=1", "game.example.com#x", "game.example.com:0", "game.example.com:65536", "game .example.com", "game\\example.com" })
            Reject(delegate { ServerEndpoint.Parse(bad); }, "invalid endpoint");
        ServerEndpoint server = ServerEndpoint.Parse("http://127.0.0.1:26040");
        Check(server.Route("/local/client/login").AbsolutePath == "/local/client/login", "login path");
        Reject(delegate { server.Route("/../other"); }, "route traversal");
        Reject(delegate { server.Route("https://other.example/"); }, "route origin override");
        Reject(delegate { server.Route("/Connect?token=x"); }, "route query injection");
        Reject(delegate { server.Route("/Connect\n"); }, "route newline injection");

        JObject request = JObject.Parse(CnProtocol.CreateLogin("ABCDEF0123456789ABCDEF0123456789", CnProtocol.UnityVersion));
        Check((string)request["uuid"] == "abcdef01-2345-6789-abcd-ef0123456789", "legacy compact UUID canonicalized without replacing identity");
        Check(CnProtocol.NormalizeGuestUuid("abcdef01-2345-6789-abcd-ef0123456789") == (string)request["uuid"], "canonical UUID unchanged");
        foreach (string badUuid in new[] { "", "recovery-fixture-uuid", "{abcdef01-2345-6789-abcd-ef0123456789}", " abcdef01-2345-6789-abcd-ef0123456789", "abcdef01-2345-6789-abcd-ef012345678z" })
            Reject(delegate { CnProtocol.CreateLogin(badUuid, CnProtocol.UnityVersion); }, "invalid guest UUID");
        Check((string)request["resource_platform"] == "iOS", "never masquerade as Android or Windows");
        Check((string)request["clver"] == "2.0.4", "current server version gate");
        Check((string)request["unity_version"] == "6000.3.26f1", "exact Unity resource version");
        Check(request.Count == 4, "expected login fields only");
        Check(CnProtocol.CreateSessionRequest(Session, new JObject()) == Session + "{}", "session framing without separator");
        Check(CnProtocol.CreateSessionRequest(Session, null) == Session, "session-only framing");
        Check(CnProtocol.CreateUserRequest(Session, "测试骑士", 3) == Session + "{\"name\":\"测试骑士\",\"arthur_type\":3}", "character creation payload");
        Reject(delegate { CnProtocol.CreateUserRequest(Session, "bad name", 1); }, "name with space");
        Reject(delegate { CnProtocol.CreateUserRequest(Session, " ", 1); }, "empty character name");
        Reject(delegate { CnProtocol.CreateUserRequest(Session, "name", 5); }, "invalid starting role");
        string createdResponse = "{\"res_code\":0}\n{\"user\":{\"userid\":1337,\"name\":\"测试骑士\",\"active_arthur_type\":3},\"push_option\":{}}\n{}";
        CnCreatedUser createdUser = CnProtocol.ParseCreatedUser(createdResponse, 1337);
        Check(createdUser.Name == "测试骑士" && createdUser.ArthurType == 3, "created character fields");
        Reject(delegate { CnProtocol.ParseCreatedUser(createdResponse, 1338); }, "wrong created user");
        Reject(delegate { CnProtocol.ParseCreatedUser("{\"res_code\":0}\n{\"user\":{}}", 1337); }, "missing created user fields");
        string homeResponse = "{\"res_code\":0}\n{\"user\":{\"userid\":1337,\"name\":\"测试骑士\",\"lv\":4,\"active_arthur_type\":3,\"ap\":15,\"ap_max\":20,\"bp\":2,\"bp_max\":3,\"gold\":123456},\"server_time\":100}\n{}";
        CnHomeState home = CnProtocol.ParseHome(homeResponse, 1337);
        Check(home.Name == "测试骑士" && home.Level == 4 && home.Ap == 15 && home.ApMax == 20 && home.Bp == 2 && home.BpMax == 3 && home.Gold == 123456 && home.ServerTime == 100, "home user fields");
        Check(home.BackgroundId == null && home.NaviType == null, "absent home visual selection remains unknown");
        string visualResponse = homeResponse.Replace("\"active_arthur_type\":3", "\"active_arthur_type\":3,\"navi_type\":7").Replace("\"server_time\":100", "\"background\":123,\"server_time\":100");
        CnHomeState visualHome = CnProtocol.ParseHome(visualResponse, 1337);
        Check(visualHome.BackgroundId == 123 && visualHome.NaviType == 7 && (long)visualHome.Wire["background"] == 123, "home visual fields retained");
        Reject(delegate { CnProtocol.ParseHome(visualResponse.Replace("\"background\":123", "\"background\":-1"), 1337); }, "negative background");
        Reject(delegate { CnProtocol.ParseHome(visualResponse.Replace("\"navi_type\":7", "\"navi_type\":\"7\""), 1337); }, "invalid navigator");
        string bonusResponse = homeResponse.Replace("\"server_time\":100", "\"server_time\":100,\"login_bonus_daily\":[{\"day_num\":2,\"reward\":{\"reward\":{\"type\":10,\"reward_typeid\":0,\"num\":20}}}],\"login_bonus_beginner\":[{\"day_num\":2,\"reward\":[{\"reward\":{\"type\":1,\"reward_typeid\":111,\"num\":1}},{\"reward\":{\"type\":2,\"reward_typeid\":222,\"num\":3}}]}],\"login_bonus_total\":[{\"day_num\":7,\"reward\":{\"reward\":{\"type\":3,\"reward_typeid\":333,\"num\":4}}},{\"day_num\":14,\"reward\":{\"reward\":{\"type\":9,\"reward_typeid\":999,\"num\":1}}}]");
        string notices = CnProtocol.ParseHome(bonusResponse, 1337).BonusNotice;
        Check(notices.Contains("编号 222") && notices.Contains("数量 20") && notices.Contains("编号 333") && !notices.Contains("编号 111") && !notices.Contains("编号 999"), "only earned login rewards, not previews");
        Reject(delegate { CnProtocol.ParseHome(bonusResponse.Replace("\"day_num\":2,\"reward\":[", "\"day_num\":9,\"reward\":["), 1337); }, "invalid beginner reward day");
        Check(home.BonusNotice == "", "no login reward notice");
        string cardsResponse = "{\"res_code\":0}\n{\"1\":[{\"0\":9223372036,\"1\":123,\"2\":4,\"6\":[1,2]}],\"3\":[{\"0\":1,\"1\":0,\"4\":[9223372036,0],\"5\":[0],\"6\":[0],\"7\":[0],\"8\":\"test deck\",\"9\":1}]}";
        CnCardCollection collection = CnProtocol.ParseCardShow(cardsResponse);
        Check(collection.Cards[9223372036].CardId == 123 && collection.Decks[0].Cards[0] == 9223372036 && (int)collection.Cards[9223372036].Wire["6"][1] == 2 && (int)collection.Decks[0].Wire["9"] == 1, "card/deck identifiers and full wire fields retained");
        CnDeck editable = collection.Decks[0];
        editable.Wire["2"] = 1; editable.Wire["3"] = 0; editable.Wire["10"] = 0; editable.Wire["11"] = 0;
        Reject(delegate { CnProtocol.CreateDeckSetRequest(Session, editable, new long[] { 9223372036, 9223372036 }); }, "duplicate main card instance");
        Check(JObject.Parse(CnProtocol.CreateDeckSetRequest(Session, editable, new long[] { 0, 0 }).Substring(Session.Length))["decks"][0]["card_uniqid"].Value<JArray>().Count == 2, "empty slots may repeat");
        Check((long)JObject.Parse(CnProtocol.CreateDeckSetRequest(Session, editable, new long[] { 0, 9223372036 }).Substring(Session.Length))["decks"][0]["card_uniqid"][1] == 9223372036, "unique card draft is retained");
        long[] attempted = { 0, 9223372036 };
        var recovery = new CnDeckSaveRecovery(editable, attempted); attempted[1] = 0;
        int recoveredIndex; long[] recoveredDraft;
        Check(recovery.Reconcile(collection, out recoveredIndex, out recoveredDraft) == CnDeckRecoveryResult.RestoreDraft && recoveredIndex == 0 && recoveredDraft[1] == 9223372036, "unchanged server deck restores independent draft");
        editable.Cards = new long[] { 0, 9223372036 };
        Check(recovery.Reconcile(collection, out recoveredIndex, out recoveredDraft) == CnDeckRecoveryResult.Saved && recoveredDraft == null, "server already matches submitted deck");
        editable.Cards = new long[] { 123, 0 };
        Check(recovery.Reconcile(collection, out recoveredIndex, out recoveredDraft) == CnDeckRecoveryResult.Conflict && recoveredDraft == null, "changed server deck does not restore stale draft");
        editable.Cards = new long[] { 9223372036, 0 }; collection.Cards.Clear();
        Check(recovery.Reconcile(collection, out recoveredIndex, out recoveredDraft) == CnDeckRecoveryResult.Conflict && recoveredDraft == null, "missing card does not restore stale draft");
        collection.Decks.Add(editable);
        Check(recovery.Reconcile(collection, out recoveredIndex, out recoveredDraft) == CnDeckRecoveryResult.Conflict && recoveredDraft == null, "duplicate deck identity does not restore draft");
        Reject(delegate { CnProtocol.ParseCardShow("{\"res_code\":0}\n{\"1\":[],\"3\":[{\"0\":1,\"1\":0,\"4\":[\"1\"],\"5\":[],\"6\":[],\"7\":[],\"8\":\"a\"}]}"); }, "non-integer deck slot");
        Reject(delegate { CnProtocol.ParseCardShow(cardsResponse.Replace("\"3\":[", "\"3\":null,\"unused\":[")); }, "missing deck array");
        string questResponse = "{\"res_code\":0}\n{\"9\":[{\"0\":23,\"4\":\"Boss\",\"10\":[{\"0\":99,\"4\":\"Hard\",\"5\":5,\"10\":1,\"26\":0}]}],\"10\":[],\"11\":[],\"12\":[]}";
        var quest = CnProtocol.ParseSoloQuests(questResponse);
        Check(quest.Count == 1 && quest[0].BossId == 99 && quest[0].BpCost == 5 && quest[0].Category == "普通", "quest identity, category and cost");
        Reject(delegate { CnProtocol.ParseSoloQuests(questResponse.Replace("\"12\":[]", "\"12\":null")); }, "missing quest category");
        string partnerResponse = "{\"res_code\":0}\n{\"arthurs\":[{\"arthur_type\":1,\"partners\":[{\"userid\":12,\"arthur_type\":1,\"name\":\"test\",\"lv\":10,\"rental_idx\":2}]}]}";
        Check(CnProtocol.ParseSoloPartners(partnerResponse)[0].UserId == 12, "partner identity");
        var draft = new CnSoloPartyDraft();
        draft.Add(CnProtocol.ParseSoloPartners(partnerResponse)[0]);
        Check(draft.Count == 1 && (long)draft.RequestPartners()[0]["userid"] == 12 && (int)draft.RequestPartners()[0]["deck_idx"] == 2, "partner selection request retains rental index");
        try { draft.Add(CnProtocol.ParseSoloPartners(partnerResponse)[0]); throw new Exception("duplicate partner accepted"); } catch (InvalidOperationException) { checks++; }
        draft.RemoveLast(); Check(draft.Count == 0, "remove last partner");
        Reject(delegate { CnProtocol.ParseSoloPartners(partnerResponse.Replace("\"rental_idx\":2", "\"rental_idx\":-1")); }, "negative partner deck index");
        Reject(delegate { CnProtocol.ParseSoloPartners(partnerResponse.Replace("\"arthur_type\":1,\"name\"", "\"arthur_type\":2,\"name\"")); }, "partner profession mismatch");
        var partners = new JArray(new JObject { { "userid", 1000001 }, { "arthur_type", 1 }, { "deck_idx", 0 } });
        string soloRequest = CnProtocol.CreateSoloBattleStartRequest(Session, 30010102, 3, 0, partners);
        Check((long)JObject.Parse(soloRequest.Substring(Session.Length))["partner_deck_selects"][0]["userid"] == 1000001, "solo partner selection");
        Reject(delegate { CnProtocol.CreateSoloBattleStartRequest(Session, 0, 3, 0, partners); }, "invalid boss");
        Reject(delegate { CnProtocol.CreateSoloBattleStartRequest(Session, 1, 3, 0, new JArray(new JObject { { "userid", 1 } })); }, "incomplete partner");
        string startResponse = "{\"res_code\":0}\n{\"seed\":-1,\"start_time\":2,\"end_turn\":20,\"battles\":[{\"enemy_partyid\":1,\"enemy_type\":0}],\"partner_deck\":[{\"deck\":[42]}]}";
        var started = CnProtocol.ParseSoloBattleStart(startResponse);
        Check(started.Seed == -1 && started.Battles.Count == 1 && (int)started.Wire["partner_deck"][0]["deck"][0] == 42, "start state retains full loadout");
        Check(started.EndTurn == 20, "solo start turn limit");
        Reject(delegate { CnProtocol.ParseSoloBattleStart(startResponse.Replace("\"end_turn\":20", "\"end_turn\":-1")); }, "negative turn limit");
        Reject(delegate { CnProtocol.ParseSoloBattleStart(startResponse.Replace("\"enemy_partyid\":1", "\"enemy_partyid\":0")); }, "invalid enemy party");
        Reject(delegate { CnProtocol.ParseSoloBattleStart(startResponse.Replace("\"battles\":[{\"enemy_partyid\":1,\"enemy_type\":0}]", "\"battles\":[]")); }, "empty battles");
        Reject(delegate { CnProtocol.ParseHome(homeResponse, 1338); }, "home user mismatch");
        Reject(delegate { CnProtocol.ParseHome("{\"res_code\":0}\n{\"user\":{\"userid\":1337,\"name\":\"name\"}}", 1337); }, "incomplete home response");
        Reject(delegate { CnProtocol.CreateSessionRequest("short", new JObject()); }, "short session");
        Reject(delegate { CnProtocol.CreateSessionRequest(Session + "\n", new JObject()); }, "session newline injection");
        Check(CnProtocol.ParseHealth("{\"state\":\"PASS\",\"battle_port\":26041}") == 26041, "health response");
        Reject(delegate { CnProtocol.ParseHealth("{\"state\":\"FAIL\",\"battle_port\":26041}"); }, "unready health");
        Reject(delegate { CnProtocol.ParseHealth("{\"state\":\"PASS\",\"battle_port\":0}"); }, "invalid battle port");

        CnEnvelope connect = CnProtocol.ParseEnvelope("{\"res_code\":0}\n{\"user\":{\"id\":1}}\n");
        Check((int)connect.Payload["user"]["id"] == 1 && connect.Popup == null, "two-segment Connect");
        CnConnectState existing = CnProtocol.ParseConnect("{\"res_code\":0}\n{\"is_user\":1,\"tutorial_flag\":134217727}");
        Check(existing.UserCreated && existing.TutorialFlag == 134217727, "existing character and tutorial state");
        CnConnectState fresh = CnProtocol.ParseConnect("{\"res_code\":0}\n{\"is_user\":0,\"tutorial_flag\":0}");
        Check(!fresh.UserCreated && fresh.TutorialFlag == 0, "new character state");
        Reject(delegate { CnProtocol.ParseConnect("{\"res_code\":0}\n{}"); }, "missing Connect state");
        Reject(delegate { CnProtocol.ParseConnect("{\"res_code\":0}\n{\"is_user\":2,\"tutorial_flag\":0}"); }, "invalid character state");
        Reject(delegate { CnProtocol.ParseConnect("{\"res_code\":0}\n{\"is_user\":1,\"tutorial_flag\":\"0\"}"); }, "invalid tutorial state");
        Reject(delegate { CnProtocol.ParseConnect("{\"res_code\":0}\n[]"); }, "Connect array payload");
        CnEnvelope three = CnProtocol.ParseEnvelope("\uFEFF{\"res_code\":0}\r\n[]\r\n{\"popup\":[]}\r\n");
        Check(three.Popup != null && three.Payload.Type == JTokenType.Array, "three-segment business envelope and CRLF/BOM");
        Reject(delegate { CnProtocol.ParseEnvelope("{\"res_code\":0}"); }, "missing payload");
        Reject(delegate { CnProtocol.ParseEnvelope("{}\n{}"); }, "missing result code");
        Reject(delegate { CnProtocol.ParseEnvelope("{\"res_code\":0}\nnull"); }, "null payload");
        Reject(delegate { CnProtocol.ParseEnvelope("{\"res_code\":0}\n{}\n{}\n{}"); }, "extra protocol segment");
        try { CnProtocol.ParseEnvelope("{\"res_code\":-3208,\"res_str\":\"session expired\"}\n{}\n{\"popup\":[]}"); throw new Exception("accepted expired session"); }
        catch (CnProtocolException error) { Check(error.Code == -3208 && error.Message == "session expired", "session expiry propagated"); }

        CnLogin login = CnProtocol.ParseLogin(LoginBody("http://127.0.0.1:26040").ToString(), server);
        Check(login.UserId == 1337 && login.SessionKey == Session, "login identity");
        Check(login.EnlargedCardUri(10002013) == null, "older login leaves enlarged images unavailable");
        JObject imageLogin = LoginBody("http://127.0.0.1:26040");
        imageLogin["res_img_url"] = "https://assets.example/image/abc123";
        CnLogin cdn = CnProtocol.ParseLogin(imageLogin.ToString(), server);
        Check(cdn.EnlargedCardUri(10002013).AbsoluteUri == "https://assets.example/image/abc123/chr51/chr51_10002013.png",
            "card image uses the versioned public CDN path");
        Check(cdn.EnlargedCardUri(0) == null && cdn.EnlargedCardUri(100000000) == null, "invalid large picture IDs");
        imageLogin["res_img_url"] = "http://127.0.0.1:26040/local/resources/image/dev/";
        Check(CnProtocol.ParseLogin(imageLogin.ToString(), server).EnlargedCardUri(10002014).AbsolutePath ==
            "/local/resources/image/dev/chr51/chr51_10002014.png", "same-origin local image publication");
        foreach (string invalid in new[] { "file:///tmp/pictures", "http://other.example/images", "https://a:b@other.example/img",
            "https://other.example/img?query=1", "https://other.example/img#fragment" })
        {
            imageLogin["res_img_url"] = invalid;
            Check(CnProtocol.ParseLogin(imageLogin.ToString(), server).EnlargedCardUri(10002013) == null, "invalid optional image root");
        }
        JObject badLogin = LoginBody("http://127.0.0.1:26040");
        badLogin["api_url"] = "http://other.example:26040/";
        Reject(delegate { CnProtocol.ParseLogin(badLogin.ToString(), server); }, "session forwarding to another origin");
        badLogin = LoginBody("http://127.0.0.1:26040"); badLogin["version_url"] = "file:///tmp/catalog";
        Reject(delegate { CnProtocol.ParseLogin(badLogin.ToString(), server); }, "non-HTTP content URL");
        badLogin = LoginBody("http://127.0.0.1:26040"); badLogin["sess_key"] = "short";
        Reject(delegate { CnProtocol.ParseLogin(badLogin.ToString(), server); }, "bad returned session");
    }

    private static void NetworkChecks(string origin)
    {
        ServerEndpoint endpoint = ServerEndpoint.Parse(origin);
        using (HttpClientHandler handler = new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        using (HttpClient client = new HttpClient(handler))
        {
            client.Timeout = TimeSpan.FromSeconds(10);
            string health = client.GetStringAsync(endpoint.Route("/healthz")).GetAwaiter().GetResult();
            Check(CnProtocol.ParseHealth(health) == 26041, "loopback health transport");
            string request = CnProtocol.CreateLogin("abcdef0123456789abcdef0123456789", CnProtocol.UnityVersion);
            using (HttpResponseMessage response = client.PostAsync(endpoint.Route("/local/client/login"), new StringContent(request, Encoding.UTF8, "application/json")).GetAwaiter().GetResult())
            {
                response.EnsureSuccessStatusCode();
                CnLogin login = CnProtocol.ParseLogin(response.Content.ReadAsStringAsync().GetAwaiter().GetResult(), endpoint);
                Check(login.UserId == 1337, "loopback login transport");
                string body = CnProtocol.CreateSessionRequest(login.SessionKey, new JObject());
                using (HttpResponseMessage connect = client.PostAsync(login.Api.Route("/Connect"), new StringContent(body, Encoding.UTF8, "application/json")).GetAwaiter().GetResult())
                {
                    connect.EnsureSuccessStatusCode();
                    CnConnectState state = CnProtocol.ParseConnect(connect.Content.ReadAsStringAsync().GetAwaiter().GetResult());
                    Check(!state.UserCreated && state.TutorialFlag == 0, "loopback new character state");
                }
                string create = CnProtocol.CreateUserRequest(login.SessionKey, "测试骑士", 3);
                using (HttpResponseMessage responseCreate = client.PostAsync(login.Api.Route("/UserCreate"), new StringContent(create, Encoding.UTF8, "application/json")).GetAwaiter().GetResult())
                {
                    responseCreate.EnsureSuccessStatusCode();
                    CnCreatedUser user = CnProtocol.ParseCreatedUser(responseCreate.Content.ReadAsStringAsync().GetAwaiter().GetResult(), login.UserId);
                    Check(user.Name == "测试骑士" && user.ArthurType == 3, "loopback character creation");
                }
                using (HttpResponseMessage reconnect = client.PostAsync(login.Api.Route("/Connect"), new StringContent(body, Encoding.UTF8, "application/json")).GetAwaiter().GetResult())
                {
                    reconnect.EnsureSuccessStatusCode();
                    Check(CnProtocol.ParseConnect(reconnect.Content.ReadAsStringAsync().GetAwaiter().GetResult()).UserCreated, "loopback created state after reconnect");
                }
                using (HttpResponseMessage home = client.PostAsync(login.Api.Route("/HomeShow"), new StringContent(CnProtocol.CreateSessionRequest(login.SessionKey, null), Encoding.UTF8, "application/json")).GetAwaiter().GetResult())
                {
                    home.EnsureSuccessStatusCode();
                    CnHomeState state = CnProtocol.ParseHome(home.Content.ReadAsStringAsync().GetAwaiter().GetResult(), login.UserId);
                    Check(state.Name == "测试骑士" && state.Ap == 15 && state.Gold == 123456, "loopback home user state");
                }
                using (HttpResponseMessage cards = client.PostAsync(login.Api.Route("/CardShow2"), new StringContent(CnProtocol.CreateSessionRequest(login.SessionKey, new JObject { { "0", 1 } }), Encoding.UTF8, "application/json")).GetAwaiter().GetResult())
                {
                    cards.EnsureSuccessStatusCode();
                    CnCardCollection state = CnProtocol.ParseCardShow(cards.Content.ReadAsStringAsync().GetAwaiter().GetResult());
                    Check(state.Decks.Count > 0 && state.Cards.Count > 0, "loopback cards and decks");
                }
                using (HttpResponseMessage quests = client.PostAsync(login.Api.Route("/TeamBattleSoloShow"), new StringContent(CnProtocol.CreateSessionRequest(login.SessionKey, new JObject { { "0", 3 } }), Encoding.UTF8, "application/json")).GetAwaiter().GetResult())
                {
                    quests.EnsureSuccessStatusCode();
                    Check(CnProtocol.ParseSoloQuests(quests.Content.ReadAsStringAsync().GetAwaiter().GetResult()).Count > 0, "loopback solo quests");
                }
                using (HttpResponseMessage partners = client.PostAsync(login.Api.Route("/TeamBattleSoloPartnerShow"), new StringContent(CnProtocol.CreateSessionRequest(login.SessionKey, new JObject { { "bossid", 30010102 } }), Encoding.UTF8, "application/json")).GetAwaiter().GetResult())
                {
                    partners.EnsureSuccessStatusCode();
                    Check(CnProtocol.ParseSoloPartners(partners.Content.ReadAsStringAsync().GetAwaiter().GetResult()).Count > 0, "loopback solo partners");
                }
            }
        }
    }

    // Check the original default option, supplied ceiling, same-account receipt and rejected balance states.
    private static void CardExpansionChecks()
    {
        const string header = "{\"res_code\":0}\n";
        var user = new JObject { ["userid"] = 11, ["card_num"] = 100, ["card_max"] = 100,
            ["card_extend_limit"] = 5, ["coin"] = 15, ["coin_free"] = 25 };
        var home = new CnHomeState { UserId = 11, CardCapacity = 100, CardCount = 100,
            Wire = new JObject { ["user"] = user } };
        Check(CnProtocol.TryQuoteCardExpansion(home, out long capacity, out long balance) &&
            capacity == 100 && balance == 40 && CnProtocol.CardExpansionAmount == 5 &&
            CnProtocol.CardExpansionPrice == 40, "original card expansion quote at exact balance");
        Check(CnProtocol.CreateCardExpansionRequest(Session) == Session + "{\"type\":2,\"param\":0}",
            "original capacity dialog sends CoinUse Card option zero");
        user["card_extend_limit"] = 4;
        Check(!CnProtocol.TryQuoteCardExpansion(home, out _, out _), "expansion unavailable beyond server ceiling");
        user.Remove("card_extend_limit");
        Check(!CnProtocol.TryQuoteCardExpansion(home, out _, out _), "unknown server ceiling does not enable a purchase");
        user["card_extend_limit"] = 5;

        var otherUser = new JObject { ["userid"] = 12, ["card_max"] = 105, ["card_num"] = 100, ["coin"] = 0, ["coin_free"] = 0 };
        var reply = new JObject { ["type"] = 2, ["user"] = otherUser };
        string Envelope() { return header + reply.ToString(Newtonsoft.Json.Formatting.None); }
        Reject(() => CnProtocol.ApplyCardExpansion(home, 100, Envelope()), "wrong account receipt");
        otherUser["userid"] = 11;
        otherUser["card_max"] = 104;
        Reject(() => CnProtocol.ApplyCardExpansion(home, 100, Envelope()), "insufficient increase receipt");
        Check(home.CardCapacity == 100 && (long)user["coin"] == 15 && (long)user["coin_free"] == 25,
            "rejected receipts leave capacity and wallet unchanged");
        otherUser["card_max"] = 105;
        Check(CnProtocol.ApplyCardExpansion(home, 100, Envelope()) == 105 && home.CardCapacity == 105 &&
            home.CardCount == 100 && (long)user["coin"] == 0 && (long)user["coin_free"] == 0 &&
            !home.MainQuestCapacityBlock().HasValue, "server receipt updates wallet and removes the full-card admission block");
        Check(!CnProtocol.TryQuoteCardExpansion(home, out _, out _), "updated capacity reaches the exact server ceiling");
    }

    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        try
        {
            UnitChecks();
            MainQuestChecks();
            CardExpansionChecks();
            string homeFixture = Environment.GetEnvironmentVariable("IOS_HOME_OBJECTIVE_FIXTURE");
            if (!String.IsNullOrEmpty(homeFixture))
            {
                HomeObjectiveChecks(homeFixture);
                MainQuestCapacityChecks(homeFixture);
            }
            if (args.Length == 1) NetworkChecks(args[0]);
            if (args.Length == 2)
            {
                NetworkChecks(args[0]);
                string actual = File.ReadAllText(args[1]);
                JObject actualUser = (JObject)CnProtocol.ParseEnvelope(actual).Payload["user"];
                CnHomeState actualHome = CnProtocol.ParseHome(actual, (long)actualUser["userid"]);
                Check(actualHome.Name == "测试骑士" && actualHome.ServerTime > 0, "actual isolated service home response");
                Check(actualHome.BackgroundId == 1 && actualHome.NaviType == 0 && (long)actualHome.Wire["background"] == 1, "isolated service home visual selection");
            }
            string projected = Environment.GetEnvironmentVariable("IOS_BONUS_PROJECTION_FIXTURE");
            if (!String.IsNullOrEmpty(projected))
            {
                string bonus = CnProtocol.ParseHome(File.ReadAllText(projected), 1337).BonusNotice;
                Check(bonus.Contains("编号 20") && bonus.Contains("编号 70") && !bonus.Contains("编号 10") && !bonus.Contains("编号 140"), "isolated actual service reward projections exclude previews");
            }
            string actualCards = Environment.GetEnvironmentVariable("IOS_CARD_TEST_FIXTURE");
            if (!String.IsNullOrEmpty(actualCards))
            {
                CnCardCollection actualCollection = CnProtocol.ParseCardShow(File.ReadAllText(actualCards));
                Check(actualCollection.Cards.Count == 10 && actualCollection.Decks.Count == 4 && actualCollection.Cards.ContainsKey(actualCollection.Decks[0].Cards[0]), "isolated service starter cards and decks");
                var choices = CnProtocol.SelectSoloDecks(actualCollection);
                Check(choices.Count == 4 && choices[2].ArthurType == 3 && choices[2].Index == 0, "isolated service own deck choices");
                // 此用例仅开放主控卡组的槽位，按当前编队规则验证无队友的出发请求。
                var playerOnlySlots = new JObject {
                    ["slot1_arthur_type"] = 3, ["slot2_arthur_type"] = -1,
                    ["slot3_arthur_type"] = -1, ["slot4_arthur_type"] = -1
                };
                var playerOnlyQuest = new CnQuest {
                    BossId = 99,
                    EntryRules = new CnSoloEntryRules(0, new JObject {
                        ["entry_limit"] = new JArray(playerOnlySlots)
                    })
                };
                string ownDeckBody = new CnSoloPartyDraft().CreateStartRequest(Session, playerOnlyQuest, 1337, choices[2]);
                JObject ownDeckRequest = JObject.Parse(ownDeckBody.Substring(Session.Length));
                Check((int)ownDeckRequest["deck_arthur_type"] == 3 && (int)ownDeckRequest["deck_arthur_type_idx"] == 0 && ((JArray)ownDeckRequest["partner_deck_selects"]).Count == 0, "own deck included in prepared start request");
                actualCollection.Decks.Add(actualCollection.Decks[2]);
                Reject(delegate { CnProtocol.SelectSoloDecks(actualCollection); }, "duplicate own deck identity");
                actualCollection.Decks.RemoveAt(actualCollection.Decks.Count - 1);
                string expectedPath = Environment.GetEnvironmentVariable("IOS_DECK_REQUEST_FIXTURE");
                if (!String.IsNullOrEmpty(expectedPath))
                {
                    CnDeck deck = actualCollection.Decks[0];
                    long[] draft = (long[])deck.Cards.Clone();
                    long temp = draft[1]; draft[1] = draft[2]; draft[2] = temp;
                    string body = CnProtocol.CreateDeckSetRequest(Session, deck, draft);
                    Check(JToken.DeepEquals(JObject.Parse(body.Substring(Session.Length)), JObject.Parse(File.ReadAllText(expectedPath))), "deck set request matches actual isolated service reorder");
                    Check(deck.Cards[1] != draft[1], "editing draft leaves server snapshot unchanged");
                    Reject(delegate { CnProtocol.CreateDeckSetRequest(Session, deck, new long[0]); }, "invalid draft slot count");
                }
            }
            string actualQuests = Environment.GetEnvironmentVariable("IOS_QUEST_TEST_FIXTURE");
            if (!String.IsNullOrEmpty(actualQuests))
            {
                var stages = CnProtocol.ParseSoloQuests(File.ReadAllText(actualQuests));
                Check(stages.Count > 0 && stages[0].BossId == 30020102 && stages[0].BpCost == 1, "isolated service tutorial quest");
            }
            string actualPartners = Environment.GetEnvironmentVariable("IOS_PARTNER_TEST_FIXTURE");
            if (!String.IsNullOrEmpty(actualPartners))
            {
                var candidates = CnProtocol.ParseSoloPartners(File.ReadAllText(actualPartners));
                Check(candidates.Count >= 4, "isolated service partner candidates");
                var actualDraft = new CnSoloPartyDraft();
                for (int i = 0; i < 3; i++) actualDraft.Add(candidates[i]);
                string body = CnProtocol.CreateSoloBattleStartRequest(Session, 30010102, 3, 0, actualDraft.RequestPartners());
                JArray selections = (JArray)JObject.Parse(body.Substring(Session.Length))["partner_deck_selects"];
                Check(selections.Count == 3 && (long)selections[0]["userid"] == candidates[0].UserId && (long)selections[2]["deck_idx"] == candidates[2].RentalIndex, "isolated candidates form start request");
                try { actualDraft.Add(candidates[3]); throw new Exception("fourth partner accepted"); } catch (InvalidOperationException) { checks++; }
                actualDraft.Clear(); Check(actualDraft.Count == 0, "clear party for new quest");
            }
            string actualStart = Environment.GetEnvironmentVariable("IOS_SOLO_START_FIXTURE");
            string actualStartRequest = Environment.GetEnvironmentVariable("IOS_SOLO_START_REQUEST_FIXTURE");
            if (!String.IsNullOrEmpty(actualStart) && !String.IsNullOrEmpty(actualStartRequest))
            {
                JObject expected = JObject.Parse(File.ReadAllText(actualStartRequest));
                string requestBody = CnProtocol.CreateSoloBattleStartRequest(Session, (long)expected["bossid"], (int)expected["deck_arthur_type"], (int)expected["deck_arthur_type_idx"], (JArray)expected["partner_deck_selects"]);
                Check(JToken.DeepEquals(expected, JObject.Parse(requestBody.Substring(Session.Length))), "solo request matches isolated service");
                var result = CnProtocol.ParseSoloBattleStart(File.ReadAllText(actualStart));
                Check(result.Battles.Count == 1 && (int)result.Battles[0]["enemy_partyid"] == 1 && ((JArray)result.Wire["partner_deck"]).Count == 3 && (int)result.Wire["hold_max"] == 6, "isolated service battle data retained");
                int[] nativeUser = CnProtocol.ProjectSoloPartnerUser(result,0);
                int[] expectedUser = {1000001,3298,3298,1276,1110,557,1,1,3,0,0,1,1,0,0,0,0,6};
                Check(String.Join(",",Array.ConvertAll(nativeUser, x => x.ToString())) == String.Join(",",Array.ConvertAll(expectedUser, x => x.ToString())), "isolated partner maps to native user layout");
                Reject(delegate { CnProtocol.ProjectSoloPartnerUser(result,-1); }, "invalid partner index");
                var broken = CnProtocol.ParseSoloBattleStart(File.ReadAllText(actualStart));
                broken.Wire["partner_deck"][0]["avatar"]["avatar_partsids"] = new JArray(1,2);
                Reject(delegate { CnProtocol.ProjectSoloPartnerUser(broken,0); }, "short avatar parts");
                byte[] normal = new byte[2436], bonus = new byte[2436];
                Buffer.BlockCopy(BitConverter.GetBytes(1001),0,normal,0,4);
                normal[2435]=17;bonus[2435]=23;
                int[] profile = {1,80,60,82,160,50,2,101,102,103,104,105,106,107,108};
                byte[] packed = CnProtocol.ProjectSoloPartnerCard(result,0,0,100,0,0,normal,bonus,profile);
                Check(packed.Length == 4960 && BitConverter.ToInt32(packed,0) == 10109028 && BitConverter.ToInt32(packed,4) == 500 && BitConverter.ToInt32(packed,8) == 60 && BitConverter.ToInt32(packed,12) == 100, "service card identity and parameters packed");
                Check(BitConverter.ToInt32(packed,16) == 100 && BitConverter.ToInt32(packed,28) == 1001 && packed[2463] == 17 && packed[4899] == 23 && BitConverter.ToInt32(packed,4900) == 1 && BitConverter.ToInt32(packed,4928) == 101 && BitConverter.ToInt32(packed,4956) == 108, "skills and complete profile use native layout");
                Reject(delegate { CnProtocol.ProjectSoloPartnerCard(result,0,0,100,0,0,null,bonus,profile); }, "missing master skill");
                Reject(delegate { CnProtocol.ProjectSoloPartnerCard(result,0,0,100,0,0,new byte[2436],new byte[2436],profile); }, "empty skill records");
                Reject(delegate { CnProtocol.ProjectSoloPartnerCard(result,0,0,100,0,0,normal,bonus,new int[8]); }, "incomplete card profile");
            }
            Console.WriteLine("PASS " + checks + " protocol checks");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error.ToString()); return 1; }
    }
}
