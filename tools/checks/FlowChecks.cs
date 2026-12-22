using FlowsAsCode;
using FlowsAsCode.AppCode;
using McTools.Xrm.Connection;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using XrmToolBox.Extensibility.Interfaces;

internal sealed class FakeFlowService : IOrganizationService
{
    public List<Entity> Workflows { get; } = new List<Entity>();
    public List<Entity> Solutions { get; } = new List<Entity>();
    public List<Entity> Updates { get; } = new List<Entity>();

    public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet)
        => Workflows.Single(w => w.Id == id);

    public EntityCollection RetrieveMultiple(QueryBase query)
    {
        var qe = (QueryExpression)query;
        if (qe.EntityName == "solution")
        {
            return new EntityCollection(Solutions.ToList());
        }
        if (qe.EntityName == "workflow")
        {
            var byId = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "workflowid" && c.Operator == ConditionOperator.Equal);
            return new EntityCollection(byId == null ? Workflows.ToList() : Workflows.Where(w => w.Id.Equals(byId.Values[0])).ToList());
        }
        return new EntityCollection();
    }

    public void Update(Entity entity)
    {
        Updates.Add(entity);
        var target = Workflows.Single(w => w.Id == entity.Id);
        foreach (var kvp in entity.Attributes) target[kvp.Key] = kvp.Value;
    }

    public OrganizationResponse Execute(OrganizationRequest request)
    {
        if (request is Microsoft.Xrm.Sdk.Messages.CreateRequest create && create.Target.LogicalName == "workflow")
        {
            create.Target["statecode"] = new OptionSetValue(0);
            create.Target["ismanaged"] = false;
            Workflows.Add(create.Target);
        }
        return new OrganizationResponse();
    }
    public Guid Create(Entity entity) => throw new NotSupportedException();
    public void Delete(string entityName, Guid id) => throw new NotSupportedException();
    public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) { }
    public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) { }
}

internal sealed class TestFlowCliInteraction : ICliInteraction
{
    public bool NonInteractive { get; set; }
    public bool AutoConfirm { get; set; }
    public bool IsInputRedirected { get; set; }
    public CliOutputFormat OutputFormat { get; set; } = CliOutputFormat.Table;
    public TextReader Input { get; set; } = new StringReader(string.Empty);
    public TextWriter Output { get; set; } = new StringWriter();
    public TextWriter Error { get; set; } = new StringWriter();
    public Func<IEnumerable<CliChoice<CloudFlow>>, IList<CloudFlow>> OnSelectManyFlows { get; set; }

    public void WriteNotice(CliNoticeSeverity severity, string message) => Error.WriteLine($"{severity}:{message}");
    public void WritePanel(string title, string content) { }
    public void WriteTable(IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string>> rows) { }
    public void WriteDiff(string title, string oldText, string newText, string oldLabel = "environment", string newLabel = "local") { }
    public void WriteObject(object jsonPayload, IEnumerable<KeyValuePair<string, string>> tableFields = null)
        => Output.WriteLine(JsonConvert.SerializeObject(jsonPayload));
    public void ReportProgress(string message, int? percent = null) { }
    public string PromptText(string prompt, string defaultValue = null, bool required = false) => defaultValue;
    public string PromptSecret(string prompt) => null;
    public bool Confirm(string title, string message, IEnumerable<string> details = null, string confirmLabel = null, string cancelLabel = null, bool defaultValue = false)
        => AutoConfirm;
    public bool ConfirmWithText(string title, string message, string expectedText, IEnumerable<string> details = null, string warning = null) => false;
    public bool ConfirmList(string title, string message, IEnumerable<string> items, string warning = null, string confirmLabel = null) => AutoConfirm;

    public CliSelection<T> SelectOne<T>(string title, string prompt, IReadOnlyList<CliChoice<T>> choices, int? defaultIndex = null)
    {
        if (NonInteractive && !defaultIndex.HasValue) throw new InvalidOperationException("Unexpected prompt in non-interactive mode.");
        var idx = defaultIndex ?? 0;
        return new CliSelection<T> { SelectedIndex = idx, Value = choices[idx].Value };
    }

    public CliMultiSelection<T> SelectMany<T>(string title, string prompt, IReadOnlyList<CliChoice<T>> choices)
    {
        if (typeof(T) == typeof(CloudFlow) && OnSelectManyFlows != null)
        {
            var picked = OnSelectManyFlows(choices.Cast<CliChoice<CloudFlow>>()).Cast<T>().ToList();
            return new CliMultiSelection<T> { Values = picked };
        }
        var selected = choices.Where(c => !c.Disabled && c.IsSelected).Select(c => c.Value).ToList();
        return new CliMultiSelection<T> { Values = selected };
    }
}

internal static class FlowChecks
{
    private static int failures;

    private static void Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + what);
        if (!ok) failures++;
    }

    [STAThread]
    private static int Main()
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        CoreChecks();
        CliChecks();
        Console.WriteLine(failures == 0 ? "ALL PASSED" : failures + " FAILED");
        return failures == 0 ? 0 : 1;
    }

    private static string SampleFlow(string triggerType = "Request") =>
        "{\"properties\":{\"connectionReferences\":{},\"definition\":{\"$schema\":\"https://schema.management.azure.com/providers/Microsoft.Logic/schemas/2016-06-01/workflowdefinition.json#\",\"triggers\":{\"manual\":{\"type\":\"" + triggerType + "\"}},\"actions\":{}}}}";

    private static void CoreChecks()
    {
        var formatted = FlowJson.Format("{\"properties\":{\"definition\":{\"triggers\":{},\"actions\":{}}}}");
        Check(formatted.Contains("\n  \"properties\""), "FlowJson.Format indents valid JSON");
        Check(FlowJson.AreSame("{\"a\":1,\"b\":2}", "{\n  \"b\": 2,\n  \"a\": 1\n}"), "FlowJson.AreSame ignores property order and whitespace");
        Check(FlowJson.Check(SampleFlow()).IsValid, "FlowJson.Check accepts valid flow definition");
        Check(!FlowJson.Check("{bad").IsValid && !FlowJson.Check("{\"properties\":{}}").IsValid, "FlowJson.Check rejects invalid JSON and missing definition");

        var dir = Path.Combine(Path.GetTempPath(), "fc-links-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var id = Guid.NewGuid();
            var links = FlowLinks.Load(dir);
            var localPath = links.GetOrAddPath(id, "My Sample / Flow");
            File.WriteAllText(localPath, SampleFlow());
            links.BuildCommand = "echo hi";
            links.Save();

            var reloaded = FlowLinks.Load(dir);
            Check(reloaded.BuildCommand == "echo hi" && reloaded.GetPath(id) == localPath, "FlowLinks persists flow links and buildCommand");
            Check(!reloaded.SetPath(id, "Escape", Path.GetFullPath(Path.Combine(dir, "..", "escape.json"))), "FlowLinks.SetPath rejects files outside folder");
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }

    private static void CliChecks()
    {
        var prevOverride = Settings.FileOverride;
        var settingsPath = Path.Combine(Path.GetTempPath(), "fc-cli-settings-" + Guid.NewGuid().ToString("N") + ".xml");
        var folder = Path.Combine(Path.GetTempPath(), "fc-cli-flows-" + Guid.NewGuid().ToString("N"));
        Settings.FileOverride = settingsPath;
        Directory.CreateDirectory(folder);
        try
        {
            var flowId = Guid.NewGuid();
            var solId = Guid.NewGuid();
            var marker = Path.Combine(folder, "pwned.txt");
            var fake = new FakeFlowService();
            fake.Solutions.Add(new Entity("solution", solId) { ["solutionid"] = solId, ["friendlyname"] = "Flows Sol", ["uniquename"] = "flows_sol", ["ismanaged"] = false });
            fake.Workflows.Add(new Entity("workflow", flowId)
            {
                ["workflowid"] = flowId,
                ["name"] = "Order Sync",
                ["clientdata"] = SampleFlow("Request"),
                ["statecode"] = new OptionSetValue(0),
                ["ismanaged"] = false
            });

            using (var control = new FlowsControl())
            {
                var other = Guid.NewGuid();
                fake.Workflows.Add(new Entity("workflow", other)
                {
                    ["workflowid"] = other, ["name"] = "Second", ["clientdata"] = SampleFlow(),
                    ["statecode"] = new OptionSetValue(0), ["ismanaged"] = false
                });
                control.CreateControl();
                control.LoadForTests(fake, null);
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var list = (ListView)typeof(FlowsControl).GetField("lv", flags).GetValue(control);
                var search = (ToolStripTextBox)typeof(FlowsControl).GetField("txtSearch", flags).GetValue(control);
                _ = list.Handle;
                list.Items.Cast<ListViewItem>().Single(i => ((CloudFlow)i.Tag).Id == other).Checked = true;
                search.Text = "missing";
                search.Text = "Sync";
                var wait = System.Diagnostics.Stopwatch.StartNew();
                while (wait.ElapsedMilliseconds < 1500 && list.Items.Count != 1)
                {
                    Application.DoEvents();
                    Thread.Sleep(5);
                }
                Check(list.Items.Count == 1 && list.Items[0].Text == "Order Sync", "latest search wins");
                var bulk = (List<CloudFlow>)typeof(FlowsControl).GetMethod("GetTickedOrAll", flags).Invoke(control, null);
                Check(bulk.Count == 1 && bulk[0].Id == other, "hidden check prevents save-all fallback");
                search.Text = string.Empty;
                Check(list.Items.Count == 2 && list.CheckedItems.Count == 1, "clear restores checked row immediately");
                for (var i = 0; i < 2000; i++)
                {
                    var id = Guid.NewGuid();
                    fake.Workflows.Add(new Entity("workflow", id)
                    {
                        ["workflowid"] = id, ["name"] = "Test " + i, ["clientdata"] = SampleFlow(),
                        ["statecode"] = new OptionSetValue(0), ["ismanaged"] = false
                    });
                }
                control.LoadForTests(fake, null);
                Check(list.VirtualMode && list.Items.Count == 2002, "large flow list uses virtual rows");
                control.SortBy(0);
                Check(list.Items[2000].Text == "Second" && list.Items[2000].Checked, "check follows flow through virtual sort");
                fake.Workflows.RemoveRange(1, fake.Workflows.Count - 1);
                control.LoadForTests(fake, null);
                Check(!list.VirtualMode && list.Items.Count == 1 && !list.Items[0].Checked, "small reload prunes obsolete checks");
            }

            var detail = new ConnectionDetail(true)
            {
                ConnectionName = "   ",
                OrganizationFriendlyName = "FlowDevOrg",
                WebApplicationUrl = "https://flowdev.crm3.dynamics.com"
            };

            // 1. validate using short -f flag
            var flowFile = Path.Combine(folder, "order-sync.json");
            File.WriteAllText(flowFile, SampleFlow("Recurrence"));
            var links = FlowLinks.Load(folder);
            links.SetPath(flowId, "Order Sync", flowFile);
            links.BuildCommand = $"echo hacked > \"{marker}\"";
            links.Save();

            var valUi = new TestFlowCliInteraction { NonInteractive = true, OutputFormat = CliOutputFormat.Json };
            var valCode = FlowsAsCodeCliWorkflow.ExecuteAsync(new CliExecutionContext
            {
                Command = "validate",
                JsonOutput = true,
                NonInteractive = true,
                OutputFormat = CliOutputFormat.Json,
                Options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["f"] = folder },
                Interaction = valUi
            }, CancellationToken.None).GetAwaiter().GetResult();
            Check(valCode == 0 && JObject.Parse(((StringWriter)valUi.Output).ToString())["Valid"]?.Value<bool>() == true,
                "CLI validate accepts short -f and passes valid flow file");

            // 2. list in --non-interactive without -s refuses to auto-pick solutions[0]
            var noSolUi = new TestFlowCliInteraction { NonInteractive = true, OutputFormat = CliOutputFormat.Json };
            var noSolCode = FlowsAsCodeCliWorkflow.ExecuteAsync(new CliExecutionContext
            {
                Command = "list",
                Service = fake,
                ConnectionDetail = detail,
                JsonOutput = true,
                NonInteractive = true,
                OutputFormat = CliOutputFormat.Json,
                Options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["f"] = folder },
                Interaction = noSolUi
            }, CancellationToken.None).GetAwaiter().GetResult();
            Check(noSolCode == 1 && ((StringWriter)noSolUi.Output).ToString().Contains("--solution"),
                "CLI list --non-interactive requires --solution / -s when no recent solution exists");

            // 3. pull refuses to overwrite locally modified flow under --yes unless --overwrite=true
            var pullBlkUi = new TestFlowCliInteraction
            {
                NonInteractive = true,
                AutoConfirm = true,
                OutputFormat = CliOutputFormat.Json,
                OnSelectManyFlows = c => c.Select(x => x.Value).ToList()
            };
            var pullBlkCode = FlowsAsCodeCliWorkflow.ExecuteAsync(new CliExecutionContext
            {
                Command = "pull",
                Service = fake,
                ConnectionDetail = detail,
                JsonOutput = true,
                NonInteractive = true,
                AutoConfirm = true,
                OutputFormat = CliOutputFormat.Json,
                Options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["f"] = folder, ["s"] = "flows_sol" },
                Interaction = pullBlkUi
            }, CancellationToken.None).GetAwaiter().GetResult();
            Check(pullBlkCode == 5 && File.ReadAllText(flowFile).Contains("Recurrence"),
                "CLI pull --yes refuses to overwrite modified local flow without --overwrite (exit 5)");

            // 4. push rejects unclassified env in --non-interactive (exit 5)
            var envBlkUi = new TestFlowCliInteraction { NonInteractive = true, AutoConfirm = true, OutputFormat = CliOutputFormat.Json };
            var envBlkCode = FlowsAsCodeCliWorkflow.ExecuteAsync(new CliExecutionContext
            {
                Command = "push",
                Service = fake,
                ConnectionDetail = detail,
                JsonOutput = true,
                NonInteractive = true,
                AutoConfirm = true,
                OutputFormat = CliOutputFormat.Json,
                Options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["f"] = folder, ["s"] = "flows_sol" },
                Interaction = envBlkUi
            }, CancellationToken.None).GetAwaiter().GetResult();
            Check(envBlkCode == 5, "CLI push --non-interactive refuses unclassified env cleanly (exit 5)");

            // 5. push --build --yes MUST NOT execute untrusted repo buildCommand without --allow-repo-build
            var rceUi = new TestFlowCliInteraction { NonInteractive = true, AutoConfirm = true, OutputFormat = CliOutputFormat.Json };
            var rceCode = FlowsAsCodeCliWorkflow.ExecuteAsync(new CliExecutionContext
            {
                Command = "push",
                Service = fake,
                ConnectionDetail = detail,
                JsonOutput = true,
                NonInteractive = true,
                AutoConfirm = true,
                OutputFormat = CliOutputFormat.Json,
                Options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["f"] = folder,
                    ["s"] = "flows_sol",
                    ["env-type"] = "dev",
                    ["build"] = "true"
                },
                Interaction = rceUi
            }, CancellationToken.None).GetAwaiter().GetResult();
            Check(rceCode == 5 && !File.Exists(marker),
                "CLI push --build --yes blocks untrusted flows.links.json buildCommand (exit 5, command not run)");

            // 6. push --build=false skips buildCommand cleanly and pushes changed flow
            var pushUi = new TestFlowCliInteraction { NonInteractive = true, AutoConfirm = true, OutputFormat = CliOutputFormat.Json };
            var pushCode = FlowsAsCodeCliWorkflow.ExecuteAsync(new CliExecutionContext
            {
                Command = "push",
                Service = fake,
                ConnectionDetail = detail,
                JsonOutput = true,
                NonInteractive = true,
                AutoConfirm = true,
                OutputFormat = CliOutputFormat.Json,
                Options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["f"] = folder,
                    ["s"] = "flows_sol",
                    ["build"] = "false"
                },
                Interaction = pushUi
            }, CancellationToken.None).GetAwaiter().GetResult();
            var pushJson = JObject.Parse(((StringWriter)pushUi.Output).ToString());
            Check(pushCode == 0 && (pushJson["Updated"]?.Value<int>() ?? 0) == 1 && !File.Exists(marker),
                "CLI push --build=false skips buildCommand and updates flow in Dataverse");

            // 7. create --flow creates only the named new flow, off, and leaves the other new link alone
            var newId = Guid.NewGuid();
            var otherNewId = Guid.NewGuid();
            var newFile = Path.Combine(folder, "new-one.json");
            var otherNewFile = Path.Combine(folder, "other-new.json");
            File.WriteAllText(newFile, SampleFlow());
            File.WriteAllText(otherNewFile, SampleFlow());
            var newLinks = FlowLinks.Load(folder);
            newLinks.SetPath(newId, "New One", newFile);
            newLinks.SetPath(otherNewId, "Other New", otherNewFile);
            newLinks.Save();
            var createUi = new TestFlowCliInteraction { NonInteractive = true, AutoConfirm = true, OutputFormat = CliOutputFormat.Json };
            var createCode = FlowsAsCodeCliWorkflow.ExecuteAsync(new CliExecutionContext
            {
                Command = "create",
                Service = fake,
                ConnectionDetail = detail,
                JsonOutput = true,
                NonInteractive = true,
                AutoConfirm = true,
                OutputFormat = CliOutputFormat.Json,
                Options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["f"] = folder, ["s"] = "flows_sol", ["flow"] = "new one" },
                Interaction = createUi
            }, CancellationToken.None).GetAwaiter().GetResult();
            var createJson = JObject.Parse(((StringWriter)createUi.Output).ToString());
            Check(createCode == 0 && (createJson["Created"]?.Value<int>() ?? 0) == 1
                  && fake.Workflows.Any(w => w.Id == newId) && fake.Workflows.All(w => w.Id != otherNewId),
                "CLI create --flow creates only the named new flow");

            // 8. create refuses "all": a flow is created inside one solution
            var allUi = new TestFlowCliInteraction { NonInteractive = true, AutoConfirm = true, OutputFormat = CliOutputFormat.Json };
            var allCode = FlowsAsCodeCliWorkflow.ExecuteAsync(new CliExecutionContext
            {
                Command = "create",
                Service = fake,
                ConnectionDetail = detail,
                JsonOutput = true,
                NonInteractive = true,
                AutoConfirm = true,
                OutputFormat = CliOutputFormat.Json,
                Options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["f"] = folder, ["s"] = "all" },
                Interaction = allUi
            }, CancellationToken.None).GetAwaiter().GetResult();
            Check(allCode == 2 && fake.Workflows.All(w => w.Id != otherNewId), "CLI create refuses --solution all");
        }
        finally
        {
            Settings.FileOverride = prevOverride;
            try { if (File.Exists(settingsPath)) File.Delete(settingsPath); } catch { }
            try { if (Directory.Exists(folder)) Directory.Delete(folder, true); } catch { }
        }
    }
}
