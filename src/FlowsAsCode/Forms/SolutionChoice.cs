using FlowsAsCode.AppCode;
using FlowsAsCode.UI.Guided;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace FlowsAsCode.Forms
{
    /// <summary>
    /// Lists unmanaged solutions with checkboxes, and can ask whether the flows' connection references and environment
    /// variables are added to them too. Managed solutions are never listed
    /// </summary>
    public class SolutionChoice : Form
    {
        private readonly ListView lv;
        private readonly CheckBox chkPrerequisites;
        private readonly ToolTip tips = new ToolTip();

        public SolutionChoice(IEnumerable<FlowSolution> solutions, string title, string header, IEnumerable<string> preTicked = null, bool askPrerequisites = false)
        {
            var ticked = new HashSet<string>(preTicked ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);

            Text = title;
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(Look.Px(580), Look.Px(480));
            MinimumSize = new Size(Look.Px(420), Look.Px(320));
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
            top.Controls.Add(Ui.Heading(title));
            top.Controls.Add(Ui.Muted(header));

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
            lv.Columns.Add("Solution", Look.Px(260));
            lv.Columns.Add("Unique name", Look.Px(200));
            foreach (var solution in solutions.Where(s => s != null && !s.IsManaged && !SolutionMembership.IsSystemSolution(s.UniqueName))
                .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
            {
                var item = new ListViewItem(solution.Name ?? solution.UniqueName) { Tag = solution };
                item.SubItems.Add(solution.UniqueName ?? string.Empty);
                item.Checked = solution.UniqueName != null && ticked.Contains(solution.UniqueName);
                lv.Items.Add(item);
            }

            var listPad = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Look.Px(18), 0, Look.Px(18), Look.Px(10)), BackColor = Look.Page };
            var listFrame = new Panel { Dock = DockStyle.Fill, Padding = new Padding(1), BackColor = Look.Line };
            listFrame.Controls.Add(lv);
            listPad.Controls.Add(listFrame);

            chkPrerequisites = new CheckBox
            {
                Name = "chkPrerequisites",
                Dock = DockStyle.Bottom,
                Text = @"Also add its connection references and environment variables",
                AutoSize = true,
                Checked = askPrerequisites,
                Visible = askPrerequisites,
                Font = Look.Body,
                ForeColor = Look.Ink,
                BackColor = Look.Page,
                Padding = new Padding(Look.Px(18), 0, Look.Px(18), Look.Px(8))
            };

            var ok = Ui.Primary("OK");
            ok.DialogResult = DialogResult.OK;
            BtnOk = ok;
            var btnCancel = Ui.Secondary("Cancel");
            btnCancel.DialogResult = DialogResult.Cancel;

            tips.SetToolTip(lv, @"Tick the solutions to add the flows to. Managed solutions are not listed");
            tips.SetToolTip(chkPrerequisites, @"Also adds, to the same solutions, the environment variables and connection references the flows use, when they exist in this environment");
            tips.SetToolTip(BtnOk, @"Confirm the ticked solutions");
            tips.SetToolTip(btnCancel, @"Close without changing anything");

            var bottom = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = Look.Px(68),
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(Look.Px(18), Look.Px(12), Look.Px(10), 0),
                BackColor = Look.Surface
            };
            bottom.Paint += (s, e) =>
            {
                using (var pen = new Pen(Look.Line))
                {
                    e.Graphics.DrawLine(pen, 0, 0, bottom.Width, 0);
                }
            };
            btnCancel.Margin = BtnOk.Margin = new Padding(Look.Px(8), 0, 0, 0);
            bottom.Controls.Add(btnCancel);
            bottom.Controls.Add(BtnOk);

            Controls.Add(listPad);
            Controls.Add(chkPrerequisites);
            Controls.Add(top);
            Controls.Add(bottom);
            AcceptButton = BtnOk;
            CancelButton = btnCancel;

            UpdateButtons();
            lv.ItemChecked += (s, e) => UpdateButtons();
            Native.WatchTheme(this);
        }

        /// <summary>The OK button, for the tests</summary>
        public Button BtnOk { get; }

        /// <summary>The solutions ticked</summary>
        public List<FlowSolution> Selected => lv.CheckedItems.Cast<ListViewItem>().Select(i => (FlowSolution)i.Tag).ToList();

        /// <summary>
        /// True when the connection references and environment variables are to be added too: only when the checkbox was shown and is ticked
        /// </summary>
        public bool WithPrerequisites => chkPrerequisites.Visible && chkPrerequisites.Checked;

        /// <summary>Releases the tooltips</summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing) tips.Dispose();
            base.Dispose(disposing);
        }

        private void UpdateButtons()
        {
            var count = lv.CheckedItems.Count;
            BtnOk.Enabled = count > 0;
            if (BtnOk is FlatButton fb) fb.Apply();
        }
    }
}
