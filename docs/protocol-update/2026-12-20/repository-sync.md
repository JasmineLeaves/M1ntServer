# 2026-12-20 repository synchronization

## Scope

Synchronize the existing 1.6.5 development changes into the public server repository:

- Captured gameplay RPC bindings, PlayerState properties, character/TPS layouts, and attribute replication.
- Durable formation flags and camp plan names; world-level requests and item-grant commands.
- Combat effects, cooldown/resource options, cultivation costs and supported awakening rewards.
- Friend/UserCache archives, social projection, GM identity handling, and default ChatSDK startup.
- Corresponding generators, evidence, tests, and feature documentation.

The public repository retains its README/resource installation instructions, GPL license, build/test project differences, ignore rules, and existing bundled patch DLLs. Resources remain in the separate NTE-Resources repository; this synchronization does not update that third repository. The development repository also includes its existing WorldEntities.json update.

The synchronization additionally updates the loopback harness to allocate temporary ChatSDK TCP/HTTP ports and check their release, accounts for ChatSDK in startup logs, and verifies gold in the bounded reconnect inventory batch. Runtime configuration files, player databases, workflows, installed game files, and running game clients are outside this change.

## Validation performed

Run in both server repositories:

- `dotnet build MintServer.sln -c Debug --no-restore`: passed, zero warnings/errors. The public repository also ran `dotnet restore MintServer.sln`.
- `python -m unittest discover -s tests -p "test_*.py" -v`: 115 tests passed in each repository; repeated after the harness edits, also passed.
- `python tools/generate_mintserver_layouts.py --check`: passed.
- `python tools/generate_nte_profile.py --check`: passed.
- `python tools/generate_nte_1514_profile.py --check`: passed.
- `python tools/generate_nte_165_profile.py --check`: passed (167 direct RPC bindings, 620 fields).
- `python tools/generate_nte_165_replication.py --check`: passed (24 class caches, 25 layouts, 396 attribute leaves; two derived component layouts).
- `python tools/nte_165_gameplay.py --check`: passed (41/71 requested RPCs have direct cache indices).
- `git diff --cached --check`: passed.

Development repository only:

- `dotnet run --project tests/MintServer.Tests/MintServer.Tests.csproj --no-build`: passed on retry (exit code 0). The initial run stopped at the reconnect inventory assertion in MailTests; after updating the expected gold notification, all suites completed successfully.
- `Program/bin/Debug/net10.0/MintServer.exe --check-profile`: passed; no listeners started.
- `python tools/verify_mintserver.py`: 18 checks passed after updating the startup expectation for default ChatSDK.
- `python tools/verify_current_client.py`: 13 checks passed.
- `python tools/verify_client_version.py`: 8 checks passed.
- `python tools/verify_native_login.py`: 13 checks passed.
- `python tools/verify_phone_login.py`: 10 checks passed.
- `python tools/verify_mintserver_proxy.py`: 14 checks passed on retry; the initial run timed out on a missing-path request.
- `python tools/verify_character_actions.py`: 30 checks passed.
- `python tools/verify_combat_practice.py`: 11 checks passed.
- `python tools/verify_social.py`: 14 checks passed.

The public repository has no local Resources directory. Its full C# suite and resource-dependent loopback scripts were not run independently; the shared implementations were exercised in the development repository.

## Unresolved checks and acceptance limits

- In both repositories, `python tools/verify_mintserver_protocols.py` fails with `GameSDK message IDs differ from reference`: the pinned legacy baseline excludes the added GameSDK 1110/1112 messages. The baseline/checker was not relaxed for this synchronization.
- `python tools/verify_entry_165.py` initially returned no Challenge before the helper timeout. On retry, authentication, UDP entry, ability specs, and possession passed, but the inventory assertion requiring exactly 27 owned characters failed. The remainder of that script is not verified.
- `python tools/verify_character_cultivation_loopback.py` fails with `KeyError: 4` because the expected actor channel was absent. The failure remains unresolved.
- `python tools/generate_nte_165_character_replication.py --sdk G:/EbonCore-Dumper/out/sdk/CppSDK --check` cannot reproduce the import: the available external SDK metadata lacks `/Script/HTGame.HTPlayerCharacter` ClassNetCache. Checked-in evidence/generator checks above pass; this does not substitute for the missing original source snapshot.
- `python tools/generate_character_appearances.py --source Resources/data/_offline_pak/DataTable/Character/Appearance --check` reports that the saved appearance tables differ from the checked-in catalog. No catalog was regenerated from this mismatched input.
- These checks do not establish live game client acceptance. Formation UI, camp plans, world level, combat/cultivation, inventory/currency, and friend/chat UI interactions still require acceptance against the target client. Unsupported RPCs and serializers remain rejected; `packet_verified=false` and derived-layout markers are retained.
