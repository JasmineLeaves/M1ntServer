"""Inspect, back up and revoke local sessions in an existing MintServer SQLite database."""
import argparse
from pathlib import Path
import sqlite3


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--database', type=Path, default=Path('PlayerData/MintServer.sqlite3'))
    actions = parser.add_subparsers(dest='action', required=True)
    actions.add_parser('check')
    actions.add_parser('summary')
    backup = actions.add_parser('backup')
    backup.add_argument('destination', type=Path)
    revoke = actions.add_parser('revoke-session')
    revoke.add_argument('user_id', type=int)
    args = parser.parse_args()
    mode = 'rw' if args.action == 'revoke-session' else 'ro'
    try:
        with sqlite3.connect(args.database.resolve().as_uri() + '?mode=' + mode, uri=True, timeout=5) as database:
            version = database.execute('PRAGMA user_version').fetchone()[0]
            if version not in (1, 2):
                raise ValueError('Unsupported MintServer database schema.')
            if args.action == 'check':
                result = database.execute('PRAGMA integrity_check').fetchall()
                foreign_keys = database.execute('PRAGMA foreign_key_check').fetchall()
                if result != [('ok',)] or foreign_keys:
                    raise ValueError('SQLite integrity or foreign key check failed.')
                print('SQLite integrity and foreign keys: OK')
            elif args.action == 'summary':
                for table in ('accounts', 'sessions', 'sdk_credentials', 'players', 'characters', 'weapons', 'inventory', 'player_features'):
                    print(f'{table}: {database.execute("SELECT count(*) FROM " + table).fetchone()[0]}')
                if version >= 2:
                    for table in ('social_friends', 'social_requests', 'social_blocks', 'social_messages'):
                        print(f'{table}: {database.execute("SELECT count(*) FROM " + table).fetchone()[0]}')
            elif args.action == 'backup':
                destination = args.destination.resolve()
                destination.parent.mkdir(parents=True, exist_ok=True)
                with destination.open('xb'):
                    pass
                try:
                    with sqlite3.connect(destination) as copy:
                        database.backup(copy)
                        if copy.execute('PRAGMA integrity_check').fetchall() != [('ok',)]:
                            raise ValueError('Backup integrity check failed.')
                except BaseException:
                    destination.unlink()
                    raise
                print(f'Created consistent SQLite backup: {destination}')
            else:
                count = database.execute('DELETE FROM sessions WHERE user_id=?', (args.user_id,)).rowcount
                print(f'Revoked {count} local session(s). Existing world admission ends on disconnect or idle timeout.')
    except (OSError, ValueError, sqlite3.Error) as error:
        parser.error(str(error))


if __name__ == '__main__':
    main()
