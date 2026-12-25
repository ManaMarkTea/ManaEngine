using Mana.Code.Content;
using ManaEditor.Code.Assets;

namespace ManaEditor.Code.Levels
{
    /// <summary>
    /// Where levels live on disk, and what is in there. Levels are authored content, unlike the caches
    /// <see cref="ManaProjectFolder"/> is also used for -- the "first folder that already exists wins" rule
    /// it applies here is what makes a repo checkout keep its levels in the repo, travelling with it, rather
    /// than beside a build output nobody would think to look in.
    /// </summary>
    public static class ManaLevelLibrary
    {
        public const string FolderName = "Content/Levels";

        /// <summary>
        /// The folder levels are read from and written to, created if this is the first time. Never throws
        /// on a read-only location -- it falls back to the executable's own folder, which is at worst a
        /// place levels can still be saved.
        /// </summary>
        public static string ResolveFolder() => ManaProjectFolder.Resolve(FolderName);

        /// <summary>
        /// Every folder levels are kept in: the main one (no name), then each game's own
        /// (<c>Games/&lt;Name&gt;/Content/Levels</c>, the content mounts beside it), named by its game.
        /// </summary>
        public static IReadOnlyList<(string Game, string Folder)> Folders() => Folders(ResolveFolder());

        public static IReadOnlyList<(string Game, string Folder)> Folders(string mainFolder)
        {
            var main = Path.GetFullPath(mainFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var folders = new List<(string, string)> { (string.Empty, main) };
            if (Path.GetDirectoryName(main) is { } content)
            {
                folders.AddRange(ManaContentMounts.For(content).Where(mount => !mount.IsMain)
                    .Select(mount => (mount.Name, Path.Combine(mount.Root, "Levels")))
                    .Where(game => Directory.Exists(game.Item2)));
            }
            return folders;
        }

        /// <summary>Downloaded scene packs: the zips in <c>Downloaded/</c> and the levels imported from them into
        /// <c>Library/Imported/</c> (both gitignored). Listed in the editor only.</summary>
        public const string DownloadedName = Imports.ManaDownloads.FolderName;

        /// <summary>
        /// What the editor offers: <see cref="Folders(string)"/>, then the downloaded packs and their imports when there
        /// are any. Kept apart so the content checks, the web selector and the phone never see those scenes.
        /// </summary>
        public static IReadOnlyList<(string Game, string Folder)> EditorFolders(string mainFolder)
        {
            var folders = Folders(mainFolder).ToList();
            if (Imports.ManaDownloads.Checkout(mainFolder) is { Length: > 0 } checkout)
            {
                foreach (var folder in new[] { Imports.ManaDownloads.Folder(checkout), Imports.ManaDownloads.ImportedRoot(checkout) })
                {
                    if (Directory.Exists(folder))
                    {
                        folders.Add((DownloadedName, folder));
                    }
                }
            }
            return folders;
        }

        /// <summary>Every level the editor lists -- and every downloaded pack, which imports when opened -- newest first.</summary>
        public static IReadOnlyList<string> List()
        {
            var main = ResolveFolder();
            var levels = EditorFolders(main).SelectMany(folder => ListOne(folder.Folder))
                .Where(path => !IsInsideImportSource(path));
            if (Imports.ManaDownloads.Checkout(main) is { Length: > 0 } checkout)
            {
                levels = levels.Concat(Imports.ManaDownloads.Packs(checkout));
            }
            return levels.OrderByDescending(File.GetLastWriteTimeUtc).ToList();
        }

        // A pack's own unpacked files are the importer's working copy, not levels of ours.
        private static bool IsInsideImportSource(string path)
        {
            var forward = path.Replace(Path.DirectorySeparatorChar, '/');
            return forward.Contains("/Library/Imported/", StringComparison.OrdinalIgnoreCase)
                && forward.Contains("/source/", StringComparison.OrdinalIgnoreCase);
        }

        public static IReadOnlyList<string> List(string mainFolder)
        {
            return Folders(mainFolder).SelectMany(folder => ListOne(folder.Folder))
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .ToList();
        }

        private static IEnumerable<string> ListOne(string folder)
        {
            if (!Directory.Exists(folder))
            {
                return Array.Empty<string>();
            }

            try
            {
                return Directory
                    .EnumerateFiles(folder, "*" + ManaLevel.FileExtension, new EnumerationOptions
                    {
                        RecurseSubdirectories = true, IgnoreInaccessible = true,
                        AttributesToSkip = FileAttributes.ReparsePoint
                    })
                    .ToList();
            }
            catch (IOException)
            {
                return Array.Empty<string>();
            }
        }

        /// <summary>
        /// Where a level sits among the folders, for menus and the scene browser: relative to the main folder,
        /// <c>Games/&lt;Name&gt;/...</c> for a game's, <c>Downloaded/...</c> for a pack or its imported levels -- or null for none.
        /// </summary>
        public static string? RelativePath(string path, string mainFolder)
        {
            var full = Path.GetFullPath(path);
            foreach (var (game, folder) in EditorFolders(mainFolder))
            {
                var relative = Path.GetRelativePath(folder, full);
                if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar))
                {
                    continue;
                }
                if (game.Length == 0)
                {
                    return relative;
                }
                if (game == DownloadedName)
                {
                    return Path.Combine(DownloadedName, relative);
                }
                return Path.Combine("Games", game, relative);
            }
            return null;
        }

        /// <summary>Turns a typed-in name into a full path, and leaves a path that is already one alone.</summary>
        public static string ResolvePath(string nameOrPath)
        {
            if (string.IsNullOrWhiteSpace(nameOrPath))
            {
                nameOrPath = "Untitled";
            }

            if (Path.IsPathRooted(nameOrPath))
            {
                return Path.ChangeExtension(nameOrPath, ManaLevel.FileExtension);
            }

            var safeName = string.Concat(nameOrPath.Split(ManaCore.Assets.ManaFileNames.InvalidChars)).Trim();
            if (safeName.Length == 0)
            {
                safeName = "Untitled";
            }

            // A level by that name in any folder (a game's own included) is that one; otherwise a new one in the main folder.
            var file = Path.ChangeExtension(safeName, ManaLevel.FileExtension);
            return Folders().Select(folder => Path.Combine(folder.Folder, file)).FirstOrDefault(File.Exists)
                ?? Path.Combine(ResolveFolder(), file);
        }

        /// <summary>
        /// A level a game names (<see cref="Mana.Code.GameModes.ManaPlaySession.OpenLevel"/>): beside the level playing
        /// when it is there, else any folder's (<see cref="ResolvePath"/>); a path with folders in it is kept as it is.
        /// </summary>
        public static string ResolveNear(string nameOrPath, string? playing, Func<string, bool>? exists = null)
        {
            var file = nameOrPath;
            if (!file.EndsWith(ManaLevel.FileExtension, StringComparison.OrdinalIgnoreCase))
            {
                file += ManaLevel.FileExtension;
            }
            // A content path (@Game/Levels/X.manalevel), as a placed level or a door names one.
            if (file.StartsWith('@') && Mana.Code.Content.ManaContentMounts.FullPath(ManaEditor.Code.Assets.ManaContentLibrary.Root, file) is { } mounted)
            {
                return mounted;
            }
            if (Path.IsPathRooted(file) || file.Contains('/') || file.Contains('\\'))
            {
                return file;
            }
            exists ??= File.Exists;
            if (!string.IsNullOrEmpty(playing))
            {
                var beside = Path.Combine(Path.GetDirectoryName(playing) ?? "", file);
                if (exists(beside))
                {
                    return beside;
                }
            }
            return ResolvePath(Path.GetFileNameWithoutExtension(file));
        }

        public static string DisplayName(string path) => Path.GetFileNameWithoutExtension(path);
    }
}
