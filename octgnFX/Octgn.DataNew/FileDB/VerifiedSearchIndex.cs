namespace Octgn.DataNew.FileDB
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;

    using Octgn.Library.Verification;

    /// <summary>
    /// Makes the folders a query looks in follow the game that was verified, instead of what
    /// is on disk at the time of the query.
    /// </summary>
    /// <remarks>
    /// A query lists folders on disk and loads the collection's file from each. For the files
    /// of a verified game that is not good enough:
    ///  - A file that was removed after the game was verified would just not be listed, and
    ///    the game would go on without it. Here it stays listed, so that it is loaded from the
    ///    verified copy, or the load fails where no copy was kept.
    ///  - A file that was added after the game was verified is not part of that game. Here it
    ///    is not listed.
    /// Folders of other games, and collections whose file the snapshot does not cover, are
    /// left as they are on disk.
    /// </remarks>
    internal static class VerifiedSearchIndex
    {
        public static DirectoryInfo[] Apply(ICollectionDefinition definition, DirectoryInfo[] onDisk, GameSnapshot snapshot)
        {
            if (snapshot == null) return onDisk;

            var filePart = definition.Parts.FirstOrDefault(x => x.PartType == PartType.File);
            if (filePart == null) return onDisk;
            var fileName = filePart.PartString;

            var folders = new List<DirectoryInfo>();
            var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var folder in onDisk)
            {
                var file = Path.Combine(folder.FullName, fileName);
                if (snapshot.Covers(file) && !snapshot.Contains(file)) continue;

                folders.Add(folder);
                listed.Add(Trim(folder.FullName));
            }

            foreach (var file in snapshot.Files)
            {
                if (!string.Equals(Path.GetFileName(file), fileName, StringComparison.OrdinalIgnoreCase)) continue;

                var folder = Trim(Path.GetDirectoryName(file));
                if (listed.Contains(folder)) continue;
                if (!IsFolderOf(definition, folder)) continue;

                folders.Add(new DirectoryInfo(folder));
                listed.Add(folder);
            }

            return folders.ToArray();
        }

        /// <summary>
        /// Whether the folder is where the collection keeps one of its files: under the
        /// collection's root, as deep as the collection's parts say, with the fixed folder
        /// names in the right places.
        /// </summary>
        private static bool IsFolderOf(ICollectionDefinition definition, string folder)
        {
            var root = Trim(Path.GetFullPath(Path.Combine(definition.Config.Directory, definition.Root.PartString)));
            if (!folder.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;

            var names = folder.Substring(root.Length + 1).Split(Path.DirectorySeparatorChar);
            var parts = definition.Parts.TakeWhile(x => x.PartType != PartType.File).ToArray();
            if (names.Length != parts.Length) return false;

            for (var i = 0; i < parts.Length; i++)
            {
                if (parts[i].PartType != PartType.Directory) continue;
                if (!string.Equals(names[i], parts[i].PartString, StringComparison.OrdinalIgnoreCase)) return false;
            }
            return true;
        }

        private static string Trim(string folder)
        {
            return folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }
}
