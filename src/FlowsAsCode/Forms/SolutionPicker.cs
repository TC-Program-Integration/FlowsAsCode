using FlowsAsCode.AppCode;
using FlowsAsCode.UI.Guided;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace FlowsAsCode.Forms
{
    /// <summary>Picks the solution whose cloud flows to load</summary>
    public class SolutionPicker : Form
    {
        private readonly List<FlowSolution> solutions;
        private readonly ListBox lb;
        private readonly TextBox txtFilter;
        private readonly ToolTip tips = new ToolTip();

        public SolutionPicker(IEnumerable<FlowSolution> solutions, Guid? selectedId)
        {
            this.solutions = solutions.ToList();

            Text = @"Load the flows of a solution";
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(Look.Px(580), Look.Px(500));
            MinimumSize = new Size(Look.Px(400), Look.Px(320));
            ShowIcon = false;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.None;
            Font = Look.Body;
            BackColor = Look.Page;
            ForeColor = Look.Ink;

            var top = new VStack
            {
                Dock = DockStyle.Top,
                Inset = new Padding(Look.Px(18), Look.Px(16), Look.Px(18), Look.Px(8)),
                Gap = Look.Px(6),
                BackColor = Look.Page
            };
            top.Controls.Add(Ui.Heading("Load the flows of a solution"));

            txtFilter = new TextBox
            {
                Height = Look.Px(30),
                Font = Look.Body,
                BackColor = Look.Surface,
                ForeColor = Look.Ink
            };
            Native.StyleInput(txtFilter);
            Cue.Set(txtFilter, "Search by solution name...");
            var txtFilterUpdate = new XrmTools.UI.DebouncedAction(this, Fill);
            txtFilter.TextChanged += (s, e) => txtFilterUpdate.Schedule(txtFilter.Text.Length == 0);
            top.Controls.Add(txtFilter);

            lb = new ListBox
            {
                Dock = DockStyle.Fill,
                IntegralHeight = false,
                BorderStyle = BorderStyle.None,
                Font = Look.Body,
                BackColor = Look.Surface,
                ForeColor = Look.Ink
            };
            lb.DoubleClick += (s, e) => Accept();

            var listPad = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Look.Px(18), 0, Look.Px(18), Look.Px(12)), BackColor = Look.Page };
            var listFrame = new Panel { Dock = DockStyle.Fill, Padding = new Padding(1), BackColor = Look.Line };
            listFrame.Controls.Add(lb);
            listPad.Controls.Add(listFrame);

            var btnOk = Ui.Primary("Load", Accept);
            var btnCancel = Ui.Secondary("Cancel");
            btnCancel.DialogResult = DialogResult.Cancel;

            tips.SetToolTip(txtFilter, @"Show only the solutions whose name or unique name contains this text");
            tips.SetToolTip(lb, @"Solutions of the connected environment. Double-click one to load its cloud flows");
            tips.SetToolTip(btnOk, @"Load the cloud flows of the selected solution");
            tips.SetToolTip(btnCancel, @"Keep the flows already loaded");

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
            btnCancel.Margin = btnOk.Margin = new Padding(Look.Px(8), 0, 0, 0);
            bottom.Controls.Add(btnCancel);
            bottom.Controls.Add(btnOk);

            Controls.Add(listPad);
            Controls.Add(top);
            Controls.Add(bottom);
            AcceptButton = btnOk;
            CancelButton = btnCancel;

            Fill();
            var selected = this.solutions.FirstOrDefault(s => s.Id == selectedId);
            if (selected != null) lb.SelectedItem = selected;
            Native.WatchTheme(this);
        }

        public FlowSolution SelectedSolution => lb.SelectedItem as FlowSolution;

        /// <summary>Releases the tooltips</summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing) tips.Dispose();
            base.Dispose(disposing);
        }

        private void Accept()
        {
            if (SelectedSolution == null) return;
            DialogResult = DialogResult.OK;
            Close();
        }

        private void Fill()
        {
            var filter = txtFilter.Text.Trim();
            lb.BeginUpdate();
            lb.Items.Clear();
            foreach (var solution in solutions.Where(s => filter.Length == 0
                                                         || (s.Name ?? "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0
                                                         || (s.UniqueName ?? "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0))
            {
                lb.Items.Add(solution);
            }

            lb.EndUpdate();
            if (lb.Items.Count > 0 && lb.SelectedIndex < 0) lb.SelectedIndex = 0;
        }
    }
}
