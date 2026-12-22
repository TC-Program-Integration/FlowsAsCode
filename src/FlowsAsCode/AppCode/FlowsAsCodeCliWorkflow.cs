using FlowsAsCode.AppCode;
using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using XrmToolBox.Extensibility.Interfaces;

namespace FlowsAsCode
{
    /// <summary>
    /// Shares Flows as Code validation, diffing, pull/push, state toggling, and build workflows with the XrmToolBox CLI.
    /// </summary>
    [PartNotDiscoverable]
    internal static partial class FlowsAsCodeCliWorkflow
    {
        public static IReadOnlyList<CliCommandDescriptor> GetCommands()
        {
            return new[]
            {
                new CliCommandDescriptor
                {
                    Name = "validate",
                    Description = "Validate local flow JSON files (linked via flows.links.json or *.json in the folder) offline.",
                    RequiresConnection = false,
                    Options = new[]
                    {
                        new CliOptionDescriptor { Name = "folder", ShortName = "f", Description = "Flows folder holding flows.links.json", ValueName = "dir", DefaultValue = "." }
                    },
                    Examples = new[] { "xtb run flows-as-code -- validate --folder C:\\repo\\flows" }
                },
                new CliCommandDescriptor
                {
                    Name = "list",
                    Description = "List cloud flows from Dataverse and show sync status against local JSON files.",
                    RequiresConnection = true,
                    Options = new[]
                    {
                        new CliOptionDescriptor { Name = "folder", ShortName = "f", Description = "Flows folder holding flows.links.json", ValueName = "dir", DefaultValue = "." },
                        new CliOptionDescriptor { Name = "solution", ShortName = "s", Description = "Solution unique name, name, or 'all'", ValueName = "solution" }
                    },
                    Examples = new[] { "xtb run flows-as-code -c MyDevOrg -- list --folder C:\\repo\\flows --solution MySol" }
                },
                new CliCommandDescriptor
                {
                    Name = "diff",
                    Description = "Compare changed local flow JSON definitions against Dataverse.",
                    RequiresConnection = true,
                    Options = new[]
                    {
                        new CliOptionDescriptor { Name = "folder", ShortName = "f", Description = "Flows folder", ValueName = "dir", DefaultValue = "." },
                        new CliOptionDescriptor { Name = "solution", ShortName = "s", Description = "Solution unique name, name, or 'all'", ValueName = "solution" }
                    },
                    Examples = new[] { "xtb run flows-as-code -c MyDevOrg -- diff --folder C:\\repo\\flows" }
                },
                new CliCommandDescriptor
                {
                    Name = "pull",
                    Description = "Save selected cloud flows from Dataverse as formatted JSON files and update flows.links.json.",
                    RequiresConnection = true,
                    Options = new[]
                    {
                        new CliOptionDescriptor { Name = "folder", ShortName = "f", Description = "Flows folder", ValueName = "dir", DefaultValue = "." },
                        new CliOptionDescriptor { Name = "solution", ShortName = "s", Description = "Solution unique name, name, or 'all'", ValueName = "solution" },
                        new CliOptionDescriptor { Name = "overwrite", Description = "Overwrite locally modified flow files", IsFlag = true }
                    },
                    Examples = new[] { "xtb run flows-as-code -c MyDevOrg -- pull --folder C:\\repo\\flows --solution MySol" }
                },
                new CliCommandDescriptor
                {
                    Name = "push",
                    Description = "Validate, optionally run buildCommand, confirm, and push modified flow JSON files to dev/test.",
                    RequiresConnection = true,
                    Options = new[]
                    {
                        new CliOptionDescriptor { Name = "folder", ShortName = "f", Description = "Flows folder", ValueName = "dir", DefaultValue = "." },
                        new CliOptionDescriptor { Name = "solution", ShortName = "s", Description = "Solution unique name, name, or 'all'", ValueName = "solution" },
                        new CliOptionDescriptor { Name = "build", Description = "Run configured buildCommand before pushing", IsFlag = true },
                        new CliOptionDescriptor { Name = "allow-repo-build", Description = "Trust and execute buildCommand from flows.links.json non-interactively", IsFlag = true },
                        new CliOptionDescriptor { Name = "env-type", Description = "Classify environment when running non-interactively (dev|prod)", ValueName = "dev|prod" }
                    },
                    Examples = new[] { "xtb run flows-as-code -c MyDevOrg -- push --folder C:\\repo\\flows --solution MySol" }
                },
                CreateCommand(),
                new CliCommandDescriptor
                {
                    Name = "turn-on",
                    Description = "Turn selected cloud flows on after checking connection reference bindings.",
                    RequiresConnection = true,
                    Options = new[]
                    {
                        new CliOptionDescriptor { Name = "folder", ShortName = "f", Description = "Flows folder", ValueName = "dir", DefaultValue = "." },
                        new CliOptionDescriptor { Name = "solution", ShortName = "s", Description = "Solution unique name, name, or 'all'", ValueName = "solution" },
                        new CliOptionDescriptor { Name = "env-type", Description = "Classify environment when running non-interactively (dev|prod)", ValueName = "dev|prod" },
                        FlowOption()
                    },
                    Examples = new[] { "xtb run flows-as-code -c MyDevOrg -- turn-on --solution MySol" }
                },
                new CliCommandDescriptor
                {
                    Name = "turn-off",
                    Description = "Turn selected cloud flows off.",
                    RequiresConnection = true,
                    Options = new[]
                    {
                        new CliOptionDescriptor { Name = "folder", ShortName = "f", Description = "Flows folder", ValueName = "dir", DefaultValue = "." },
                        new CliOptionDescriptor { Name = "solution", ShortName = "s", Description = "Solution unique name, name, or 'all'", ValueName = "solution" },
                        new CliOptionDescriptor { Name = "env-type", Description = "Classify environment when running non-interactively (dev|prod)", ValueName = "dev|prod" },
                        FlowOption()
                    },
                    Examples = new[] { "xtb run flows-as-code -c MyDevOrg -- turn-off --solution MySol" }
                }
            };
        }

        public static async Task<int> ExecuteAsync(CliExecutionContext context, CancellationToken ct)
        {
            var ui = context.Interaction;
            var cmd = string.IsNullOrWhiteSpace(context.Command) ? "validate" : context.Command.Trim().ToLowerInvariant();
            var settings = Settings.Load();
            var url = GetConnectionUrl(context);
            var passedFolder = context.GetOption("folder", "repo", "f", "r");
            var folder = !string.IsNullOrWhiteSpace(passedFolder)
                ? passedFolder
                : ui.PromptText("Flows folder (containing flows.links.json or flow JSON files)", settings.GetFolder(url) ?? ".", required: true);

            switch (cmd)
            {
                case "validate":
                    return RunValidate(folder, context, ui);
                case "list":
                case "scan":
                case "status":
                    if (!await context.EnsureConnectedAsync("Connect to Dataverse to list cloud flows.", ct))
                    {
                        EmitConnectionError(context, ui, "Connect to Dataverse to list cloud flows.");
                        return 4;
                    }
                    return LoadFlows(folder, settings, context, ui, emitList: true, ct: ct) != null ? 0 : (ct.IsCancellationRequested ? 130 : 1);
                case "diff":
                case "compare":
                    if (!await context.EnsureConnectedAsync("Connect to Dataverse to compare flows.", ct))
                    {
                        EmitConnectionError(context, ui, "Connect to Dataverse to compare flows.");
                        return 4;
                    }
                    return RunDiff(folder, settings, context, ui, ct);
                case "pull":
                case "save":
                    if (!await context.EnsureConnectedAsync("Connect to Dataverse to save flows to disk.", ct))
                    {
                        EmitConnectionError(context, ui, "Connect to Dataverse to save flows to disk.");
                        return 4;
                    }
                    return RunPull(folder, settings, context, ui, ct);
                case "push":
                case "apply":
                    if (!await context.EnsureConnectedAsync("Connect to Dataverse to push changed flows.", ct))
                    {
                        EmitConnectionError(context, ui, "Connect to Dataverse to push changed flows.");
                        return 4;
                    }
                    return RunPush(folder, settings, context, ui, ct);
                case "create":
                case "new":
                    if (!await context.EnsureConnectedAsync("Connect to Dataverse to create flows.", ct))
                    {
                        EmitConnectionError(context, ui, "Connect to Dataverse to create flows.");
                        return 4;
                    }
                    return RunCreate(folder, settings, context, ui, ct);
                case "turn-on":
                case "enable":
                    if (!await context.EnsureConnectedAsync("Connect to Dataverse to turn flows on.", ct))
                    {
                        EmitConnectionError(context, ui, "Connect to Dataverse to turn flows on.");
                        return 4;
                    }
                    return RunSetState(folder, settings, context, ui, turnOn: true, ct: ct);
                case "turn-off":
                case "disable":
                    if (!await context.EnsureConnectedAsync("Connect to Dataverse to turn flows off.", ct))
                    {
                        EmitConnectionError(context, ui, "Connect to Dataverse to turn flows off.");
                        return 4;
                    }
                    return RunSetState(folder, settings, context, ui, turnOn: false, ct: ct);
                default:
                    if (context.IsJsonOutput) ui.WriteObject(new { Success = false, Error = $"Unknown command '{cmd}'. Supported: validate, list, diff, pull, push, create, turn-on, turn-off." });
                    else ui.WriteNotice(CliNoticeSeverity.Error, $"Unknown command '{cmd}'. Supported: validate, list, diff, pull, push, create, turn-on, turn-off.");
                    return 2;
            }
        }

        public static async Task<int> RunInteractiveAsync(CliExecutionContext context, CancellationToken ct)
        {
            var ui = context.Interaction;
            var settings = Settings.Load();
            var url = GetConnectionUrl(context);
            var passedFolder = context.GetOption("folder", "repo", "f", "r");
            var folder = !string.IsNullOrWhiteSpace(passedFolder)
                ? passedFolder
                : ui.PromptText("Flows folder (containing flows.links.json or flow JSON files)", settings.GetFolder(url) ?? ".", required: true);

            while (!ct.IsCancellationRequested)
            {
                var connLabel = context.GetSafeEnvironmentName("(not connected)");
                var pick = ui.SelectOne(
                    $"=== Flows as Code (CLI Interactive Session) ===\nFolder: {folder}\nConnection: {connLabel}",
                    "Select action",
                    new[]
                    {
                        new CliChoice<string> { Label = "Validate local flow JSON files", Description = "Offline check", Value = "validate" },
                        new CliChoice<string> { Label = "List flows & compare with local files", Description = connLabel, Value = "list" },
                        new CliChoice<string> { Label = "View JSON diffs vs Dataverse", Description = connLabel, Value = "diff" },
                        new CliChoice<string> { Label = "Pull flows from Dataverse to folder", Description = "Writes JSON + flows.links.json", Value = "pull" },
                        new CliChoice<string> { Label = "Push changed flows to Dataverse", Description = "Dev/test only", Value = "push" },
                        new CliChoice<string> { Label = "Create new flows from flows.links.json", Description = "Dev/test only, created off", Value = "create" },
                        new CliChoice<string> { Label = "Turn flows on", Description = connLabel, Value = "turn-on" },
                        new CliChoice<string> { Label = "Turn flows off", Description = connLabel, Value = "turn-off" },
                        new CliChoice<string> { Label = "Change flows folder", Description = folder, Value = "folder" },
                        new CliChoice<string> { Label = "Connect / switch Dataverse environment", Description = connLabel, Value = "connect" }
                    });

                if (pick.IsCancelled) return 0;

                if (pick.Value == "folder")
                {
                    folder = ui.PromptText("Flows folder (containing flows.links.json or flow JSON files)", folder, required: true);
                    continue;
                }

                if (pick.Value == "connect")
                {
                    await context.SwitchConnectionAsync(null, ct);
                    continue;
                }

                if (pick.Value == "validate")
                {
                    RunValidate(folder, context, ui);
                    continue;
                }

                if (!await context.EnsureConnectedAsync("Connect to Dataverse to inspect or update cloud flows.", ct))
                {
                    continue;
                }

                switch (pick.Value)
                {
                    case "list":
                        LoadFlows(folder, settings, context, ui, emitList: true, ct: ct);
                        break;
                    case "diff":
                        RunDiff(folder, settings, context, ui, ct);
                        break;
                    case "pull":
                        RunPull(folder, settings, context, ui, ct);
                        break;
                    case "push":
                        RunPush(folder, settings, context, ui, ct);
                        break;
                    case "create":
                        RunCreate(folder, settings, context, ui, ct);
                        break;
                    case "turn-on":
                        RunSetState(folder, settings, context, ui, turnOn: true, ct: ct);
                        break;
                    case "turn-off":
                        RunSetState(folder, settings, context, ui, turnOn: false, ct: ct);
                        break;
                }
            }

            return ct.IsCancellationRequested ? 130 : 0;
        }

        private static string GetConnectionUrl(CliExecutionContext context) =>
            context?.ConnectionDetail?.WebApplicationUrl ?? context?.ConnectionDetail?.OriginalUrl;

        private static void EmitConnectionError(CliExecutionContext context, ICliInteraction ui, string message)
        {
            if (context.IsJsonOutput)
            {
                ui.WriteObject(new { Success = false, Connected = false, Error = message });
            }
        }

        private static int RunValidate(string folder, CliExecutionContext context, ICliInteraction ui)
        {
            if (!Directory.Exists(folder))
            {
                if (context.IsJsonOutput) ui.WriteObject(new { Valid = false, Error = $"Folder '{folder}' does not exist." });
                else ui.WriteNotice(CliNoticeSeverity.Error, $"Folder '{folder}' does not exist.");
                return 1;
            }

            FlowLinks links;
            try
            {
                links = FlowLinks.Load(folder);
            }
            catch (Exception error)
            {
                if (context.IsJsonOutput) ui.WriteObject(new { Valid = false, Error = error.Message });
                else ui.WriteNotice(CliNoticeSeverity.Error, error.Message);
                return 1;
            }

            var files = new List<Tuple<string, string>>();
            if (links.Links.Count > 0)
            {
                foreach (var link in links.Links)
                {
                    var path = links.GetPath(link.Id);
                    if (path != null) files.Add(Tuple.Create(link.Name ?? Path.GetFileName(path), path));
                }
            }
            else
            {
                foreach (var file in Directory.GetFiles(Path.GetFullPath(folder), "*.json", SearchOption.TopDirectoryOnly)
                             .Where(f => !string.Equals(Path.GetFileName(f), FlowLinks.FileName, StringComparison.OrdinalIgnoreCase))
                             .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    files.Add(Tuple.Create(Path.GetFileNameWithoutExtension(file), file));
                }
            }

            var results = files.Select(f =>
            {
                if (!File.Exists(f.Item2))
                {
                    var missingCheck = new FlowCheck();
                    missingCheck.Errors.Add("File not found: " + f.Item2);
                    return Tuple.Create(f.Item1, f.Item2, missingCheck);
                }

                var check = FlowJson.Check(File.ReadAllText(f.Item2));
                return Tuple.Create(f.Item1, f.Item2, check);
            }).ToList();

            var valid = results.All(r => r.Item3.IsValid);
            if (context.IsJsonOutput)
            {
                ui.WriteObject(new
                {
                    Valid = valid,
                    Folder = Path.GetFullPath(folder),
                    HasLinksFile = File.Exists(links.LinksFilePath),
                    FileCount = results.Count,
                    Flows = results.Select(r => new
                    {
                        Name = r.Item1,
                        Path = r.Item2,
                        r.Item3.IsValid,
                        r.Item3.Errors,
                        r.Item3.Warnings
                    })
                });
                return valid ? 0 : 1;
            }

            if (results.Count == 0)
            {
                ui.WriteNotice(CliNoticeSeverity.Info, $"No flow JSON files found in '{Path.GetFullPath(folder)}'.");
                return 0;
            }

            ui.WriteNotice(
                valid ? CliNoticeSeverity.Success : CliNoticeSeverity.Error,
                valid
                    ? $"Validated {results.Count} flow JSON file(s) cleanly."
                    : $"{results.Count(r => !r.Item3.IsValid)} flow JSON file(s) failed validation.");
            ui.WriteTable(
                new[] { "Flow", "Valid", "Errors", "Warnings" },
                results.Select(r => new[]
                {
                    r.Item1,
                    r.Item3.IsValid ? "Yes" : "No",
                    string.Join(" ", r.Item3.Errors),
                    string.Join(" ", r.Item3.Warnings)
                }));
            return valid ? 0 : 1;
        }

        private static Tuple<FlowLinks, FlowSolution, List<CloudFlow>> LoadFlows(
            string folder,
            Settings settings,
            CliExecutionContext context,
            ICliInteraction ui,
            bool emitList,
            CancellationToken ct = default)
        {
            if (ct.IsCancellationRequested) return null;

            FlowLinks links;
            try
            {
                Directory.CreateDirectory(folder);
                links = FlowLinks.Load(folder);
            }
            catch (Exception error)
            {
                if (context.IsJsonOutput) ui.WriteObject(new { Success = false, Error = error.Message });
                else ui.WriteNotice(CliNoticeSeverity.Error, error.Message);
                return null;
            }

            var service = new FlowService(context.Service);
            var url = GetConnectionUrl(context);
            var solution = PickSolution(service, settings.GetRecentSolutions(url).FirstOrDefault()?.ToSolution(), context, ui, allowAll: true);
            if (solution == null) return null;

            List<CloudFlow> flows;
            try
            {
                ui.ReportProgress("Reading cloud flows from Dataverse...", 30);
                flows = service.GetFlows(solution.Id == Guid.Empty ? (Guid?)null : solution.Id);
            }
            catch (Exception error)
            {
                if (context.IsJsonOutput) ui.WriteObject(new { Success = false, Error = error.Message });
                else ui.WriteNotice(CliNoticeSeverity.Error, "Failed to read cloud flows: " + error.Message);
                return null;
            }

            if (ct.IsCancellationRequested) return null;

            foreach (var flow in flows)
            {
                flow.LocalPath = links.GetPath(flow.Id);
                if (flow.LocalPath != null && File.Exists(flow.LocalPath))
                {
                    flow.LocalContent = File.ReadAllText(flow.LocalPath);
                    flow.LocalCheck = FlowJson.Check(flow.LocalContent);
                }
            }

            if (solution.Id != Guid.Empty && !string.IsNullOrWhiteSpace(url))
            {
                try
                {
                    settings.AddRecentSolution(url, solution);
                    settings.SetFolder(url, Path.GetFullPath(folder));
                    settings.Save();
                }
                catch (Exception ex)
                {
                    if (!context.IsJsonOutput) ui.WriteNotice(CliNoticeSeverity.Warning, "Could not save settings: " + ex.Message);
                }
            }

            if (emitList)
            {
                if (context.IsJsonOutput)
                {
                    ui.WriteObject(new
                    {
                        Solution = new { solution.Id, solution.Name, solution.UniqueName },
                        Folder = links.Folder,
                        Count = flows.Count,
                        Flows = flows.Select(f => new
                        {
                            f.Id,
                            f.Name,
                            f.IsOn,
                            f.IsManaged,
                            State = f.State.ToString(),
                            f.StateText,
                            f.LocalPath
                        })
                    });
                }
                else
                {
                    ui.WriteTable(
                        new[] { "Name", "On", "Managed", "State", "LocalFile" },
                        flows.Select(f => new[]
                        {
                            f.Name,
                            f.IsOn ? "On" : "Off",
                            f.IsManaged ? "Yes" : "No",
                            f.StateText,
                            f.LocalPath != null ? Path.GetFileName(f.LocalPath) : "-"
                        }));
                }
            }

            return Tuple.Create(links, solution, flows);
        }

        private static int RunDiff(string folder, Settings settings, CliExecutionContext context, ICliInteraction ui, CancellationToken ct)
        {
            var loaded = LoadFlows(folder, settings, context, ui, emitList: false, ct: ct);
            if (loaded == null) return ct.IsCancellationRequested ? 130 : 1;

            var changed = loaded.Item3.Where(f => f.State == LocalState.Changed || f.State == LocalState.Invalid).ToList();
            if (changed.Count == 0)
            {
                if (context.IsJsonOutput) ui.WriteObject(new { Count = 0, Diffs = Array.Empty<object>() });
                else ui.WriteNotice(CliNoticeSeverity.Info, "No modified local flows differ from Dataverse.");
                return 0;
            }

            if (context.IsJsonOutput)
            {
                ui.WriteObject(new
                {
                    Count = changed.Count,
                    Diffs = changed.Select(f => new
                    {
                        f.Id,
                        f.Name,
                        EnvironmentJson = FlowJson.Format(f.OrganizationContent),
                        LocalJson = FlowJson.Format(f.LocalContent)
                    })
                });
                return 0;
            }

            foreach (var flow in changed)
            {
                ui.WriteDiff(flow.Name, FlowJson.Format(flow.OrganizationContent), FlowJson.Format(flow.LocalContent), "environment", "local");
            }
            return 0;
        }

        private static int RunPull(string folder, Settings settings, CliExecutionContext context, ICliInteraction ui, CancellationToken ct)
        {
            var loaded = LoadFlows(folder, settings, context, ui, emitList: false, ct: ct);
            if (loaded == null) return ct.IsCancellationRequested ? 130 : 1;

            var links = loaded.Item1;
            var flows = loaded.Item3;
            if (flows.Count == 0)
            {
                if (context.IsJsonOutput) ui.WriteObject(new { Saved = 0, LinksFile = links.LinksFilePath, Files = Array.Empty<object>() });
                else ui.WriteNotice(CliNoticeSeverity.Info, "No cloud flows found in this scope.");
                return 0;
            }

            bool explicitOverwrite;
            try
            {
                explicitOverwrite = context.GetFlag("overwrite");
            }
            catch (ArgumentException ex)
            {
                if (context.IsJsonOutput) ui.WriteObject(new { Saved = 0, Error = ex.Message });
                else ui.WriteNotice(CliNoticeSeverity.Error, ex.Message);
                return 2;
            }

            var selection = ui.SelectMany(
                "Select flows to save locally",
                "Toggle flows",
                flows.Select(f => new CliChoice<CloudFlow>
                {
                    Label = f.Name,
                    Description = $"{(f.IsOn ? "On" : "Off")} - {f.StateText}",
                    Value = f,
                    // Pre-select missing flows only (plus changed flows only when --overwrite is explicitly set) so existing edits aren't silently queued for overwrite.
                    IsSelected = f.State == LocalState.NotOnDisk || (explicitOverwrite && (f.State == LocalState.Changed || f.State == LocalState.Invalid))
                }).ToList());

            if (selection.IsCancelled || selection.Values.Count == 0)
            {
                if (context.IsJsonOutput) ui.WriteObject(new { Saved = 0, Cancelled = selection.IsCancelled, Files = Array.Empty<object>() });
                else ui.WriteNotice(CliNoticeSeverity.Info, "No flows selected.");
                return selection.IsCancelled ? 130 : 0;
            }

            var toSave = selection.Values.ToList();
            var withChanges = toSave.Where(f => f.State == LocalState.Changed || f.State == LocalState.Invalid).ToList();
            if (withChanges.Count > 0 && !explicitOverwrite)
            {
                if (ui.NonInteractive)
                {
                    var names = string.Join(", ", withChanges.Select(f => f.Name));
                    var msg = $"Refusing to overwrite locally modified flow file(s) ({names}). Pass --overwrite to replace them.";
                    if (context.IsJsonOutput) ui.WriteObject(new { Saved = 0, Blocked = true, Error = msg });
                    else ui.WriteNotice(CliNoticeSeverity.Error, msg);
                    return 5;
                }

                var confirmOverwrite = ui.Confirm(
                    "Overwrite local changes?",
                    $"Overwrite {withChanges.Count} locally modified flow file(s) with the Dataverse version?",
                    withChanges.Select(f => f.Name),
                    defaultValue: false);
                if (!confirmOverwrite)
                {
                    if (context.IsJsonOutput) ui.WriteObject(new { Saved = 0, Cancelled = true });
                    else ui.WriteNotice(CliNoticeSeverity.Warning, "Pull cancelled: local changes preserved.");
                    return 130;
                }
            }

            var written = new List<Tuple<string, string>>();
            foreach (var flow in toSave)
            {
                if (ct.IsCancellationRequested) break;
                var path = links.GetOrAddPath(flow.Id, flow.Name);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, FlowJson.Format(flow.OrganizationContent), new UTF8Encoding(false));
                written.Add(Tuple.Create(flow.Name, path));
            }
            links.Save();

            if (context.IsJsonOutput)
            {
                ui.WriteObject(new
                {
                    Saved = written.Count,
                    Cancelled = ct.IsCancellationRequested,
                    LinksFile = links.LinksFilePath,
                    Files = written.Select(w => new { Name = w.Item1, Path = w.Item2 })
                });
            }
            else
            {
                ui.WriteNotice(CliNoticeSeverity.Success, $"Saved {written.Count} flow(s) and updated {FlowLinks.FileName}.");
            }
            return ct.IsCancellationRequested ? 130 : 0;
        }

        private static int RunPush(string folder, Settings settings, CliExecutionContext context, ICliInteraction ui, CancellationToken ct)
        {
            var envStatus = EnsureDevOrTest(settings, context, ui, "Flows are pushed directly only to development and test environments.");
            if (envStatus != 0)
            {
                return envStatus;
            }

            FlowLinks links;
            try
            {
                links = FlowLinks.Load(folder);
            }
            catch (Exception error)
            {
                if (context.IsJsonOutput) ui.WriteObject(new { Updated = 0, Failed = 0, Error = error.Message });
                else ui.WriteNotice(CliNoticeSeverity.Error, error.Message);
                return 1;
            }

            bool buildFlag;
            bool allowRepoBuild;
            try
            {
                buildFlag = context.GetFlag("build");
                allowRepoBuild = context.GetFlag("allow-repo-build");
            }
            catch (ArgumentException ex)
            {
                if (context.IsJsonOutput) ui.WriteObject(new { Updated = 0, Failed = 0, Error = ex.Message });
                else ui.WriteNotice(CliNoticeSeverity.Error, ex.Message);
                return 2;
            }

            var fromLinksFile = !string.IsNullOrWhiteSpace(links.BuildCommand);
            var buildCmd = fromLinksFile ? links.BuildCommand : settings.BuildCommand;
            var hasExplicitBuild = context.Options.ContainsKey("build");
            if (!string.IsNullOrWhiteSpace(buildCmd))
            {
                var shouldBuild = hasExplicitBuild
                    ? buildFlag
                    : (!ui.NonInteractive && !ui.AutoConfirm && ui.Confirm("Run build command?", $"Run '{buildCmd}' before pushing flows?", defaultValue: false));

                if (shouldBuild)
                {
                    if (fromLinksFile)
                    {
                        var linksPath = Path.GetFullPath(links.LinksFilePath);
                        var allowKey = $"{linksPath}|{buildCmd}";
                        var isTrusted = settings.AllowedBuildCommands.Contains(allowKey) || allowRepoBuild;
                        if (!isTrusted)
                        {
                            if (ui.NonInteractive || ui.AutoConfirm)
                            {
                                var msg = $"Untrusted repo build command '{buildCmd}' in '{linksPath}'. Approve interactively or pass --allow-repo-build.";
                                if (context.IsJsonOutput) ui.WriteObject(new { Updated = 0, Failed = 0, Blocked = true, Error = msg });
                                else ui.WriteNotice(CliNoticeSeverity.Error, msg);
                                return 5;
                            }

                            var approved = ui.Confirm(
                                "Build command from repo",
                                $"'{linksPath}' asks to run this command before pushes:\n{buildCmd}\nAllow it only if you trust this repository?",
                                defaultValue: false);
                            if (!approved)
                            {
                                if (context.IsJsonOutput) ui.WriteObject(new { Updated = 0, Failed = 0, Cancelled = true });
                                else ui.WriteNotice(CliNoticeSeverity.Warning, "Build command declined. Push aborted.");
                                return 130;
                            }

                            settings.AllowedBuildCommands.RemoveAll(k => k.StartsWith(linksPath + "|", StringComparison.OrdinalIgnoreCase));
                            settings.AllowedBuildCommands.Add(allowKey);
                            try { settings.Save(); }
                            catch (Exception ex) { if (!context.IsJsonOutput) ui.WriteNotice(CliNoticeSeverity.Warning, "Could not save settings: " + ex.Message); }
                        }
                    }

                    var buildFolder = fromLinksFile
                        ? links.Folder
                        : (!string.IsNullOrWhiteSpace(settings.BuildFolder) ? settings.BuildFolder : links.Folder);
                    ui.ReportProgress("Running build command...", 10);
                    var build = BuildRunner.Run(buildCmd, buildFolder);
                    if (!build.Succeeded)
                    {
                        if (context.IsJsonOutput)
                        {
                            ui.WriteObject(new { Updated = 0, Failed = 1, BuildFailed = true, build.ExitCode, BuildOutput = build.Output });
                        }
                        else
                        {
                            ui.WritePanel("Build output", build.Output);
                            ui.WriteNotice(CliNoticeSeverity.Error, $"Build failed with exit code {build.ExitCode}. Push aborted.");
                        }
                        return 1;
                    }
                }
            }

            var loaded = LoadFlows(folder, settings, context, ui, emitList: false, ct: ct);
            if (loaded == null) return ct.IsCancellationRequested ? 130 : 1;

            var flows = loaded.Item3;
            var pushable = flows.Where(f => f.State == LocalState.Changed && !f.IsManaged).ToList();
            if (pushable.Count == 0)
            {
                if (context.IsJsonOutput) ui.WriteObject(new { Updated = 0, Failed = 0, Message = "No changed unmanaged flows are ready to push." });
                else ui.WriteNotice(CliNoticeSeverity.Info, "No changed unmanaged flows are ready to push.");
                return 0;
            }

            var selection = ui.SelectMany(
                "Select flows to push",
                "Toggle flows",
                flows.Where(f => f.State == LocalState.Changed || f.State == LocalState.Invalid).Select(f => new CliChoice<CloudFlow>
                {
                    Label = f.Name,
                    Description = f.StateText + (f.IsOn ? " (will turn off -> update -> turn back on)" : " (stays off)"),
                    Value = f,
                    IsSelected = f.State == LocalState.Changed && !f.IsManaged,
                    Disabled = f.IsManaged || f.State == LocalState.Invalid,
                    DisabledReason = f.IsManaged ? "Managed" : f.LocalCheck?.ToString()
                }).ToList());

            if (selection.IsCancelled || selection.Values.Count == 0)
            {
                if (context.IsJsonOutput) ui.WriteObject(new { Updated = 0, Failed = 0, Cancelled = selection.IsCancelled, Selected = 0 });
                else ui.WriteNotice(CliNoticeSeverity.Info, "No flows selected.");
                return selection.IsCancelled ? 130 : 0;
            }

            var selected = selection.Values.ToList();
            var envName = context.GetSafeEnvironmentName();
            if (!ui.ConfirmList("Confirm Push", $"Push {selected.Count} flow(s) to {envName}:", selected.Select(f => f.Name)))
            {
                if (context.IsJsonOutput) ui.WriteObject(new { Updated = 0, Failed = 0, Cancelled = true });
                return 130;
            }

            var service = new FlowService(context.Service);
            var results = new List<PushResult>();
            for (var i = 0; i < selected.Count; i++)
            {
                if (ct.IsCancellationRequested) break;
                var flow = selected[i];
                var percent = (int)Math.Round(((i + 1) * 100.0) / selected.Count);
                ui.ReportProgress($"Pushing {flow.Name}...", percent);
                results.Add(service.Push(flow.Id, flow.LocalContent, msg => ui.ReportProgress(msg)));
            }

            var failed = results.Count(r => !r.Updated || r.LeftOff);
            if (context.IsJsonOutput)
            {
                ui.WriteObject(new
                {
                    Updated = results.Count(r => r.Updated),
                    Failed = failed,
                    Cancelled = ct.IsCancellationRequested,
                    Results = results.Select(r => new { r.FlowId, r.Name, r.Updated, r.WasOn, r.LeftOff, r.Message })
                });
            }
            else
            {
                ui.WriteTable(
                    new[] { "Outcome", "Flow", "Message" },
                    results.Select(r => new[]
                    {
                        !r.Updated ? "FAILED" : (r.LeftOff ? "WARN (OFF)" : "PUSHED"),
                        r.Name ?? r.FlowId.ToString(),
                        r.Message
                    }));
            }

            return ct.IsCancellationRequested ? 130 : (failed > 0 ? 1 : 0);
        }

        private static int RunSetState(string folder, Settings settings, CliExecutionContext context, ICliInteraction ui, bool turnOn, CancellationToken ct)
        {
            var envStatus = EnsureDevOrTest(settings, context, ui, "Turning flows on or off directly from Flows as Code is restricted to development and test environments.");
            if (envStatus != 0)
            {
                return envStatus;
            }

            var loaded = LoadFlows(folder, settings, context, ui, emitList: false, ct: ct);
            if (loaded == null) return ct.IsCancellationRequested ? 130 : 1;

            var named = FlowNames(context);
            var candidates = loaded.Item3.Where(f => f.IsOn != turnOn && (named == null || named.Contains(f.Name))).ToList();
            if (candidates.Count == 0)
            {
                var msg = turnOn ? "All matching flows are already on." : "All matching flows are already off.";
                if (context.IsJsonOutput) ui.WriteObject(new { Action = turnOn ? "turn-on" : "turn-off", Changed = 0, Failed = 0, Message = msg });
                else ui.WriteNotice(CliNoticeSeverity.Info, msg);
                return 0;
            }

            var selection = ui.SelectMany(
                turnOn ? "Select flows to turn ON" : "Select flows to turn OFF",
                "Toggle flows",
                candidates.Select(f => new CliChoice<CloudFlow>
                {
                    Label = f.Name,
                    Description = f.IsOn ? "Currently On" : "Currently Off",
                    Value = f,
                    IsSelected = named != null
                }).ToList());

            if (selection.IsCancelled || selection.Values.Count == 0)
            {
                if (context.IsJsonOutput) ui.WriteObject(new { Action = turnOn ? "turn-on" : "turn-off", Changed = 0, Failed = 0, Cancelled = selection.IsCancelled, Selected = 0 });
                else ui.WriteNotice(CliNoticeSeverity.Info, "No flows selected.");
                return selection.IsCancelled ? 130 : 0;
            }

            var selected = selection.Values.ToList();
            var verb = turnOn ? "Turn ON" : "Turn OFF";
            if (!ui.ConfirmList($"Confirm {verb}", $"{verb} {selected.Count} flow(s):", selected.Select(f => f.Name)))
            {
                if (context.IsJsonOutput) ui.WriteObject(new { Action = turnOn ? "turn-on" : "turn-off", Changed = 0, Failed = 0, Cancelled = true });
                return 130;
            }

            if (ct.IsCancellationRequested)
            {
                if (context.IsJsonOutput) ui.WriteObject(new { Action = turnOn ? "turn-on" : "turn-off", Changed = 0, Failed = 0, Cancelled = true });
                return 130;
            }

            var service = new FlowService(context.Service);
            var results = service.SetStates(selected, turnOn, msg => ui.ReportProgress(msg));
            var failed = results.Count(r => r.Error != null);

            if (context.IsJsonOutput)
            {
                ui.WriteObject(new
                {
                    Action = turnOn ? "turn-on" : "turn-off",
                    Changed = results.Count(r => r.Changed),
                    Failed = failed,
                    Results = results.Select(r => new { r.FlowId, r.Name, r.Changed, Error = r.Error?.Message, r.Message })
                });
            }
            else
            {
                ui.WriteTable(
                    new[] { "Outcome", "Flow", "Message" },
                    results.Select(r => new[]
                    {
                        r.Error != null ? "FAILED" : (r.Changed ? "CHANGED" : "UNCHANGED"),
                        r.Name ?? r.FlowId.ToString(),
                        r.Message
                    }));
            }

            return failed > 0 ? 1 : 0;
        }

        private static int EnsureDevOrTest(Settings settings, CliExecutionContext context, ICliInteraction ui, string rationale)
        {
            var url = GetConnectionUrl(context);
            var name = context.GetSafeEnvironmentName();
            if (string.IsNullOrWhiteSpace(url))
            {
                var msg = $"The address of '{name}' is unknown, so it cannot be verified as development or test.";
                if (context.IsJsonOutput) ui.WriteObject(new { Updated = 0, Failed = 0, Blocked = true, Reason = msg });
                else ui.WriteNotice(CliNoticeSeverity.Error, msg);
                return 5;
            }

            var known = settings.GetEnvironmentType(url);
            if (known != null)
            {
                if (!known.IsDevOrTest)
                {
                    var msg = $"{name} is a production environment: direct flow writes are blocked.";
                    if (context.IsJsonOutput) ui.WriteObject(new { Updated = 0, Failed = 0, Blocked = true, Reason = msg });
                    else ui.WriteNotice(CliNoticeSeverity.Error, msg);
                    return 5;
                }
                return 0;
            }

            if (context.ConnectionDetail?.EnvironmentText?.IndexOf("prod", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var msg = $"{name} appears to be a production environment: direct flow writes are blocked.";
                if (context.IsJsonOutput) ui.WriteObject(new { Updated = 0, Failed = 0, Blocked = true, Reason = msg });
                else ui.WriteNotice(CliNoticeSeverity.Error, msg);
                return 5;
            }

            var envTypeArg = context.GetOption("env-type");
            bool isDev;
            if (!string.IsNullOrWhiteSpace(envTypeArg))
            {
                if (string.Equals(envTypeArg, "dev", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(envTypeArg, "test", StringComparison.OrdinalIgnoreCase))
                {
                    isDev = true;
                }
                else if (string.Equals(envTypeArg, "prod", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(envTypeArg, "production", StringComparison.OrdinalIgnoreCase))
                {
                    isDev = false;
                }
                else
                {
                    var msg = $"Invalid --env-type '{envTypeArg}'. Use 'dev' or 'prod'.";
                    if (context.IsJsonOutput) ui.WriteObject(new { Updated = 0, Failed = 0, Error = msg });
                    else ui.WriteNotice(CliNoticeSeverity.Error, msg);
                    return 2;
                }
            }
            else if (ui.NonInteractive)
            {
                var msg = $"Environment '{name}' is not classified yet. Re-run interactively or pass --env-type dev.";
                if (context.IsJsonOutput) ui.WriteObject(new { Updated = 0, Failed = 0, Blocked = true, Reason = msg });
                else ui.WriteNotice(CliNoticeSeverity.Error, msg);
                return 5;
            }
            else
            {
                var pick = ui.SelectOne(
                    "Confirm environment type",
                    $"Is '{name}' a development or test environment?\n{rationale}",
                    new[]
                    {
                        new CliChoice<bool> { Label = "Development or Test (allow writes)", Value = true },
                        new CliChoice<bool> { Label = "Production (block writes)", Value = false }
                    });
                if (pick.IsCancelled)
                {
                    if (context.IsJsonOutput) ui.WriteObject(new { Updated = 0, Failed = 0, Cancelled = true });
                    return 130;
                }
                isDev = pick.Value;
            }

            settings.SetEnvironmentType(url, name, isDev);
            try { settings.Save(); }
            catch (Exception ex) { if (!context.IsJsonOutput) ui.WriteNotice(CliNoticeSeverity.Warning, "Could not save settings: " + ex.Message); }

            if (!isDev)
            {
                var msg = $"{name} is marked production: direct flow writes are blocked.";
                if (context.IsJsonOutput) ui.WriteObject(new { Updated = 0, Failed = 0, Blocked = true, Reason = msg });
                else ui.WriteNotice(CliNoticeSeverity.Error, msg);
                return 5;
            }

            return 0;
        }

        private static FlowSolution PickSolution(FlowService service, FlowSolution saved, CliExecutionContext context, ICliInteraction ui, bool allowAll)
        {
            var solutions = service.GetSolutions();
            if (allowAll)
            {
                solutions.Insert(0, new FlowSolution { Id = Guid.Empty, Name = "All cloud flows", UniqueName = "all" });
            }

            var requested = context.GetOption("solution", "s");
            if (!string.IsNullOrWhiteSpace(requested))
            {
                var found = solutions.FirstOrDefault(s =>
                    string.Equals(s.UniqueName, requested, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(s.Name, requested, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(s.Id.ToString(), requested, StringComparison.OrdinalIgnoreCase));
                if (found != null) return found;
                var msg = $"Solution '{requested}' was not found.";
                if (context.IsJsonOutput) ui.WriteObject(new { Success = false, Error = msg });
                else ui.WriteNotice(CliNoticeSeverity.Error, msg);
                return null;
            }

            var savedIdx = saved == null ? -1 : solutions.FindIndex(s => s.Id == saved.Id);
            int? defaultIndex = savedIdx >= 0 ? (int?)savedIdx : null;
            if (ui.NonInteractive && !defaultIndex.HasValue)
            {
                const string err = "Specify --solution / -s (or 'all') when running non-interactively without a recent solution.";
                if (context.IsJsonOutput) ui.WriteObject(new { Success = false, Error = err });
                else ui.WriteNotice(CliNoticeSeverity.Error, err);
                return null;
            }

            var pick = ui.SelectOne(
                "Choose solution",
                "Select solution",
                solutions.Select(s => new CliChoice<FlowSolution>
                {
                    Label = s.Name,
                    Description = s.UniqueName + (s.IsManaged ? " (managed)" : string.Empty),
                    Value = s
                }).ToList(),
                defaultIndex);
            return pick.IsCancelled ? null : pick.Value;
        }
    }
}
