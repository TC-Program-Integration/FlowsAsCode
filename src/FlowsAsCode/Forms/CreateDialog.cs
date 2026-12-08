using FlowsAsCode.AppCode;
using FlowsAsCode.UI.Guided;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using XrmTools.UI;

namespace FlowsAsCode.Forms
{
    /// <summary>A flow of the links file that is not in the loaded solution yet, with its state on the organization</summary>
    public class CreateCandidate
    {
        /// <summary>
        /// The file of the flow, or null when the link has none
        /// </summary>
        public string Path { get; set; }

        /// <summary>
        /// Text of the file, or null when there is no file
        /// </summary>
        public string Content { get; set; }

        /// <summary>
        /// The check of the file, or null when there is no file
        /// </summary>
        public FlowCheck Check { get; set; }

        /// <summary>
        /// True when a flow with this id exists in the organization, but outside the loaded solution
        /// </summary>
        public bool ExistsElsewhere { get; set; }

        /// <summary>
        /// The connection references and environment variables the organization lacks for the flow
        /// </summary>
        public List<string> Missing { get; set; } = new List<string>();

        /// <summary>
        /// The link of the flow in the links file
        /// </summary>
        public FlowLink Link { get; set; }

        /// <summary>
        /// True when the flow can be created: nothing stops it. Missing prerequisites don't stop it: they are created first
        /// </summary>
        public bool CanCreate => Problem == null;

        /// <summary>
        /// True when the organization lacks environment variables or connection references the flow needs,
        /// which are created first
        /// </summary>
        public bool NeedsPrerequisites => Missing != null && Missing.Count > 0;

        /// <summary>
        /// Why the flow can't be created, or null when it can
        /// </summary>
        public string Problem
        {
            get
            {
                if (Content == null) return "The file was not found.";
                if (Check != null && !Check.IsValid) return "The file has errors: " + Check;
                if (ExistsElsewhere) return "A flow with this id is already in the organization, outside this solution: add it to the solution instead.";
                return null;
            }
        }
    }

    /// <summary>Lists the flows that can be created in the loaded solution, and lets the user pick. Flows that can't be created are gray and can't be ticked</summary>
    public class CreateDialog : Form
    {
        private readonly List<CreateCandidate> candidates;
        private readonly List<FlowSolution> otherSolutions;
        private readonly ListView lv;
        private readonly TextBox txtDetails;
        private readonly CheckBox chkConfigureReferences;
        private readonly ToolTip tips = new ToolTip();
        private bool filling;

        /// <summary>
        /// Builds the dialog for the candidates: the ones that can be created start ticked. The other solutions
        /// are the ones the created flows can also be added to, from the button
        /// </summary>
        public CreateDialog(IEnumerable<CreateCandidate> candidates, string solutionName, string environmentName, string environmentUrl, IEnumerable<FlowSolution> otherSolutions = null)
        {
            this.candidates = candidates.ToList();
            this.otherSolutions = otherSolutions?.ToList() ?? new List<FlowSolution>();

            Text = @"Create flows";
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(Look.Px(960), Look.Px(580));
            MinimumSize = new Size(Look.Px(620), Look.Px(400));
            ShowIcon = false;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.None;
            Font = Look.Body;
            BackColor = Look.Page;
            ForeColor = Look.Ink;

            var top = new VStack
            {
                Dock = DockStyle.Top,
                Inset = new Padding(Look.Px(18), Look.Px(16), Look.Px(18), Look.Px(10)),
                Gap = Look.Px(4),
                BackColor = Look.Page
            };
            top.Controls.Add(Ui.Heading($"Create in {solutionName} on {environmentName}"));
            top.Controls.Add(Ui.Muted($"{environmentUrl} · Each flow is created off from its file; missing environment variables and connection references are created first."));

            lv = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                CheckBoxes = true,
                FullRowSelect = true,
                HideSelection = false,
                MultiSelect = false,
                BorderStyle = BorderStyle.None,
                Font = Look.Body,
                BackColor = Look.Surface,
                ForeColor = Look.Ink
            };
            lv.Columns.Add("Flow", Look.Px(260));
            lv.Columns.Add("File", Look.Px(280));
            lv.Columns.Add("Ready", Look.Px(380));
            lv.ItemCheck += OnItemCheck;
            lv.ItemChecked += (s, e) => UpdateButtons();
            lv.SelectedIndexChanged += (s, e) => ShowDetails();

            var listPad = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Look.Px(18), 0, Look.Px(18), Look.Px(10)), BackColor = Look.Page };
            var listFrame = new Panel { Dock = DockStyle.Fill, Padding = new Padding(1), BackColor = Look.Line };
            listFrame.Controls.Add(lv);
            listPad.Controls.Add(listFrame);

            txtDetails = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Look.Surface,
                ForeColor = Look.Ink,
                Font = Look.Mono,
                BorderStyle = BorderStyle.FixedSingle
            };
            var detailsPad = new Panel { Dock = DockStyle.Bottom, Height = Look.Px(106), Padding = new Padding(Look.Px(18), 0, Look.Px(18), Look.Px(8)), BackColor = Look.Page };
            detailsPad.Controls.Add(txtDetails);

            chkConfigureReferences = new CheckBox
            {
                Name = "chkConfigureReferences",
                Text = @"Configure unbound connection references after creation",
                Dock = DockStyle.Bottom,
                AutoSize = true,
                Checked = false,
                Visible = this.candidates.Any(c => c.NeedsPrerequisites),
                Font = Look.Body,
                ForeColor = Look.Ink,
                BackColor = Look.Page,
                Padding = new Padding(Look.Px(18), 0, Look.Px(18), Look.Px(8))
            };

            BtnCreate = Ui.Primary("Create", () => { DialogResult = DialogResult.OK; Close(); });
            BtnAddSolutions = Ui.Secondary("Also add to other solutions...", PickSolutions);
            BtnAddSolutions.Enabled = this.otherSolutions.Count > 0;
            if (BtnAddSolutions is FlatButton fbAdd) fbAdd.Apply();
            var btnCancel = Ui.Secondary("Cancel");
            btnCancel.DialogResult = DialogResult.Cancel;

            tips.SetToolTip(chkConfigureReferences, @"Open the Connection references dialog right after creation to bind any unbound references");
            tips.SetToolTip(BtnCreate, @"Create the ticked flows in the solution, off");
            tips.SetToolTip(BtnAddSolutions, this.otherSolutions.Count > 0
                ? @"Also add each created flow to these other unmanaged solutions. Nothing is copied"
                : @"There is no other unmanaged solution to add the flows to");
            tips.SetToolTip(btnCancel, @"Close without creating anything");
            tips.SetToolTip(lv, @"Tick the flows to create. Gray flows can't be created yet: the Ready column says why");

            var bottom = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = Look.Px(68),
                BackColor = Look.Surface
            };
            bottom.Paint += (s, e) =>
            {
                using (var pen = new Pen(Look.Line))
                {
                    e.Graphics.DrawLine(pen, 0, 0, bottom.Width, 0);
                }
            };
            bottom.Controls.AddRange(new Control[] { BtnAddSolutions, BtnCreate, btnCancel });
            bottom.Layout += (s, e) =>
            {
                var edge = Look.Px(18);
                BtnAddSolutions.Location = new Point(edge, (bottom.Height - BtnAddSolutions.Height) / 2);
                btnCancel.Location = new Point(bottom.Width - edge - btnCancel.Width, (bottom.Height - btnCancel.Height) / 2);
                BtnCreate.Location = new Point(btnCancel.Left - Look.Px(8) - BtnCreate.Width, (bottom.Height - BtnCreate.Height) / 2);
            };

            Controls.Add(listPad);
            Controls.Add(detailsPad);
            Controls.Add(chkConfigureReferences);
            Controls.Add(top);
            Controls.Add(bottom);
            CancelButton = btnCancel;

            Fill();
            Native.WatchTheme(this);
        }

        /// <summary>
        /// The Create button, for the tests
        /// </summary>
        public Button BtnCreate { get; }

        /// <summary>
        /// The "Also add to other solutions..." button, for the tests
        /// </summary>
        public Button BtnAddSolutions { get; }

        /// <summary>
        /// Flows ticked for creating
        /// </summary>
        public List<CreateCandidate> Selected => lv.CheckedItems.Cast<ListViewItem>().Select(i => (CreateCandidate)i.Tag).ToList();

        /// <summary>
        /// True when the user ticked to configure unbound connection references after creation
        /// </summary>
        public bool ConfigureReferences => chkConfigureReferences.Visible && chkConfigureReferences.Checked;

        /// <summary>
        /// The other solutions each created flow is also added to, as picked with the button
        /// </summary>
        public List<FlowSolution> ExtraSolutions { get; private set; } = new List<FlowSolution>();

        private void Fill()
        {
            filling = true;
            lv.BeginUpdate();
            foreach (var c in candidates.OrderBy(c => c.Link.Name, StringComparer.OrdinalIgnoreCase))
            {
                var item = new ListViewItem(c.Link.Name ?? c.Link.Id.ToString()) { Tag = c };
                item.SubItems.Add(c.Link.File ?? string.Empty);
                item.SubItems.Add(!c.CanCreate ? c.Problem : c.NeedsPrerequisites ? "Ready: creates first " + string.Join(", ", c.Missing) : "Ready");
                item.Checked = c.CanCreate;
                if (!c.CanCreate) item.ForeColor = Theme.RowMuted;
                lv.Items.Add(item);
            }
            lv.EndUpdate();
            filling = false;

            if (lv.Items.Count > 0) lv.Items[0].Selected = true;
            UpdateButtons();
        }

        /// <summary>
        /// A flow that can't be created can't be ticked
        /// </summary>
        private void OnItemCheck(object sender, ItemCheckEventArgs e)
        {
            if (filling || e.NewValue != CheckState.Checked) return;

            var c = (CreateCandidate)lv.Items[e.Index].Tag;
            if (!c.CanCreate) e.NewValue = CheckState.Unchecked;
        }

        private void ShowDetails()
        {
            if (lv.SelectedItems.Count != 1)
            {
                txtDetails.Text = string.Empty;
                return;
            }

            var c = (CreateCandidate)lv.SelectedItems[0].Tag;
            var lines = new List<string>
            {
                "Id: " + c.Link.Id,
                "File: " + (c.Path ?? "none: the link has no file in the folder"),
                "Description: " + (string.IsNullOrWhiteSpace(c.Link.Description) ? "none" : c.Link.Description),
                c.CanCreate ? "Ready: nothing stops this flow from being created." : "Problem: " + c.Problem
            };
            if (c.NeedsPrerequisites) lines.Add("Created first: " + string.Join(", ", c.Missing));
            txtDetails.Text = string.Join(Environment.NewLine, lines);
        }

        /// <summary>
        /// Lets the user pick the other solutions the created flows are also added to. The ones picked stay until changed
        /// </summary>
        private void PickSolutions()
        {
            var picked = ExtraSolutions.Select(s => s.UniqueName);
            using (var dialog = new SolutionChoice(otherSolutions, @"Also add to other solutions",
                "Each flow created here is also added to the solutions ticked, with its connection references and environment variables that exist. "
                + "Membership only: nothing is copied, and each flow stays in the solution it is created in.", picked, false))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                ExtraSolutions = dialog.Selected;
            }

            UpdateButtons();
        }

        private void UpdateButtons()
        {
            var count = lv.CheckedItems.Count;
            BtnCreate.Enabled = count > 0;
            BtnCreate.Text = count > 0 ? $"Create {count} flow(s)" : @"Create";
            if (BtnCreate is FlatButton fbCreate) fbCreate.Apply();
            var extra = ExtraSolutions.Count;
            BtnAddSolutions.Text = extra > 0 ? $"Also add to {extra} other solution(s)..." : @"Also add to other solutions...";
            if (BtnAddSolutions is FlatButton fbAdd) fbAdd.Apply();
        }
    }
}
