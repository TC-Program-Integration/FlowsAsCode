using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Serialization;
using XrmToolBox.Extensibility;

namespace FlowsAsCode.AppCode
{
    /// <summary>
    /// Settings of the tool, saved on this computer by XrmToolBox. They hold no secrets: folders,
    /// environment addresses and the editor command
    /// </summary>
    public class Settings
    {
        /// <summary>
        /// Commands from links files the user allowed to run, as "full links file path|command"
        /// </summary>
        public List<string> AllowedBuildCommands { get; set; } = new List<string>();

        /// <summary>
        /// Command run before each push (npm run build, python build.py...). A buildCommand in the
        /// links file of the folder wins over it
        /// </summary>
        public string BuildCommand { get; set; }

        /// <summary>
        /// Folder the build command runs in; the flows folder when empty
        /// </summary>
        public string BuildFolder { get; set; }

        /// <summary>
        /// Arguments given to the compare tool before the two files
        /// </summary>
        public string CompareToolArgs { get; set; }

        /// <summary>
        /// External compare tool (WinMerge, Beyond Compare, VS Code...), optional
        /// </summary>
        public string CompareToolPath { get; set; }

        /// <summary>
        /// Solutions opened lately, per environment, most recent first
        /// </summary>
        public List<RecentSolution> RecentSolutions { get; set; } = new List<RecentSolution>();

        /// <summary>
        /// Runs tab: how many days back to read runs
        /// </summary>
        public int RunsDays { get; set; } = 7;

        /// <summary>
        /// Runs tab: failed runs at the top of the list
        /// </summary>
        public bool RunsFailedFirst { get; set; }

        /// <summary>
        /// Runs tab: read only failed runs
        /// </summary>
        public bool RunsFailedOnly { get; set; }

        /// <summary>
        /// Loads the flows of the last solution when connecting to an environment
        /// </summary>
        public bool ReopenLastSolution { get; set; } = true;

        /// <summary>
        /// Command used by Open in your editor, followed by the file path
        /// </summary>
        public string EditorCommand { get; set; } = "code";

        /// <summary>
        /// Answers to "is this a development or test environment?", one per environment address
        /// </summary>
        public List<EnvironmentType> EnvironmentTypes { get; set; } = new List<EnvironmentType>();

        /// <summary>
        /// Flows folder used for each environment, by environment address
        /// </summary>
        public List<EnvironmentFolder> Folders { get; set; } = new List<EnvironmentFolder>();

        /// <summary>
        /// For the checks only: a file that keeps the settings instead of XrmToolBox's own file, so a check
        /// never reads or writes the user's settings. Null, the default, keeps them in XrmToolBox's file
        /// </summary>
        public static string FileOverride { get; set; }

        public static Settings Load()
        {
            try
            {
                var settings = Read();
                if (settings != null)
                {
                    settings.EnvironmentTypes = settings.EnvironmentTypes ?? new List<EnvironmentType>();
                    settings.Folders = settings.Folders ?? new List<EnvironmentFolder>();
                    settings.RecentSolutions = settings.RecentSolutions ?? new List<RecentSolution>();
                    settings.AllowedBuildCommands = settings.AllowedBuildCommands ?? new List<string>();
                    if (settings.RunsDays < 1) settings.RunsDays = 7;
                    return settings;
                }
            }
            catch (Exception)
            {
                // Unreadable settings: start again rather than failing to open
            }

            return new Settings();
        }

        /// <summary>The saved settings, or null when there are none yet</summary>
        private static Settings Read()
        {
            if (FileOverride != null)
            {
                if (!File.Exists(FileOverride)) return null;
                using (var stream = File.OpenRead(FileOverride))
                {
                    return (Settings)new XmlSerializer(typeof(Settings)).Deserialize(stream);
                }
            }

            return SettingsManager.Instance.TryLoad(typeof(FlowsControl), out Settings settings) ? settings : null;
        }

        public EnvironmentType GetEnvironmentType(string url)
        {
            var key = EnvironmentType.Normalize(url);
            return EnvironmentTypes.FirstOrDefault(t => EnvironmentType.Normalize(t.Url) == key);
        }

        public string GetFolder(string url)
        {
            var key = EnvironmentType.Normalize(url);
            return Folders.FirstOrDefault(f => EnvironmentType.Normalize(f.Url) == key)?.Folder;
        }

        /// <summary>
        /// Remembers a solution as the most recent one of an environment (8 at most per environment)
        /// </summary>
        public void AddRecentSolution(string url, FlowSolution solution)
        {
            var key = EnvironmentType.Normalize(url);
            RecentSolutions.RemoveAll(r => EnvironmentType.Normalize(r.Url) == key && r.Id == solution.Id);
            RecentSolutions.Insert(0, new RecentSolution { Url = key, Id = solution.Id, Name = solution.Name, UniqueName = solution.UniqueName });
            var mine = RecentSolutions.Where(r => EnvironmentType.Normalize(r.Url) == key).Skip(8).ToList();
            RecentSolutions.RemoveAll(r => mine.Contains(r));
        }

        /// <summary>
        /// Solutions opened lately on an environment, most recent first
        /// </summary>
        public List<RecentSolution> GetRecentSolutions(string url)
        {
            var key = EnvironmentType.Normalize(url);
            return RecentSolutions.Where(r => EnvironmentType.Normalize(r.Url) == key).ToList();
        }

        public void Save()
        {
            if (FileOverride != null)
            {
                using (var stream = File.Create(FileOverride))
                {
                    new XmlSerializer(typeof(Settings)).Serialize(stream, this);
                }

                return;
            }

            SettingsManager.Instance.Save(typeof(FlowsControl), this);
        }

        public void SetEnvironmentType(string url, string name, bool isDevOrTest)
        {
            var key = EnvironmentType.Normalize(url);
            EnvironmentTypes.RemoveAll(t => EnvironmentType.Normalize(t.Url) == key);
            EnvironmentTypes.Add(new EnvironmentType { Url = key, Name = name, IsDevOrTest = isDevOrTest });
        }

        public void SetFolder(string url, string folder)
        {
            var key = EnvironmentType.Normalize(url);
            Folders.RemoveAll(f => EnvironmentType.Normalize(f.Url) == key);
            Folders.Add(new EnvironmentFolder { Url = key, Folder = folder });
        }
    }

    /// <summary>Whether an environment is a development or test one, as answered by the user</summary>
    public class EnvironmentType
    {
        public bool IsDevOrTest { get; set; }

        public string Name { get; set; }

        public string Url { get; set; }

        public static string Normalize(string url) => (url ?? string.Empty).Trim().TrimEnd('/').ToLowerInvariant();

        public override string ToString() => $"{Name} ({(IsDevOrTest ? "dev or test" : "production")})";
    }

    /// <summary>The flows folder chosen for one environment</summary>
    public class EnvironmentFolder
    {
        public string Folder { get; set; }

        public string Url { get; set; }
    }

    /// <summary>A solution opened lately on an environment</summary>
    public class RecentSolution
    {
        public Guid Id { get; set; }

        public string Name { get; set; }

        public string UniqueName { get; set; }

        public string Url { get; set; }

        public FlowSolution ToSolution() => new FlowSolution { Id = Id, Name = Name, UniqueName = UniqueName };
    }
}
