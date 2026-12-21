using FlowsAsCode.AppCode;
using FlowsAsCode.Forms;
using FlowsAsCode.UI.Guided;
using McTools.Xrm.Connection;
using Microsoft.Xrm.Sdk;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using XrmToolBox.Extensibility;
using XrmTools.UI;

namespace FlowsAsCode
{
    /// <summary>
    /// Main screen: the cloud flows of a solution, their local files, and the guided push workflow
    /// </summary>
    public partial class FlowsControl : PluginControlBase
    {
        private readonly ToolStripMenuItem miCreate;
        private readonly ToolStripMenuItem miSolutionConnectionReferences;
        private readonly ContextMenuStrip contextMenu;
        private readonly ToolStripMenuItem miCompare;
        private readonly ToolStripMenuItem miEditor;
        private readonly ToolStripMenuItem miSave;
        private readonly ToolStripMenuItem miOpenFolder;
        private readonly ToolStripMenuItem miLink;
        private readonly ToolStripMenuItem miUnlink;
        private readonly ToolStripMenuItem miAddToSolution;
        private readonly ToolStripMenuItem miRemoveFromSolution;
        private readonly ToolStripMenuItem miOpenPowerAutomate;
        private readonly ToolStripMenuItem miConnectionReferences;
        private readonly ToolStripMenuItem miTurnOn;
        private readonly ToolStripMenuItem miTurnOff;
        private readonly XrmTools.UI.ModelListView lv;
        private readonly LinkedFileWatcher watcher;
        private ToolStripMenuItem miRecent;
        private ToolStripMenuItem miReopen;
        private readonly RunsPanel runsPanel;
        private readonly TabControl tabs;
        private readonly TabPage tabRuns;
        private readonly TabPage tabFlows;
        private readonly ToolStripTextBox txtSearch;
        private bool loading;
        private List<CloudFlow> flows = new List<CloudFlow>();
        private FlowLinks links;
        private FlowSolution loadedSolution;
        private bool loadedAll;
        private Settings settings = Settings.Load();
        private int sortColumn;
        private bool sortDescending;
        private static readonly string[] ColumnNames = { "Flow", "On / Off", "Managed" };

        public FlowsControl()
        {
            miCreate = new ToolStripMenuItem("Create new flows...", null, (s, e) => ExecuteMethod(CreateNewFlows))
            {
                ToolTipText = "Create in the loaded solution the flows of flows.links.json that aren't in the organization yet"
            };
            miSolutionConnectionReferences = new ToolStripMenuItem("Connection references in solution...", null, (s, e) => ExecuteMethod(ShowSolutionConnectionReferences))
            {
                ToolTipText = "View and bind the connection references of the loaded solution"
            };

            txtSearch = new ToolStripTextBox { AutoSize = false, Width = Look.Px(160), ToolTipText = "Search flows by name (Ctrl+F)" };
            var searchUpdate = new XrmTools.UI.DebouncedAction(this, () => RenderFlows(false));
            txtSearch.TextChanged += (s, e) => searchUpdate.Schedule(txtSearch.Text.Length == 0);

            lv = new XrmTools.UI.ModelListView
            {
                Name = "list",
                Dock = DockStyle.Fill,
                View = View.Details,
                CheckBoxes = true,
                FullRowSelect = true,
                HideSelection = false,
                BorderStyle = BorderStyle.None,
                ShowItemToolTips = true,
                BackColor = Look.Surface,
                ForeColor = Look.Ink,
                Font = Look.Body
            };
            ListViewHelpers.FitColumns(lv,
                new ColumnSpec("Flow", 220, 3),
                new ColumnSpec("On / Off", 70, 0),
                new ColumnSpec("Managed", 80, 0),
                new ColumnSpec("State", 160, 1),
                new ColumnSpec("File", 200, 2));
            ListViewHelpers.EnableDoubleBuffer(lv);
            lv.ColumnClick += (s, e) => SortBy(e.Column);
            lv.DoubleClick += (s, e) => CompareFlow(SelectedFlow);
            lv.SelectedIndexChanged += (s, e) => { if (!renderingFlows) UpdateButtons(); };
            lv.ItemChecked += (s, e) =>
            {
                if (renderingFlows || !(e.Item.Tag is CloudFlow flow)) return;
                if (e.Item.Checked) checkedFlows.Add(flow.Id);
                else checkedFlows.Remove(flow.Id);
                UpdateCheckCount();
            };

            contextMenu = new ContextMenuStrip();
            miCompare = new ToolStripMenuItem("Compare with organization", null, (s, e) => CompareFlow(SelectedFlow));
            miEditor = new ToolStripMenuItem("Open in your editor", null, (s, e) => OpenInEditor(SelectedFlow?.LocalPath));
            miSave = new ToolStripMenuItem("Save to folder", null, (s, e) => SaveToFolder(SelectedFlows));
            miOpenFolder = new ToolStripMenuItem("Open the folder", null, (s, e) => OpenFolder(SelectedFlow?.LocalPath));
            miLink = new ToolStripMenuItem("Link to an existing file...", null, (s, e) => LinkToExistingFile(SelectedFlow));
            miUnlink = new ToolStripMenuItem("Unlink", null, (s, e) => Unlink(SelectedFlow));
            miAddToSolution = new ToolStripMenuItem("Add to solution...", null, (s, e) => ExecuteMethod(() => AddToSolution(SelectedFlows)));
            miRemoveFromSolution = new ToolStripMenuItem("Remove from this solution", null, (s, e) => ExecuteMethod(() => RemoveFromSolution(SelectedFlows)));
            miOpenPowerAutomate = new ToolStripMenuItem("Open in Power Automate", null, (s, e) => OpenInPowerAutomate(SelectedFlow));
            miConnectionReferences = new ToolStripMenuItem("View connection references...", null, (s, e) => ExecuteMethod(() => ShowFlowConnectionReferences(SelectedFlows)));
            miTurnOn = new ToolStripMenuItem("Turn on", null, (s, e) => ExecuteMethod(() => SetFlowsState(SelectedFlows, true)));
            miTurnOff = new ToolStripMenuItem("Turn off", null, (s, e) => ExecuteMethod(() => SetFlowsState(SelectedFlows, false)));
            contextMenu.Items.AddRange(new ToolStripItem[]
            {
                miCompare, miEditor, miSave, miOpenFolder, new ToolStripSeparator(),
                miLink, miUnlink, new ToolStripSeparator(),
                miAddToSolution, miRemoveFromSolution, new ToolStripSeparator(),
                miOpenPowerAutomate, miConnectionReferences, miTurnOn, miTurnOff
            });
            contextMenu.Opening += (s, e) =>
            {
                var selected = SelectedFlows;
                if (selected.Count == 0) { e.Cancel = true; return; }
                var flow = SelectedFlow;
                var onDisk = flow?.LocalContent != null;
                miCompare.Enabled = onDisk;
                miEditor.Enabled = onDisk;
                miOpenFolder.Enabled = onDisk;
                miLink.Enabled = flow != null;
                miUnlink.Enabled = flow?.LocalPath != null;
                var unmanaged = selected.Any(f => !f.IsManaged);
                miAddToSolution.Enabled = unmanaged;
                miRemoveFromSolution.Enabled = unmanaged && loadedSolution != null;
                miOpenPowerAutomate.Enabled = flow != null;
                miConnectionReferences.Enabled = selected.Count > 0;
                var toTurnOn = selected.Count(f => !f.IsOn);
                var toTurnOff = selected.Count(f => f.IsOn);
                miTurnOn.Text = selected.Count > 1 ? $"Turn on ({toTurnOn})" : "Turn on";
                miTurnOff.Text = selected.Count > 1 ? $"Turn off ({toTurnOff})" : "Turn off";
                miTurnOn.Enabled = toTurnOn > 0;
                miTurnOff.Enabled = toTurnOff > 0;
            };
            lv.ContextMenuStrip = contextMenu;

            runsPanel = new RunsPanel(settings.RunsDays, settings.RunsFailedOnly, settings.RunsFailedFirst)
            {
                RunUrl = run => PowerAutomateLinks.RunUrl(ConnectionDetail?.EnvironmentId, run.FlowUniqueId, run.RunName)
            };
            runsPanel.RefreshRequested += () => ExecuteMethod(LoadRuns);
            runsPanel.SettingsChanged += () =>
            {
                settings.RunsDays = runsPanel.Days;
                settings.RunsFailedOnly = runsPanel.FailedOnly;
                settings.RunsFailedFirst = runsPanel.FailedFirst;
                settings.Save();
            };

            tabFlows = new TabPage("Flows") { BackColor = Look.Surface, ToolTipText = "The cloud flows of the solution loaded, with their state and their file" };
            tabFlows.Controls.Add(lv);
            tabRuns = new TabPage("Runs") { BackColor = Look.Surface, ToolTipText = "Recent runs of the flows listed, from the run history in Dataverse" };
            tabRuns.Controls.Add(runsPanel);
            tabs = new TabControl { Dock = DockStyle.Fill, ShowToolTips = true };
            tabs.TabPages.Add(tabFlows);
            tabs.TabPages.Add(tabRuns);
            tabs.SelectedIndexChanged += (s, e) =>
            {
                if (tabs.SelectedTab == tabRuns && !runsPanel.HasResult && flows.Count > 0) ExecuteMethod(LoadRuns);
            };

            InitGuidedUi();
            GoTo(StepLoad);

            watcher = new LinkedFileWatcher(files =>
            {
                if (IsHandleCreated && !IsDisposed) BeginInvoke(new Action(() => OnFilesChanged(files)));
            });

            Load += (s, e) =>
            {
                UpdateEnvironmentChip();
                FillList();
                RefreshCurrentPage();
                ArrangeDocking();
            };
        }

        private CloudFlow SelectedFlow => lv.SelectedIndices.Count == 1 ? (CloudFlow)lv.Items[lv.SelectedIndices[0]].Tag : null;

        private List<CloudFlow> SelectedFlows => lv.SelectedIndices.Cast<int>().Select(i => (CloudFlow)lv.Items[i].Tag).ToList();

        /// <summary>
        /// Flows shown in the list, for the tests
        /// </summary>
        public IReadOnlyList<CloudFlow> Flows => flows;

        public override void ClosingPlugin(PluginCloseInfo info)
        {
            watcher.Dispose();
            base.ClosingPlugin(info);
        }

        /// <summary>
        /// A new connection: forget the flows of the previous one and use the folder chosen for this environment
        /// </summary>
        public override void UpdateConnection(IOrganizationService newService, ConnectionDetail detail, string actionName, object parameter)
        {
            base.UpdateConnection(newService, detail, actionName, parameter);

            checkedFlows.Clear();
            flows = new List<CloudFlow>();
            loadedSolution = null;
            loadedAll = false;
            links = null;
            runsPanel.Clear();
            var folder = settings.GetFolder(detail?.WebApplicationUrl);
            if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
            {
                TryUseFolder(folder, false);
            }

            FillList();
            UpdateFolderLabel();
            UpdateBadge();
            SetStatus(@"Load the flows of a solution to start.");

            var last = settings.GetRecentSolutions(detail?.WebApplicationUrl).FirstOrDefault();
            if (settings.ReopenLastSolution && last != null && newService != null)
            {
                LoadFlows(last.ToSolution());
            }
        }

        /// <summary>
        /// Loads flows from a fake service, for the tests
        /// </summary>
        public void LoadForTests(IOrganizationService service, string folder)
        {
            flows = new FlowService(service).GetFlows(null);
            if (folder != null) TryUseFolder(folder, false);
            ReadLocalFiles(flows);
            FillList();
            UpdateFolderLabel();
            GoTo(flows.Count > 0 ? StepReview : StepLoad);
        }

        /// <summary>
        /// Shows the Runs tab with the runs read from a fake service, for the tests
        /// </summary>
        public void ShowRunsForTests(IOrganizationService service, DateTime? nowUtc = null)
        {
            GoTo(StepReview);
            tabs.SelectedTab = tabRuns;
            runsPanel.ShowResult(new FlowRunService(service).GetRuns(flows, runsPanel.Days, runsPanel.FailedOnly, nowUtc));
        }

        /// <summary>
        /// The Runs tab, for the tests
        /// </summary>
        public RunsPanel Runs => runsPanel;

        /// <summary>
        /// Reads the recent runs of the flows listed. Read-only, so allowed on every environment
        /// </summary>
        private void LoadRuns()
        {
            if (flows.Count == 0)
            {
                runsPanel.ShowResult(new FlowRunResult { Message = "Load the flows of a solution first: the runs shown are the runs of the flows listed." });
                return;
            }

            var list = flows.ToList();
            var days = runsPanel.Days;
            var failedOnly = runsPanel.FailedOnly;
            runsPanel.ShowMessage("Reading the runs...");
            WorkAsync(new WorkAsyncInfo
            {
                Message = $"Reading the runs of the last {days} day(s)...",
                Work = (w, e) =>
                {
                    if (Service == null)
                    {
                        e.Result = new FlowRunResult { Message = "Not connected: connect to an environment, then press Refresh.", Error = "No connection" };
                        return;
                    }

                    e.Result = new FlowRunService(Service).GetRuns(list, days, failedOnly);
                },
                PostWorkCallBack = e =>
                {
                    try
                    {
                        if (e.Error != null)
                        {
                            var failed = new FlowRunResult { Message = $"The runs couldn't be read: {e.Error.Message}", Error = e.Error.Message };
                            failed.Diagnostics.Add("FAILED: " + FlowRunService.Describe(e.Error));
                            runsPanel.ShowResult(failed);
                            SetStatus("The runs couldn't be read: see the Runs tab.");
                            ShowError("The runs couldn't be read", e.Error);
                            return;
                        }

                        var result = e.Result as FlowRunResult
                                     ?? new FlowRunResult { Message = "The read returned no result.", Error = "No result" };
                        runsPanel.ShowResult(result);
                        SetStatus(result.Unavailable ? "The run history can't be read on this environment: see the Runs tab."
                            : result.Error != null ? "The runs couldn't be read: see the Runs tab."
                            : $"{result.Runs.Count} run(s) in the last {days} day(s), {result.Runs.Count(r => r.IsFailed)} failed.");
                    }
                    catch (Exception error)
                    {
                        runsPanel.ShowMessage($"The runs couldn't be shown: {error.Message}");
                        runsPanel.ShowDetails(null, FlowRunService.Describe(error) + Environment.NewLine + error.StackTrace);
                        SetStatus("The runs couldn't be shown: see the Runs tab.");
                    }
                }
            });
        }

        private static void OpenFolder(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            // explorer.exe /select only shows the file: it doesn't run it
            using (Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false }))
            {
            }
        }

        /// <summary>
        /// Reads a file, retrying for a moment when the editor still holds it
        /// </summary>
        private static string ReadFile(string path)
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    return File.ReadAllText(path);
                }
                catch (IOException) when (attempt < 5 && File.Exists(path))
                {
                    Thread.Sleep(100);
                }
            }
        }

        private void ChangeEditorCommand()
        {
            var command = InputDialog.Ask(this, "Editor command",
                "Command that opens a file in your editor",
                "The file path is added after it, between quotes. Examples: code (VS Code), notepad++, subl.",
                settings.EditorCommand ?? "code",
                EditorCommandError);
            if (command == null) return;

            settings.EditorCommand = command.Trim();
            settings.Save();
        }

        /// <summary>An editor command is needed: an empty one would leave Notepad to open every file</summary>
        private static string EditorCommandError(string text)
        {
            return string.IsNullOrWhiteSpace(text) ? "Type the command, for example code." : null;
        }

        private void ChooseFolder()
        {
            using (var dialog = new FolderBrowserDialog
            {
                Description = @"Folder of your repo that holds the flow files (and flows.links.json)",
                SelectedPath = links?.Folder ?? string.Empty
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                if (!TryUseFolder(dialog.SelectedPath, true)) return;
            }

            if (ConnectionDetail != null)
            {
                settings.SetFolder(ConnectionDetail.WebApplicationUrl, links.Folder);
                settings.Save();
            }

            ReadLocalFiles(flows);
            FillList();
            UpdateFolderLabel();
            SetStatus(links.Links.Count > 0
                ? $"{links.Links.Count} flow(s) are linked to files in this folder."
                : "No flows.links.json in this folder yet: Save to folder creates it.");
        }

        private void ChooseSolution()
        {
            WorkAsync(new WorkAsyncInfo
            {
                Message = "Reading the solutions...",
                Work = (w, e) => e.Result = new FlowService(Service).GetSolutions(),
                PostWorkCallBack = e =>
                {
                    if (e.Error != null)
                    {
                        ShowError("The solutions couldn't be read", e.Error);
                        return;
                    }

                    using (var picker = new SolutionPicker((List<FlowSolution>)e.Result, loadedSolution?.Id))
                    {
                        if (picker.ShowDialog(this) == DialogResult.OK) LoadFlows(picker.SelectedSolution);
                    }
                }
            });
        }

        private void CompareFlow(CloudFlow flow)
        {
            if (flow == null) return;
            if (flow.LocalContent == null)
            {
                MessageBox.Show(this, @"This flow isn't saved to the folder yet: use Save to folder first.", @"Compare", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var comparisons = new List<Comparison>
            {
                new Comparison("Organization vs your file", "Lines starting with - are only on the organization (as loaded), lines starting with + are only in your file.",
                    flow.OrganizationContent, flow.LocalContent)
            };
            using (var form = new CompareForm(flow.Name, comparisons, FlowCompare.Options(settings, flow.Name)))
            {
                form.ShowDialog(this);
            }
        }

        /// <summary>
        /// The team pushes flows directly only to development and test environments. The type of each
        /// environment is asked once, then remembered
        /// </summary>
        private bool ConfirmEnvironment(ConnectionDetail detail)
        {
            var name = detail?.ConnectionName ?? detail?.OrganizationFriendlyName ?? "this environment";
            var url = detail?.WebApplicationUrl;
            if (string.IsNullOrWhiteSpace(url))
            {
                EnvironmentPrompt.ShowUnknownAddress(this, name, "Push changes");
                return false;
            }

            var known = settings.GetEnvironmentType(url);
            if (known != null)
            {
                if (!known.IsDevOrTest) ShowProductionRefusal(name);
                return known.IsDevOrTest;
            }

            if (detail.EnvironmentText?.IndexOf("prod", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                ShowProductionRefusal(name);
                return false;
            }

            var answer = EnvironmentPrompt.Ask(this, name, url, "Push changes",
                "Flows are pushed directly only to development and test environments. Production gets its changes through solutions.");
            if (answer == EnvironmentAnswer.Cancel) return false;

            settings.SetEnvironmentType(url, name, answer == EnvironmentAnswer.DevOrTest);
            settings.Save();
            UpdateBadge();
            UpdateGuidance();

            if (answer == EnvironmentAnswer.Production)
            {
                ShowProductionRefusal(name);
                return false;
            }

            return true;
        }

        private readonly HashSet<Guid> checkedFlows = new HashSet<Guid>();
        private readonly Dictionary<Guid, ListViewItem> flowRows = new Dictionary<Guid, ListViewItem>();
        private List<CloudFlow> orderedFlows;
        private bool renderingFlows;
        private int hiddenChecks;

        private void UpdateCheckCount()
        {
            if (reviewSubline == null) return;
            reviewSubline.Text = checkedFlows.Count == 0 ? reviewSummary
                : $"{reviewSummary} · {checkedFlows.Count} checked ({hiddenChecks} hidden)";
        }

        private void FillList() => RenderFlows(true);

        private ListViewItem FlowItem(CloudFlow flow)
        {
            var item = new ListViewItem(flow.Name ?? flow.Id.ToString()) { Tag = flow, UseItemStyleForSubItems = true };
            item.SubItems.Add(flow.IsOn ? "On" : "Off");
            item.SubItems.Add(flow.IsManaged ? "Managed" : string.Empty);
            item.SubItems.Add(flow.StateText);
            item.SubItems.Add(links != null && flow.LocalPath != null ? GetRelativePath(flow.LocalPath) : string.Empty);
            item.ToolTipText = flow.LocalCheck != null && !flow.LocalCheck.IsValid ? flow.LocalCheck.ToString() : flow.LocalPath;

            switch (flow.State)
            {
                case LocalState.Changed:
                    item.ForeColor = Theme.RowReady;
                    break;

                case LocalState.Invalid:
                    item.ForeColor = Theme.RowConflict;
                    break;

                case LocalState.NotOnDisk:
                    item.ForeColor = Look.Muted;
                    break;
            }
            item.Checked = checkedFlows.Contains(flow.Id);
            return item;
        }

        private void RenderFlows(bool dataChanged)
        {
            if (dataChanged)
            {
                checkedFlows.IntersectWith(flows.Select(f => f.Id));
                orderedFlows = null;
                flowRows.Clear();
            }

            if (orderedFlows == null) orderedFlows = Sort(flows).ToList();
            var selected = new HashSet<Guid>(SelectedFlows.Select(f => f.Id));
            var top = lv.IsHandleCreated ? (lv.TopItem?.Tag as CloudFlow)?.Id : null;
            hiddenChecks = checkedFlows.Count;

            var search = txtSearch.Text.Trim();
            renderingFlows = true;
            lv.BeginUpdate();
            try
            {
                var visible = orderedFlows.Where(MatchesFlowBucket)
                    .Where(f => search.Length == 0 || (f.Name ?? string.Empty).IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0)
                    .ToList();
                if (flows.Count >= XrmTools.UI.ModelListView.Threshold)
                {
                    flowRows.Clear();
                    lv.SetRows(visible.Count, i => FlowItem(visible[i]), i => visible[i].Name);
                    for (var i = 0; i < visible.Count; i++)
                    {
                        var id = visible[i].Id;
                        if (checkedFlows.Contains(id)) hiddenChecks--;
                        if (selected.Contains(id)) lv.SelectedIndices.Add(i);
                        if (id == top) lv.TopItem = lv.Items[i];
                    }
                }
                else
                {
                    lv.UseNativeRows();
                    lv.Items.Clear();
                    foreach (var flow in visible)
                    {
                        if (!flowRows.TryGetValue(flow.Id, out var item))
                            flowRows[flow.Id] = item = FlowItem(flow);
                        item.Checked = checkedFlows.Contains(flow.Id);
                        if (item.Checked) hiddenChecks--;
                        lv.Items.Add(item);
                        item.Selected = selected.Contains(flow.Id);
                    }
                }
            }
            finally
            {
                lv.EndUpdate();
                renderingFlows = false;
            }
            if (top.HasValue && flowRows.TryGetValue(top.Value, out var first) && first.ListView == lv)
                lv.TopItem = first;
            UpdateCheckCount();
            lv.ShowItemToolTips = true;

            if (dataChanged) watcher.SetFiles(flows.Where(f => f.LocalPath != null).Select(f => f.LocalPath));
            UpdateButtons();
            if (step == StepReview) RefreshReviewPage();
            UpdateGuidance();
            ArrangeDocking();
        }

        private void RecolorList()
        {
            if (lv == null) return;
            if (lv.VirtualMode) lv.ResetCache();
            foreach (var item in flowRows.Values)
            {
                if (!(item.Tag is CloudFlow flow)) continue;
                switch (flow.State)
                {
                    case LocalState.Changed:
                        item.ForeColor = Theme.RowReady;
                        break;
                    case LocalState.Invalid:
                        item.ForeColor = Theme.RowConflict;
                        break;
                    case LocalState.NotOnDisk:
                        item.ForeColor = Look.Muted;
                        break;
                    default:
                        item.ForeColor = Look.Ink;
                        break;
                }
            }
        }

        /// <summary>
        /// Sorts on a clicked column (Flow, On / Off, Managed); a second click reverses the order
        /// </summary>
        public void SortBy(int column)
        {
            if (column >= ColumnNames.Length) return;
            sortDescending = column == sortColumn && !sortDescending;
            sortColumn = column;
            for (var i = 0; i < ColumnNames.Length; i++)
            {
                lv.Columns[i].Text = i == sortColumn ? $"{ColumnNames[i]} {(sortDescending ? "▼" : "▲")}" : ColumnNames[i];
            }

            orderedFlows = null;
            RenderFlows(false);
        }

        /// <summary>
        /// The flows in the order of the clicked column, then by name
        /// </summary>
        public IEnumerable<CloudFlow> Sort(IEnumerable<CloudFlow> list)
        {
            var byName = StringComparer.OrdinalIgnoreCase;
            switch (sortColumn)
            {
                case 1:
                    // On first, then off
                    var byState = sortDescending ? list.OrderBy(f => f.IsOn) : list.OrderByDescending(f => f.IsOn);
                    return byState.ThenBy(f => f.Name, byName);

                case 2:
                    // Managed first, then unmanaged
                    var byManaged = sortDescending ? list.OrderBy(f => f.IsManaged) : list.OrderByDescending(f => f.IsManaged);
                    return byManaged.ThenBy(f => f.Name, byName);

                default:
                    return sortDescending ? list.OrderByDescending(f => f.Name, byName) : list.OrderBy(f => f.Name, byName);
            }
        }

        /// <summary>
        /// Names of the flows in the order shown, for the tests
        /// </summary>
        public List<string> ShownNames => Enumerable.Range(0, lv.Items.Count).Select(i => lv.Items[i].Text).ToList();

        private void ForgetEnvironmentAnswers()
        {
            var remembered = settings.EnvironmentTypes.Select(t => t.ToString()).ToList();
            if (!EnvironmentPrompt.ConfirmForget(this, remembered)) return;

            settings.EnvironmentTypes.Clear();
            settings.Save();
            UpdateBadge();
            UpdateGuidance();
        }

        private string GetRelativePath(string path)
        {
            var folder = links.Folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) ? path.Substring(folder.Length) : path;
        }

        private List<CloudFlow> GetTicked()
        {
            return flows.Where(f => checkedFlows.Contains(f.Id)).ToList();
        }

        private List<CloudFlow> GetTickedOrAll()
        {
            var ticked = GetTicked();
            return ticked.Count > 0 ? ticked : flows.ToList();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            switch (keyData)
            {
                case Keys.F1:
                    ShowHelp();
                    return true;

                case Keys.F5:
                    if (step == StepReview && tabs.SelectedTab == tabRuns) ExecuteMethod(LoadRuns);
                    else ExecuteMethod(Reload);
                    return true;

                case Keys.Control | Keys.F:
                    if (step != StepReview && flows.Count > 0) GoTo(StepReview);
                    tabs.SelectedTab = tabFlows;
                    txtSearch.Focus();
                    return true;
            }

            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void ChangeBuildCommand()
        {
            var command = InputDialog.Ask(this, "Build command",
                "Command run in the build folder before each push, for example: python flows/build-all.py or npm run build",
                "Leave empty for none. A buildCommand in flows.links.json wins over this setting.",
                settings.BuildCommand ?? string.Empty);
            if (command == null) return;

            settings.BuildCommand = string.IsNullOrWhiteSpace(command) ? null : command.Trim();
            settings.Save();
        }

        private void ChangeBuildFolder()
        {
            using (var dialog = new FolderBrowserDialog
            {
                Description = @"Folder the build command runs in (usually the root of your repo). Cancel to use the flows folder.",
                SelectedPath = settings.BuildFolder ?? links?.Folder ?? string.Empty
            })
            {
                settings.BuildFolder = dialog.ShowDialog(this) == DialogResult.OK ? dialog.SelectedPath : null;
                settings.Save();
            }
        }

        private void ChangeCompareTool()
        {
            using (var dialog = new OpenFileDialog
            {
                Title = @"Compare tool (WinMerge, Beyond Compare, VS Code...). Cancel to remove it.",
                Filter = @"Programs (*.exe)|*.exe|All files (*.*)|*.*",
                FileName = settings.CompareToolPath ?? string.Empty
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    settings.CompareToolPath = null;
                    settings.Save();
                    return;
                }

                settings.CompareToolPath = dialog.FileName;
            }

            var args = InputDialog.Ask(this, "Compare tool arguments",
                "Arguments given before the two files, for example --diff for VS Code (Code.exe)",
                "Leave empty for none.",
                settings.CompareToolArgs ?? string.Empty);
            if (args == null) return;

            settings.CompareToolArgs = string.IsNullOrWhiteSpace(args) ? null : args.Trim();
            settings.Save();
        }

        /// <summary>
        /// A build command from the repo runs only after the user allows it, and again whenever it changes
        /// </summary>
        /// <param name="what">What the build stops when refused, for example "pushed" or "created"</param>
        private bool ConfirmBuildCommandFromLinksFile(string command, string what)
        {
            var key = $"{Path.GetFullPath(links.LinksFilePath)}|{command}";
            if (settings.AllowedBuildCommands.Contains(key)) return true;

            var message = $"{links.LinksFilePath} asks to run this command on your computer before each push:\n\n{command}\n\n"
                          + "Allow it only if you trust the repo and know what this command does. You'll be asked again if it changes.\n\n"
                          + "Run it now and before the next pushes?";
            if (MessageBox.Show(this, message, @"Build command from the repo", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                MessageBox.Show(this, $"Nothing was {what}. Remove buildCommand from the links file, or allow it, to {(what == "pushed" ? "push" : "create")}.",
                    what == "pushed" ? @"Push changes" : @"Create new flows", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }

            settings.AllowedBuildCommands.RemoveAll(k => k.StartsWith(Path.GetFullPath(links.LinksFilePath) + "|", StringComparison.OrdinalIgnoreCase));
            settings.AllowedBuildCommands.Add(key);
            settings.Save();
            return true;
        }

        private void FillRecentMenu()
        {
            miRecent.DropDownItems.Clear();
            var recent = settings.GetRecentSolutions(ConnectionDetail?.WebApplicationUrl);
            foreach (var r in recent)
            {
                var solution = r.ToSolution();
                var item = miRecent.DropDownItems.Add($"{r.Name} ({r.UniqueName})", null, (s, e) => ExecuteMethod(() => LoadFlows(solution)));
                item.ToolTipText = "Load the cloud flows of this solution";
            }

            if (recent.Count == 0)
            {
                var none = miRecent.DropDownItems.Add("(none yet)");
                none.Enabled = false;
                none.ToolTipText = "Solutions you load appear here";
            }
        }

        /// <summary>
        /// The build command and its folder, and whether it comes from the links file of the repo
        /// </summary>
        private Tuple<string, string, bool> GetBuildCommand()
        {
            if (!string.IsNullOrWhiteSpace(links?.BuildCommand))
            {
                return Tuple.Create(links.BuildCommand, links.Folder, true);
            }

            if (string.IsNullOrWhiteSpace(settings.BuildCommand)) return null;
            return Tuple.Create(settings.BuildCommand, !string.IsNullOrWhiteSpace(settings.BuildFolder) ? settings.BuildFolder : links?.Folder, false);
        }

        /// <summary>
        /// What is watched and the last change seen, to find out why a save wasn't picked up
        /// </summary>
        public string GetWatchDetails()
        {
            if (links == null) return "No flows folder yet: nothing is watched.";

            var text = new StringBuilder();
            text.AppendLine($"Flows folder: {links.Folder}");
            text.AppendLine($"Watching {watcher.WatchedFiles.Count} linked file(s) in {watcher.WatchedFolders.Count} folder(s):");
            foreach (var folder in watcher.WatchedFolders.Take(10)) text.AppendLine("  " + folder);
            text.AppendLine();
            if (watcher.LastEventTime.HasValue)
            {
                text.AppendLine($"Last change seen: {watcher.LastEventTime:HH:mm:ss} {watcher.LastEventPath}");
                text.AppendLine(watcher.LastEventMatched ? "It is a linked file: it was read again." : "It isn't a linked file, so it was ignored.");
            }
            else
            {
                text.AppendLine("No change seen yet in these folders.");
            }

            text.AppendLine();
            text.AppendLine("If a save isn't picked up, Refresh from disk always reads every file again.");
            return text.ToString();
        }

        /// <summary>Shows what is watched, in the details dialog</summary>
        private void ShowWatchDetails()
        {
            DetailsDialog.Show(this, "Watching files", GetWatchDetails());
        }

        private void OpenInPowerAutomate(CloudFlow flow)
        {
            if (flow == null) return;
            var url = PowerAutomateLinks.FlowUrl(ConnectionDetail?.EnvironmentId, flow.UniqueId);
            if (url == null)
            {
                MessageBox.Show(this, @"XrmToolBox doesn't know the Power Platform environment id of this connection, so the flow can't be opened directly. Find it in make.powerautomate.com > Solutions.",
                    @"Open in Power Automate", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            using (Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }))
            {
            }
        }

        /// <summary>
        /// Turns flows on or off, one after the other. Failures don't stop the others and are shown
        /// at the end with their error codes, ready to copy
        /// </summary>
        private void SetFlowsState(List<CloudFlow> list, bool on)
        {
            var word = on ? "on" : "off";
            var toChange = list.Where(f => f.IsOn != on).ToList();
            if (toChange.Count == 0)
            {
                MessageBox.Show(this, list.Count == 0
                        ? $"Tick the flows to turn {word} first (or select them and right-click)."
                        : $"The flows chosen are already {word}.",
                    $@"Turn {word}", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (!ConfirmEnvironment(ConnectionDetail)) return;
            if (toChange.Count > 1)
            {
                var names = string.Join("\n", toChange.Take(15).Select(f => "- " + f.Name)) + (toChange.Count > 15 ? $"\n... and {toChange.Count - 15} more" : string.Empty);
                if (MessageBox.Show(this, $"Turn {word} these {toChange.Count} flows?\n\n{names}", $@"Turn {word}",
                        MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            }

            WorkAsync(new WorkAsyncInfo
            {
                Message = $"{(on ? "Turning on" : "Turning off")} {toChange.Count} flow(s)...",
                Work = (w, e) => e.Result = new FlowService(Service).SetStates(toChange, on, m => w.ReportProgress(0, m)),
                ProgressChanged = e => SetWorkingMessage(e.UserState as string),
                PostWorkCallBack = e =>
                {
                    if (e.Error != null)
                    {
                        ShowError($"The flows couldn't be turned {word}", e.Error);
                        return;
                    }

                    var results = (List<StateResult>)e.Result;
                    foreach (var result in results.Where(r => r.Changed))
                    {
                        var flow = flows.FirstOrDefault(f => f.Id == result.FlowId);
                        if (flow != null) flow.IsOn = on;
                    }

                    FillList();
                    var failed = results.Where(r => r.Error != null).ToList();
                    foreach (var r in failed) LogError($"{r.Name} couldn't be turned {word}: {r.Error}");
                    if (failed.Count == 0)
                    {
                        SetStatus(results.Count == 1 ? $"{results[0].Name} is {word}." : $"Turned {word} {results.Count(r => r.Changed)} flow(s) at {DateTime.Now:HH:mm:ss}.");
                        return;
                    }

                    SetStatus($"Turned {word} {results.Count(r => r.Changed)} of {results.Count} flow(s); {failed.Count} failed.");
                    var shortMessage = failed.Count == 1 && results.Count == 1
                        ? $"{failed[0].Name} couldn't be turned {word}."
                        : $"{failed.Count} of {results.Count} flow(s) couldn't be turned {word}.";
                    notice.ShowWithDetails(Severity.Danger, $"Turn {word} failed: {shortMessage}", $"Turn {word}", ErrorReport.ForStates(results, EnvironmentText()));
                    var unboundFailures = on
                        ? failed.Where(f => (f.Message ?? string.Empty).IndexOf("is not bound to a connection", StringComparison.OrdinalIgnoreCase) >= 0).ToList()
                        : new List<StateResult>();
                    if (unboundFailures.Count > 0)
                    {
                        var affectedFlows = unboundFailures
                            .Select(f => toChange.FirstOrDefault(c => c.Id == f.FlowId))
                            .Where(c => c != null)
                            .ToList();
                        var stepText = unboundFailures.Count == 1
                            ? unboundFailures[0].Message
                            : $"{unboundFailures.Count} flow(s) cannot be turned on because of unbound connection references.";
                        notice.Show(Severity.Warn, stepText, "Configure connection reference...", () => ExecuteMethod(() => ShowFlowConnectionReferences(affectedFlows)));
                    }

                    ArrangeDocking();
                }
            });
        }

        /// <summary>
        /// Name and address of the connection, for the error texts
        /// </summary>
        private string EnvironmentText()
        {
            var name = ConnectionDetail?.ConnectionName ?? ConnectionDetail?.OrganizationFriendlyName;
            var url = ConnectionDetail?.WebApplicationUrl;
            return string.Join(" ", new[] { name, string.IsNullOrEmpty(url) ? null : $"({url})" }.Where(p => !string.IsNullOrEmpty(p)));
        }

        /// <summary>
        /// Shows the notice bar at the top of the list, for changes the user didn't trigger directly
        /// </summary>
        private void ShowNotice(string text)
        {
            notice.Show(Severity.Warn, text);
            ArrangeDocking();
        }

        /// <summary>
        /// Text of the notice bar, for the tests
        /// </summary>
        public string NoticeText => notice.CurrentText;

        /// <summary>
        /// True while the start/load step is shown before flows are loaded, for the tests
        /// </summary>
        public bool StartPageShown => step == StepLoad && flows.Count == 0;

        /// <summary>
        /// Links a flow to a file you already have in the folder (a flow.json of your repo, for
        /// example). The file is then the local version of the flow: nothing is written to it
        /// </summary>
        private void LinkToExistingFile(CloudFlow flow)
        {
            if (flow == null) return;
            if (links == null)
            {
                ChooseFolder();
                if (links == null) return;
            }

            string path;
            using (var dialog = new OpenFileDialog
            {
                Title = $@"File holding the flow {flow.Name}",
                Filter = @"JSON files (*.json)|*.json|All files (*.*)|*.*",
                InitialDirectory = flow.LocalPath != null ? Path.GetDirectoryName(flow.LocalPath) : links.Folder,
                CheckFileExists = true
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                path = dialog.FileName;
            }

            if (!PathSafety.IsInside(path, links.Folder))
            {
                MessageBox.Show(this, $"Pick a file inside the flows folder:\n{links.Folder}\n\nLinks are stored relative to that folder so the team can share them. "
                                      + "To use another folder, click Folder... first.", @"Link to an existing file", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var check = FlowJson.Check(File.ReadAllText(path));
            if (!check.IsValid && MessageBox.Show(this, $"This file doesn't look like a flow definition:\n\n{check}\n\nLink it anyway?",
                    @"Link to an existing file", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

            var previous = flow.LocalPath;
            if (!links.SetPath(flow.Id, flow.Name, path))
            {
                MessageBox.Show(this, $@"{Path.GetFileName(path)} can't hold a flow.", @"Link to an existing file", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            SaveLinks();
            ReadLocalFiles(flows);
            FillList();
            SetStatus($"{flow.Name} is now linked to {GetRelativePath(path)}: {flow.StateText.ToLowerInvariant()}.");
            if (previous != null && !string.Equals(previous, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase) && File.Exists(previous))
            {
                MessageBox.Show(this, $"The file it was linked to before is kept:\n{previous}\n\nDelete it if you don't need it.",
                    @"Link to an existing file", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        /// <summary>
        /// Before writing new files, offers the files of the folder that already hold these flows.
        /// Returns false when the user cancels
        /// </summary>
        private bool OfferExistingFiles(List<CloudFlow> list)
        {
            List<FileMatch> matches;
            try
            {
                matches = FlowFileMatcher.Find(list, links);
            }
            catch (Exception)
            {
                // Folder not readable: just write the files
                return true;
            }

            if (matches.Count == 0) return true;

            var lines = string.Join("\n", matches.Take(15).Select(m => $"- {m.Flow.Name}  ->  {GetRelativePath(m.Path)}{(m.Same ? "" : " (edited)")}"))
                        + (matches.Count > 15 ? "\n..." : string.Empty);
            var answer = MessageBox.Show(this, $"These flows seem to be in files you already have:\n\n{lines}\n\n"
                                               + "Yes: link them to those files (nothing is written to them).\nNo: write new copies from the organization instead.",
                @"Save to folder", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (answer == DialogResult.Cancel) return false;
            if (answer == DialogResult.No) return true;

            foreach (var match in matches)
            {
                links.SetPath(match.Flow.Id, match.Flow.Name, match.Path);
            }

            SaveLinks();
            ReadLocalFiles(list);
            return true;
        }

        private void SaveLinks()
        {
            try
            {
                links.Save();
            }
            catch (Exception error)
            {
                MessageBox.Show(this, $@"{FlowLinks.FileName} couldn't be saved: {error.Message}", @"Flows folder", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void Unlink(CloudFlow flow)
        {
            if (flow?.LocalPath == null || links == null) return;

            links.Remove(flow.Id);
            SaveLinks();
            ReadLocalFiles(flows);
            FillList();
            SetStatus($"{flow.Name} is no longer linked. Its file was kept.");
        }

        private void LoadFlows(FlowSolution solution)
        {
            loading = true;
            SetBusy(true, solution == null ? "Reading cloud flows..." : $"Reading flows of {solution.Name}...");
            WorkAsync(new WorkAsyncInfo
            {
                Message = solution == null ? "Reading the cloud flows..." : $"Reading the cloud flows of {solution.Name}...",
                Work = (w, e) => e.Result = new FlowService(Service).GetFlows(solution?.Id),
                PostWorkCallBack = e =>
                {
                    loading = false;
                    SetBusy(false);
                    if (e.Error != null)
                    {
                        FillList();
                        ShowError("The flows couldn't be read", e.Error);
                        return;
                    }

                    flows = (List<CloudFlow>)e.Result;
                    if (solution != null && ConnectionDetail != null)
                    {
                        settings.AddRecentSolution(ConnectionDetail.WebApplicationUrl, solution);
                        settings.Save();
                    }

                    loadedSolution = solution;
                    loadedAll = solution == null;
                    ReadLocalFiles(flows);
                    FillList();
                    runsPanel.Clear();
                    if (tabs.SelectedTab == tabRuns && flows.Count > 0) LoadRuns();

                    var source = solution == null ? "the organization" : solution.Name;
                    SetStatus(flows.Count == 0
                        ? $"No cloud flows in {source}."
                        : $"{flows.Count} cloud flow(s) in {source}." + (links == null ? " Pick a folder, then Save to folder." : string.Empty));
                    if (flows.Count > 0) GoTo(StepReview);
                    else RefreshCurrentPage();
                }
            });
        }

        private void OnFilesChanged(List<string> files)
        {
            var changed = flows.Where(f => f.LocalPath != null && files.Contains(f.LocalPath, StringComparer.OrdinalIgnoreCase)).ToList();
            if (changed.Count == 0) return;

            ReadLocalFiles(changed);
            FillList();
            var names = string.Join(", ", changed.Select(f => f.Name));
            SetStatus($"Read again at {DateTime.Now:HH:mm:ss}: {names}");
            var invalid = changed.Count(f => f.State == LocalState.Invalid);
            ShowNotice($"Saved file(s) read again at {DateTime.Now:HH:mm:ss}: {names}."
                       + (invalid > 0 ? $" {invalid} with errors: hover the flow to see them." : string.Empty));
        }

        /// <summary>Opens a file in the editor of the settings, through the shell so that commands like code work</summary>
        private void OpenInEditor(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                MessageBox.Show(this, $@"The file was not found: {path}", @"Open in your editor", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var command = settings.EditorCommand?.Trim();
            // cmd.exe expands %...% even between quotes: such a file name goes to Notepad instead
            if (!string.IsNullOrEmpty(command) && path.IndexOfAny(new[] { '%', '"' }) < 0)
            {
                try
                {
                    using (Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c {command} \"{path}\"")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        WorkingDirectory = Path.GetDirectoryName(path)
                    }))
                    {
                    }
                    return;
                }
                catch (Exception)
                {
                    // Not found: Notepad below
                }
            }

            try
            {
                using (Process.Start(new ProcessStartInfo("notepad.exe") { Arguments = $"\"{path}\"", UseShellExecute = false }))
                {
                }
            }
            catch (Exception error)
            {
                MessageBox.Show(this, $@"The file couldn't be opened: {error.Message}", @"Open in your editor", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        /// <summary>
        /// Pushes the changed flow files, after the build command
        /// </summary>
        private void PushChanges()
        {
            BuildThen("pushed", PushChangesAfterBuild);
        }

        /// <summary>
        /// Runs the build command first, when there is one: the files sent are the ones it produced. Then calls next.
        /// A failed build stops here, and its dialog says what was not done
        /// </summary>
        /// <param name="what">What the build failure stopped, for example "pushed"</param>
        /// <param name="next">What to do once the build succeeded, or when there is none</param>
        private void BuildThen(string what, Action next)
        {
            var build = GetBuildCommand();
            if (build == null)
            {
                next();
                return;
            }

            if (build.Item3 && !ConfirmBuildCommandFromLinksFile(build.Item1, what)) return;

            WorkAsync(new WorkAsyncInfo
            {
                Message = $"Building: {build.Item1}",
                Work = (w, e) => e.Result = BuildRunner.Run(build.Item1, build.Item2, line => w.ReportProgress(0, line)),
                ProgressChanged = e => SetWorkingMessage($"Building: {build.Item1}\n{e.UserState}"),
                PostWorkCallBack = e =>
                {
                    if (e.Error != null)
                    {
                        ShowError("The build couldn't run", e.Error);
                        return;
                    }

                    var result = (BuildResult)e.Result;
                    if (!result.Succeeded)
                    {
                        var why = result.TimedOut ? $"stopped after {BuildRunner.Timeout.TotalMinutes:0} minutes" : $"exit code {result.ExitCode}";
                        using (var dialog = new TextOutputDialog("Build failed", $"The build failed ({why}), so nothing was {what}.\n{result.Command}  (in {result.Folder})", result.Output))
                        {
                            dialog.ShowDialog(this);
                        }
                        return;
                    }

                    SetStatus($"Build succeeded: {result.Command}");
                    next();
                }
            });
        }

        /// <summary>
        /// Reads the changed files, checks them, reads the same flows from the organization, then
        /// shows the push window
        /// </summary>
        private void PushChangesAfterBuild()
        {
            ReadLocalFiles(flows);
            FillList();

            var changed = flows.Where(f => f.State == LocalState.Changed || f.State == LocalState.Invalid).ToList();
            if (changed.Count == 0)
            {
                MessageBox.Show(this, links == null
                        ? "Pick the flows folder and save the flows to it first, then edit the files."
                        : "No flow file differs from the organization.",
                    @"Push changes", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (!ConfirmEnvironment(ConnectionDetail)) return;

            WorkAsync(new WorkAsyncInfo
            {
                Message = "Checking the flows on the organization...",
                Work = (w, e) =>
                {
                    var service = new FlowService(Service);
                    e.Result = changed.Select(f => new PushCandidate
                    {
                        Flow = f,
                        Server = service.Get(f.Id),
                        Check = FlowJson.Check(f.LocalContent)
                    }).ToList();
                },
                PostWorkCallBack = e =>
                {
                    if (e.Error != null)
                    {
                        ShowError("The flows couldn't be read from the organization", e.Error);
                        return;
                    }

                    var candidates = (List<PushCandidate>)e.Result;
                    List<PushCandidate> selected;
                    var name = ConnectionDetail?.ConnectionName ?? ConnectionDetail?.OrganizationFriendlyName;
                    using (var dialog = new PushDialog(candidates, name, ConnectionDetail?.WebApplicationUrl, settings))
                    {
                        if (dialog.ShowDialog(this) != DialogResult.OK) return;
                        selected = dialog.Selected;
                    }

                    if (selected.Count > 0) Push(selected);
                }
            });
        }

        /// <summary>
        /// Creates, in the loaded solution, the flows of the links file that aren't in the organization yet.
        /// Builds first, like a push
        /// </summary>
        private void CreateNewFlows()
        {
            if (links == null || loadedSolution == null)
            {
                MessageBox.Show(this, @"Load the flows of a solution and pick the flows folder first: new flows are created in the loaded solution, from the files of flows.links.json.",
                    @"Create new flows", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            BuildThen("created", CreateNewFlowsAfterBuild);
        }

        /// <summary>
        /// Reads the links file again, finds the links whose flow isn't in the loaded solution, checks their
        /// files against the organization, then shows the create window
        /// </summary>
        private void CreateNewFlowsAfterBuild()
        {
            try
            {
                links = FlowLinks.Load(links.Folder);
            }
            catch (Exception error)
            {
                ShowError("The links file couldn't be read", error);
                return;
            }

            var inSolution = new HashSet<Guid>(flows.Select(f => f.Id));
            var candidates = links.Links.Where(l => !inSolution.Contains(l.Id)).ToList();
            if (candidates.Count == 0)
            {
                MessageBox.Show(this, $"Every flow of flows.links.json is already in {loadedSolution.Name}.", @"Create new flows", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (!ConfirmEnvironment(ConnectionDetail)) return;

            var current = links;
            var solution = loadedSolution;
            WorkAsync(new WorkAsyncInfo
            {
                Message = "Checking the new flows...",
                Work = (w, e) =>
                {
                    var creator = new FlowCreator(Service);
                    var checkedFlows = candidates.Select(link => CheckNewFlow(creator, current, link)).ToList();
                    e.Result = Tuple.Create(checkedFlows, new FlowService(Service).GetSolutions());
                },
                PostWorkCallBack = e =>
                {
                    if (e.Error != null)
                    {
                        ShowError("The new flows couldn't be checked", e.Error);
                        return;
                    }

                    var outcome = (Tuple<List<CreateCandidate>, List<FlowSolution>>)e.Result;
                    List<CreateCandidate> selected;
                    List<FlowSolution> extra;
                    bool configureReferences;
                    var name = ConnectionDetail?.ConnectionName ?? ConnectionDetail?.OrganizationFriendlyName;
                    using (var dialog = new CreateDialog(outcome.Item1, solution.Name, name, ConnectionDetail?.WebApplicationUrl, OtherSolutions(outcome.Item2)))
                    {
                        if (dialog.ShowDialog(this) != DialogResult.OK) return;
                        selected = dialog.Selected;
                        extra = dialog.ExtraSolutions;
                        configureReferences = dialog.ConfigureReferences;
                    }

                    if (selected.Count > 0) CreateFlows(selected, extra, configureReferences);
                }
            });
        }

        /// <summary>
        /// The solutions flows can be added to from the list or the create window: unmanaged, not system (Default, Active,
        /// Basic), and not the one loaded
        /// </summary>
        private List<FlowSolution> OtherSolutions(IEnumerable<FlowSolution> all)
        {
            return SolutionMembership.TargetsOf(all, loadedSolution?.Id);
        }

        /// <summary>
        /// Reads the file of a new flow and what the organization lacks for it. Runs off the UI thread
        /// </summary>
        private static CreateCandidate CheckNewFlow(FlowCreator creator, FlowLinks current, FlowLink link)
        {
            var path = current.GetPath(link.Id);
            var content = path != null && File.Exists(path) ? ReadFile(path) : null;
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
        /// Creates the ticked flows, each off, inside the loaded solution, then adds each created flow to the other
        /// solutions picked, then says what happened and reads the flows again
        /// </summary>
        /// <param name="selected">The flows to create</param>
        /// <param name="extra">The other solutions each created flow is also added to</param>
        /// <param name="configureReferences">True to open the Connection references dialog right after creation</param>
        private void CreateFlows(List<CreateCandidate> selected, List<FlowSolution> extra, bool configureReferences)
        {
            var solution = loadedSolution;
            var envName = ConnectionDetail?.ConnectionName ?? ConnectionDetail?.OrganizationFriendlyName;
            var folder = links?.Folder;
            WorkAsync(new WorkAsyncInfo
            {
                Message = "Creating...",
                Work = (w, e) =>
                {
                    var config = string.IsNullOrWhiteSpace(folder) ? null : ConnectionReferenceConfig.Load(folder, envName);
                    var creator = new FlowCreator(Service, config);
                    var membership = new SolutionMembership(Service);
                    var prerequisites = new List<string>();
                    var results = new List<CreateResult>();
                    foreach (var c in selected)
                    {
                        // A flow whose environment variables or connection references are missing gets them first
                        if (c.NeedsPrerequisites) prerequisites.AddRange(creator.CreatePrerequisites(c.Content, solution.UniqueName, m => w.ReportProgress(0, m)));
                        var result = creator.Create(c.Link.Id, c.Link.Name, c.Link.Description, c.Content, solution.UniqueName, m => w.ReportProgress(0, m));
                        results.Add(result);
                        if (!result.Created) continue;

                        foreach (var other in extra)
                        {
                            result.OtherSolutions.AddRange(membership.Add(c.Link.Id, c.Link.Name ?? c.Link.Id.ToString(), other.UniqueName, true, m => w.ReportProgress(0, m)));
                        }
                    }

                    var solutionRefs = configureReferences
                        ? new ConnectionReferenceService(Service).GetForSolution(solution.Id)
                        : null;
                    e.Result = Tuple.Create(prerequisites, results, solutionRefs);
                },
                ProgressChanged = e => SetWorkingMessage(e.UserState as string),
                PostWorkCallBack = e =>
                {
                    if (e.Error != null)
                    {
                        ShowError("The flows couldn't be created", e.Error);
                        return;
                    }

                    var outcome = (Tuple<List<string>, List<CreateResult>, List<ConnectionReferenceItem>>)e.Result;
                    ShowCreateResults(outcome.Item1, outcome.Item2);
                    if (outcome.Item3 != null)
                    {
                        OpenConnectionReferencesDialog(outcome.Item3, $"Connection references in {solution.Name}");
                    }

                    Reload();
                }
            });
        }

        /// <summary>
        /// Says what was created first (environment variables and connection references), then, for each flow,
        /// whether it was created or why it wasn't: one list
        /// </summary>
        /// <param name="prerequisites">One line per environment variable or connection reference handled</param>
        /// <param name="results">What happened to each flow</param>
        private void ShowCreateResults(List<string> prerequisites, List<CreateResult> results)
        {
            var lines = new List<string>(prerequisites);
            foreach (var r in results)
            {
                lines.Add($"{r.Name}: {r.Message}");
                lines.AddRange(r.OtherSolutions.Select(line => "    " + line));
            }

            var anyNotCreated = results.Any(r => !r.Created) || prerequisites.Any(p => p.Contains("couldn't be created"))
                                || results.Any(r => r.OtherSolutions.Any(IsProblem));
            MessageBox.Show(this, string.Join(Environment.NewLine, lines),
                @"Create new flows", MessageBoxButtons.OK, anyNotCreated ? MessageBoxIcon.Warning : MessageBoxIcon.Information);

            if (prerequisites.Any(p => p.Contains("pick its connection")))
            {
                notice.Show(Severity.Warn,
                    "One or more connection references were created without a connection.",
                    "Configure connection reference...",
                    () => ExecuteMethod(ShowSolutionConnectionReferences));
                ArrangeDocking();
            }
        }

        /// <summary>
        /// Adds the unmanaged flows to solutions the user picks, other than the one loaded. Membership only: nothing is copied
        /// </summary>
        private void AddToSolution(List<CloudFlow> list)
        {
            var toAdd = list.Where(f => !f.IsManaged).ToList();
            if (toAdd.Count == 0)
            {
                MessageBox.Show(this, @"Managed flows can't be added to solutions here: change them where they are developed.", @"Add to solution", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            WorkAsync(new WorkAsyncInfo
            {
                Message = "Reading the solutions...",
                Work = (w, e) => e.Result = new FlowService(Service).GetSolutions(),
                PostWorkCallBack = e =>
                {
                    if (e.Error != null)
                    {
                        ShowError("The solutions couldn't be read", e.Error);
                        return;
                    }

                    var targets = OtherSolutions((List<FlowSolution>)e.Result);
                    if (targets.Count == 0)
                    {
                        MessageBox.Show(this, @"There is no other unmanaged solution to add these flows to.", @"Add to solution", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }

                    List<FlowSolution> chosen;
                    bool withPrerequisites;
                    using (var dialog = new SolutionChoice(targets, @"Add to solution",
                        $"Add {toAdd.Count} flow(s) to the solutions ticked. Membership only: the flows are not copied, and each stays where it is.",
                        null, true))
                    {
                        if (dialog.ShowDialog(this) != DialogResult.OK) return;
                        chosen = dialog.Selected;
                        withPrerequisites = dialog.WithPrerequisites;
                    }

                    if (!ConfirmEnvironment(ConnectionDetail)) return;
                    AddFlowsToSolutions(toAdd, chosen, withPrerequisites);
                }
            });
        }

        /// <summary>
        /// Adds each flow to each solution, one after the other, then shows what happened
        /// </summary>
        private void AddFlowsToSolutions(List<CloudFlow> list, List<FlowSolution> solutions, bool withPrerequisites)
        {
            WorkAsync(new WorkAsyncInfo
            {
                Message = "Adding to solutions...",
                Work = (w, e) =>
                {
                    var membership = new SolutionMembership(Service);
                    var lines = new List<string>();
                    foreach (var flow in list)
                    {
                        foreach (var solution in solutions)
                        {
                            lines.AddRange(membership.Add(flow.Id, flow.Name, solution.UniqueName, withPrerequisites, m => w.ReportProgress(0, m)));
                        }
                    }

                    e.Result = lines;
                },
                ProgressChanged = e => SetWorkingMessage(e.UserState as string),
                PostWorkCallBack = e =>
                {
                    if (e.Error != null)
                    {
                        ShowError("The flows couldn't be added to the solutions", e.Error);
                        return;
                    }

                    SetStatus($"Added {list.Count} flow(s) to {solutions.Count} solution(s) at {DateTime.Now:HH:mm:ss}.");
                    ShowMembershipResults("Add to solution", (List<string>)e.Result);
                }
            });
        }

        /// <summary>
        /// Removes the unmanaged flows from the loaded solution. First it lists the other solutions each flow stays in,
        /// and the flows only in this one, which are refused. Nothing is deleted
        /// </summary>
        private void RemoveFromSolution(List<CloudFlow> list)
        {
            var solution = loadedSolution;
            var toRemove = list.Where(f => !f.IsManaged).ToList();
            if (solution == null || toRemove.Count == 0)
            {
                MessageBox.Show(this, @"Load a solution, then pick unmanaged flows: they are removed from the loaded solution.", @"Remove from this solution", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            WorkAsync(new WorkAsyncInfo
            {
                Message = "Reading the solutions of the flows...",
                Work = (w, e) =>
                {
                    var membership = new SolutionMembership(Service);
                    e.Result = toRemove.Select(f => Tuple.Create(f, membership.SolutionsOf(f.Id))).ToList();
                },
                PostWorkCallBack = e =>
                {
                    if (e.Error != null)
                    {
                        ShowError("The solutions of the flows couldn't be read", e.Error);
                        return;
                    }

                    var found = (List<Tuple<CloudFlow, List<FlowSolution>>>)e.Result;
                    var lines = found.Select(t => DescribeRemoval(t.Item1, t.Item2, solution)).ToList();
                    var message = $"Remove {toRemove.Count} flow(s) from {solution.Name}? The flows are not deleted: they only leave this solution.";
                    if (!ConfirmListDialog.Confirm(this, @"Remove from this solution", message, lines, $"Remove {toRemove.Count} flow(s)")) return;
                    if (!ConfirmEnvironment(ConnectionDetail)) return;
                    RemoveFlowsFromSolution(toRemove, solution);
                }
            });
        }

        /// <summary>
        /// One line of the removal confirmation: the other solutions the flow stays in, or that it is only in this one
        /// </summary>
        private static string DescribeRemoval(CloudFlow flow, List<FlowSolution> solutions, FlowSolution from)
        {
            var others = solutions.Where(s => !string.Equals(s.UniqueName, from.UniqueName, StringComparison.OrdinalIgnoreCase))
                .Select(s => s.UniqueName).ToList();
            return others.Count == 0
                ? $"{flow.Name}: only in {from.UniqueName}. Refused: removing it would leave it outside every solution."
                : $"{flow.Name}: stays in {string.Join(", ", others)}.";
        }

        /// <summary>
        /// Removes each flow from the solution, one after the other, then shows what happened and reads the flows again
        /// </summary>
        private void RemoveFlowsFromSolution(List<CloudFlow> list, FlowSolution solution)
        {
            WorkAsync(new WorkAsyncInfo
            {
                Message = $"Removing from {solution.Name}...",
                Work = (w, e) =>
                {
                    var membership = new SolutionMembership(Service);
                    e.Result = list.Select(f => membership.Remove(f.Id, f.Name, solution.UniqueName)).ToList();
                },
                PostWorkCallBack = e =>
                {
                    if (e.Error != null)
                    {
                        ShowError("The flows couldn't be removed", e.Error);
                        return;
                    }

                    ShowMembershipResults("Remove from this solution", (List<string>)e.Result);
                    Reload();
                }
            });
        }

        /// <summary>
        /// Shows what happened when adding or removing membership, one line per flow and solution. A warning icon when a line says something wasn't done
        /// </summary>
        private void ShowMembershipResults(string title, List<string> lines)
        {
            var anyProblem = lines.Any(IsProblem);
            MessageBox.Show(this, string.Join(Environment.NewLine, lines), title, MessageBoxButtons.OK,
                anyProblem ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        }

        /// <summary>
        /// True for a result line that says something was not done
        /// </summary>
        private static bool IsProblem(string line)
        {
            return line.Contains("couldn't") || line.Contains("doesn't exist") || line.Contains("isn't in");
        }

        private void Push(List<PushCandidate> selected)
        {
            WorkAsync(new WorkAsyncInfo
            {
                Message = "Pushing...",
                Work = (w, e) =>
                {
                    var service = new FlowService(Service);
                    e.Result = selected.Select(c => service.Push(c.Flow.Id, c.Flow.LocalContent, m => w.ReportProgress(0, m))).ToList();
                },
                ProgressChanged = e => SetWorkingMessage(e.UserState as string),
                PostWorkCallBack = e =>
                {
                    if (e.Error != null)
                    {
                        ShowError("The push failed", e.Error);
                        return;
                    }

                    var results = (List<PushResult>)e.Result;
                    foreach (var result in results)
                    {
                        var flow = flows.FirstOrDefault(f => f.Id == result.FlowId);
                        if (flow == null) continue;
                        if (result.Updated) flow.OrganizationContent = result.PushedContent;
                        if (result.LeftOff) flow.IsOn = false;
                        else if (result.Updated) flow.IsOn = result.WasOn;
                    }

                    ReadLocalFiles(flows);
                    FillList();
                    ShowPushResults(results);
                }
            });
        }

        /// <summary>
        /// Reads the local file of each flow and checks the ones that differ from the organization
        /// </summary>
        private void ReadLocalFiles(IEnumerable<CloudFlow> list)
        {
            foreach (var flow in list)
            {
                flow.LocalPath = links?.GetPath(flow.Id);
                flow.LocalContent = null;
                flow.LocalCheck = null;
                if (flow.LocalPath == null || !File.Exists(flow.LocalPath)) continue;

                try
                {
                    flow.LocalContent = ReadFile(flow.LocalPath);
                }
                catch (Exception)
                {
                    // Unreadable: shown as not saved, Refresh from disk tries again
                    continue;
                }

                if (!FlowJson.AreSame(flow.LocalContent, flow.OrganizationContent))
                {
                    flow.LocalCheck = FlowJson.Check(flow.LocalContent);
                }
            }
        }

        private void RefreshFromDisk()
        {
            ReadLocalFiles(flows);
            FillList();
            var changed = flows.Count(f => f.State == LocalState.Changed || f.State == LocalState.Invalid);
            SetStatus($"Read every file again at {DateTime.Now:HH:mm:ss}: {changed} changed flow(s).");
        }

        private void Reload()
        {
            if (loadedSolution != null) LoadFlows(loadedSolution);
            else if (loadedAll) LoadFlows(null);
            else ChooseSolution();
        }

        /// <summary>
        /// Writes flows to the folder as indented JSON. Files with changes not pushed are overwritten
        /// only after asking
        /// </summary>
        private void SaveToFolder(List<CloudFlow> list)
        {
            if (list.Count == 0) return;
            if (links == null)
            {
                ChooseFolder();
                if (links == null) return;
            }

            if (!OfferExistingFiles(list)) return;

            ReadLocalFiles(list);
            var withChanges = list.Where(f => f.State == LocalState.Changed || f.State == LocalState.Invalid).ToList();
            var toWrite = list.ToList();
            if (withChanges.Count > 0)
            {
                var names = string.Join("\n", withChanges.Take(10).Select(f => "- " + f.Name)) + (withChanges.Count > 10 ? "\n..." : string.Empty);
                var answer = MessageBox.Show(this, $"These files have changes that aren't pushed:\n\n{names}\n\n"
                                                   + "Yes: replace them with the organization version (your changes are lost).\nNo: keep them, save the other flows.",
                    @"Save to folder", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (answer == DialogResult.Cancel) return;
                if (answer == DialogResult.No) toWrite = toWrite.Except(withChanges).ToList();
            }

            var errors = new StringBuilder();
            var written = 0;
            foreach (var flow in toWrite)
            {
                // Already holds the same definition: left as is, so your own formatting stays
                if (flow.State == LocalState.Same) continue;

                if (string.IsNullOrEmpty(flow.OrganizationContent))
                {
                    errors.AppendLine($"{flow.Name}: no definition on the organization.");
                    continue;
                }

                var path = links.GetOrAddPath(flow.Id, flow.Name);
                if (path == null)
                {
                    errors.AppendLine($"{flow.Name}: its path in {FlowLinks.FileName} points outside the folder.");
                    continue;
                }

                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllText(path, FlowJson.Format(flow.OrganizationContent), new UTF8Encoding(false));
                    written++;
                }
                catch (Exception error)
                {
                    errors.AppendLine($"{flow.Name}: {error.Message}");
                }
            }

            try
            {
                links.Save();
            }
            catch (Exception error)
            {
                errors.AppendLine($"{FlowLinks.FileName}: {error.Message}");
            }

            ReadLocalFiles(flows);
            FillList();
            SetStatus($"Saved {written} flow(s) to {links.Folder}.");
            if (errors.Length > 0)
            {
                using (var dialog = new TextOutputDialog("Save to folder", "Some flows weren't saved:", errors.ToString()))
                {
                    dialog.ShowDialog(this);
                }
            }
        }

        private void ShowError(string what, Exception error)
        {
            LogError($"{what}: {error}");
            var message = error?.Message ?? "unknown error";
            notice.ShowWithDetails(Severity.Danger, $"{what} failed: {message}", what, ErrorReport.Build(what, error, EnvironmentText()));
            ArrangeDocking();
        }

        private void ShowHelp()
        {
            var topics = HelpContent.Topics.Select(t => new KeyValuePair<string, string>(t.Title, t.Body));
            using (var help = new HelpForm($"Flows as Code {typeof(FlowsControl).Assembly.GetName().Version.ToString(3)} - Help", topics))
            {
                help.ShowDialog(this);
            }
        }

        private void ShowProductionRefusal(string name)
        {
            EnvironmentPrompt.ShowRefusal(this, name, $"{name} is a production environment: flows aren't pushed there directly. Move them with a solution instead.");
        }

        private void ShowPushResults(List<PushResult> results)
        {
            lastPushResults = results ?? new List<PushResult>();
            pushDone = true;
            var leftOff = lastPushResults.Where(r => r.LeftOff).ToList();
            var failed = lastPushResults.Where(r => !r.Updated).ToList();
            var updated = lastPushResults.Count(r => r.Updated);
            SetStatus($"Pushed {updated} of {lastPushResults.Count} flow(s) at {DateTime.Now:HH:mm:ss}.");

            if (leftOff.Count == 0 && failed.Count == 0)
            {
                SetStatus($"Pushed {updated} flow(s) at {DateTime.Now:HH:mm:ss}. " + string.Join(" ", lastPushResults.Select(r => $"{r.Name}: {r.Message}")));
                GoTo(StepPush);
                return;
            }

            GoTo(StepPush);
        }

        /// <summary>
        /// Uses a folder and its links file. Returns false when the links file can't be read
        /// </summary>
        private bool TryUseFolder(string folder, bool showErrors)
        {
            try
            {
                links = FlowLinks.Load(folder);
                return true;
            }
            catch (Exception error)
            {
                if (showErrors)
                {
                    MessageBox.Show(this, error.Message, @"Flows folder", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                return false;
            }
        }

        private void UpdateButtons()
        {
            if (btnReviewCompare != null)
            {
                btnReviewCompare.Enabled = SelectedFlow?.LocalContent != null;
                btnReviewCompare.Apply();
            }

            miCreate.Enabled = links != null && loadedSolution != null && !loadedAll && !loading;
            miSolutionConnectionReferences.Enabled = loadedSolution != null && !loadedAll && !loading;
            UpdateFooter();
            RefreshStepper();
        }

        private void ShowSolutionConnectionReferences()
        {
            var solution = loadedSolution;
            if (solution == null)
            {
                MessageBox.Show(this, @"Load the flows of a solution first.", @"Connection references", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var currentFlows = flows.ToList();
            WorkAsync(new WorkAsyncInfo
            {
                Message = $"Reading connection references of {solution.Name}...",
                Work = (w, e) => e.Result = new ConnectionReferenceService(Service).GetForSolution(solution.Id, currentFlows),
                PostWorkCallBack = e =>
                {
                    if (e.Error != null)
                    {
                        ShowError("Connection references couldn't be read", e.Error);
                        return;
                    }

                    var list = (List<ConnectionReferenceItem>)e.Result;
                    OpenConnectionReferencesDialog(list, $"Connection references in {solution.Name}");
                }
            });
        }

        private void ShowFlowConnectionReferences(List<CloudFlow> selected)
        {
            if (selected == null || selected.Count == 0) return;

            var scope = selected.Count == 1
                ? $"Connection references used by {selected[0].Name}"
                : $"Connection references used by {selected.Count} selected flows";
            var copy = selected.ToList();
            WorkAsync(new WorkAsyncInfo
            {
                Message = "Reading connection references...",
                Work = (w, e) => e.Result = new ConnectionReferenceService(Service).GetForFlows(copy),
                PostWorkCallBack = e =>
                {
                    if (e.Error != null)
                    {
                        ShowError("Connection references couldn't be read", e.Error);
                        return;
                    }

                    var list = (List<ConnectionReferenceItem>)e.Result;
                    OpenConnectionReferencesDialog(list, scope);
                }
            });
        }

        private void OpenConnectionReferencesDialog(List<ConnectionReferenceItem> items, string scopeTitle)
        {
            var envName = ConnectionDetail?.ConnectionName ?? ConnectionDetail?.OrganizationFriendlyName;
            using (var dialog = new ConnectionReferencesDialog(
                Service,
                items,
                scopeTitle,
                ConnectionDetail?.EnvironmentId,
                loadedSolution?.Id,
                links?.Folder,
                envName))
            {
                dialog.ShowDialog(this);
                if (dialog.Changed)
                {
                    UpdateGuidance();
                }
            }
        }

        /// <summary>True when the environment is production: from the answer remembered, or from its label in XrmToolBox</summary>
        private bool IsProduction(ConnectionDetail detail)
        {
            var known = settings.GetEnvironmentType(detail.WebApplicationUrl);
            if (known != null) return !known.IsDevOrTest;
            return detail.EnvironmentText?.IndexOf("prod", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
