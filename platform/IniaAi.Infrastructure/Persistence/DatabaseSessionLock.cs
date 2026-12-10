using System.Buffers.Binary;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace IniaAi.Infrastructure.Persistence;

/// <summary>
/// A lock that one database session at a time holds: a PostgreSQL advisory lock or a SQL Server
/// application lock. Its connection is unpooled, so disposing it ends the session and releases the
/// lock, as a dying host's session does. Other providers have no such lock; their databases serve
/// one process, so there every caller gets a lock that holds nothing.
/// </summary>
internal sealed class DatabaseSessionLock : IDisposable
{
    private readonly DbConnection? _connection;

    private DatabaseSessionLock(DbConnection? connection)
    {
        _connection = connection;
    }

    /// <summary>
    /// The lock, or null when another session holds it. With <paramref name="wait"/> the call waits
    /// for the holder to let go and never returns null.
    /// </summary>
    public static DatabaseSessionLock? TryAcquire(DbContext context, DatabaseLockName name, bool wait)
    {
        return LockSession.For(context, name) is LockSession session
            ? context.Database.CreateExecutionStrategy().Execute(() => session.Open(wait))
            : new DatabaseSessionLock(null);
    }

    /// <summary>
    /// The lock, once every other session has let go of it. The database itself holds the wait,
    /// so the lock comes as soon as its holder lets go; cancelling stops the wait.
    /// </summary>
    public static async Task<DatabaseSessionLock> AcquireAsync(DbContext context, DatabaseLockName name, CancellationToken cancellationToken)
    {
        return LockSession.For(context, name) is LockSession session
            ? await context.Database.CreateExecutionStrategy().ExecuteAsync(session.OpenWaitingAsync, cancellationToken)
            : new DatabaseSessionLock(null);
    }

    public void Dispose()
    {
        _connection?.Dispose();
    }

    /// <summary>
    /// One attempt at a lock on a provider that has session locks: the dedicated connection it
    /// opens, the command that asks for the lock, and how the answer reads.
    /// </summary>
    private sealed record LockSession(bool IsPostgres, string ConnectionString, DatabaseLockName Name)
    {
        private const string POSTGRES_TRY_ACQUIRE_SQL = "SELECT pg_try_advisory_lock(@key)";
        private const string POSTGRES_ACQUIRE_SQL = "SELECT pg_advisory_lock(@key)";
        private const string POSTGRES_KEY_PARAMETER = "key";

        /// <summary>
        /// The server probes an idle lock session after this many seconds, every interval after,
        /// and ends it once that many probes go unanswered: a host that vanishes without
        /// closing its connection releases its lock within about a minute. SQL Server probes its
        /// sessions every 30 seconds by default, so its connection needs no setting.
        /// </summary>
        private const string POSTGRES_SERVER_KEEPALIVE_OPTIONS = "-c tcp_keepalives_idle=30 -c tcp_keepalives_interval=10 -c tcp_keepalives_count=3";
        private const int CLIENT_KEEPALIVE_SECONDS = 30;
        private const int CLIENT_KEEPALIVE_INTERVAL_SECONDS = 10;

        private const string SQL_SERVER_ACQUIRE_SQL = """
            DECLARE @result int;
            EXEC @result = sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = @timeout;
            SELECT @result;
            """;
        private const string SQL_SERVER_RESOURCE_PARAMETER = "@resource";
        private const string SQL_SERVER_TIMEOUT_PARAMETER = "@timeout";
        private const int SQL_SERVER_NO_WAIT = 0;
        private const int SQL_SERVER_WAIT_FOREVER = -1;
        private const int SQL_SERVER_TIMED_OUT = -1;

        private const int WAIT_WITHOUT_TIMEOUT = 0;

        private const string NO_CONNECTION_STRING = "A database session lock needs the context's connection string.";

        /// <summary>The attempt on the context's database, or null when its provider has no session locks.</summary>
        public static LockSession? For(DbContext context, DatabaseLockName name)
        {
            bool isPostgres = context.Database.IsNpgsql();
            if (!isPostgres && !context.Database.IsSqlServer())
            {
                return null;
            }

            string connectionString = context.Database.GetConnectionString()
                ?? throw new InvalidOperationException(NO_CONNECTION_STRING);

            return new LockSession(isPostgres, connectionString, name);
        }

        public DatabaseSessionLock? Open(bool wait)
        {
            DbConnection connection = NewDedicatedConnection();
            DatabaseSessionLock? held = null;

            try
            {
                connection.Open();
                using DbCommand command = LockCommand(connection, wait);
                if (IsGranted(command.ExecuteScalar(), wait))
                {
                    held = new DatabaseSessionLock(connection);
                }
            }
            finally
            {
                if (held is null)
                {
                    connection.Dispose();
                }
            }

            return held;
        }

        public async Task<DatabaseSessionLock> OpenWaitingAsync(CancellationToken cancellationToken)
        {
            DbConnection connection = NewDedicatedConnection();
            try
            {
                await connection.OpenAsync(cancellationToken);
                await using DbCommand command = LockCommand(connection, wait: true);
                _ = IsGranted(await command.ExecuteScalarAsync(cancellationToken), wait: true);

                return new DatabaseSessionLock(connection);
            }
            catch
            {
                await connection.DisposeAsync();
                throw;
            }
        }

        /// <summary>
        /// An unpooled connection, so that disposing it ends the session, with keepalive probes so a
        /// session whose host vanished ends too.
        /// </summary>
        public DbConnection NewDedicatedConnection()
        {
            if (!IsPostgres)
            {
                return new SqlConnection(new SqlConnectionStringBuilder(ConnectionString) { Pooling = false }.ConnectionString);
            }

            var builder = new NpgsqlConnectionStringBuilder(ConnectionString)
            {
                Pooling = false,
                TcpKeepAlive = true,
                TcpKeepAliveTime = CLIENT_KEEPALIVE_SECONDS,
                TcpKeepAliveInterval = CLIENT_KEEPALIVE_INTERVAL_SECONDS,
            };
            builder.Options = string.IsNullOrWhiteSpace(builder.Options)
                ? POSTGRES_SERVER_KEEPALIVE_OPTIONS
                : $"{builder.Options} {POSTGRES_SERVER_KEEPALIVE_OPTIONS}";

            return new NpgsqlConnection(builder.ConnectionString);
        }

        private DbCommand LockCommand(DbConnection connection, bool wait)
        {
            if (IsPostgres)
            {
                // Raw SQL reviewed: constant advisory-lock text; the lock key enters as the @key parameter
                var postgres = new NpgsqlCommand(wait ? POSTGRES_ACQUIRE_SQL : POSTGRES_TRY_ACQUIRE_SQL, (NpgsqlConnection)connection)
                {
                    CommandTimeout = WAIT_WITHOUT_TIMEOUT,
                };
                _ = postgres.Parameters.AddWithValue(POSTGRES_KEY_PARAMETER, Name.PostgresKey);

                return postgres;
            }

            // Raw SQL reviewed: constant sp_getapplock text; resource and timeout enter as parameters
            var sqlServer = new SqlCommand(SQL_SERVER_ACQUIRE_SQL, (SqlConnection)connection) { CommandTimeout = WAIT_WITHOUT_TIMEOUT };
            _ = sqlServer.Parameters.AddWithValue(SQL_SERVER_RESOURCE_PARAMETER, Name.SqlServerResource);
            _ = sqlServer.Parameters.AddWithValue(SQL_SERVER_TIMEOUT_PARAMETER, wait ? SQL_SERVER_WAIT_FOREVER : SQL_SERVER_NO_WAIT);

            return sqlServer;
        }

        /// <summary>
        /// Whether the lock command's answer grants the lock. PostgreSQL's waiting lock answers
        /// only once it is granted, and its try answers true or false. SQL Server answers a result
        /// code: zero or more is granted, a timeout without waiting is not, and anything else is a
        /// refusal, thrown.
        /// </summary>
        private bool IsGranted(object? result, bool wait)
        {
            if (IsPostgres)
            {
                return wait || result is true;
            }

            int code = Convert.ToInt32(result);
            if (code >= 0)
            {
                return true;
            }

            if (code == SQL_SERVER_TIMED_OUT && !wait)
            {
                return false;
            }

            throw new InvalidOperationException(
                $"SQL Server refused the {Name.Description} lock (sp_getapplock returned {code}).");
        }
    }
}

/// <summary>
/// One session lock's identity on each provider. Every lock needs its own key and resource.
/// </summary>
internal sealed record DatabaseLockName(long PostgresKey, string SqlServerResource, string Description)
{
    private const string DOCUMENT_PROCESSING_RESOURCE = "IniaAi.DocumentProcessing.";

    public static readonly DatabaseLockName Startup = new(7_265_102_811, "IniaAi.StartupDatabaseLock", "startup database");

    public static readonly DatabaseLockName TokenUsageTotals = new(7_265_102_812, "IniaAi.TokenUsageTotals", "usage totals");

    /// <summary>
    /// The lock of one document's processing. The PostgreSQL key is taken from a hash of the
    /// document's id: two documents that share a key only wait for each other.
    /// </summary>
    public static DatabaseLockName ForDocumentProcessing(string documentId)
    {
        string resource = DOCUMENT_PROCESSING_RESOURCE + documentId;
        long key = BinaryPrimitives.ReadInt64LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(resource)));

        return new DatabaseLockName(key, resource, $"processing of document {documentId}");
    }
}
