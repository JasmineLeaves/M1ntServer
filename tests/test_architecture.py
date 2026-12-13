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

    def test_player_packet_projection_is_implemented_in_send_layer(self):
        contract = (GAME_ROOT / "Player" / "IPlayerPacketProjection.cs").read_text(encoding="utf-8")
        implementation = ROOT / "GameServer" / "Server" / "Packet" / "Send" / "Player" / "PlayerPacketProjection.cs"
        self.assertIn("public interface IPlayerPacketProjection", contract)
        self.assertIn("class PlayerPacketProjection : IPlayerPacketProjection", implementation.read_text(encoding="utf-8"))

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