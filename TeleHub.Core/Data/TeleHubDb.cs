using Microsoft.Data.Sqlite;

namespace TeleHub.Core.Data;

public sealed class TeleHubDb
{
    public string DatabasePath { get; }

    public TeleHubDb(string databasePath)
    {
        DatabasePath = Path.GetFullPath(databasePath);
        var dir = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        Initialize();
    }

    public SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection($"Data Source={DatabasePath};Mode=ReadWriteCreate;Pooling=True");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = NORMAL;
            PRAGMA busy_timeout = 5000;
            PRAGMA foreign_keys = ON;
            """;
        cmd.ExecuteNonQuery();
        return conn;
    }

    private void Initialize()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS admin_credential (
                id INTEGER PRIMARY KEY CHECK (id = 1),
                password_hash TEXT NOT NULL,
                security_stamp TEXT NOT NULL,
                created_at TEXT NOT NULL,
                password_changed_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS system_settings (
                id INTEGER PRIMARY KEY CHECK (id = 1),
                public_api_enabled INTEGER NOT NULL DEFAULT 1,
                public_base_url TEXT NOT NULL,
                backup_base_url TEXT NULL,
                link_prefix TEXT NOT NULL DEFAULT 'ly',
                html_fetch_mode TEXT NOT NULL DEFAULT 'on_click',
                trust_proxy_headers TEXT NOT NULL DEFAULT 'none',
                default_api_id INTEGER NULL,
                default_api_hash TEXT NULL,
                min_interval_sec INTEGER NOT NULL DEFAULT 5,
                per_minute INTEGER NOT NULL DEFAULT 12,
                daily_limit INTEGER NOT NULL DEFAULT 500,
                cache_seconds INTEGER NOT NULL DEFAULT 8,
                max_code_age_seconds INTEGER NOT NULL DEFAULT 300,
                check_concurrency INTEGER NOT NULL DEFAULT 3,
                record_retention_days INTEGER NOT NULL DEFAULT 30,
                version INTEGER NOT NULL DEFAULT 1,
                updated_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS duckip_settings (
                id INTEGER PRIMARY KEY CHECK (id = 1),
                api_base TEXT NOT NULL,
                app_key TEXT NOT NULL DEFAULT '',
                country_code TEXT NOT NULL DEFAULT 'AUTO',
                rotation_mode TEXT NOT NULL DEFAULT 'PerAccount',
                life_minutes INTEGER NOT NULL DEFAULT 30,
                product_type INTEGER NOT NULL DEFAULT 9,
                updated_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS static_proxies (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE,
                protocol TEXT NOT NULL,
                host TEXT NOT NULL,
                port INTEGER NOT NULL,
                username TEXT NULL,
                password TEXT NULL,
                enabled INTEGER NOT NULL DEFAULT 1,
                version INTEGER NOT NULL DEFAULT 1,
                updated_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS account_groups (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL UNIQUE,
                sort_order INTEGER NOT NULL DEFAULT 0
            );

            CREATE TABLE IF NOT EXISTS accounts (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL,
                phone TEXT NOT NULL,
                country_code TEXT NOT NULL,
                two_fa TEXT NULL,
                session_path TEXT NULL,
                device_json TEXT NULL,
                group_id INTEGER NOT NULL REFERENCES account_groups(id),
                static_proxy_id INTEGER NULL REFERENCES static_proxies(id),
                status TEXT NOT NULL DEFAULT 'idle',
                cooldown_until TEXT NULL,
                stock_state TEXT NOT NULL DEFAULT 'in_stock',
                exported_at TEXT NULL,
                export_note TEXT NULL,
                last_code TEXT NULL,
                last_pulled_at TEXT NULL,
                link_enabled INTEGER NOT NULL DEFAULT 1,
                max_success_pulls INTEGER NULL,
                success_pull_count INTEGER NOT NULL DEFAULT 0,
                link_expires_at TEXT NULL,
                version INTEGER NOT NULL DEFAULT 1,
                created_at TEXT NOT NULL,
                deleted_at TEXT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_accounts_phone_active
                ON accounts(phone) WHERE deleted_at IS NULL;
            CREATE INDEX IF NOT EXISTS idx_accounts_filters
                ON accounts(deleted_at, status, stock_state, country_code, group_id);

            CREATE TABLE IF NOT EXISTS public_ids (
                guid TEXT PRIMARY KEY,
                account_id INTEGER NOT NULL REFERENCES accounts(id),
                issued_at TEXT NOT NULL,
                revoked_at TEXT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_public_ids_account_active
                ON public_ids(account_id) WHERE revoked_at IS NULL;

            CREATE TABLE IF NOT EXISTS pull_records (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                public_guid TEXT NOT NULL,
                account_name TEXT NOT NULL,
                phone_snapshot TEXT NULL,
                action_type TEXT NOT NULL,
                result TEXT NOT NULL,
                code_value TEXT NULL,
                error_code TEXT NULL,
                error_detail TEXT NULL,
                caller_ip TEXT NOT NULL,
                proxy_exit_ip TEXT NULL,
                proxy_country TEXT NULL,
                cache_hit INTEGER NOT NULL DEFAULT 0,
                duration_ms INTEGER NOT NULL DEFAULT 0,
                checked_at TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_pull_records_checked_at
                ON pull_records(checked_at DESC);
            """;
        cmd.ExecuteNonQuery();

        EnsureColumnExists(conn, "system_settings", "default_max_code_pulls", "INTEGER NULL");
        EnsureColumnExists(conn, "system_settings", "default_max_file_downloads", "INTEGER NULL DEFAULT 1");
        EnsureColumnExists(conn, "accounts", "max_file_downloads", "INTEGER NULL");
        EnsureColumnExists(conn, "accounts", "file_download_count", "INTEGER NOT NULL DEFAULT 0");

        SeedDefaults(conn);
    }

    private static void EnsureColumnExists(
        SqliteConnection conn,
        string tableName,
        string columnName,
        string columnDefinition)
    {
        using var checkCmd = conn.CreateCommand();
        checkCmd.CommandText = $"PRAGMA table_info({tableName});";
        using var reader = checkCmd.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        using var alterCmd = conn.CreateCommand();
        alterCmd.CommandText = $"ALTER TABLE {tableName} ADD COLUMN {columnName} {columnDefinition};";
        alterCmd.ExecuteNonQuery();
    }

    private static void SeedDefaults(SqliteConnection conn)
    {
        var now = DateTimeOffset.UtcNow.ToString("O");
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT OR IGNORE INTO system_settings (
                id, public_api_enabled, public_base_url, backup_base_url, link_prefix,
                html_fetch_mode, trust_proxy_headers, default_api_id, default_api_hash,
                min_interval_sec, per_minute, daily_limit, cache_seconds,
                max_code_age_seconds, check_concurrency, record_retention_days, version, updated_at
            ) VALUES (
                1, 1, 'http://localhost:5080', NULL, 'ly',
                'on_click', 'none', 2040, NULL,
                5, 12, 500, 8,
                300, 3, 30, 1, @now
            );

            INSERT OR IGNORE INTO duckip_settings (
                id, api_base, app_key, country_code, rotation_mode, life_minutes, product_type, updated_at
            ) VALUES (
                1, 'http://api.duckip.com/web_v1/ip/get-ip-v3', '', 'AUTO', 'PerAccount', 30, 9, @now
            );

            INSERT OR IGNORE INTO account_groups (name, sort_order) VALUES
                ('运营一组', 1),
                ('运营二组', 2),
                ('海外业务', 3),
                ('测试组', 4);
            """;
        cmd.Parameters.AddWithValue("@now", now);
        cmd.ExecuteNonQuery();
    }
}
