using KuraTako.Core.Models;
using KuraTako.Core.Storage;

namespace KuraTako.Core.Binaries;

public enum BinaryRemovalKind
{
    /// <summary><c>scoop uninstall &lt;package&gt;</c>: removes every version of the package from the user's Scoop.</summary>
    ScoopUninstall,
    /// <summary>Deletes a version KuraTako downloaded into its own bin folder.</summary>
    DeleteFolder,
    /// <summary>Drops a custom folder from the list; its files stay where they are.</summary>
    ForgetFolder,
}

/// <summary>
/// What removing an installed binary from the Version Center does, and the folder it affects. Instances with their
/// executables anywhere inside <see cref="Directory"/> block the removal.
/// </summary>
public sealed record BinaryRemoval(BinaryRemovalKind Kind, string Directory, string? ScoopRoot = null, string? Package = null)
{
    /// <summary>
    /// How <paramref name="binary"/> can be removed, or null when KuraTako may not do it: a package of the global Scoop
    /// needs administrator rights, and a download must lie inside KuraTako's own bin folder.
    /// </summary>
    public static BinaryRemoval? For(InstalledBinary binary, string userScoopRoot, StoragePaths paths) =>
        For(binary.Source, binary.PackageName, binary.RootDirectory, userScoopRoot, paths);

    /// <inheritdoc cref="For(InstalledBinary, string, StoragePaths)"/>
    public static BinaryRemoval? For(InstalledRuntime runtime, string userScoopRoot, StoragePaths paths) =>
        For(runtime.Source, runtime.PackageName, runtime.RootDirectory, userScoopRoot, paths);

    private static BinaryRemoval? For(BinarySource source, string? packageName, string rootDirectory, string userScoopRoot, StoragePaths paths)
    {
        switch (source)
        {
            case BinarySource.Scoop:
                // The scanner reports <root>\apps\<package>\<version> (the target of "current").
                if (packageName is not { } package || !ScoopCli.IsPackageName(package)) return null;
                var packageDir = Path.Combine(userScoopRoot, "apps", package);
                return PathSafety.IsWithin(rootDirectory, packageDir) && !PathSafety.IsWithin(packageDir, rootDirectory)
                    ? new BinaryRemoval(BinaryRemovalKind.ScoopUninstall, packageDir, userScoopRoot, package)
                    : null;
            case BinarySource.ManagedDownload:
                return PathSafety.IsWithin(rootDirectory, paths.BinDirectory) && !PathSafety.IsWithin(paths.BinDirectory, rootDirectory)
                    ? new BinaryRemoval(BinaryRemovalKind.DeleteFolder, rootDirectory)
                    : null;
            case BinarySource.Custom:
                return new BinaryRemoval(BinaryRemovalKind.ForgetFolder, rootDirectory);
            default:
                return null;
        }
    }

    /// <summary>
    /// Removing <paramref name="package"/> from the user's Scoop by its name, for the Version Center's package list:
    /// an installed package, or what a failed install left (<see cref="ScoopCli.IsUnfinished"/>), which lists no binary.
    /// </summary>
    public static BinaryRemoval? ForScoopPackage(string package, string userScoopRoot) =>
        ScoopCli.IsPackageName(package)
            ? new BinaryRemoval(BinaryRemovalKind.ScoopUninstall, Path.Combine(userScoopRoot, "apps", package), userScoopRoot, package)
            : null;

    public bool IsUsedBy(DatabaseInstance instance) =>
        PathSafety.IsWithin(instance.ServerBinaryPath, Directory) || PathSafety.IsWithin(instance.BinaryRootPath, Directory);

    /// <summary>The versions a Scoop uninstall removes along with the listed one (Scoop keeps older ones after an update).</summary>
    public IReadOnlyList<string> ScoopVersions()
    {
        if (Kind != BinaryRemovalKind.ScoopUninstall) return [];
        try
        {
            return System.IO.Directory.GetDirectories(Directory)
                .Select(Path.GetFileName).OfType<string>()
                .Where(name => !name.Equals("current", StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }
}
