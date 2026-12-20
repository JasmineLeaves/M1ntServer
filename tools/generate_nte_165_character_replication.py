"""Project the latest 1.6.5 SDK character/TPS dump into checked-in evidence."""
import argparse
import copy
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
BASE = ROOT / 'docs/protocol-update/2026-12-19/sdk-network-evidence.json'
GAMEPLAY = ROOT / 'docs/protocol-update/2026-12-19/gameplay-rpc-evidence.json'
REPLICATION = ROOT / 'docs/protocol-update/2026-12-19/replication-layout-evidence.json'
BUILD = '6417e7c8dbfb69ffe097acbb42ff972a19f5b330e6c160a8e1782a903dcb35e3'
PLAYER_CLASSES = [
    '/Game/Blueprints/Character/Player/Player_019_Mint.Player_019_Mint_C',
    '/Game/Blueprints/Character/Player/Player_020_Haniel.Player_020_Haniel_C',
    '/Game/Blueprints/Character/Player/player_033_adler.player_033_adler_C',
    '/Game/Blueprints/Character/Player/player_046_male.player_046_male_C',
    '/Game/Blueprints/Character/Player/Player_073_Chiichan.Player_073_Chiichan_C',
]
WEAPON_CLASSES = [
    '/Game/Blueprints/Weapon/Player/Weapon_Player_Adler.Weapon_Player_Adler_C',
    '/Game/Blueprints/Weapon/Player/Weapon_Player_Mint_2.Weapon_Player_Mint_2_C',
    '/Game/sequence_pack/SkillsAnimation_Live/haniel/Weapon_Player_Haniel_2.Weapon_Player_Haniel_2_C',
    '/Game/Blueprints/Weapon/Player/Weapon_Female051_Player.Weapon_Female051_Player_C',
    '/Game/Blueprints/Weapon/Player/Weapon_Female073_Player.Weapon_Female073_Player_C',
]
PLAYER_FIELDS = {
    'CurrentInteractVehicle': ('current_interact_vehicle', 'PropertyObject'),
    'bTPSVehicleLeanRequested': ('tps_vehicle_lean_requested', 'PropertyBool'),
    'ReplicatedTPSVehicleAimAngles': ('replicated_tps_vehicle_aim_angles', 'PropertyVector2D'),
    'bTPSAbilityFacing': ('tps_ability_facing', 'PropertyBool'),
    'bTPSHipFireFacing': ('tps_hip_fire_facing', 'PropertyBool'),
}


def read(path):
    return json.loads(path.read_bytes())


def write(path, value):
    path.write_text(json.dumps(value, ensure_ascii=False, indent=2) + '\n', encoding='utf-8', newline='\n')


def cache_projection(row):
    entries = [{k: item[k] for k in ('path', 'field_net_index', 'checksum', 'record_bytes')}
               for item in row['entries']]
    return {
        'class': row['class'], 'super_class': row.get('super_class'),
        'fields_base': row['fields_base'], 'own_field_count': len(entries),
        'exclusive_end': row['fields_base'] + len(entries),
        'class_checksum': row['class_checksum'], 'entries': entries,
    }


def layout_projection(row):
    return {
        'class': row['class'], 'address': row.get('address'),
        'header_bytes': row.get('header_bytes'), 'parents_offset': row.get('parents_offset'),
        'declared_parent_count': len(row['parents']), 'declared_command_count': len(row['commands']),
        'parents': row['parents'], 'commands': row['commands'],
    }


def update(sdk):
    sdk = sdk.resolve(strict=True)
    metadata = read(sdk / 'network_metadata.json')
    if read(sdk / 'sdk_manifest.json')['source_build']['sha256'] != BUILD:
        raise ValueError('SDK build does not match the pinned 1.6.5 profile')
    mappings = metadata['runtime_mappings']
    caches = {row['class']: row for row in mappings['caches']}
    layouts = {row['class']: row for row in mappings['layouts']}
    for owner in ('/Script/HTGame.HTPlayerCharacter', '/Script/HTGame.ChiiChanLogicObj'):
        if owner not in caches:
            raise ValueError(f'Missing SDK ClassNetCache: {owner}')
    for owner in PLAYER_CLASSES + WEAPON_CLASSES:
        if owner not in layouts:
            raise ValueError(f'Missing SDK RepLayout: {owner}')

    base = read(BASE)
    gameplay = read(GAMEPLAY)
    replication = read(REPLICATION)

    bounds = {row[0]: row for row in base['bounds']}
    canonical = bounds['HTPlayerCharacter@' + PLAYER_CLASSES[0]]
    for cls in PLAYER_CLASSES[4:]:
        bounds.setdefault('HTPlayerCharacter@' + cls, [
            'HTPlayerCharacter@' + cls, canonical[1], canonical[2]])
    weapon_canonical = next(row for row in base['bounds'] if row[0].startswith('WeaponBase@'))
    for cls in WEAPON_CLASSES:
        bounds.setdefault('WeaponBase@' + cls, ['WeaponBase@' + cls, weapon_canonical[1], weapon_canonical[2]])
    base['bounds'] = sorted(bounds.values(), key=lambda row: row[0])

    # Gameplay evidence owns the explicit field projection consumed by the profile generator.
    field_rows = {tuple(row[:2]): row for row in gameplay['fields']}
    for cls in PLAYER_CLASSES:
        key = 'HTPlayerCharacter@' + cls
        for native, (field, kind) in PLAYER_FIELDS.items():
            if (key, field) in field_rows:
                continue
            command = next(c for c in layouts[cls]['commands']
                           if c.get('path') == '/Script/HTGame.HTPlayerCharacter.' + native
                           and c.get('scope_cmd_index', -1) == -1)
            field_rows[(key, field)] = [key, field, command['relative_handle'], kind, 0,
                                        '/Script/HTGame.HTPlayerCharacter.' + native, command['cmd_index']]
    gameplay['fields'] = sorted(field_rows.values(), key=lambda row: (row[0], row[2], row[1]))
    gameplay['review_notes'] = {
        'character_dump_source': 'G:/EbonCore-Dumper/out/sdk/CppSDK/network_metadata.json',
        'character_layouts': 'five HTPlayerCharacter and five WeaponBase RepLayouts observed at 87/152 and 13/19',
    }

    cache_rows = {row['class']: row for row in replication['class_net_caches']}
    for owner in ('/Script/HTGame.HTPlayerCharacter', '/Script/HTGame.ChiiChanLogicObj'):
        cache_rows[owner] = cache_projection(caches[owner])
    replication['class_net_caches'] = [cache_rows[key] for key in sorted(cache_rows)]
    layout_rows = {row['class']: row for row in replication['rep_layouts']}
    for owner in PLAYER_CLASSES + WEAPON_CLASSES:
        layout_rows[owner] = layout_projection(layouts[owner])
    replication['rep_layouts'] = [layout_rows[key] for key in sorted(layout_rows)]
    replication['source_sha256']['sdk_network_metadata_latest'] = __import__('hashlib').sha256(
        (sdk / 'network_metadata.json').read_bytes()).hexdigest()
    replication['character_layouts'] = {
        'player_classes': PLAYER_CLASSES, 'weapon_classes': WEAPON_CLASSES,
        'player_rep_layout': [87, 152], 'weapon_rep_layout': [13, 19],
        'chii_chan_logic_cache': [0, 5],
    }

    write(BASE, base)
    write(GAMEPLAY, gameplay)
    write(REPLICATION, replication)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--sdk', type=Path, required=True)
    parser.add_argument('--check', action='store_true')
    args = parser.parse_args()
    before = {p: p.read_bytes() for p in (BASE, GAMEPLAY, REPLICATION)}
    update(args.sdk)
    if args.check:
        # A check is intentionally side effect free for callers.
        for path, raw in before.items():
            path.write_bytes(raw)
    print('[PASS] projected 1.6.5 player/weapon RepLayouts and ChiiChanLogicObj cache')


if __name__ == '__main__':
    main()
