namespace MintServer.Database;

internal sealed class SqliteSchemaMigrator(
    Func<string, object?> scalar, Action<string> execute, Func<Func<bool>, bool> transaction)
{
    private readonly Func<string, object?> _scalar = scalar;
    private readonly Action<string> _execute = execute;
    private readonly Func<Func<bool>, bool> _transaction = transaction;

    public void Migrate()
    {
            var version = Convert.ToInt32(_scalar("PRAGMA user_version;"));
            if (version > MintServerDatabase.SchemaVersion) throw new InvalidDataException("Database schema is newer than this server; refusing to overwrite it.");
            _execute("PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL;");
            if (version == 0)
            {
                _transaction(() =>
                {
                    // Another cooperating process may have migrated after our initial read.
                    var current = Convert.ToInt32(_scalar("PRAGMA user_version"));
                    if (current is >= 1 and <= MintServerDatabase.SchemaVersion) return true;
                    if (current != 0) throw new InvalidDataException("Unsupported database schema during migration.");
                    _execute("""
                        CREATE TABLE accounts (
                            user_id INTEGER PRIMARY KEY CHECK(user_id > 0 AND user_id <= 9007199254740991),
                            kind TEXT NOT NULL, identity TEXT NOT NULL, salt TEXT NOT NULL,
                            password_hash TEXT NOT NULL, iterations INTEGER NOT NULL,
                            created_utc TEXT NOT NULL, last_login_utc TEXT,
                            UNIQUE(kind, identity));
                        CREATE TABLE sessions (
                            user_id INTEGER PRIMARY KEY REFERENCES accounts(user_id), token_hash BLOB NOT NULL,
                            issued_utc TEXT NOT NULL);
                        CREATE TABLE sdk_credentials (
                            user_id INTEGER NOT NULL REFERENCES accounts(user_id), client_sha256 TEXT NOT NULL,
                            identity_sha256 TEXT NOT NULL, token_sha256 TEXT NOT NULL,
                            PRIMARY KEY(user_id, client_sha256), UNIQUE(client_sha256, identity_sha256));
                        CREATE TABLE players (
                            account_id INTEGER PRIMARY KEY REFERENCES accounts(user_id),
                            revision INTEGER NOT NULL CHECK(revision > 0), payload_version INTEGER NOT NULL,
                            data_json TEXT NOT NULL, updated_utc TEXT NOT NULL);
                        CREATE TABLE characters (
                            account_id INTEGER NOT NULL REFERENCES players(account_id) ON DELETE CASCADE,
                            character_key TEXT NOT NULL, slot INTEGER NOT NULL, data_json TEXT NOT NULL,
                            PRIMARY KEY(account_id, character_key), UNIQUE(account_id, slot));
                        CREATE TABLE weapons (
                            account_id INTEGER NOT NULL REFERENCES players(account_id) ON DELETE CASCADE,
                            instance_id INTEGER NOT NULL, template_id TEXT NOT NULL, data_json TEXT NOT NULL,
                            PRIMARY KEY(account_id, instance_id));
                        CREATE TABLE inventory (
                            account_id INTEGER NOT NULL REFERENCES players(account_id) ON DELETE CASCADE,
                            instance_id INTEGER NOT NULL, container TEXT NOT NULL, template_id TEXT NOT NULL,
                            quantity INTEGER NOT NULL CHECK(quantity > 0), data_json TEXT NOT NULL,
                            PRIMARY KEY(account_id, instance_id));
                        CREATE INDEX inventory_templates ON inventory(account_id, container, template_id);
                        CREATE TABLE player_features (
                            account_id INTEGER NOT NULL REFERENCES players(account_id) ON DELETE CASCADE,
                            feature_key TEXT NOT NULL, data_json TEXT NOT NULL, PRIMARY KEY(account_id, feature_key));
                        CREATE TABLE legacy_imports (source TEXT PRIMARY KEY, imported_utc TEXT NOT NULL);
                        PRAGMA user_version=1;
                        """);
                    return true;
                });
            }
            if (version < 2)
            {
                _transaction(() =>
                {
                    var current = Convert.ToInt32(_scalar("PRAGMA user_version"));
                    if (current == 2) return true;
                    if (current != 1) throw new InvalidDataException("Unsupported database schema during social migration.");
                    _execute("""
                        CREATE TABLE social_friends (
                            owner_id INTEGER NOT NULL REFERENCES accounts(user_id) ON DELETE CASCADE,
                            friend_id INTEGER NOT NULL REFERENCES accounts(user_id) ON DELETE CASCADE,
                            PRIMARY KEY(owner_id, friend_id), CHECK(owner_id <> friend_id));
                        CREATE TABLE social_requests (
                            sender_id INTEGER NOT NULL REFERENCES accounts(user_id) ON DELETE CASCADE,
                            recipient_id INTEGER NOT NULL REFERENCES accounts(user_id) ON DELETE CASCADE,
                            created_utc TEXT NOT NULL, PRIMARY KEY(sender_id, recipient_id),
                            CHECK(sender_id <> recipient_id));
                        CREATE INDEX social_requests_recipient ON social_requests(recipient_id);
                        CREATE TABLE social_blocks (
                            owner_id INTEGER NOT NULL REFERENCES accounts(user_id) ON DELETE CASCADE,
                            blocked_id INTEGER NOT NULL REFERENCES accounts(user_id) ON DELETE CASCADE,
                            PRIMARY KEY(owner_id, blocked_id), CHECK(owner_id <> blocked_id));
                        CREATE TABLE social_messages (
                            message_id INTEGER PRIMARY KEY AUTOINCREMENT,
                            sender_id INTEGER REFERENCES accounts(user_id) ON DELETE CASCADE,
                            recipient_id INTEGER REFERENCES accounts(user_id) ON DELETE CASCADE,
                            text TEXT NOT NULL CHECK(length(text) BETWEEN 1 AND 500), created_utc TEXT NOT NULL,
                            CHECK(sender_id IS NOT recipient_id));
                        CREATE INDEX social_messages_conversation ON social_messages(sender_id, recipient_id, message_id);
                        PRAGMA user_version=2;
                        """);
                    return true;
                });
            }
    }
}
