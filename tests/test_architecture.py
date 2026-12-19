import re
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
GAME_ROOT = ROOT / "GameServer" / "Game" / "MintServer"


class ArchitectureTests(unittest.TestCase):
    def test_gameplay_does_not_depend_on_host_or_send_implementation(self):
        forbidden = (
            "MintServer.GameServer.Server.Packet.Send",
            "MintServer.WebServer",
            "MintServer.Program",
            "MintServer.Command",
        )
        violations = []
        for path in sorted(GAME_ROOT.rglob("*.cs")):
            for line_number, line in enumerate(path.read_text(encoding="utf-8-sig").splitlines(), 1):
                if not line.lstrip().startswith("using "):
                    continue
                if any(namespace in line for namespace in forbidden):
                    violations.append(f"{path.relative_to(ROOT)}:{line_number}: {line.strip()}")
        self.assertEqual([], violations, "Forbidden gameplay dependencies:\n" + "\n".join(violations))

    def test_domain_event_contracts_do_not_depend_on_replication_or_transport(self):
        root = GAME_ROOT / "Domain"
        forbidden = ("MintServer.GameServer.Server", "MintServer.NteProtocol", "BitBuffer",
                     "ActorChannel", "MintServerConnection")
        violations = []
        for path in sorted(root.rglob("*.cs")):
            for line_number, line in enumerate(path.read_text(encoding="utf-8-sig").splitlines(), 1):
                if any(name in line for name in forbidden):
                    violations.append(f"{path.relative_to(ROOT)}:{line_number}: {line.strip()}")
        self.assertEqual([], violations, "Domain event contracts depend on transport:\n" + "\n".join(violations))

    def test_player_packet_projection_is_implemented_in_send_layer(self):
        contract = (GAME_ROOT / "Player" / "IPlayerPacketProjection.cs").read_text(encoding="utf-8")
        implementation = ROOT / "GameServer" / "Server" / "Packet" / "Send" / "Player" / "PlayerPacketProjection.cs"
        self.assertIn("public interface IPlayerPacketProjection", contract)
        self.assertIn("class PlayerPacketProjection : IPlayerPacketProjection", implementation.read_text(encoding="utf-8"))

    def test_send_layer_does_not_depend_on_receive_handlers(self):
        send_root = ROOT / "GameServer" / "Server" / "Packet" / "Send"
        violations = []
        for path in sorted(send_root.rglob("*.cs")):
            for line_number, line in enumerate(path.read_text(encoding="utf-8-sig").splitlines(), 1):
                if "Packet.Recv" in line or "Recv." in line:
                    violations.append(f"{path.relative_to(ROOT)}:{line_number}: {line.strip()}")
        self.assertEqual([], violations, "Send layer depends on Recv layer:\n" + "\n".join(violations))

    def test_rpc_dispatch_uses_attribute_routes_and_shared_guard(self):
        recv_root = ROOT / "GameServer" / "Server" / "Packet" / "Recv"
        dispatcher = (recv_root / "RpcDispatcher.cs").read_text(encoding="utf-8-sig")
        routes = (recv_root / "RpcRoutes.cs").read_text(encoding="utf-8-sig")
        guard = (recv_root / "RpcGuard.cs").read_text(encoding="utf-8-sig")
        self.assertIn("RpcHandlerRegistry.Create(typeof(RpcRoutes))", dispatcher)
        self.assertNotIn("switch (rpc)", dispatcher)
        self.assertIn("[RpcHandler(", routes)
        self.assertIn("OwnsPlayerState", guard)
        self.assertIn("RpcGuard.Dispatch", dispatcher)
        self.assertIn("RpcDispatcher.ValidateRoutes()", (ROOT / "GameServer" / "Server" / "MintServer" / "MintServerUdpServer.cs").read_text(encoding="utf-8-sig"))
    def test_application_assemblies_do_not_depend_on_sqlite_database_concrete_type(self):
        roots = (
            ROOT / "GameServer",
            ROOT / "WebServer",
            ROOT / "Command",
        )
        violations = []
        for root in roots:
            for path in sorted(root.rglob("*.cs")):
                for line_number, line in enumerate(path.read_text(encoding="utf-8-sig").splitlines(), 1):
                    if "MintServerDatabase" in line:
                        violations.append(f"{path.relative_to(ROOT)}:{line_number}: {line.strip()}")
        self.assertEqual([], violations, "Application code depends on concrete SQLite implementation:\n" + "\n".join(violations))

    def test_game_data_is_independent_of_application_assemblies(self):
        root = ROOT / "GameData"
        forbidden = ("MintServer.GameServer", "MintServer.WebServer", "MintServer.Program",
                     "MintServer.Command")
        violations = []
        for path in sorted(root.rglob("*.cs")):
            for line_number, line in enumerate(path.read_text(encoding="utf-8-sig").splitlines(), 1):
                if any(name in line for name in forbidden):
                    violations.append(f"{path.relative_to(ROOT)}:{line_number}: {line.strip()}")
        self.assertEqual([], violations, "GameData references an application assembly:\n" + "\n".join(violations))
        project = (root / "GameData.csproj").read_text(encoding="utf-8-sig")
        self.assertIn("MintServerGameData", project)
        self.assertNotIn("GameServer.csproj", project)
        project_references = set(re.findall(r'<ProjectReference Include="([^"]+)"', project))
        self.assertEqual({r"..\Common\Common.csproj", r"..\NteProtocol\NteProtocol.csproj"}, project_references)
        catalog_violations = []
        for path in sorted((root / "Catalogs").rglob("*.cs")):
            source = path.read_text(encoding="utf-8-sig")
            if "MintServer.GameData.Loaders" in source or "GameAssets." in source:
                catalog_violations.append(str(path.relative_to(ROOT)))
        self.assertEqual([], catalog_violations,
                         "Catalogs must not depend on the GameAssets loader:\n" + "\n".join(catalog_violations))
    def test_application_consumers_use_store_ports(self):
        persistence = (GAME_ROOT / "State" / "PlayerPersistence.cs").read_text(encoding="utf-8")
        native_auth = (ROOT / "WebServer" / "MintServer" / "NativeAuthentication.cs").read_text(encoding="utf-8")
        native_phone = (ROOT / "WebServer" / "MintServer" / "NativePhoneAccounts.cs").read_text(encoding="utf-8")
        native_sdk = (ROOT / "WebServer" / "MintServer" / "NativeSdkCredentials.cs").read_text(encoding="utf-8")
        self.assertRegex(persistence, r"PlayerPersistence\(IPlayerStore\s+database")
        self.assertRegex(native_auth, r"IAuthenticationStore\?\s+database\s*=\s*null")
        self.assertRegex(native_phone, r"IAccountStore\?\s+database\s*=\s*null")
        self.assertRegex(native_sdk, r"ISdkCredentialStore\?\s+database\s*=\s*null")
if __name__ == "__main__":
    unittest.main()
