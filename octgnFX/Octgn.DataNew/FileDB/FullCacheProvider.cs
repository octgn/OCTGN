namespace Octgn.DataNew.FileDB
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Reflection;

    using log4net;

    public class FullCacheProvider : ICacheProvider
    {
        internal static ILog Log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);
        internal Dictionary<string, CacheObject> Cache { get; set; }
        internal readonly object CacheLocker = new object();
        private bool _watchFiles = true;
        public FullCacheProvider()
        {
            Cache = new Dictionary<string, CacheObject>();
        }

        /// <summary>
        /// Whether a cached object is dropped when its file changes, so that the next query
        /// reads the file again.
        /// </summary>
        public bool WatchesFiles
        {
            get
            {
                lock (CacheLocker)
                    return _watchFiles;
            }
        }

        /// <summary>
        /// Keeps every cached object, and every object cached from here on, whatever happens
        /// to its file. See <see cref="FileDbConfiguration.KeepLoadedData"/>.
        /// </summary>
        public void StopWatchingFiles()
        {
            lock (CacheLocker)
            {
                _watchFiles = false;
                foreach (var cached in Cache.Values)
                {
                    cached.StopWatching();
                }
            }
        }

        public bool ObjectExistsFromPath(string path)
        {
            lock(CacheLocker)
                return Cache.ContainsKey(path);
        }

        public T GetObjectFromPath<T>(string path) where T : class
        {
            lock (CacheLocker)
            {
                if (!Cache.ContainsKey(path)) return default(T);
                var ret = Cache[path].Object as T;
                return ret;
            }
        }

        public void AddObjectToCache(string path, object obj)
        {
            lock (CacheLocker)
            {
                if (Cache.ContainsKey(path))
                {
                    Cache[path].Dispose();
                    Cache.Remove(path);
                }
                Cache.Add(path,new CacheObject(this,path,obj,_watchFiles));
            }
        }

        /// <summary>
        /// Adds a loaded object and returns the object to use for the file. While files are
        /// watched that is the new object, which replaces an older one. Once the watching has
        /// stopped, an object that is already cached for the file stays and is returned.
        /// </summary>
        public T AddOrKeepObject<T>(string path, T obj) where T : class
        {
            lock (CacheLocker)
            {
                CacheObject cached;
                if (!_watchFiles && Cache.TryGetValue(path, out cached))
                {
                    var first = cached.Object as T;
                    if (first != null) return first;
                }
                AddObjectToCache(path, obj);
                return obj;
            }
        }

        public void InvalidatePath(string path)
        {
            lock (CacheLocker)
            {
                if (Cache.ContainsKey(path))
                {
                    Log.DebugFormat("Invalidating Path {0}", path);
                    Cache[path].Dispose();
                    Cache.Remove(path);
                    Log.DebugFormat("Path Invalidated {0}",path);
                }
            }
        }

        /// <summary>
        /// Drops every cached object whose file the test picks, watched or not.
        /// </summary>
        internal void InvalidatePaths(Func<string, bool> isDropped)
        {
            lock (CacheLocker)
            {
                foreach (var path in Cache.Keys.Where(isDropped).ToArray())
                {
                    Cache[path].Dispose();
                    Cache.Remove(path);
                }
            }
        }

        public void InvalidateObject(object obj)
        {
            lock (CacheLocker)
            {
                foreach (var o in Cache.Where(x => x.Value.Object == obj).ToArray())
                {
                    Cache[o.Key].Dispose();
                    Cache.Remove(o.Key);
                }
            }
        }

        /// <summary>
        /// Drops a cached object because its file changed, unless the watching stopped in the
        /// meantime. The check and the drop happen under the lock that
        /// <see cref="StopWatchingFiles"/> holds, so an event that was already on its way when
        /// the watching stopped finds it stopped, however late it gets here.
        /// </summary>
        internal void FileChanged(CacheObject cached)
        {
            lock (CacheLocker)
            {
                if (!_watchFiles || cached.Watcher == null) return;
                var path = cached.Path;
                if (path == null) return;
                InvalidatePath(path);
            }
        }
    }
    internal class CacheObject : IDisposable
    {
        internal string Path { get; set; }
        internal object Object { get; set; }
        internal FileSystemWatcher Watcher { get; set; }
        internal ICacheProvider Provider { get; set; }
        internal bool Disposed;
        public CacheObject(ICacheProvider provider, string path, object obj, bool watchFile = true)
        {
            var fi = new FileInfo(path);
            Provider = provider;
            Path = path;
            Object = obj;
            if (!watchFile) return;
            Watcher = new FileSystemWatcher(fi.Directory.FullName,fi.Name);
            Watcher.NotifyFilter =  NotifyFilters.LastWrite | NotifyFilters.Size
                                   | NotifyFilters.FileName | NotifyFilters.DirectoryName ;
            Watcher.Changed += WatcherOnChanged;
            Watcher.Deleted += WatcherOnDeleted;
            Watcher.Renamed += WatcherOnRenamed;
            Watcher.EnableRaisingEvents = true;
        }

        private void WatcherOnRenamed(object sender, RenamedEventArgs renamedEventArgs)
        {
            InvalidateIfWatching();
        }

        private void WatcherOnDeleted(object sender, FileSystemEventArgs fileSystemEventArgs)
        {
            InvalidateIfWatching();
        }

        private void WatcherOnChanged(object sender, FileSystemEventArgs fileSystemEventArgs)
        {
            InvalidateIfWatching();
        }

        internal void InvalidateIfWatching()
        {
            // An event can still arrive just after the watching stopped. The cache decides
            // under its own lock, which is the one the watching is stopped under.
            var cache = Provider as FullCacheProvider;
            if (cache != null)
            {
                cache.FileChanged(this);
                return;
            }
            var path = Path;
            if (Watcher == null || path == null) return;
            Provider.InvalidatePath(path);
        }

        /// <summary>
        /// Keeps the object whatever happens to its file from here on.
        /// </summary>
        internal void StopWatching()
        {
            var watcher = Watcher;
            if (watcher == null) return;
            Watcher = null;
            watcher.EnableRaisingEvents = false;
            watcher.Changed -= this.WatcherOnChanged;
            watcher.Deleted -= this.WatcherOnDeleted;
            watcher.Renamed -= this.WatcherOnRenamed;
            watcher.Dispose();
        }

        public void Dispose()
        {
            if (Disposed) return;
            StopWatching();
            Disposed = true;
            Object = null;
            Path = null;
        }
    }
}