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
        private GameSnapshot _keptSearchIndexSnapshot;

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
        /// added later is not picked up. This needs a cache provider: without one every query
        /// reads the files again.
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
            if (!KeepsLoadedData) return VerifiedSearchIndex.Apply(definition, definition.CreateSearchIndex(), snapshot);

            lock (_keptSearchIndex)
            {
                // A list that was made before the game was verified doesn't follow what was verified.
                if (!ReferenceEquals(_keptSearchIndexSnapshot, snapshot))
                {
                    _keptSearchIndex.Clear();
                    _keptSearchIndexSnapshot = snapshot;
                }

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
        /// Makes the next query of every collection list its folders again. For when this
        /// process itself changed the files, as installing or removing a game does.
        /// </summary>
        internal void ForgetSearchIndex()
        {
            lock (_keptSearchIndex)
            {
                _keptSearchIndex.Clear();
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