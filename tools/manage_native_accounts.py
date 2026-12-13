"""Create a local MintServer account file; never imports client keys or credentials."""
import argparse
import base64
import getpass
import hashlib
import json
import os
from pathlib import Path
import secrets
import sqlite3
import tempfile


FORMAT = 'eboncore-native-accounts-v1'
ITERATIONS = 600000
MAXIMUM_USER_ID = 9007199254740991
MAXIMUM_PASSWORD_BYTES = 245  # 2048-bit RSA PKCS#1 v1.5 payload limit.


def add_account(path, username, password, user_id=None):
    path = Path(path).resolve()
    if not username.strip() or username != username.strip() or len(username) > 254:
        raise ValueError('Use a nonempty account name without surrounding spaces.')
    encoded = password.encode('utf-8')
    if not encoded or len(encoded) > MAXIMUM_PASSWORD_BYTES:
        raise ValueError('Password must contain between 1 and 245 UTF-8 bytes for the native RSA login.')
    if path.exists():
        original = path.read_bytes()
        document = json.loads(original)
        if not isinstance(document, dict) or document.get('format') != FORMAT or not isinstance(document.get('accounts'), list):
            raise ValueError('Existing file has an unsupported account format.')
    else:
        original = None
        document = {'format': FORMAT, 'accounts': []}
    accounts = document['accounts']
    for entry in accounts:
        if (not isinstance(entry, dict) or not isinstance(entry.get('username'), str)
                or not isinstance(entry.get('userId'), int) or isinstance(entry['userId'], bool)
                or not 1 <= entry['userId'] <= MAXIMUM_USER_ID or not isinstance(entry.get('iterations'), int)
                or not 100000 <= entry['iterations'] <= 1000000):
            raise ValueError('Existing account record has invalid identity or password parameters.')
        try:
            salt_bytes = base64.b64decode(entry['salt'], validate=True)
            hash_bytes = base64.b64decode(entry['passwordHash'], validate=True)
        except (ValueError, KeyError, TypeError) as error:
            raise ValueError('Existing account record has invalid password encoding.') from error
        if not 16 <= len(salt_bytes) <= 64 or len(hash_bytes) != 32:
            raise ValueError('Existing account record has invalid password hash sizes.')
    if len(accounts) >= 10000 or any(entry['username'].casefold() == username.casefold() for entry in accounts):
        raise ValueError('The account already exists or the account limit was reached.')
    ids = {entry['userId'] for entry in accounts}
    if user_id is None:
        user_id = max(ids, default=10000) + 1
    if not isinstance(user_id, int) or isinstance(user_id, bool) or not 1 <= user_id <= MAXIMUM_USER_ID or user_id in ids:
        raise ValueError('User ID must be unique, positive, and exactly representable in a JSON Double.')
    salt = secrets.token_bytes(16)
    digest = hashlib.pbkdf2_hmac('sha256', encoded, salt, ITERATIONS, dklen=32)
    accounts.append({'username': username, 'userId': user_id, 'salt': base64.b64encode(salt).decode('ascii'),
                     'passwordHash': base64.b64encode(digest).decode('ascii'), 'iterations': ITERATIONS})
    path.parent.mkdir(parents=True, exist_ok=True)
    descriptor, temporary = tempfile.mkstemp(prefix='.native-accounts-', suffix='.json', dir=path.parent)
    try:
        with os.fdopen(descriptor, 'w', encoding='utf-8', newline='\n') as output:
            json.dump(document, output, ensure_ascii=False, indent=2)
            output.write('\n')
        # Refuse to overwrite another editor's concurrent change.
        if (path.read_bytes() if path.exists() else None) != original:
            raise ValueError('Account file changed while preparing this account; retry after reviewing it.')
        os.replace(temporary, path)
    finally:
        if os.path.exists(temporary):
            os.unlink(temporary)
    return user_id


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--file', type=Path, default=Path('Config/NativeAccounts.json'))
    parser.add_argument('--database', type=Path, help='Add directly to an initialized MintServer SQLite database; visible without restarting.')
    parser.add_argument('--username', required=True)
    parser.add_argument('--user-id', type=int)
    args = parser.parse_args()
    password = getpass.getpass('Local account password: ')
    if password != getpass.getpass('Confirm password: '):
        parser.error('Passwords do not match.')
    try:
        user_id = (add_sqlite_account(args.database, args.username, password, args.user_id) if args.database
                   else add_account(args.file, args.username, password, args.user_id))
    except (OSError, ValueError, KeyError, TypeError, sqlite3.Error) as error:
        parser.error(str(error))
    print(f'Created local account ID {user_id}; stored a salted password hash in {(args.database or args.file).resolve()}.')


def add_sqlite_account(path, username, password, user_id=None):
    path = Path(path).resolve()
    if not username.strip() or username != username.strip() or len(username) > 254:
        raise ValueError('Use a nonempty account name without surrounding spaces.')
    encoded = password.encode('utf-8')
    if not 1 <= len(encoded) <= MAXIMUM_PASSWORD_BYTES:
        raise ValueError('Password must contain between 1 and 245 UTF-8 bytes.')
    with sqlite3.connect(path.as_uri() + '?mode=rw', uri=True, timeout=5) as database:
        if database.execute('PRAGMA user_version').fetchone()[0] not in (1, 2):
            raise ValueError('Start MintServer once to initialize its supported SQLite schema.')
        database.execute('PRAGMA foreign_keys=ON')
        database.execute('BEGIN IMMEDIATE')
        if user_id is None:
            user_id = max(10001, database.execute('SELECT COALESCE(MAX(user_id),0)+1 FROM accounts').fetchone()[0])
        if not isinstance(user_id, int) or isinstance(user_id, bool) or not 1 <= user_id <= MAXIMUM_USER_ID:
            raise ValueError('User ID must be a positive, exactly representable JSON integer.')
        salt = secrets.token_bytes(16)
        digest = hashlib.pbkdf2_hmac('sha256', encoded, salt, ITERATIONS, dklen=32)
        database.execute("INSERT INTO accounts(user_id,kind,identity,salt,password_hash,iterations,created_utc) VALUES(?,'sso',?,?,?,?,strftime('%Y-%m-%dT%H:%M:%fZ','now'))",
            (user_id, username.upper(), base64.b64encode(salt).decode('ascii'), base64.b64encode(digest).decode('ascii'), ITERATIONS))
    return user_id


if __name__ == '__main__':
    main()
