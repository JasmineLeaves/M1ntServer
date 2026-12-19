using Microsoft.Data.Sqlite;

namespace MintServer.Database;

/// <summary>Owns and configures the single SQLite connection shared by repositories.</summary>
internal sealed class SqliteConnectionHost : IDisposable
{
    public SqliteConnection Connection { get; }

    public SqliteConnectionHost(string path)
    {
        var absolute = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(absolute) ?? throw new InvalidDataException("Invalid database path."));
        Connection = new(new SqliteConnectionStringBuilder
        {
            DataSource = absolute, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false, DefaultTimeout = 5
        }.ToString());
        try
        {
            Connection.Open();
            Execute("PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;");
            Execute("PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL;");
        }
        catch
        {
            Connection.Dispose();
            throw;
        }
    }

    private void Execute(string sql)
    {
        using var command = Connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    public void Dispose() => Connection.Dispose();
}
