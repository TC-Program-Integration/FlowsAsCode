using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FlowsAsCode.AppCode
{
    /// <summary>
    /// The links file of a flows folder (flows.links.json): which file holds which flow. Paths are
    /// relative to the folder, so the file can be committed and used by the whole team
    /// </summary>
    public class FlowLinks
    {
        public const string FileName = "flows.links.json";

        private const int MaxNameLength = 80;

        private FlowLinks(string folder, List<FlowLink> links, string buildCommand = null, Dictionary<string, ConnectionReferenceLink> connectionReferences = null)
        {
            Folder = folder;
            Links = links;
            BuildCommand = buildCommand;
            ConnectionReferences = connectionReferences ?? new Dictionary<string, ConnectionReferenceLink>(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Command the team runs before pushing (for example "python flows/build-all.py"), from the
        /// "buildCommand" entry of the links file. It runs only after the user allows it
        /// </summary>
        public string BuildCommand { get; set; }

        /// <summary>
        /// Optional connection reference bindings stored in flows.links.json
        /// </summary>
        public Dictionary<string, ConnectionReferenceLink> ConnectionReferences { get; }

        /// <summary>
        /// Full path of the folder holding the flows and the links file
        /// </summary>
        public string Folder { get; }

        public List<FlowLink> Links { get; }

        public string LinksFilePath => Path.Combine(Folder, FileName);

        /// <summary>
        /// Reads the links file of a folder; an empty set when there is none yet
        /// </summary>
        public static FlowLinks Load(string folder)
        {
            folder = Path.GetFullPath(folder);
            var path = Path.Combine(folder, FileName);
            if (!File.Exists(path)) return new FlowLinks(folder, new List<FlowLink>());

            LinksFileContent content;
            try
            {
                content = JsonConvert.DeserializeObject<LinksFileContent>(File.ReadAllText(path), new JsonSerializerSettings
                {
                    // Plain data only: no type names from the file
                    TypeNameHandling = TypeNameHandling.None,
                    MaxDepth = 16
                });
            }
            catch (JsonException error)
            {
                throw new InvalidDataException($"{path} can't be read: {error.Message}", error);
            }

            var links = (content?.Flows ?? new List<FlowLink>())
                .Where(l => l != null && l.Id != Guid.Empty && !string.IsNullOrWhiteSpace(l.File))
                .GroupBy(l => l.Id)
                .Select(g => g.First())
                .ToList();
            var connectionRefs = new Dictionary<string, ConnectionReferenceLink>(StringComparer.OrdinalIgnoreCase);
            if (content?.ConnectionReferences != null)
            {
                foreach (var kvp in content.ConnectionReferences)
                {
                    if (!string.IsNullOrWhiteSpace(kvp.Key) && kvp.Value != null)
                    {
                        connectionRefs[kvp.Key.Trim()] = kvp.Value;
                    }
                }
            }

            return new FlowLinks(folder, links, string.IsNullOrWhiteSpace(content?.BuildCommand) ? null : content.BuildCommand.Trim(), connectionRefs);
        }

        /// <summary>
        /// Full path of the file of a flow, or null when it isn't linked or its path leaves the folder
        /// </summary>
        public string GetPath(Guid flowId)
        {
            var link = Links.FirstOrDefault(l => l.Id == flowId);
            return link == null ? null : PathSafety.CombineInside(Folder, link.File);
        }

        /// <summary>
        /// The file of a flow: its link when it has one, otherwise a new link to a file named after the flow
        /// </summary>
        public string GetOrAddPath(Guid flowId, string flowName)
        {
            var existing = GetPath(flowId);
            if (existing != null) return existing;

            var description = Links.FirstOrDefault(l => l.Id == flowId)?.Description;
            Links.RemoveAll(l => l.Id == flowId);
            var file = UniqueFileName(flowId, flowName);
            Links.Add(new FlowLink { Id = flowId, Name = flowName, File = file, Description = description });
            return PathSafety.CombineInside(Folder, file);
        }

        /// <summary>
        /// Links a flow to an existing file. Returns false when the file isn't inside the folder:
        /// paths in the links file are relative to it
        /// </summary>
        public bool SetPath(Guid flowId, string flowName, string fullPath)
        {
            if (!PathSafety.IsInside(fullPath, Folder)) return false;

            var full = Path.GetFullPath(fullPath);
            var relative = full.Substring(Folder.TrimEnd(Path.DirectorySeparatorChar).Length + 1).Replace(Path.DirectorySeparatorChar, '/');
            if (relative.Length == 0 || string.Equals(relative, FileName, StringComparison.OrdinalIgnoreCase)) return false;

            var description = Links.FirstOrDefault(l => l.Id == flowId)?.Description;
            Links.RemoveAll(l => l.Id == flowId);
            Links.Add(new FlowLink { Id = flowId, Name = flowName, File = relative, Description = description });
            return true;
        }

        /// <summary>
        /// Forgets the file of a flow (the file itself is kept)
        /// </summary>
        public void Remove(Guid flowId)
        {
            Links.RemoveAll(l => l.Id == flowId);
        }

        /// <summary>
        /// Writes the links file, sorted by name so diffs stay small
        /// </summary>
        public void Save()
        {
            var content = new LinksFileContent
            {
                BuildCommand = BuildCommand,
                Flows = Links.OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase).ThenBy(l => l.Id).ToList(),
                ConnectionReferences = ConnectionReferences.Count > 0 ? ConnectionReferences : null
            };
            var json = JsonConvert.SerializeObject(content, Formatting.Indented, new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore });
            File.WriteAllText(LinksFilePath, json + Environment.NewLine, new UTF8Encoding(false));
        }

        /// <summary>
        /// A file name made from the flow name, unique in the folder
        /// </summary>
        private string UniqueFileName(Guid flowId, string flowName)
        {
            var invalid = new HashSet<char>(Path.GetInvalidFileNameChars().Concat(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|' }));
            var cleaned = new string((flowName ?? string.Empty).Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray()).Trim().Trim('.');
            if (cleaned.Length > MaxNameLength) cleaned = cleaned.Substring(0, MaxNameLength).Trim();
            if (cleaned.Length == 0) cleaned = "flow";

            var file = cleaned + ".json";
            var taken = new HashSet<string>(Links.Select(l => l.File), StringComparer.OrdinalIgnoreCase);
            if (taken.Contains(file) || string.Equals(file, FileName, StringComparison.OrdinalIgnoreCase))
            {
                file = $"{cleaned} ({flowId.ToString("N").Substring(0, 8)}).json";
            }

            return file;
        }

        private class LinksFileContent
        {
            [JsonProperty("buildCommand")]
            public string BuildCommand { get; set; }

            [JsonProperty("connectionReferences")]
            public Dictionary<string, ConnectionReferenceLink> ConnectionReferences { get; set; }

            [JsonProperty("flows")]
            public List<FlowLink> Flows { get; set; }
        }
    }

    /// <summary>One entry of the links file</summary>
    public class FlowLink
    {
        /// <summary>
        /// Path of the file, relative to the folder of the links file
        /// </summary>
        [JsonProperty("file")]
        public string File { get; set; }

        /// <summary>
        /// Description of the flow, used when the flow is created from the file. Optional
        /// </summary>
        [JsonProperty("description")]
        public string Description { get; set; }

        [JsonProperty("id")]
        public Guid Id { get; set; }

        /// <summary>
        /// Name of the flow when it was linked, to make the file readable
        /// </summary>
        [JsonProperty("name")]
        public string Name { get; set; }
    }
}
