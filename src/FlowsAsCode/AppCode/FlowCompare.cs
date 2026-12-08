using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using XrmTools.UI;

namespace FlowsAsCode.AppCode
{
    /// <summary>
    /// The plugin's options for the shared compare window: flow JSON is formatted and compared without layout
    /// differences, and the compare tool of the settings opens both sides as formatted files
    /// </summary>
    internal static class FlowCompare
    {
        /// <summary>Compare options for the flows of this plugin</summary>
        /// <param name="settings">Settings with the compare tool; may be null (no compare tool button then works as disabled).</param>
        /// <param name="flowName">Flow name, used in the temporary file names.</param>
        public static CompareOptions Options(Settings settings, string flowName)
        {
            return new CompareOptions
            {
                AreSame = FlowJson.AreSame,
                SameText = "No differences in the flow definition (only indentation or line endings may differ).",
                Format = (string oldText, string newText, out string oldFormatted, out string newFormatted) =>
                {
                    oldFormatted = FlowJson.Format(oldText);
                    newFormatted = FlowJson.Format(newText);
                },
                ExternalTool = new ExternalCompareTool(
                    "Open in compare tool",
                    () => !string.IsNullOrWhiteSpace(settings?.CompareToolPath),
                    comparison => OpenInCompareTool(settings, flowName, comparison))
            };
        }

        /// <summary>
        /// Writes both sides of the comparison, indented the same way, to a temporary folder and opens them with the
        /// compare tool of the settings
        /// </summary>
        private static void OpenInCompareTool(Settings settings, string flowName, Comparison comparison)
        {
            var folder = Path.Combine(Path.GetTempPath(), "FlowsAsCodeCompare", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            var safeName = string.Concat((flowName ?? "flow").Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            var oldFile = Path.Combine(folder, "organization_" + safeName + ".json");
            var newFile = Path.Combine(folder, "other_" + safeName + ".json");
            File.WriteAllText(oldFile, FlowJson.Format(comparison.OldText));
            File.WriteAllText(newFile, FlowJson.Format(comparison.NewText));

            using (Process.Start(new ProcessStartInfo(settings.CompareToolPath)
            {
                Arguments = $"{settings.CompareToolArgs} \"{oldFile}\" \"{newFile}\"",
                UseShellExecute = false
            }))
            {
            }
        }
    }
}
