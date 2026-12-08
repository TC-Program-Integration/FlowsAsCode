using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FlowsAsCode.AppCode
{
    /// <summary>A file of the folder that looks like the definition of a flow</summary>
    public class FileMatch
    {
        public CloudFlow Flow { get; set; }

        /// <summary>
        /// Full path of the file
        /// </summary>
        public string Path { get; set; }

        /// <summary>
        /// True when the file holds exactly the definition on the organization
        /// </summary>
        public bool Same { get; set; }
    }

    /// <summary>
    /// Finds, among the JSON files already in the flows folder (a flow.json kept in the repo, for
    /// example), the one holding each flow, so it is linked instead of writing a second copy
    /// </summary>
    public static class FlowFileMatcher
    {
        private const long MaxFileSize = 20 * 1024 * 1024;

        /// <summary>
        /// One match per flow, for files not linked yet. A file is a match when it holds the same
        /// definition, or the same trigger and the same action names (edited since). Files matching
        /// several flows, and flows matching several files, are left out: those are picked by hand
        /// </summary>
        public static List<FileMatch> Find(IEnumerable<CloudFlow> flows, FlowLinks links)
        {
            var linked = new HashSet<string>(links.Links.Select(l => links.GetPath(l.Id)).Where(p => p != null), StringComparer.OrdinalIgnoreCase);
            var files = Directory.EnumerateFiles(links.Folder, "*.json", SearchOption.AllDirectories)
                .Where(f => !linked.Contains(f) && !string.Equals(System.IO.Path.GetFileName(f), FlowLinks.FileName, StringComparison.OrdinalIgnoreCase))
                .Where(f => !IsIgnoredFolder(links.Folder, f))
                .Select(f => new { Path = f, Shape = ReadShape(f) })
                .Where(f => f.Shape != null)
                .ToList();

            var candidates = new List<FileMatch>();
            foreach (var flow in flows.Where(f => links.GetPath(f.Id) == null || !File.Exists(links.GetPath(f.Id))))
            {
                var shape = Shape(Parse(flow.OrganizationContent));
                if (shape == null) continue;

                foreach (var file in files)
                {
                    var same = FlowJson.AreSame(file.Shape.Text, flow.OrganizationContent);
                    if (same || file.Shape.Key == shape.Key)
                    {
                        candidates.Add(new FileMatch { Flow = flow, Path = file.Path, Same = same });
                    }
                }
            }

            // Exact copies win over look-alikes, then only unique pairs are kept
            var exact = candidates.Where(c => c.Same).ToList();
            var chosen = Unique(exact);
            var taken = new HashSet<string>(chosen.Select(c => c.Path), StringComparer.OrdinalIgnoreCase);
            var flowsDone = new HashSet<Guid>(chosen.Select(c => c.Flow.Id));
            chosen.AddRange(Unique(candidates.Where(c => !c.Same && !taken.Contains(c.Path) && !flowsDone.Contains(c.Flow.Id)).ToList()));
            return chosen;
        }

        private static bool IsIgnoredFolder(string root, string file)
        {
            var relative = file.Substring(root.TrimEnd(System.IO.Path.DirectorySeparatorChar).Length + 1);
            return relative.Split(System.IO.Path.DirectorySeparatorChar)
                .Any(part => part == "node_modules" || part == ".git" || part == "bin" || part == "obj");
        }

        private static JObject Parse(string json)
        {
            try
            {
                return string.IsNullOrWhiteSpace(json) ? null : JToken.Parse(json) as JObject;
            }
            catch (JsonReaderException)
            {
                return null;
            }
        }

        private static FileShape ReadShape(string path)
        {
            try
            {
                if (new FileInfo(path).Length > MaxFileSize) return null;
                var text = File.ReadAllText(path);
                var shape = Shape(Parse(text));
                if (shape != null) shape.Text = text;
                return shape;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// The trigger and top-level action names of a flow definition, or null when it isn't one
        /// </summary>
        private static FileShape Shape(JObject root)
        {
            if (!(root?["properties"]?["definition"] is JObject definition)) return null;
            var triggers = (definition["triggers"] as JObject)?.Properties().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal) ?? Enumerable.Empty<string>();
            var actions = (definition["actions"] as JObject)?.Properties().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal) ?? Enumerable.Empty<string>();
            var key = string.Join("|", triggers) + "#" + string.Join("|", actions);
            return key == "#" ? null : new FileShape { Key = key };
        }

        private static List<FileMatch> Unique(List<FileMatch> matches)
        {
            return matches
                .Where(m => matches.Count(o => o.Flow.Id == m.Flow.Id) == 1
                            && matches.Count(o => string.Equals(o.Path, m.Path, StringComparison.OrdinalIgnoreCase)) == 1)
                .ToList();
        }

        private class FileShape
        {
            public string Key { get; set; }

            public string Text { get; set; }
        }
    }
}
