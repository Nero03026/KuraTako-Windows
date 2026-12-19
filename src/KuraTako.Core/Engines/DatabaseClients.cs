using System.Globalization;
using KuraTako.Core.Models;

namespace KuraTako.Core.Engines;

/// <summary>A database GUI that an instance can be opened in, with its connection filled in.</summary>
/// <param name="Id">Kept in the settings (<see cref="AppSettings.PreferredDbClient"/>, <see cref="AppSettings.DatabaseClientPaths"/>):
/// never rename.</param>
/// <param name="Folders">The folders it is usually installed in, relative to Program Files, %LOCALAPPDATA% and the like.</param>
/// <param name="ScoopApp">The Scoop package that installs it (Extras bucket).</param>
public sealed record DatabaseClient(string Id, string Name, string Executable, IReadOnlyList<string> Folders, string ScoopApp, IReadOnlyList<DatabaseEngineType> Engines)
{
    public bool Supports(DatabaseEngineType engine) => Engines.Contains(engine);
}

/// <summary>How to start a client for an instance.</summary>
/// <param name="Arguments">Passed one by one (<c>ProcessStartInfo.ArgumentList</c>).</param>
/// <param name="CommandLine">Passed as it is, instead of <paramref name="Arguments"/>, to a client that reads its own
/// command line with patterns rather than as arguments (HeidiSQL).</param>
/// <param name="PasswordLeftOut">The instance has a password that can't be passed safely, so the client asks for it.</param>
public sealed record DatabaseClientCommand(string ExecutablePath, IReadOnlyList<string> Arguments, string? CommandLine, bool PasswordLeftOut);

/// <summary>The database GUIs KuraTako can open an instance in, and the command line each one needs.</summary>
public static class DatabaseClients
{
    private static readonly DatabaseEngineType[] SqlEngines = [DatabaseEngineType.MySql, DatabaseEngineType.MariaDb, DatabaseEngineType.PostgreSql];

    /// <summary>HeidiSQL: its installer, the portable ZIP, Scoop's extras/heidisql, or Laragon's <c>bin\heidisql</c>.</summary>
    public static DatabaseClient HeidiSql { get; } = new("heidisql", "HeidiSQL", "heidisql.exe", ["HeidiSQL"], "heidisql", SqlEngines);

    /// <summary>DBeaver Community: installed for all users or the current user, or Scoop's extras/dbeaver.</summary>
    public static DatabaseClient DBeaver { get; } = new("dbeaver", "DBeaver", "dbeaver.exe", ["DBeaver"], "dbeaver", SqlEngines);

    public static IReadOnlyList<DatabaseClient> All { get; } = [HeidiSql, DBeaver];

    public static IEnumerable<DatabaseClient> For(DatabaseEngineType engine) => All.Where(c => c.Supports(engine));

    public static DatabaseClient? ById(string? id) => All.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Where the client usually is: each of <paramref name="installRoots"/> (Program Files, %LOCALAPPDATA%, Laragon's
    /// <c>bin</c>) with each of its folders, then each Scoop root's <c>apps\&lt;app&gt;\current</c>.
    /// </summary>
    public static IEnumerable<string> Candidates(DatabaseClient client, IEnumerable<string> installRoots, IEnumerable<string> scoopRoots)
    {
        foreach (var root in installRoots)
            foreach (var folder in client.Folders)
                yield return Path.Combine(root, folder, client.Executable);
        foreach (var scoop in scoopRoots)
            yield return Path.Combine(scoop, "apps", client.ScoopApp, "current", client.Executable);
    }

    /// <summary>The first of the user's own choice and <paramref name="candidates"/> that exists.</summary>
    public static string? Find(string? chosen, IEnumerable<string?> candidates) =>
        new[] { chosen }.Concat(candidates).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p) && Path.IsPathFullyQualified(p) && File.Exists(p));

    /// <exception cref="ArgumentException">The client doesn't support the instance's engine.</exception>
    public static DatabaseClientCommand Command(DatabaseClient client, string executable, DatabaseInstance instance)
    {
        if (!client.Supports(instance.Engine)) throw new ArgumentException($"{client.Name} 不支援 {instance.Engine.DisplayName()}。", nameof(client));
        var user = EngineDriver.For(instance.Engine).User(instance);
        var password = instance.Options.Password;
        var port = instance.Port.ToString(CultureInfo.InvariantCulture);
        var postgres = instance.Engine == DatabaseEngineType.PostgreSql;
        return client.Id == HeidiSql.Id
            ? HeidiSqlCommand(executable, postgres, port, user, password)
            : DBeaverCommand(executable, instance, postgres, port, user, password);
    }

    /// <summary>
    /// HeidiSQL finds each switch in its raw command line with a pattern (<c>ParseCommandLine</c> in its
    /// <c>apphelpers.pas</c>): <c>--host="value"</c>, quotes removed, from 12.x to the current version. A value can't
    /// hold a quote, and one starting with <c>-</c> or holding a space could be read as another switch. Without
    /// <c>--description</c> the session is temporary: HeidiSQL deletes it afterwards. Network type 0 is MariaDB/MySQL over
    /// TCP/IP, 8 PostgreSQL over TCP/IP.
    /// </summary>
    private static DatabaseClientCommand HeidiSqlCommand(string executable, bool postgres, string port, string user, string? password)
    {
        List<string> parts = [$"--nettype={(postgres ? 8 : 0)}", "--host=\"127.0.0.1\"", $"--port={port}"];
        if (IsHeidiSqlValue(user)) parts.Add($"--user=\"{user}\"");
        var leftOut = false;
        if (!string.IsNullOrEmpty(password))
        {
            if (IsHeidiSqlValue(password)) parts.Add($"--password=\"{password}\"");
            else leftOut = true;
        }
        // A PostgreSQL connection needs a database: the one every cluster has, as the CLI command uses.
        if (postgres) parts.Add("--databases=\"postgres\"");
        return new DatabaseClientCommand(executable, [], string.Join(' ', parts), leftOut);
    }

    /// <summary>
    /// DBeaver's <c>-con</c> takes one argument of <c>name=value</c> pairs split by <c>|</c>: a user or password holding
    /// either character is left out for DBeaver to ask, and the name has them replaced. The driver is named by its
    /// ID (<c>postgresql</c> is DBeaver's old PostgreSQL driver). The connection is temporary (<c>save</c> defaults to
    /// false), so opening an instance again doesn't pile up saved connections.
    /// </summary>
    private static DatabaseClientCommand DBeaverCommand(string executable, DatabaseInstance instance, bool postgres, string port, string user, string? password)
    {
        var driver = instance.Engine switch
        {
            DatabaseEngineType.MariaDb => "mariaDB",
            DatabaseEngineType.PostgreSql => "postgres-jdbc",
            _ => "mysql8",
        };
        List<string> pairs = [$"driver={driver}", "host=127.0.0.1", $"port={port}"];
        if (postgres) pairs.Add("database=postgres");
        if (IsDBeaverValue(user)) pairs.Add($"user={user}");
        var leftOut = !string.IsNullOrEmpty(password) && !IsDBeaverValue(password);
        // Saving the password (an empty one included) keeps DBeaver from asking for it; one left out is asked for.
        if (!leftOut)
        {
            if (!string.IsNullOrEmpty(password)) pairs.Add($"password={password}");
            pairs.Add("savePassword=true");
        }
        var name = new string($"KuraTako · {instance.Name}".Select(c => c is '|' or '=' || char.IsControl(c) ? ' ' : c).ToArray());
        pairs.Add($"name={name}");
        pairs.Add("connect=true");
        return new DatabaseClientCommand(executable, ["-con", string.Join('|', pairs)], null, leftOut);
    }

    private static bool IsHeidiSqlValue(string value) =>
        value.Length > 0 && value[0] != '-' && !value.Any(c => c == '"' || char.IsWhiteSpace(c) || char.IsControl(c));

    private static bool IsDBeaverValue(string value) =>
        value.Length > 0 && !value.Any(c => c is '|' or '=' || char.IsControl(c));
}
