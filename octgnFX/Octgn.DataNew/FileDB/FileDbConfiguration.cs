namespace Octgn.DataNew.FileDB
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;

    using Octgn.Library.Verification;

    public class FileDbConfiguration
    {
        internal string Directory { get; set; }
        internal List<ICollectionDefinition> Configurations { get; set; }
        internal bool IsExternalDb { get; set; }
        internal ICacheProvider Cache { get; set; }

        /// <summary>
        /// Whether the database keeps what it has loaded. See <see cref="KeepLoadedData"/>.
        /// </summary>
        public bool KeepsLoadedData { get; private set; }

        private readonly Dictionary<Guid, DirectoryInfo[]> _keptSearchIndex = new Dictionary<Guid, DirectoryInfo[]>();
        private GameSnapshot _followedSnapshot;

        private readonly HashSet<string> _failedLoads = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public FileDbConfiguration()
        {
            Configurations = new List<ICollectionDefinition>();
            IsExternalDb = false;
        }

        public FileDbConfiguration SetCacheProvider(ICacheProvider cache)
        {
            Cache = cache;
            if (KeepsLoadedData) StopWatchingFiles();
            return this;
        }

        public FileDbConfiguration SetCacheProvider<T>() where T : ICacheProvider
        {
            return SetCacheProvider(Activator.CreateInstance<T>());
        }

        /// <summary>
        /// Makes the database go on using the data it has loaded, whatever happens to the files
        /// afterwards. From here on each collection's folders are listed once, the first time
        /// the collection is queried, and a loaded file is not watched and not read again. So
        /// a file that is changed or deleted later stays as it was loaded, and a file that is
        /// added later is not picked up. A file that could not be loaded is not tried again
        /// either, so the data stays as it was first loaded even if the file is repaired. This
        /// needs a cache provider: without one every query reads the files again.
        /// The game engine turns this on outside developer mode, so that a game in progress
        /// does not depend on its files.
        /// </summary>
        public FileDbConfiguration KeepLoadedData()
        {
            KeepsLoadedData = true;
            StopWatchingFiles();
            return this;
        }

        /// <summary>
        /// The folders a query of the collection looks in. They are listed again for every
        /// query, unless the database keeps what it has loaded. For a game that was verified
        /// the list follows what was verified, see <see cref="VerifiedSearchIndex"/>.
        /// </summary>
        internal DirectoryInfo[] SearchIndex(ICollectionDefinition definition)
        {
            var snapshot = GameSnapshot.Current;

            lock (_keptSearchIndex)
            {
                if (!ReferenceEquals(_followedSnapshot, snapshot))
                {
                    _followedSnapshot = snapshot;
                    ForgetWhatWasLoadedBefore(snapshot);
                }
            }

            if (!KeepsLoadedData) return VerifiedSearchIndex.Apply(definition, definition.CreateSearchIndex(), snapshot);

            lock (_keptSearchIndex)
            {
                DirectoryInfo[] index;
                if (!_keptSearchIndex.TryGetValue(definition.Key, out index))
                {
                    index = VerifiedSearchIndex.Apply(definition, definition.CreateSearchIndex(), snapshot);
                    _keptSearchIndex.Add(definition.Key, index);
                }
                // A query narrows its own copy.
                return (DirectoryInfo[])index.Clone();
            }
        }

        /// <summary>
        /// Drops what the database holds from before the game was verified, so that nothing of
        /// the game is used that did not come from its verified files. The engine verifies a
        /// game before it reads it, so there is normally nothing to drop. This is for the case
        /// that something read the game first.
        /// </summary>
        private void ForgetWhatWasLoadedBefore(GameSnapshot snapshot)
        {
            // A list that was made before the game was verified doesn't follow what was verified.
            _keptSearchIndex.Clear();
            // What failed to load before the game was verified gets its try as verified.
            lock (_failedLoads)
            {
                _failedLoads.Clear();
            }

            if (snapshot == null) return;

            // An object that was loaded from the game's files as they were before is not verified.
            var cache = Cache as FullCacheProvider;
            if (cache != null) cache.InvalidatePaths(snapshot.Covers);
        }

        /// <summary>
        /// Makes the next query of every collection list its folders again, and try again the
        /// files that could not be loaded. For when this process itself changed the files, as
        /// installing or removing a game does.
        /// </summary>
        internal void ForgetSearchIndex()
        {
            lock (_keptSearchIndex)
            {
                _keptSearchIndex.Clear();
            }
            lock (_failedLoads)
            {
                _failedLoads.Clear();
            }
        }

        /// <summary>
        /// Puts a freshly loaded object in the cache and gives back the object to use for the
        /// file. While the database keeps what it loaded that is the object that was loaded
        /// first: two queries can both find the file not loaded yet and both read it, and the
        /// second must not replace what the first one is already using.
        /// </summary>
        internal T Cached<T>(string path, T loaded) where T : class
        {
            var cache = Cache;
            if (cache == null) return loaded;

            var keeping = cache as FullCacheProvider;
            if (keeping != null) return keeping.AddOrKeepObject(path, loaded);

            cache.AddObjectToCache(path, loaded);
            return loaded;
        }

        /// <summary>
        /// Notes that a file could not be loaded. While the database keeps what it loaded, the
        /// file is then left out for good, instead of being read again by every later query.
        /// </summary>
        internal void RememberFailedLoad(string path)
        {
            if (!KeepsLoadedData || string.IsNullOrEmpty(path)) return;

            lock (_failedLoads)
            {
                _failedLoads.Add(path);
            }
        }

        /// <summary>
        /// Whether the file was tried before and is now left out. See <see cref="RememberFailedLoad"/>.
        /// </summary>
        internal bool HasFailedToLoad(string path)
        {
            if (!KeepsLoadedData) return false;

            lock (_failedLoads)
            {
                return _failedLoads.Contains(path);
            }
        }

        /// <summary>
        /// Runs work that queries the database just before this process changes the files, as
        /// removing a game does. The work sees the folders as they are now, and the folders
        /// are listed again after it, whichever way it ends: its own queries would otherwise
        /// leave a kept list behind that still names what is about to be removed.
        /// </summary>
        internal void WithFreshSearchIndex(Action work)
        {
            ForgetSearchIndex();
            try
            {
                work();
            }
            finally
            {
                ForgetSearchIndex();
            }
        }

        private void StopWatchingFiles()
        {
            var cache = Cache as FullCacheProvider;
            if (cache != null) cache.StopWatchingFiles();
        }

        public FileDbConfiguration SetDirectory(string directory)
        {
            Directory = directory;
            return this;
        }

        public FileDbConfiguration SetExternalDb()
        {
            IsExternalDb = true;
            return this;
        }

        public CollectionDefinition<T> DefineCollection<T>(string name)
        {
            var coll = new CollectionDefinition<T>(this,name);
            Configurations.Add(coll);
            return coll;
        }
    }
}