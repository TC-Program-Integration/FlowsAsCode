using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace FlowsAsCode.AppCode
{
    /// <summary>
    /// Watches a set of local files and reports the ones that changed. Changes are batched:
    /// editors and build tools often write a file several times in a row, so the callback
    /// runs once things have been quiet for a short delay.
    /// </summary>
    public class LinkedFileWatcher : IDisposable
    {
        private readonly int delayMilliseconds;
        private readonly object sync = new object();
        private readonly Action<List<string>> onFilesChanged;
        private readonly HashSet<string> pendingFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Timer timer;
        private readonly Dictionary<string, FileSystemWatcher> watchers = new Dictionary<string, FileSystemWatcher>(StringComparer.OrdinalIgnoreCase);
        private HashSet<string> watchedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <param name="onFilesChanged">Called on a background thread with the full paths of the changed files</param>
        public LinkedFileWatcher(Action<List<string>> onFilesChanged, int delayMilliseconds = 500)
        {
            this.onFilesChanged = onFilesChanged;
            this.delayMilliseconds = delayMilliseconds;
            timer = new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
        }

        /// <summary>
        /// Full paths of the files watched
        /// </summary>
        public IReadOnlyCollection<string> WatchedFiles => watchedFiles;

        /// <summary>
        /// Folders with a FileSystemWatcher: one per folder holding linked files
        /// </summary>
        public List<string> WatchedFolders
        {
            get { lock (sync) return watchers.Keys.ToList(); }
        }

        /// <summary>Last change reported by Windows in a watched folder, linked or not (for troubleshooting)</summary>
        public string LastEventPath { get; private set; }

        /// <summary>
        /// When <see cref="LastEventPath"/> was reported
        /// </summary>
        public DateTime? LastEventTime { get; private set; }

        /// <summary>
        /// True when <see cref="LastEventPath"/> is one of the watched files
        /// </summary>
        public bool LastEventMatched { get; private set; }

        /// <summary>
        /// Stops watching every folder
        /// </summary>
        public void Dispose()
        {
            SetFiles(new string[0]);
            timer.Dispose();
        }

        /// <summary>Replaces the set of watched files</summary>
        public void SetFiles(IEnumerable<string> files)
        {
            var newFiles = new HashSet<string>(files.Select(GetFullPathOrNull).Where(f => f != null), StringComparer.OrdinalIgnoreCase);
            var folders = new HashSet<string>(newFiles.Select(Path.GetDirectoryName).Where(Directory.Exists), StringComparer.OrdinalIgnoreCase);

            lock (sync)
            {
                watchedFiles = newFiles;

                foreach (var folder in watchers.Keys.Where(f => !folders.Contains(f)).ToList())
                {
                    watchers[folder].Dispose();
                    watchers.Remove(folder);
                }

                foreach (var folder in folders.Where(f => !watchers.ContainsKey(f)))
                {
                    try
                    {
                        var watcher = new FileSystemWatcher(folder)
                        {
                            IncludeSubdirectories = false,
                            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size
                        };
                        watcher.Changed += (s, e) => OnFileEvent(e.FullPath);
                        watcher.Created += (s, e) => OnFileEvent(e.FullPath);
                        // Many editors save to a temporary file and rename it over the original
                        watcher.Renamed += (s, e) => OnFileEvent(e.FullPath);
                        watcher.EnableRaisingEvents = true;
                        watchers.Add(folder, watcher);
                    }
                    catch (Exception)
                    {
                        // Folder not watchable (network share, permissions...): skip it
                    }
                }
            }
        }

        /// <summary>
        /// Full path, or null for an invalid path (which is then not watched)
        /// </summary>
        private static string GetFullPathOrNull(string path)
        {
            try
            {
                return string.IsNullOrEmpty(path) ? null : Path.GetFullPath(path);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Reports the files changed since the last report, once the delay has passed with no new change
        /// </summary>
        private void Flush()
        {
            List<string> files;
            lock (sync)
            {
                files = pendingFiles.ToList();
                pendingFiles.Clear();
            }

            if (files.Count > 0)
            {
                onFilesChanged(files);
            }
        }

        /// <summary>
        /// Records a change reported by a watcher and restarts the delay
        /// </summary>
        private void OnFileEvent(string fullPath)
        {
            lock (sync)
            {
                LastEventPath = fullPath;
                LastEventTime = DateTime.Now;
                LastEventMatched = watchedFiles.Contains(fullPath);
                if (!LastEventMatched) return;

                pendingFiles.Add(fullPath);
                timer.Change(delayMilliseconds, Timeout.Infinite);
            }
        }
    }
}
