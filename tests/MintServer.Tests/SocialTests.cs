using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using MintServer.Database;
using MintServer.GameServer.Game.MintServer.Social;
using MintServer.Command.Command;
using MintServer.GameData.Catalogs;
using MintServer.GameData.Loaders;
using MintServer.Util;
using System.Buffers.Binary;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using MintServer.Configuration;
using MintServer.NteProtocol.ChatSdk;
using MintServer.WebServer.MintServer;

namespace MintServer.Tests;

internal static class SocialTests
{
    public static void Run()
    {
        var directory = Directory.CreateTempSubdirectory("mintserver-social-");
        var path = Path.Combine(directory.FullName, "test.sqlite3");
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !Directory.Exists(Path.Combine(root.FullName, "Resources"))) root = root.Parent;
        var assets = GameAssets.Load(TestAssets.Directory);
        var manager = new CommandManager();
        var sender = new ConsoleCommandSender(new Logger("CommandTests"));
        string ExecuteCommand(string command, MintServerDatabase? db) => manager.Execute(manager.Parse(command, sender), new(new(), assets, db, []));
        try
        {
            using (var database = new MintServerDatabase(path))
            {
                var social = new SocialService(database.Social);
                var created = ExecuteCommand("/ACCOUNT CREATE 'Alice A' 'CaSe 密码' @10001", database);
                Require(created.Contains("10001", StringComparison.Ordinal) && !created.Contains("CaSe", StringComparison.Ordinal), "Creation preserves password case and excludes it from command output");
                var bob = database.CreatePasswordAccount("Bob", "Bob-password", 10002);
                var carol = database.CreatePasswordAccount("Carol", "Carol-password", 10003);
                Require(database.FindAccount(10001)?.Identity == "ALICE A", "Account identity uses existing SSO normalization");
                Reject<ArgumentException>(() => database.CreatePasswordAccount("alice a", "replacement"));
                Reject<ArgumentException>(() => database.CreatePasswordAccount("New name", "replacement", 10001));
                Reject<ArgumentException>(() => database.CreatePasswordAccount("Oversized", new string('中', 82)));
                Reject<ArgumentException>(() => database.CreatePasswordAccount("Bad", "", 10004));
                Require(database.FindAccount(10004) == null && database.FindAccount(0) == null, "Invalid accounts and the virtual bot have no credentials");

                using (var authentication = new NativeAuthentication(Path.Combine(directory.FullName, "absent.json"), 0, database: database))
                {
                    database.CreatePasswordAccount("After startup", "Case-Sensitive", 10004);
                    using var rsa = RSA.Create();
                    rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(authentication.PublicKey), out _);
                    string Encrypt(string value) => Convert.ToBase64String(rsa.Encrypt(Encoding.UTF8.GetBytes(value), RSAEncryptionPadding.Pkcs1));
                    Require(authentication.TryPasswordLogin("alice a", Encrypt("CaSe 密码"), out var id, out var code) && id == 10001
                        && authentication.TryRedeemAuthorizationCode(id.ToString(), code, out var token)
                        && authentication.AuthorizesGameSdk(id.ToString(), token), "Console-created account completes password/code/SDK-token login");
                    Require(authentication.TryPasswordLogin("After startup", Encrypt("Case-Sensitive"), out _, out _)
                        && !authentication.TryPasswordLogin("After startup", Encrypt("case-sensitive"), out _, out _), "New accounts are visible to running authentication without restart");
                }

                Require(social.Snapshot(10001).Friends.Single() == SocialService.Gm
                    && social.Snapshot(bob).Friends.Single() == SocialService.Gm, "Every account has the virtual GM friend");
                Require(SocialService.Gm.AvatarId == PlayerData.DefaultAvatarId && PlayerData.DefaultAvatarId == "1019",
                    "New accounts and the virtual GM use Mint's avatar");
                Require(database.Social.Profile(10001).AvatarId == PlayerData.DefaultAvatarId,
                    "An account without a saved player profile uses Mint's avatar in social profiles");
                Reject<ArgumentException>(() => social.ChangeRelationship(10001, 0, "remove"));
                Reject<ArgumentException>(() => social.ChangeRelationship(10001, 10001, "request"));
                Reject<ArgumentException>(() => social.ChangeRelationship(10001, 99999, "request"));
                Reject<ArgumentException>(() => social.Send(10001, bob, "not friends"));
                social.ChangeRelationship(10001, bob, "request");
                social.ChangeRelationship(10001, bob, "request");
                Require(social.Snapshot(bob).Requests.Single().Id == 10001, "Duplicate requests are idempotent and owned by the recipient");
                Reject<ArgumentException>(() => social.ChangeRelationship(carol, 10001, "accept"));
                social.ChangeRelationship(bob, 10001, "accept");
                Require(social.Snapshot(10001).Friends.Any(friend => friend.Id == bob)
                    && social.Snapshot(bob).Friends.Any(friend => friend.Id == 10001)
                    && social.Snapshot(bob).Requests.Count == 0, "Accepting creates both friend links and consumes the request");

                var sent = social.Send(10001, bob, "你好 Bob '); DROP TABLE accounts; --");
                var response = social.Send(bob, 10001, "Hello Alice");
                Require(sent.Count == 1 && response[0].Id > sent[0].Id
                    && social.History(bob, 10001).Count == 2
                    && social.History(carol, 10001).Count == 0, "Private Unicode messages persist and are scoped to the two participants");
                Require(social.History(10001, bob, response[0].Id).Single().Id == sent[0].Id, "History cursors page without repeating newer messages");
                Reject<ArgumentException>(() => social.Send(10001, bob, "\u001b[31m"));
                Reject<ArgumentException>(() => social.Send(10001, bob, new string('x', 501)));
                Reject<ArgumentException>(() => social.History(10001, bob, limit: 101));
                Reject<ArgumentException>(() => social.Send(10001, 10001, "self"));

                var gm = social.Send(10001, 0, "/help");
                Require(gm.Count == 2 && gm[0].SenderId == 10001 && gm[1].SenderId == 0
                    && gm[1].RecipientId == 10001 && social.History(bob, 0).Count == 0, "GM replies belong only to the sender's private conversation");
                social.Send(10001, 0, "/account create Intruder new-password");
                Require(database.FindAccount("sso", "INTRUDER") == null, "Bot text cannot execute privileged account creation");

                social.ChangeRelationship(bob, 10001, "block");
                Require(social.Snapshot(bob).Blocked.Single().Id == 10001
                    && social.Snapshot(10001).Friends.Count == 1, "Blocking removes both friendship directions");
                Reject<ArgumentException>(() => social.Send(10001, bob, "blocked"));
                Reject<ArgumentException>(() => social.Send(bob, 10001, "blocked too"));
                Reject<ArgumentException>(() => social.ChangeRelationship(10001, bob, "request"));
                social.ChangeRelationship(bob, 10001, "unblock");
                Reject<ArgumentException>(() => social.Send(10001, bob, "still not friends"));
                Require(social.History(bob, 10001).Count == 2, "Unblocking does not restore friendship or erase prior history");
                VerifyFriendCommandResults(command => ExecuteCommand(command, database), social, 10001, bob);

                using var connection = Open(path);
                Execute(connection, "CREATE TRIGGER reject_bot BEFORE INSERT ON social_messages WHEN NEW.sender_id IS NULL BEGIN SELECT RAISE(ABORT,'test failure'); END");
                var before = social.History(carol, 0).Count;
                Reject<SqliteException>(() => social.Send(carol, 0, "/help"));
                Require(social.History(carol, 0).Count == before, "A failed bot reply rolls back the incoming message too");
                Execute(connection, "DROP TRIGGER reject_bot");
                social.ChangeRelationship(10001, carol, "request");
                Execute(connection, "CREATE TRIGGER reject_reverse BEFORE INSERT ON social_friends WHEN NEW.owner_id=10003 BEGIN SELECT RAISE(ABORT,'test failure'); END");
                Reject<SqliteException>(() => social.ChangeRelationship(carol, 10001, "accept"));
                Require(social.Snapshot(carol).Friends.Count == 1 && social.Snapshot(carol).Requests.Count == 1
                    && social.Snapshot(10001).Friends.Count == 1, "A failed friendship transaction preserves the request and has no one-sided link");
                Execute(connection, "DROP TRIGGER reject_reverse");
                social.ChangeRelationship(carol, 10001, "reject");
                Require(social.Snapshot(carol).Requests.Count == 0, "Reject consumes only the incoming request");
                Require(ServerConsole.ContainsPassword(" /AcCoUnT create Alice Secret")
                    && manager.Parse("/chat send gm '中文 空格' @10001", sender).Arguments[1] == "中文 空格", "Sensitive commands bypass history and quoted Unicode arguments survive parsing");
                Reject<ArgumentException>(() => manager.Parse("account create 'unfinished", sender));
                Reject<InvalidOperationException>(() => ExecuteCommand("/friend list @10001", null));
                Require(ExecuteCommand("/friend list @10001", database).Contains("GM", StringComparison.Ordinal), "Administrator friend list exposes the default bot");
            }

            using (var reopened = new MintServerDatabase(path))
            {
                var social = new SocialService(reopened.Social);
                Require(social.History(10001, 10002).Count == 2 && social.History(10001, 0).Count == 4
                    && social.Snapshot(10001).Friends.Single().IsBot, "Private conversations and the default GM survive server restart");
            }
            using (var connection = Open(path))
            {
                Execute(connection, "DROP TABLE social_friends; DROP TABLE social_requests; DROP TABLE social_blocks; DROP TABLE social_messages; PRAGMA user_version=1;");
            }
            using (var migrated = new MintServerDatabase(path))
            using (var connection = Open(path))
            {
                Require(migrated.FindAccount(10001)?.Identity == "ALICE A" && migrated.Social.Snapshot(10001).Friends.Count == 0,
                    "Schema-1 migration preserves existing accounts and initializes empty social tables");
                using var command = connection.CreateCommand();
                command.CommandText = "PRAGMA user_version";
                Require(Convert.ToInt32(command.ExecuteScalar()) == 2, "Schema migration reaches version 2");
            }
            VerifyChatSdkServer(directory.FullName);
            Console.WriteLine("PASS: social persistence, GM commands, account login, ChatSDK server and schema migration");
        }
        finally { directory.Delete(true); }
    }

    private static void VerifyFriendCommandResults(Func<string, string> execute, SocialService social, long alice, long bob)
    {
        string Friend(string action, long owner, long target) => execute($"/friend {action} {target} @{owner}");

        Friend("request", alice, bob);
        Require(Friend("reject", alice, bob) == "No incoming friend request from that account."
            && social.Snapshot(bob).Requests.Single().Id == alice, "Reject reports no change and preserves the outgoing request");
        Require(Friend("reject", bob, alice) == "Incoming friend request removed."
            && Friend("reject", bob, alice) == "No incoming friend request from that account.", "Reject reports success only when it consumes an incoming request");

        Friend("request", alice, bob);
        Friend("request", bob, alice);
        Require(Friend("remove", alice, bob) == "Pending friend requests removed."
            && social.Snapshot(alice).Requests.Count == 0 && social.Snapshot(bob).Requests.Count == 0
            && Friend("remove", alice, bob) == "No friendship or pending request with that account.", "Remove reports pending requests separately and clears both directions");

        Friend("block", bob, alice);
        Require(Friend("unblock", alice, bob) == "No matching entry in your block list.", "Unblock reports no change when the other account owns the block");
        Friend("block", alice, bob);
        Require(Friend("unblock", alice, bob) == "Account removed from your block list."
            && social.Snapshot(alice).Blocked.Count == 0 && social.Snapshot(bob).Blocked.Single().Id == alice, "Unblock only removes the caller's block");
        Reject<ArgumentException>(() => Friend("request", alice, bob));
        Reject<ArgumentException>(() => Friend("request", bob, alice));
        Reject<ArgumentException>(() => social.Send(alice, bob, "blocked"));
        Reject<ArgumentException>(() => social.Send(bob, alice, "blocked"));

        Friend("unblock", bob, alice);
        Friend("request", alice, bob);
        Friend("accept", bob, alice);
        Require(Friend("remove", alice, bob) == "Friend removed." && social.Snapshot(alice).Friends.Single().IsBot
            && social.Snapshot(bob).Friends.Single().IsBot && social.History(bob, alice).Count == 2,
            "Removing a friendship clears both links and preserves the private conversation");
    }

    private static void VerifyChatSdkServer(string rootDir)
    {
        var user = new PwimUser("10001", "tok", 100, 0, 3, "pc-1", 1, "req-1", "1.5.14", "sub", 2);
        var decodedUser = PwimProto.DecodeUser(PwimProto.EncodeUser(user));
        Require(decodedUser.Uid == "10001" && decodedUser.Token == "tok" && decodedUser.AppVersion == "1.5.14",
            "PwimProto User round-trips cleanly");
        var frame = PwimProto.EncodeFrame(PwimCmd.Login, PwimProto.EncodeUser(user));
        var (cmd, body) = PwimProto.DecodeFrameBody(frame.AsSpan(4));
        Require(cmd == PwimCmd.Login && PwimProto.DecodeUser(body).Uid == "10001",
            "PwimProto Modbus-CRC16 frame round-trips cleanly");

        static int FreePort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            var p = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return p;
        }
        static (PwimCmd Cmd, byte[] Payload) ReadFrame(NetworkStream stream)
        {
            var lenBuf = new byte[4];
            stream.ReadExactly(lenBuf);
            var len = BinaryPrimitives.ReadInt32BigEndian(lenBuf);
            var buf = new byte[len];
            stream.ReadExactly(buf);
            return PwimProto.DecodeFrameBody(buf);
        }

        var tcpPort = FreePort();
        var httpPort = FreePort();
        var dbPath = Path.Combine(rootDir, "chatsdk.sqlite3");
        using var db = new MintServerDatabase(dbPath);
        var aliceId = db.CreatePasswordAccount("ChatAlice", "chat-pass", 10001);
        var config = new MintServerConfiguration
        {
            ChatSdkEnabled = true,
            ChatSdkAddress = $"127.0.0.1:{tcpPort}",
            ChatSdkHttpAddress = $"127.0.0.1:{httpPort}",
            DatabaseEnabled = true,
            DatabasePath = dbPath
        };
        using var chatServer = new ChatSdkServer(config, database: db);
        chatServer.Start();

        using var http = new HttpClient();
        var routeJson = http.GetStringAsync($"http://127.0.0.1:{httpPort}/user/rest/route").GetAwaiter().GetResult();
        using (var doc = JsonDocument.Parse(routeJson))
        {
            var data = doc.RootElement.GetProperty("data");
            Require(doc.RootElement.GetProperty("code").GetInt32() == 0 && data.GetProperty("port").GetInt32() == tcpPort,
                "ChatSDK /user/rest/route returns local TCP port");
        }

        using var tcp = new TcpClient();
        tcp.Connect(IPAddress.Loopback, tcpPort);
        using var stream = tcp.GetStream();
        stream.Write(PwimProto.EncodeFrame(PwimCmd.Login, PwimProto.EncodeUser(new PwimUser(aliceId.ToString(), "", 1, 0, 3, "dev-1"))));
        var (loginCmd, loginPayload) = ReadFrame(stream);
        var loginAck = PwimProto.DecodeAck(loginPayload);
        Require(loginCmd == PwimCmd.Ack && loginAck.Type == PwimAckType.LoginAck && loginAck.StateCode == PwimAckCode.Success
            && !string.IsNullOrEmpty(loginAck.UserAck?.SessionKey), "ChatSDK TCP Login returns LoginAck with sessionKey");

        stream.Write(PwimProto.EncodeFrame(PwimCmd.Msg, PwimProto.EncodeImMessage(
            new PwimImMessage(1, aliceId.ToString(), "0", "dev-1", PwimMessageType.Chat, PwimSubType.Text, Content: "/help", RequestId: "r1"))));
        var (ackCmd, ackPayload) = ReadFrame(stream);
        var msgAck = PwimProto.DecodeAck(ackPayload);
        Require(ackCmd == PwimCmd.Ack && msgAck.Type == PwimAckType.SendMsgAck && msgAck.MessageAck?.Count == 1,
            "ChatSDK TCP Msg returns SendMsgAck");

        var (pushCmd, pushPayload) = ReadFrame(stream);
        var pushList = PwimProto.DecodeMessageList(pushPayload);
        Require(pushCmd == PwimCmd.Msg && pushList.Messages?.Count == 1 && pushList.Messages[0].From == "0"
            && pushList.Messages[0].Content.Contains("MintServer GM", StringComparison.Ordinal),
            "ChatSDK pushes real-time GM auto-reply over TCP");

        var histJson = http.GetStringAsync($"http://127.0.0.1:{httpPort}/msg/rest/historymsgs?uid={aliceId}&targetId=0&limit=10").GetAwaiter().GetResult();
        using (var doc = JsonDocument.Parse(histJson))
        {
            Require(doc.RootElement.GetProperty("data").GetArrayLength() == 2,
                "ChatSDK /msg/rest/historymsgs returns persisted GM conversation");
        }
    }

    private static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }
}
