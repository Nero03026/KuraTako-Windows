using System.Text;

namespace KuraTako.Core.Runtimes;

public enum PhpExtensionGroup { Database, Common }

/// <summary>An extension that ships with PHP for Windows (a DLL in its <c>ext</c> folder), offered in the Version Center.</summary>
/// <param name="Names">What an <c>extension=</c> line may call it, current name first: <c>gd</c> was <c>gd2</c> before PHP 8.
/// Its DLL is <c>php_&lt;name&gt;.dll</c>.</param>
public sealed record PhpExtension(string Name, string Purpose, PhpExtensionGroup Group, IReadOnlyList<string> Names)
{
    public PhpExtension(string name, string purpose, PhpExtensionGroup group) : this(name, purpose, group, [name]) { }
}

/// <param name="FileName">The DLL in the extension folder, or null when this build doesn't ship it.</param>
/// <param name="EnabledIn">The ini file (relative to the PHP folder) that already enables it. Enabling it a second time
/// makes PHP warn "Module already loaded" on every run, so KuraTako leaves it to that file.</param>
/// <param name="Selected">Enabled in KuraTako's own ini file.</param>
public sealed record PhpExtensionState(PhpExtension Extension, string? FileName, string? EnabledIn, bool Selected)
{
    public bool Available => FileName is not null;
    public bool Enabled => EnabledIn is not null || Selected;
}

/// <param name="ConfigFile">KuraTako's own ini file: <c>cli\conf.d\kuratako.ini</c> in the PHP folder.</param>
/// <param name="ExtensionDirectory">Where PHP looks for extension DLLs: the <c>extension_dir</c> another ini file sets,
/// or <c>ext</c> next to php.exe.</param>
/// <param name="SetsExtensionDirectory">No other ini file sets <c>extension_dir</c> (the official ZIP ships no php.ini), so
/// KuraTako's file must: PHP's built-in default is <c>C:\php\ext</c>.</param>
/// <param name="OtherExtensions">Values of <c>extension=</c> lines in KuraTako's file that the Version Center doesn't offer,
/// kept as they are unless another ini file enables them too.</param>
public sealed record PhpExtensionSettings(
    string PhpDirectory,
    string ConfigFile,
    string ExtensionDirectory,
    bool SetsExtensionDirectory,
    IReadOnlyList<PhpExtensionState> Extensions,
    IReadOnlyList<string> OtherExtensions)
{
    public bool ExtensionDirectoryExists => Directory.Exists(ExtensionDirectory);

    /// <summary>Enabled by KuraTako's file and by another ini file too (one edited afterwards): PHP warns on every run
    /// until KuraTako's file is saved again without them.</summary>
    public IReadOnlyList<PhpExtensionState> Duplicates => Extensions.Where(s => s.Selected && s.EnabledIn is not null).ToList();
}

/// <summary>What an ini file sets that matters here: the extensions it enables and its <c>extension_dir</c>.</summary>
/// <param name="Extensions">The values of its <c>extension=</c> lines, as written (quotes removed).</param>
public sealed record PhpIniFacts(IReadOnlyList<string> Extensions, string? ExtensionDirectory);

/// <summary>
/// Turns on extensions that ship with a PHP version without touching its php.ini: KuraTako writes them to its own
/// <c>cli\conf.d\kuratako.ini</c> in the PHP folder. Every PHP that KuraTako starts reads that folder through
/// <c>PHP_INI_SCAN_DIR</c> (<see cref="RuntimeTerminal"/>, <see cref="RuntimeDefaults"/>), and so does Scoop's own.
/// </summary>
public static class PhpExtensions
{
    public const string FileName = "kuratako.ini";

    /// <summary>The ones a project typically needs to reach KuraTako's databases, and the common ones frameworks and
    /// Composer need. Redis, MongoDB and Memcached clients are PECL extensions that don't ship with PHP.</summary>
    public static IReadOnlyList<PhpExtension> Catalog { get; } =
    [
        new("pdo_mysql", "MySQL、MariaDB（PDO，框架常用）", PhpExtensionGroup.Database),
        new("mysqli", "MySQL、MariaDB（mysqli）", PhpExtensionGroup.Database),
        new("pdo_pgsql", "PostgreSQL（PDO）", PhpExtensionGroup.Database),
        new("pgsql", "PostgreSQL（pgsql）", PhpExtensionGroup.Database),
        new("pdo_sqlite", "SQLite（PDO）", PhpExtensionGroup.Database),
        new("sqlite3", "SQLite（sqlite3）", PhpExtensionGroup.Database),
        new("openssl", "HTTPS 與加密，Composer 需要", PhpExtensionGroup.Common),
        new("mbstring", "多位元組字串（中文等）", PhpExtensionGroup.Common),
        new("curl", "HTTP 連線", PhpExtensionGroup.Common),
        new("zip", "ZIP 壓縮檔，Composer 使用", PhpExtensionGroup.Common),
        new("fileinfo", "判斷檔案類型", PhpExtensionGroup.Common),
        new("intl", "國際化（日期、數字、排序）", PhpExtensionGroup.Common),
        new("gd", "圖片處理", PhpExtensionGroup.Common, ["gd", "gd2"]),
        new("sodium", "現代加密函式", PhpExtensionGroup.Common),
    ];

    /// <summary>
    /// Turned on for a PHP that KuraTako downloads, unless the user unticks it: the official ZIP enables none, Composer
    /// needs <c>openssl</c> (and uses <c>curl</c> and <c>zip</c>), and projects reach the databases through these drivers.
    /// </summary>
    public static IReadOnlySet<string> Recommended { get; } = new HashSet<string>(
        ["pdo_mysql", "mysqli", "pdo_pgsql", "pdo_sqlite", "openssl", "mbstring", "curl", "zip", "fileinfo"], StringComparer.Ordinal);

    /// <summary>
    /// What Composer and frameworks such as Laravel need that PHP for Windows ships as a DLL (ctype, dom, pdo, tokenizer,
    /// xml and the like are built in). A fresh Scoop PHP or official ZIP enables none of them.
    /// </summary>
    public static IReadOnlyList<string> Essential { get; } = ["openssl", "mbstring", "curl", "fileinfo"];

    private static readonly string[] PdoDrivers = ["pdo_mysql", "pdo_pgsql", "pdo_sqlite"];

    public static string ConfigFile(string phpDirectory) => Path.Combine(phpDirectory, "cli", "conf.d", FileName);

    /// <summary>
    /// The <see cref="Essential"/> extensions this build ships but no ini file enables, plus its PDO drivers (as one
    /// entry, <c>pdo_mysql／pdo_pgsql／pdo_sqlite</c>) when none of them is enabled: a project can't reach a database then.
    /// </summary>
    public static IReadOnlyList<string> MissingEssentials(PhpExtensionSettings settings)
    {
        var missing = settings.Extensions.Where(s => Essential.Contains(s.Extension.Name) && s.Available && !s.Enabled).Select(s => s.Extension.Name).ToList();
        var drivers = settings.Extensions.Where(s => PdoDrivers.Contains(s.Extension.Name) && s.Available).ToList();
        if (drivers.Count > 0 && !drivers.Any(d => d.Enabled)) missing.Add(string.Join("／", drivers.Select(d => d.Extension.Name)));
        return missing;
    }

    /// <summary>
    /// Adds <see cref="Recommended"/> to what KuraTako's file enables, keeping the extensions already chosen there.
    /// Returns the catalog names that are now enabled and weren't before.
    /// </summary>
    public static IReadOnlyList<string> EnableRecommended(PhpExtensionSettings settings)
    {
        var chosen = settings.Extensions.Where(s => s.Selected).Select(s => s.Extension.Name).Concat(Recommended).ToHashSet(StringComparer.Ordinal);
        Save(settings, chosen);
        return settings.Extensions
            .Where(s => Recommended.Contains(s.Extension.Name) && s.Available && !s.Enabled)
            .Select(s => s.Extension.Name)
            .ToList();
    }

    /// <summary>
    /// For a PHP that was just installed: <see cref="EnableRecommended"/>, unless KuraTako's file is there already. Scoop
    /// keeps it in the package's persisted <c>cli</c> folder, so a reinstall keeps what the user chose before.
    /// </summary>
    public static IReadOnlyList<string> EnableRecommendedForNewInstall(string phpDirectory) =>
        File.Exists(ConfigFile(phpDirectory)) ? [] : EnableRecommended(Read(phpDirectory));

    /// <summary>
    /// The ini files PHP reads besides KuraTako's when KuraTako starts it, in PHP's order: the php.ini next to php.exe
    /// (<c>php-cli.ini</c> first, as the CLI looks for it), then the <c>.ini</c> files in <c>cli</c> and <c>cli\conf.d</c>
    /// (<c>PHP_INI_SCAN_DIR</c>), each folder sorted by name.
    /// </summary>
    public static IReadOnlyList<string> IniFiles(string phpDirectory)
    {
        List<string> files = [];
        if (new[] { "php-cli.ini", "php.ini" }.Select(n => Path.Combine(phpDirectory, n)).FirstOrDefault(File.Exists) is { } main)
            files.Add(main);
        var ours = ConfigFile(phpDirectory);
        var cli = Path.Combine(phpDirectory, "cli");
        foreach (var folder in new[] { cli, Path.Combine(cli, "conf.d") })
        {
            if (!Directory.Exists(folder)) continue;
            // PHP takes names ending in ".ini" exactly, sorted byte by byte.
            files.AddRange(Directory.EnumerateFiles(folder)
                .Where(f => Path.GetFileName(f).EndsWith(".ini", StringComparison.Ordinal) && !string.Equals(f, ours, StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.Ordinal));
        }
        return files;
    }

    public static PhpExtensionSettings Read(string phpDirectory)
    {
        var enabledIn = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? extensionDirectory = null;
        foreach (var file in IniFiles(phpDirectory))
        {
            if (ReadFacts(file) is not { } facts) continue;
            foreach (var value in facts.Extensions) enabledIn.TryAdd(NormalizeName(value), Path.GetRelativePath(phpDirectory, file));
            if (facts.ExtensionDirectory is { } dir) extensionDirectory = dir;
        }

        // A relative extension_dir is found from php.exe's folder, as Windows looks there first for a DLL.
        var extensions = extensionDirectory is null
            ? Path.Combine(phpDirectory, "ext")
            : Path.GetFullPath(Path.Combine(phpDirectory, extensionDirectory));

        var config = ConfigFile(phpDirectory);
        var ours = ReadFacts(config)?.Extensions ?? [];
        var selected = ours.Select(NormalizeName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var states = Catalog.Select(e => new PhpExtensionState(
            e,
            FileName: e.Names.Select(n => $"php_{n}.dll").FirstOrDefault(f => File.Exists(Path.Combine(extensions, f))),
            EnabledIn: e.Names.Select(n => enabledIn.GetValueOrDefault(n)).FirstOrDefault(f => f is not null),
            Selected: e.Names.Any(selected.Contains))).ToList();
        var others = ours
            .Where(v => !enabledIn.ContainsKey(NormalizeName(v)) && !Catalog.Any(e => e.Names.Contains(NormalizeName(v), StringComparer.OrdinalIgnoreCase)))
            .ToList();

        return new PhpExtensionSettings(phpDirectory, config, extensions, extensionDirectory is null, states, others);
    }

    /// <summary>
    /// Writes KuraTako's ini file with the extensions of <paramref name="chosen"/> (catalog names) that this build ships
    /// and no other ini file enables. When nothing is left the file goes, and so do the folders KuraTako made for it.
    /// </summary>
    public static void Save(PhpExtensionSettings settings, IReadOnlySet<string> chosen)
    {
        var config = settings.ConfigFile;
        var files = FilesToEnable(settings, chosen);
        if (files.Count == 0 && settings.OtherExtensions.Count == 0)
        {
            if (File.Exists(config)) File.Delete(config);
            RemoveEmptyFolders(config);
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(config)!);
        var temporary = config + ".tmp";
        // No byte order mark: it isn't needed, and older PHP may read it as text.
        File.WriteAllText(temporary, Render(settings.SetsExtensionDirectory, [.. files, .. settings.OtherExtensions]), new UTF8Encoding(false));
        File.Move(temporary, config, overwrite: true);
    }

    /// <summary>The DLLs to name in KuraTako's file, in catalog order.</summary>
    public static IReadOnlyList<string> FilesToEnable(PhpExtensionSettings settings, IReadOnlySet<string> chosen) =>
        settings.Extensions
            .Where(s => chosen.Contains(s.Extension.Name) && s.FileName is not null && s.EnabledIn is null)
            .Select(s => s.FileName!)
            .ToList();

    /// <summary>
    /// The file's text. Each extension is named by its DLL (<c>php_pdo_mysql.dll</c>), which every PHP version accepts;
    /// a bare name works only from PHP 7.2.
    /// </summary>
    public static string Render(bool setsExtensionDirectory, IEnumerable<string> extensions)
    {
        var text = new StringBuilder()
            .Append("; 由 KuraTako 產生：版本中心「PHP 擴充」勾選的擴充。\r\n")
            .Append("; 請在 KuraTako 中變更，這裡的修改會在下次儲存時被覆寫。\r\n");
        if (setsExtensionDirectory) text.Append("extension_dir = \"ext\"\r\n");
        foreach (var extension in extensions)
            text.Append("extension=").Append(IsPlain(extension) ? extension : $"\"{extension}\"").Append("\r\n");
        return text.ToString();
    }

    /// <summary>
    /// The <c>extension</c> and <c>extension_dir</c> lines of an ini file. Comments are skipped, and so are the
    /// <c>[PATH=…]</c> and <c>[HOST=…]</c> sections, which only apply to web requests.
    /// </summary>
    public static PhpIniFacts Parse(string text)
    {
        List<string> extensions = [];
        string? extensionDirectory = null;
        var skipping = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line[0] is ';' or '#') continue;
            if (line[0] == '[')
            {
                var section = line.TrimStart('[').TrimStart();
                skipping = section.StartsWith("PATH=", StringComparison.OrdinalIgnoreCase) || section.StartsWith("HOST=", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            var eq = line.IndexOf('=');
            if (skipping || eq <= 0) continue;
            var key = line[..eq].Trim();
            if (Value(line[(eq + 1)..]) is not { Length: > 0 } value) continue;
            if (key.Equals("extension", StringComparison.OrdinalIgnoreCase)) extensions.Add(value);
            else if (key.Equals("extension_dir", StringComparison.OrdinalIgnoreCase)) extensionDirectory = value;
        }
        return new PhpIniFacts(extensions, extensionDirectory);
    }

    /// <summary>What PHP calls an extension given in an <c>extension=</c> line: <c>php_pdo_mysql.dll</c>,
    /// <c>pdo_mysql</c> and <c>C:\php\ext\php_pdo_mysql.dll</c> are all <c>pdo_mysql</c>.</summary>
    public static string NormalizeName(string value)
    {
        var name = value[(value.LastIndexOfAny(['\\', '/']) + 1)..].ToLowerInvariant();
        if (name.EndsWith(".dll", StringComparison.Ordinal)) name = name[..^4];
        return name.StartsWith("php_", StringComparison.Ordinal) ? name[4..] : name;
    }

    private static PhpIniFacts? ReadFacts(string file)
    {
        try { return File.Exists(file) ? Parse(File.ReadAllText(file)) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>A value with its quotes or trailing comment removed.</summary>
    private static string? Value(string raw)
    {
        var value = raw.Trim();
        if (value.Length > 0 && value[0] is '"' or '\'')
        {
            var end = value.IndexOf(value[0], 1);
            return end > 0 ? value[1..end] : null;
        }
        var comment = value.IndexOf(';');
        return (comment >= 0 ? value[..comment] : value).Trim();
    }

    private static bool IsPlain(string value) => value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-');

    /// <summary>
    /// Removes <c>cli\conf.d</c> and <c>cli</c> when they are empty real folders: KuraTako made them for a PHP that has
    /// none (the official ZIP, Laragon). Scoop's <c>cli</c> is a junction to its persisted copy and stays.
    /// </summary>
    private static void RemoveEmptyFolders(string config)
    {
        var confD = new DirectoryInfo(Path.GetDirectoryName(config)!);
        var cli = confD.Parent!;
        if (!cli.Exists || cli.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
        foreach (var folder in new[] { confD, cli })
        {
            folder.Refresh();
            if (!folder.Exists || folder.Attributes.HasFlag(FileAttributes.ReparsePoint) || folder.EnumerateFileSystemInfos().Any()) return;
            folder.Delete();
        }
    }
}
