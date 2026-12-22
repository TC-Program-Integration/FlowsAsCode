using FlowsAsCode.AppCode;
using FlowsAsCode.Forms;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using XrmToolBox.Extensibility.Interfaces;

namespace FlowsAsCode
{
    /// <summary>
    /// The CLI "create" command: creates, off and inside the chosen solution, the flows of flows.links.json that the
    /// solution doesn't have yet, after their missing environment variables and connection references. The same
    /// checks and steps as the "Create new flows..." window
    /// </summary>
    internal static partial class FlowsAsCodeCliWorkflow
    {
        /// <summary>
        /// The descriptor of the "create" command, listed with the other commands
        /// </summary>
        private static CliCommandDescriptor CreateCommand() => new CliCommandDescriptor
        {
            Name = "create",
            Description = "Create, off, the flows of flows.links.json that the solution doesn't have yet (missing environment variables and connection references first).",
            RequiresConnection = true,
            Options = new[]
            {
                new CliOptionDescriptor { Name = "folder", ShortName = "f", Description = "Flows folder holding flows.links.json", ValueName = "dir", DefaultValue = "." },
                new CliOptionDescriptor { Name = "solution", ShortName = "s", Description = "Solution unique name or name (not 'all')", ValueName = "solution" },
                new CliOptionDescriptor { Name = "env-type", Description = "Classify environment when running non-interactively (dev|prod)", ValueName = "dev|prod" },
                FlowOption()
            },
            Examples = new[] { "xtb run flows-as-code -c MyDevOrg -- create --folder C:\\repo\\flows --solution MySol" }
        };

        /// <summary>
        /// Runs "create": lists the new flows with what stops each, lets the user pick (all ready ones by default),
        /// confirms, then creates each picked flow. Returns 0 when every picked flow was created
        /// </summary>
        private static int RunCreate(string folder, Settings settings, CliExecutionContext context, ICliInteraction ui, CancellationToken ct)
        {
            var envStatus = EnsureDevOrTest(settings, context, ui, "Flows are created directly only in development and test environments.");
            if (envStatus != 0) return envStatus;

            var loaded = LoadFlows(folder, settings, context, ui, emitList: false, ct: ct);
            if (loaded == null) return ct.IsCancellationRequested ? 130 : 1;

            var links = loaded.Item1;
            var solution = loaded.Item2;
            if (solution.Id == Guid.Empty)
            {
                return Fail(context, ui, "Pick one solution with --solution: a flow is created inside a solution.", 2);
            }

            var inSolution = new HashSet<Guid>(loaded.Item3.Select(f => f.Id));
            var named = FlowNames(context);
            var newLinks = links.Links.Where(l => !inSolution.Contains(l.Id) && (named == null || named.Contains(l.Name ?? string.Empty))).ToList();
            if (newLinks.Count == 0)
            {
                if (context.IsJsonOutput) ui.WriteObject(new { Created = 0, Failed = 0, Message = "Every flow of the links file is already in the solution." });
                else ui.WriteNotice(CliNoticeSeverity.Info, $"Every flow of {FlowLinks.FileName} is already in {solution.Name}.");
                return 0;
            }

            var envName = context.GetSafeEnvironmentName();
            var config = ConnectionReferenceConfig.Load(links.Folder, envName);
            var creator = new FlowCreator(context.Service, config);
            ui.ReportProgress("Checking the new flows...", 40);
            var candidates = newLinks.Select(link => Candidate(creator, links, link)).ToList();

            var selection = ui.SelectMany(
                "Select flows to create",
                "Toggle flows",
                candidates.Select(c => new CliChoice<CreateCandidate>
                {
                    Label = c.Link.Name ?? c.Link.Id.ToString(),
                    Description = c.NeedsPrerequisites ? "Creates first: " + string.Join(", ", c.Missing) : "Ready",
                    Value = c,
                    IsSelected = c.CanCreate,
                    Disabled = !c.CanCreate,
                    DisabledReason = c.Problem
                }).ToList());

            if (selection.IsCancelled || selection.Values.Count == 0)
            {
                if (context.IsJsonOutput) ui.WriteObject(new { Created = 0, Failed = 0, Cancelled = selection.IsCancelled, Selected = 0 });
                else ui.WriteNotice(CliNoticeSeverity.Info, "No flows selected.");
                return selection.IsCancelled ? 130 : 0;
            }

            var selected = selection.Values.Where(c => c.CanCreate).ToList();
            if (!ui.ConfirmList("Confirm Create", $"Create {selected.Count} flow(s), off, in {solution.Name} on {envName}:", selected.Select(c => c.Link.Name)))
            {
                if (context.IsJsonOutput) ui.WriteObject(new { Created = 0, Failed = 0, Cancelled = true });
                return 130;
            }

            var prerequisites = new List<string>();
            var results = new List<CreateResult>();
            foreach (var c in selected)
            {
                if (ct.IsCancellationRequested) break;
                if (c.NeedsPrerequisites) prerequisites.AddRange(creator.CreatePrerequisites(c.Content, solution.UniqueName, m => ui.ReportProgress(m)));
                results.Add(creator.Create(c.Link.Id, c.Link.Name, c.Link.Description, c.Content, solution.UniqueName, m => ui.ReportProgress(m)));
            }

            return ReportCreate(context, ui, prerequisites, results, ct);
        }

        /// <summary>
        /// Reads the file of a new flow and what the organization lacks for it
        /// </summary>
        private static CreateCandidate Candidate(FlowCreator creator, FlowLinks links, FlowLink link)
        {
            var path = links.GetPath(link.Id);
            var content = path != null && File.Exists(path) ? File.ReadAllText(path) : null;
            return new CreateCandidate
            {
                Link = link,
                Path = path,
                Content = content,
                Check = content == null ? null : FlowJson.Check(content),
                ExistsElsewhere = creator.Exists(link.Id),
                Missing = content == null ? new List<string>() : creator.Missing(content)
            };
        }

        /// <summary>
        /// Writes what was created (prerequisites first, then each flow) and returns the exit code
        /// </summary>
        private static int ReportCreate(CliExecutionContext context, ICliInteraction ui, List<string> prerequisites, List<CreateResult> results, CancellationToken ct)
        {
            var failed = results.Count(r => !r.Created) + prerequisites.Count(p => p.Contains("couldn't be created"));
            if (context.IsJsonOutput)
            {
                ui.WriteObject(new
                {
                    Created = results.Count(r => r.Created),
                    Failed = failed,
                    Cancelled = ct.IsCancellationRequested,
                    Prerequisites = prerequisites,
                    Results = results.Select(r => new { r.FlowId, r.Name, r.Created, r.Message })
                });
            }
            else
            {
                foreach (var line in prerequisites) ui.WriteNotice(line.Contains("couldn't") ? CliNoticeSeverity.Warning : CliNoticeSeverity.Info, line);
                ui.WriteTable(
                    new[] { "Outcome", "Flow", "Message" },
                    results.Select(r => new[] { r.Created ? "CREATED" : "FAILED", r.Name ?? r.FlowId.ToString(), r.Message }));
            }

            return ct.IsCancellationRequested ? 130 : (failed > 0 ? 1 : 0);
        }

        /// <summary>
        /// The --flow option: limits a command to the flows named, separated by semicolons
        /// </summary>
        private static CliOptionDescriptor FlowOption() => new CliOptionDescriptor
        {
            Name = "flow",
            Description = "Only these flows, by name, separated by semicolons (they are picked without a prompt)",
            ValueName = "names"
        };

        /// <summary>
        /// The flow names of --flow, compared without case, or null when the option isn't given
        /// </summary>
        private static HashSet<string> FlowNames(CliExecutionContext context)
        {
            var value = context.GetOption("flow");
            if (string.IsNullOrWhiteSpace(value)) return null;
            return new HashSet<string>(
                value.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).Select(n => n.Trim()).Where(n => n.Length > 0),
                StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Writes one error (as JSON when asked) and returns the exit code given
        /// </summary>
        private static int Fail(CliExecutionContext context, ICliInteraction ui, string message, int code)
        {
            if (context.IsJsonOutput) ui.WriteObject(new { Success = false, Error = message });
            else ui.WriteNotice(CliNoticeSeverity.Error, message);
            return code;
        }
    }
}
