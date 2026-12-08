using FlowsAsCode.AppCode;
using FlowsAsCode.UI.Guided;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using XrmTools.UI;

namespace FlowsAsCode.Forms
{
    /// <summary>
    /// The Runs tab: recent runs of the loaded flows, read from the flowrun table. The plugin control
    /// reads the runs (RefreshRequested) and gives them back with ShowResult
    /// </summary>
    public class RunsPanel : Panel
    {
        private readonly ToolStrip toolStrip;
        private readonly ToolStripComboBox cbShow;
        private readonly ToolStripButton btnFailedFirst;
        private readonly ToolStripComboBox cbDays;
        private readonly ContextMenuStrip contextMenu;
        private readonly Label lblMessage;
        private readonly ToolStripLabel lblSummary;
        private readonly ListView lv;
        private readonly TextBox txtDetails;
        private List<FlowRun> runs = new List<FlowRun>();

        public RunsPanel(int days, bool failedOnly, bool failedFirst)
        {
            Dock = DockStyle.Fill;
            BackColor = Look.Page;
            ForeColor = Look.Ink;
            Font = Look.Body;

            toolStrip = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(4, 2, 4, 2), BackColor = Look.Page };
            cbShow = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AutoSize = false, Width = 110, ToolTipText = "Which runs to read" };
            cbShow.Items.AddRange(new object[] { "All runs", "Failed only" });
            cbShow.SelectedIndex = failedOnly ? 1 : 0;
            cbShow.SelectedIndexChanged += (s, e) =>
            {
                SettingsChanged?.Invoke();
                RefreshRequested?.Invoke();
            };

            // Dataverse keeps runs 28 days by default; an admin can keep them longer
            cbDays = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AutoSize = false, Width = 110, ToolTipText = "How far back to read runs" };
            foreach (var d in DayChoices) cbDays.Items.Add(d == 1 ? "Last day" : $"Last {d} days");
            var closest = DayChoices.OrderBy(d => Math.Abs(d - days)).First();
            cbDays.SelectedIndex = Array.IndexOf(DayChoices, closest);
            cbDays.SelectedIndexChanged += (s, e) =>
            {
                SettingsChanged?.Invoke();
                RefreshRequested?.Invoke();
            };

            btnFailedFirst = new ToolStripButton("Failed first") { CheckOnClick = true, Checked = failedFirst, ToolTipText = "Put failed runs at the top of the list" };
            btnFailedFirst.CheckedChanged += (s, e) =>
            {
                Fill();
                SettingsChanged?.Invoke();
            };

            var btnRefresh = new ToolStripButton("Refresh") { ToolTipText = "Read the runs again (F5 on this tab)" };
            btnRefresh.Click += (s, e) => RefreshRequested?.Invoke();
            lblSummary = new ToolStripLabel { ForeColor = Theme.Muted, Alignment = ToolStripItemAlignment.Right, ToolTipText = "How many runs were read, and how many failed" };

            toolStrip.Items.AddRange(new ToolStripItem[]
            {
                new ToolStripLabel("Show:"), cbShow, new ToolStripSeparator(),
                cbDays, new ToolStripSeparator(), btnFailedFirst, new ToolStripSeparator(), btnRefresh, lblSummary
            });

            lv = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                HideSelection = false,
                MultiSelect = false,
                BorderStyle = BorderStyle.None,
                ShowItemToolTips = true,
                BackColor = Look.Surface,
                ForeColor = Look.Ink,
                Font = Look.Body
            };
            lv.Columns.Add("Flow", 260);
            lv.Columns.Add("Status", 80);
            lv.Columns.Add("Start", 140);
            lv.Columns.Add("Duration", 90);
            lv.Columns.Add("Trigger", 90);
            lv.Columns.Add("Error code", 150);
            lv.Columns.Add("Error message", 500);
            lv.DoubleClick += (s, e) => OpenRun(SelectedRun);

            contextMenu = new ContextMenuStrip();
            contextMenu.Items.Add("Open run in Power Automate", null, (s, e) => OpenRun(SelectedRun));
            contextMenu.Items.Add("Copy error", null, (s, e) => CopyError(SelectedRun));
            contextMenu.Opening += (s, e) =>
            {
                var run = SelectedRun;
                if (run == null) { e.Cancel = true; return; }
                contextMenu.Items[1].Enabled = !string.IsNullOrEmpty(run.ErrorCode) || !string.IsNullOrEmpty(run.ErrorMessage);
            };
            lv.ContextMenuStrip = contextMenu;
            lv.MouseDown += (s, e) =>
            {
                // Right-click selects the row under the mouse first
                if (e.Button != MouseButtons.Right) return;
                var hit = lv.GetItemAt(e.X, e.Y);
                if (hit != null) hit.Selected = true;
            };

            lblMessage = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.TopLeft,
                Padding = new Padding(24, 24, 24, 0),
                ForeColor = Look.Muted,
                BackColor = Look.Surface,
                Visible = false
            };

            // What the last read did (queries, rows, errors): selectable, to paste in a bug report
            txtDetails = new TextBox
            {
                Dock = DockStyle.Bottom,
                Height = 110,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Look.Page,
                ForeColor = Look.Muted,
                Font = Look.Mono,
                BorderStyle = BorderStyle.None,
                Visible = false
            };

            Controls.Add(lv);
            Controls.Add(lblMessage);
            Controls.Add(txtDetails);
            Controls.Add(toolStrip);
            ShowMessage("Open this tab after loading flows to see their recent runs.");
            RefreshTheme();
        }

        public void RefreshTheme()
        {
            BackColor = Look.Page;
            ForeColor = Look.Ink;
            Native.StyleMenu(toolStrip);
            Native.StyleMenu(contextMenu);
            Native.StyleList(lv);
            Native.StyleInput(txtDetails);
            txtDetails.BorderStyle = BorderStyle.None;
            lblSummary.ForeColor = Look.Muted;
            lblMessage.BackColor = Look.Surface;
            lblMessage.ForeColor = Look.Muted;
            foreach (ListViewItem item in lv.Items)
            {
                if (!(item.Tag is FlowRun run)) continue;
                item.ForeColor = run.IsFailed ? Theme.RowConflict
                    : string.Equals(run.Status, "Cancelled", StringComparison.OrdinalIgnoreCase) ? Theme.RowMuted
                    : Look.Ink;
            }
            Invalidate(true);
        }

        /// <summary>Asks the plugin control to read the runs again</summary>
        public event Action RefreshRequested;

        /// <summary>Days, filter or order changed: the plugin control saves them</summary>
        public event Action SettingsChanged;

        /// <summary>
        /// Gives the Power Automate address of a run, or null when it can't be known
        /// </summary>
        public Func<FlowRun, string> RunUrl { get; set; }

        /// <summary>The choices of the days list</summary>
        public static readonly int[] DayChoices = { 1, 3, 7, 14, 28, 60 };

        public int Days => DayChoices[Math.Max(0, cbDays.SelectedIndex)];

        public bool FailedFirst => btnFailedFirst.Checked;

        public bool FailedOnly => cbShow.SelectedIndex == 1;

        /// <summary>
        /// True once runs (or a message) were shown for the loaded flows; false asks for a read when the tab opens
        /// </summary>
        public bool HasResult { get; private set; }

        /// <summary>
        /// The list, for the tests
        /// </summary>
        public ListView List => lv;

        /// <summary>
        /// Text shown instead of the list, or null when the list is shown, for the tests
        /// </summary>
        public string MessageText => lblMessage.Visible ? lblMessage.Text : null;

        public FlowRun SelectedRun => lv.SelectedItems.Count == 1 ? (FlowRun)lv.SelectedItems[0].Tag : null;

        /// <summary>
        /// Forgets the runs shown, when other flows are loaded
        /// </summary>
        public void Clear()
        {
            runs = new List<FlowRun>();
            HasResult = false;
            lblSummary.Text = string.Empty;
            ShowDetails(null);
            Fill();
            ShowMessage("Open this tab after loading flows to see their recent runs.");
        }

        /// <summary>Shows the runs read, or why there are none</summary>
        public void ShowResult(FlowRunResult result)
        {
            HasResult = true;
            try
            {
                runs = result.Runs ?? new List<FlowRun>();
                Fill();

                var failed = runs.Count(r => r.IsFailed);
                lblSummary.Text = result.Unavailable ? "Run history not available"
                    : result.Error != null ? "Read failed"
                    : $"{runs.Count} run(s), {failed} failed, read at {DateTime.Now:HH:mm:ss}" + (result.Truncated ? $" (newest {FlowRunService.MaxRuns} only)" : string.Empty);

                ShowDetails(result.Diagnostics);
                if (runs.Count == 0) ShowMessage(result.Message ?? "No runs.");
                else ShowList();
            }
            catch (Exception error)
            {
                // Never leave the tab blank: say what went wrong while showing the runs
                lblSummary.Text = "Display failed";
                ShowDetails(result?.Diagnostics, "DISPLAY FAILED: " + FlowRunService.Describe(error) + Environment.NewLine + error.StackTrace);
                ShowMessage($"The runs were read ({result?.Runs?.Count ?? 0}) but couldn't be displayed: {error.Message}");
            }
        }

        /// <summary>Shows the steps of the last read under the list, or hides them when there are none</summary>
        public void ShowDetails(IEnumerable<string> lines, string extra = null)
        {
            var all = (lines ?? Enumerable.Empty<string>()).ToList();
            if (extra != null) all.Add(extra);
            txtDetails.Text = string.Join(Environment.NewLine, all);
            txtDetails.Visible = all.Count > 0;
        }

        /// <summary>
        /// The details text, or null when hidden, for the tests
        /// </summary>
        public string DetailsText => txtDetails.Visible ? txtDetails.Text : null;

        /// <summary>Shows a text instead of the list, while reading for example</summary>
        public void ShowMessage(string text)
        {
            lblMessage.Text = text;
            lblMessage.Visible = true;
            lv.Visible = false;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            switch (keyData)
            {
                case Keys.F5:
                    RefreshRequested?.Invoke();
                    return true;

                case Keys.Control | Keys.C:
                    if (SelectedRun == null) break;
                    CopyError(SelectedRun);
                    return true;
            }

            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void CopyError(FlowRun run)
        {
            if (run == null) return;
            try
            {
                Clipboard.SetText(run.ErrorReport(RunUrl?.Invoke(run)));
            }
            catch (Exception error)
            {
                MessageBox.Show(this, $@"The clipboard is busy: {error.Message}", @"Copy error", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void Fill()
        {
            var selected = SelectedRun?.Id;
            lv.BeginUpdate();
            lv.Items.Clear();
            foreach (var run in FlowRunService.Sort(runs, FailedFirst))
            {
                var item = new ListViewItem(run.FlowName) { Tag = run, UseItemStyleForSubItems = true };
                item.SubItems.Add(run.Status ?? string.Empty);
                item.SubItems.Add(run.StartTime?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? string.Empty);
                item.SubItems.Add(run.DurationText);
                item.SubItems.Add(run.TriggerType ?? string.Empty);
                item.SubItems.Add(run.ErrorCode ?? string.Empty);
                // One line in the list; the whole message in the tooltip and Copy error
                item.SubItems.Add((run.ErrorMessage ?? string.Empty).Replace("\r", " ").Replace("\n", " "));
                item.ToolTipText = string.IsNullOrEmpty(run.ErrorMessage) ? run.RunName : run.ErrorMessage;

                if (run.IsFailed) item.ForeColor = Theme.RowConflict;
                else if (string.Equals(run.Status, "Cancelled", StringComparison.OrdinalIgnoreCase)) item.ForeColor = Theme.RowMuted;

                lv.Items.Add(item);
                if (run.Id == selected) item.Selected = true;
            }
            lv.EndUpdate();
        }

        private void OpenRun(FlowRun run)
        {
            if (run == null) return;
            var url = RunUrl?.Invoke(run);
            if (url == null)
            {
                MessageBox.Show(this, @"XrmToolBox doesn't know the Power Platform environment id of this connection, so the run can't be opened directly. Find it in make.powerautomate.com > the flow > Run history. Copy error gives the run id.",
                    @"Open run in Power Automate", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            using (Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }))
            {
            }
        }

        private void ShowList()
        {
            lblMessage.Visible = false;
            lv.Visible = true;
        }
    }
}
