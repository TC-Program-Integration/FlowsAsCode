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
    /// <summary>A changed flow offered for pushing, with its state on the organization right now</summary>
    public class PushCandidate
    {
        /// <summary>
        /// True when the flow is pushable: a valid file and an unmanaged flow
        /// </summary>
        public bool CanPush => Check.IsValid && !Server.IsManaged;

        /// <summary>
        /// True when someone changed the flow on the organization since it was loaded
        /// </summary>
        public bool ChangedOnOrganization => !FlowJson.AreSame(Server.OrganizationContent, Flow.OrganizationContent);

        public FlowCheck Check { get; set; }

        public CloudFlow Flow { get; set; }

        /// <summary>
        /// The flow as it is on the organization right now
        /// </summary>
        public CloudFlow Server { get; set; }
    }

    /// <summary>Lists the changed flows, says what pushing each one will do, and lets the user pick</summary>
    public class PushDialog : Form
    {
        private readonly List<PushCandidate> candidates;
        private readonly ListView lv;
        private readonly TextBox txtDetails;
        private readonly ToolTip tips = new ToolTip();
        private bool filling;

        private readonly Settings settings;

        public PushDialog(IEnumerable<PushCandidate> candidates, string environmentName, string environmentUrl, Settings settings = null)
        {
            this.settings = settings;
            this.candidates = candidates.ToList();

            Text = @"Push flows";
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
            top.Controls.Add(Ui.Heading($"Push to {environmentName}"));
            top.Controls.Add(Ui.Muted($"{environmentUrl} · Flows that are on are turned off, updated, then turned back on."));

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
            lv.Columns.Add("Flow", Look.Px(300));
            lv.Columns.Add("Now", Look.Px(70));
            lv.Columns.Add("What pushing does", Look.Px(260));
            lv.Columns.Add("Notes", Look.Px(300));
            lv.ItemCheck += OnItemCheck;
            lv.ItemChecked += (s, e) => UpdateButtons();
            lv.SelectedIndexChanged += (s, e) => ShowDetails();
            lv.DoubleClick += (s, e) => CompareSelected();

            var listPad = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Look.Px(18), 0, Look.Px(18), Look.Px(10)), BackColor = Look.Page };
            var listFrame = new Panel { Dock = DockStyle.Fill, Padding = new Padding(1), BackColor = Look.Line };
            listFrame.Controls.Add(lv);
            listPad.Controls.Add(listFrame);

            txtDetails = new TextBox
            {
                Dock = DockStyle.Bottom,
                Height = Look.Px(96),
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Look.Surface,
                ForeColor = Look.Ink,
                Font = Look.Mono,
                BorderStyle = BorderStyle.FixedSingle
            };

            var detailsPad = new Panel { Dock = DockStyle.Bottom, Height = Look.Px(108), Padding = new Padding(Look.Px(18), 0, Look.Px(18), Look.Px(10)), BackColor = Look.Page };
            txtDetails.Dock = DockStyle.Fill;
            detailsPad.Controls.Add(txtDetails);

            var btnCompare = Ui.Secondary("Compare...", CompareSelected);
            BtnPush = Ui.Primary("Push", () => { DialogResult = DialogResult.OK; Close(); });
            var btnCancel = Ui.Secondary("Cancel");
            btnCancel.DialogResult = DialogResult.Cancel;

            tips.SetToolTip(btnCompare, @"Compare the selected flow with the organization (double-clicking a row does the same)");
            tips.SetToolTip(BtnPush, @"Push the ticked flows to this environment, then publish");
            tips.SetToolTip(btnCancel, @"Close without pushing anything");
            tips.SetToolTip(lv, @"Tick the flows to push. Flows changed by someone else are unticked: ticking one asks first");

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
            bottom.Controls.AddRange(new Control[] { btnCompare, BtnPush, btnCancel });
            bottom.Layout += (s, e) =>
            {
                var edge = Look.Px(18);
                btnCompare.Location = new Point(edge, (bottom.Height - btnCompare.Height) / 2);
                btnCancel.Location = new Point(bottom.Width - edge - btnCancel.Width, (bottom.Height - btnCancel.Height) / 2);
                BtnPush.Location = new Point(btnCancel.Left - Look.Px(8) - BtnPush.Width, (bottom.Height - BtnPush.Height) / 2);
            };

            Controls.Add(listPad);
            Controls.Add(detailsPad);
            Controls.Add(top);
            Controls.Add(bottom);
            CancelButton = btnCancel;

            Fill();
            Native.WatchTheme(this);
        }

        /// <summary>
        /// Exposed for the tests
        /// </summary>
        public Button BtnPush { get; }

        /// <summary>
        /// Flows ticked for pushing
        /// </summary>
        public List<PushCandidate> Selected => lv.CheckedItems.Cast<ListViewItem>().Select(i => (PushCandidate)i.Tag).ToList();

        /// <summary>Shows the differences: organization now vs the file, and what someone else changed</summary>
        public static void ShowCompare(IWin32Window owner, PushCandidate candidate, Settings settings = null)
        {
            var comparisons = new List<Comparison>
            {
                new Comparison("Organization vs your file",
                    "Lines starting with - are only on the organization, lines starting with + are only in your file.",
                    candidate.Server.OrganizationContent, candidate.Flow.LocalContent)
            };
            if (candidate.ChangedOnOrganization)
            {
                comparisons.Insert(0, new Comparison("What someone else changed on the organization",
                    "Changes made on the organization since you loaded this flow. Pushing your file would overwrite them.",
                    candidate.Flow.OrganizationContent, candidate.Server.OrganizationContent));
            }

            using (var form = new CompareForm(candidate.Flow.Name, comparisons, FlowCompare.Options(settings, candidate.Flow.Name)))
            {
                form.ShowDialog(owner);
            }
        }

        private static string Describe(PushCandidate c)
        {
            if (c.Server.IsManaged) return "Nothing: managed flows can't be changed";
            if (!c.Check.IsValid) return "Nothing until the errors are fixed";
            return c.Server.IsOn ? "Turn off, update, turn back on" : "Update (stays off)";
        }

        private static string Notes(PushCandidate c)
        {
            if (c.Server.IsManaged) return "Managed";
            if (!c.Check.IsValid) return $"{c.Check.Errors.Count} error(s) in the file";
            if (c.ChangedOnOrganization) return "Changed by someone else on the organization";
            return c.Check.Warnings.Count > 0 ? $"{c.Check.Warnings.Count} warning(s)" : string.Empty;
        }

        private void CompareSelected()
        {
            if (lv.SelectedItems.Count == 1) ShowCompare(this, (PushCandidate)lv.SelectedItems[0].Tag, settings);
        }

        private void Fill()
        {
            filling = true;
            lv.BeginUpdate();
            foreach (var c in candidates.OrderBy(c => c.Flow.Name, StringComparer.OrdinalIgnoreCase))
            {
                var item = new ListViewItem(c.Flow.Name) { Tag = c };
                item.SubItems.Add(c.Server.IsOn ? "On" : "Off");
                item.SubItems.Add(Describe(c));
                item.SubItems.Add(Notes(c));
                item.Checked = c.CanPush && !c.ChangedOnOrganization;
                if (!c.CanPush) item.ForeColor = Theme.RowMuted;
                else if (c.ChangedOnOrganization) item.ForeColor = Theme.RowConflict;
                lv.Items.Add(item);
            }
            lv.EndUpdate();
            filling = false;

            if (lv.Items.Count > 0) lv.Items[0].Selected = true;
            UpdateButtons();
        }

        private void OnItemCheck(object sender, ItemCheckEventArgs e)
        {
            if (filling || e.NewValue != CheckState.Checked) return;

            var c = (PushCandidate)lv.Items[e.Index].Tag;
            if (!c.CanPush)
            {
                e.NewValue = CheckState.Unchecked;
                return;
            }

            if (c.ChangedOnOrganization)
            {
                var answer = MessageBox.Show(this, $"{c.Flow.Name} was changed on the organization since you loaded it, probably by someone else.\n\n"
                                                   + "Pushing your file overwrites their changes. Use Compare to see them.\n\nPush it anyway?",
                    @"Changed by someone else", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (answer != DialogResult.Yes) e.NewValue = CheckState.Unchecked;
            }
        }

        private void ShowDetails()
        {
            if (lv.SelectedItems.Count != 1)
            {
                txtDetails.Text = string.Empty;
                return;
            }

            var c = (PushCandidate)lv.SelectedItems[0].Tag;
            var lines = new List<string> { c.Flow.LocalPath ?? string.Empty };
            if (c.Server.IsManaged) lines.Add("This flow is managed on this environment: change it where it is developed, then import the solution.");
            if (c.ChangedOnOrganization) lines.Add("Changed on the organization since you loaded it. Compare to see what changed.");
            var check = c.Check.ToString();
            if (check.Length > 0) lines.Add(check);
            if (lines.Count == 1) lines.Add("The file is a valid flow definition.");
            txtDetails.Text = string.Join(Environment.NewLine, lines);
        }

        private void UpdateButtons()
        {
            var count = lv.CheckedItems.Count;
            BtnPush.Enabled = count > 0;
            BtnPush.Text = count > 0 ? $"Push {count} flow(s)" : @"Push";
            if (BtnPush is FlatButton fb) fb.Apply();
        }
    }
}
