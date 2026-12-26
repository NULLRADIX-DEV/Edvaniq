using System.Data.Common;

using Edvaniq.AppHost;

using Testcontainers.MySql;

using Xunit;

namespace Edvaniq.Testing;

// One MySQL container per test run, in the version the AppHost uses. Every test class gets a fresh database of its own
// (CreateDatabaseAsync), so tests see neither each other's data nor depend on their order. Like on the server, the
// service connects with a user of its own that may only use that database, never as root. Needs Docker, like the
// AppHost. Register it once per test project: [assembly: AssemblyFixture(typeof(MySqlTestServer))].
public sealed class MySqlTestServer : IAsyncLifetime
{
    // Same image as the AppHost (Aspire.Hosting.MySql) and the server (deploy/compose.yml), MySqlImageTests checks it.
    private const string Image = "mysql:9.7";

    // every test class leaves a pool of idle connections behind, the default of 151 runs out
    private readonly MySqlContainer container = new MySqlBuilder(Image).WithUsername("root").WithCommand("--max-connections=1000").Build();
    private int databaseCount;

    public async ValueTask InitializeAsync() => await container.StartAsync();

    public ValueTask DisposeAsync() => container.DisposeAsync();

    // Creates an empty database and a user of the same name with rights on it only, and returns the connection string
    // of that user.
    public async Task<string> CreateDatabaseAsync(string namePrefix)
    {
        var name = $"{namePrefix}{Interlocked.Increment(ref databaseCount)}";
        var password = Guid.NewGuid().ToString("N");

        // The mysql client in the container, as root. ExecScriptAsync builds a broken call for the root user. The SQL is
        // an argument of its own, so no shell quoting touches it. The grant is the one the AppHost runs.
        var sql = $"CREATE DATABASE `{name}`; CREATE USER '{name}'@'%' IDENTIFIED BY '{password}'; {ServiceDatabaseSql.Grant(name, name)};";
        var result = await container.ExecAsync(["sh", "-c", "MYSQL_PWD=\"$MYSQL_ROOT_PASSWORD\" mysql -uroot -e \"$1\"", "sh", sql]);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"Creating database {name} failed: {result.Stderr}");
        }

        var connectionString = new DbConnectionStringBuilder { ConnectionString = container.GetConnectionString() };
        connectionString["Database"] = name;
        connectionString["Uid"] = name;
        connectionString["Pwd"] = password;
        return connectionString.ConnectionString;
    }
}