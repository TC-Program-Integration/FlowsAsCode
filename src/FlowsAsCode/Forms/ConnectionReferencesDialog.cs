using FlowsAsCode.AppCode;
using FlowsAsCode.UI.Guided;
using Microsoft.Xrm.Sdk;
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
    /// Lists connection references for a solution or selected flow(s) and lets the user bind, clear, copy, or open them
    /// </summary>
    public class ConnectionReferencesDialog : Form
    {
        private readonly IOrganizationService service;
        private readonly List<ConnectionReferenceItem> items;
        private readonly string environmentId;
        private readonly Guid? solutionId;
        private readonly string folder;
        private readonly string environmentName;
        private readonly ListView lv;
        private readonly TextBox txtDetails;
        private readonly ToolTip tips = new ToolTip();

        public ConnectionReferencesDialog(
            IOrganizationService service,
            IEnumerable<ConnectionReferenceItem> items,
            string scopeTitle,
            string environmentId = null,
            Guid? solutionId = null,
            string folder = null,
            string environmentName = null)
        {
            this.service = service ?? throw new ArgumentNullException(nameof(service));
            this.items = (items ?? Enumerable.Empty<ConnectionReferenceItem>()).ToList();
            this.environmentId = environmentId;
            this.solutionId = solutionId;
            this.folder = folder;
            this.environmentName = environmentName;

            Text = @"Connection references";
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(Look.Px(1040), Look.Px(600));
            MinimumSize = new Size(Look.Px(740), Look.Px(440));
            ShowIcon = false;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.None;
            Font = Look.Body;
            BackColor = Look.Page;
            ForeColor = Look.Ink;

            var unboundCount = this.items.Count(i => !i.IsBound);
            var summary = unboundCount > 0
                ? $"{unboundCount} unbound connection reference(s) need a connection before flows using them can be turned on."
                : "All listed connection references are bound to a connection.";

            var top = new VStack
            {
                Dock = DockStyle.Top,
                Inset = new Padding(Look.Px(18), Look.Px(16), Look.Px(18), Look.Px(10)),
                Gap = Look.Px(4),
                BackColor = Look.Page
            };
            top.Controls.Add(Ui.Heading(scopeTitle));
            top.Controls.Add(Ui.Muted(summary));

            lv = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                HideSelection = false,
                MultiSelect = false,
                ShowItemToolTips = true,
                BorderStyle = BorderStyle.None,
                Font = Look.Body,
                BackColor = Look.Surface,
                ForeColor = Look.Ink
            };
            ListViewHelpers.FitColumns(lv,
                new ColumnSpec("Status", 100, 0),
                new ColumnSpec("Display Name", 180, 2),
                new ColumnSpec("Logical Name", 180, 2),
                new ColumnSpec("Connector", 140, 1),
                new ColumnSpec("Connection ID", 130, 1),
                new ColumnSpec("Used In Flows", 200, 2));
            ListViewHelpers.EnableDoubleBuffer(lv);
            lv.SelectedIndexChanged += (s, e) =>
            {
                ShowDetails();
                UpdateButtons();
            };
            lv.DoubleClick += (s, e) => PromptBindSelected();

            var menu = new ContextMenuStrip();
            var miBind = new ToolStripMenuItem("Bind / Change connection...", null, (s, e) => PromptBindSelected());
            var miClear = new ToolStripMenuItem("Clear connection", null, (s, e) => ClearSelected());
            var miCopy = new ToolStripMenuItem("Copy Connection ID", null, (s, e) => CopySelectedId());
            var miOpen = new ToolStripMenuItem("Open in Power Apps", null, (s, e) => OpenSelectedInPowerApps());
            menu.Items.AddRange(new ToolStripItem[] { miBind, miClear, new ToolStripSeparator(), miCopy, miOpen });
            menu.Opening += (s, e) =>
            {
                var current = SelectedItem;
                if (current == null)
                {
                    e.Cancel = true;
                    return;
                }

                miBind.Enabled = !current.IsManaged;
                miClear.Enabled = !current.IsManaged && current.IsBound;
                miCopy.Enabled = current.IsBound;
                miOpen.Enabled = GetPowerAppsUrl(current) != null;
            };
            lv.ContextMenuStrip = menu;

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

            var listPad = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Look.Px(18), 0, Look.Px(18), Look.Px(10)), BackColor = Look.Page };
            var listFrame = new Panel { Dock = DockStyle.Fill, Padding = new Padding(1), BackColor = Look.Line };
            listFrame.Controls.Add(lv);
            listPad.Controls.Add(listFrame);

            var detailsPad = new Panel { Dock = DockStyle.Bottom, Height = Look.Px(108), Padding = new Padding(Look.Px(18), 0, Look.Px(18), Look.Px(10)), BackColor = Look.Page };
            detailsPad.Controls.Add(txtDetails);

            BtnBind = Ui.Secondary("Bind / Change connection...", PromptBindSelected);
            BtnClear = Ui.Secondary("Clear connection", ClearSelected);
            BtnCopy = Ui.Secondary("Copy Connection ID", CopySelectedId);
            BtnOpenPowerApps = Ui.Secondary("Open in Power Apps", OpenSelectedInPowerApps);
            var btnClose = Ui.Primary("Close");
            btnClose.DialogResult = DialogResult.Cancel;

            tips.SetToolTip(BtnBind, @"Bind the selected connection reference to an existing or custom Connection ID");
            tips.SetToolTip(BtnClear, @"Remove the Connection ID binding from the selected connection reference");
            tips.SetToolTip(BtnCopy, @"Copy the full Connection ID GUID to the clipboard");
            tips.SetToolTip(BtnOpenPowerApps, @"Open this connection reference in Power Apps");
            tips.SetToolTip(btnClose, @"Close this window");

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
            bottom.Controls.AddRange(new Control[] { BtnBind, BtnClear, BtnCopy, BtnOpenPowerApps, btnClose });
            bottom.Layout += (s, e) =>
            {
                var edge = Look.Px(18);
                BtnBind.Location = new Point(edge, (bottom.Height - BtnBind.Height) / 2);
                BtnClear.Location = new Point(BtnBind.Right + Look.Px(6), (bottom.Height - BtnClear.Height) / 2);
                BtnCopy.Location = new Point(BtnClear.Right + Look.Px(6), (bottom.Height - BtnCopy.Height) / 2);
                BtnOpenPowerApps.Location = new Point(BtnCopy.Right + Look.Px(6), (bottom.Height - BtnOpenPowerApps.Height) / 2);
                btnClose.Location = new Point(bottom.Width - edge - btnClose.Width, (bottom.Height - btnClose.Height) / 2);
            };

            Controls.Add(listPad);
            Controls.Add(detailsPad);
            Controls.Add(top);
            Controls.Add(bottom);
            CancelButton = btnClose;

            Fill();
            Native.WatchTheme(this);
        }

        public Button BtnBind { get; }

        public Button BtnClear { get; }

        public Button BtnCopy { get; }

        public Button BtnOpenPowerApps { get; }

        public bool Changed { get; private set; }

        public IReadOnlyList<ConnectionReferenceItem> Items => items;

        public ConnectionReferenceItem SelectedItem => lv.SelectedItems.Count == 1 ? (ConnectionReferenceItem)lv.SelectedItems[0].Tag : null;

        /// <summary>
        /// Truncates long connection ids for display in the table
        /// </summary>
        public static string TruncateConnectionId(string connectionId)
        {
            if (string.IsNullOrWhiteSpace(connectionId)) return "(Unbound)";

            var trimmed = connectionId.Trim();
            return trimmed.Length > 16 ? $"{trimmed.Substring(0, 8)}...{trimmed.Substring(trimmed.Length - 4)}" : trimmed;
        }

        /// <summary>
        /// Binds the specified item to a connection id in Dataverse and persists the mapping when a folder is configured
        /// </summary>
        public void BindItem(ConnectionReferenceItem item, string connectionId)
        {
            if (item == null) throw new ArgumentNullException(nameof(item));

            var refService = new ConnectionReferenceService(service);
            refService.Bind(item.Id, connectionId);
            item.ConnectionId = connectionId.Trim();
            Changed = true;

            if (!string.IsNullOrWhiteSpace(folder))
            {
                try
                {
                    var config = ConnectionReferenceConfig.Load(folder, environmentName);
                    config.Set(item.LogicalName, item.DisplayName, item.ConnectorId, item.ConnectionId);
                    config.Save(folder, environmentName);
                }
                catch (Exception)
                {
                    // Config persistence is best-effort after Dataverse update succeeds
                }
            }

            Fill(item.Id);
        }

        /// <summary>
        /// Clears the connection binding on the specified item in Dataverse
        /// </summary>
        public void ClearItem(ConnectionReferenceItem item)
        {
            if (item == null) throw new ArgumentNullException(nameof(item));

            var refService = new ConnectionReferenceService(service);
            refService.Clear(item.Id);
            item.ConnectionId = null;
            Changed = true;
            Fill(item.Id);
        }

        private void ClearSelected()
        {
            var item = SelectedItem;
            if (item == null || item.IsManaged || !item.IsBound) return;

            var answer = MessageBox.Show(this,
                $"Clear the connection binding on '{item.DisplayName ?? item.LogicalName}' ({item.LogicalName})?\n\n"
                + "Flows using this reference cannot be turned on until it is bound again.",
                @"Clear connection",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes) return;

            try
            {
                ClearItem(item);
            }
            catch (Exception error)
            {
                MessageBox.Show(this, $"The connection couldn't be cleared: {error.Message}", @"Clear connection", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void CopySelectedId()
        {
            var item = SelectedItem;
            if (item == null || !item.IsBound) return;

            Clipboard.SetText(item.ConnectionId);
        }

        private void Fill(Guid? selectId = null)
        {
            var selectedId = selectId ?? SelectedItem?.Id;
            lv.BeginUpdate();
            lv.Items.Clear();
            foreach (var item in items)
            {
                var statusText = item.IsBound ? "✔ Bound" : "⚠ Unbound";
                var row = new ListViewItem(statusText) { Tag = item, UseItemStyleForSubItems = true };
                row.SubItems.Add(item.DisplayName ?? item.LogicalName ?? string.Empty);
                row.SubItems.Add(item.LogicalName ?? string.Empty);
                row.SubItems.Add(item.ConnectorName);
                row.SubItems.Add(TruncateConnectionId(item.ConnectionId));
                row.SubItems.Add(item.UsedByFlowNames != null && item.UsedByFlowNames.Count > 0 ? string.Join(", ", item.UsedByFlowNames) : string.Empty);
                row.ToolTipText = item.IsBound ? item.ConnectionId : "Unbound: configure a connection before turning on flows that use this reference.";
                if (!item.IsBound) row.ForeColor = Theme.RowConflict;
                lv.Items.Add(row);
                if (selectedId.HasValue && item.Id == selectedId.Value) row.Selected = true;
            }
            lv.EndUpdate();

            if (lv.Items.Count > 0 && lv.SelectedItems.Count == 0)
            {
                lv.Items[0].Selected = true;
            }

            ShowDetails();
            UpdateButtons();
        }

        private string GetPowerAppsUrl(ConnectionReferenceItem item)
        {
            return item == null ? null : PowerAutomateLinks.ConnectionReferenceUrl(environmentId, solutionId, item.Id);
        }

        private void OpenSelectedInPowerApps()
        {
            var item = SelectedItem;
            var url = GetPowerAppsUrl(item);
            if (url == null)
            {
                MessageBox.Show(this,
                    @"XrmToolBox needs the Power Platform environment id and a loaded solution to open this connection reference directly.",
                    @"Open in Power Apps",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            using (Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }))
            {
            }
        }

        private void PromptBindSelected()
        {
            var item = SelectedItem;
            if (item == null || item.IsManaged) return;

            List<ConnectionReferenceItem> reusable;
            try
            {
                reusable = new ConnectionReferenceService(service)
                    .GetExistingReferencesForConnector(item.ConnectorId)
                    .Where(r => r.Id != item.Id)
                    .ToList();
            }
            catch (Exception error)
            {
                MessageBox.Show(this, $"Existing connections couldn't be read: {error.Message}", @"Bind connection", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            using (var prompt = new BindConnectionDialog(item, reusable))
            {
                if (prompt.ShowDialog(this) != DialogResult.OK) return;

                try
                {
                    BindItem(item, prompt.ConnectionId);
                }
                catch (Exception error)
                {
                    MessageBox.Show(this, $"The connection couldn't be bound: {error.Message}", @"Bind connection", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void ShowDetails()
        {
            var item = SelectedItem;
            if (item == null)
            {
                txtDetails.Text = string.Empty;
                return;
            }

            var lines = new List<string>
            {
                $"Display Name: {item.DisplayName ?? item.LogicalName}   |   Logical Name: {item.LogicalName}",
                $"Connector: {item.ConnectorName} ({item.ConnectorId ?? "unknown"})",
                $"Connection ID: {(item.IsBound ? item.ConnectionId : "(Unbound)")}   |   Managed: {(item.IsManaged ? "Yes" : "No")}"
            };
            if (!string.IsNullOrWhiteSpace(item.Description))
            {
                lines.Add($"Description: {item.Description}");
            }

            if (item.UsedByFlowNames != null && item.UsedByFlowNames.Count > 0)
            {
                lines.Add($"Used in flows: {string.Join(", ", item.UsedByFlowNames)}");
            }

            txtDetails.Text = string.Join(Environment.NewLine, lines);
        }

        private void UpdateButtons()
        {
            var item = SelectedItem;
            BtnBind.Enabled = item != null && !item.IsManaged;
            BtnClear.Enabled = item != null && !item.IsManaged && item.IsBound;
            BtnCopy.Enabled = item != null && item.IsBound;
            BtnOpenPowerApps.Enabled = item != null && GetPowerAppsUrl(item) != null;
            if (BtnBind is FlatButton fbBind) fbBind.Apply();
            if (BtnClear is FlatButton fbClear) fbClear.Apply();
            if (BtnCopy is FlatButton fbCopy) fbCopy.Apply();
            if (BtnOpenPowerApps is FlatButton fbOpen) fbOpen.Apply();
        }
    }

    /// <summary>
    /// Modal dialog to bind a connection reference by reusing an existing connection or entering a Connection ID GUID
    /// </summary>
    public class BindConnectionDialog : Form
    {
        private readonly ComboBox cmbExisting;
        private readonly TextBox txtConnectionId;
        private readonly Button btnOk;

        public BindConnectionDialog(ConnectionReferenceItem item, IEnumerable<ConnectionReferenceItem> reusableReferences)
        {
            if (item == null) throw new ArgumentNullException(nameof(item));

            var existing = (reusableReferences ?? Enumerable.Empty<ConnectionReferenceItem>()).ToList();

            Text = @"Bind / Change Connection";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowIcon = false;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.None;
            Font = Look.Body;
            BackColor = Look.Page;
            ForeColor = Look.Ink;
            Size = new Size(Look.Px(580), Look.Px(340));

            var lblInfo = new VStack
            {
                Dock = DockStyle.Top,
                Inset = new Padding(Look.Px(18), Look.Px(16), Look.Px(18), Look.Px(8)),
                Gap = Look.Px(2),
                BackColor = Look.Page
            };
            lblInfo.Controls.Add(Ui.Heading(item.DisplayName ?? item.LogicalName));
            lblInfo.Controls.Add(Ui.Muted($"{item.LogicalName} · Connector: {item.ConnectorName}"));

            var lblSource = new System.Windows.Forms.Label
            {
                Dock = DockStyle.Top,
                Height = 24,
                Padding = new Padding(8, 6, 8, 0),
                Text = @"Reuse existing connection or enter a Connection ID:"
            };

            cmbExisting = new ComboBox
            {
                Dock = DockStyle.Top,
                DropDownStyle = ComboBoxStyle.DropDownList
            };
            foreach (var r in existing)
            {
                cmbExisting.Items.Add(new ReusableChoice(r));
            }
            cmbExisting.Items.Add(@"Enter Connection ID GUID");

            var pnlCombo = new Panel { Dock = DockStyle.Top, Height = 30, Padding = new Padding(8, 2, 8, 0) };
            pnlCombo.Controls.Add(cmbExisting);

            var lblCustom = new System.Windows.Forms.Label
            {
                Dock = DockStyle.Top,
                Height = 24,
                Padding = new Padding(8, 6, 8, 0),
                Text = @"Enter Connection ID GUID:"
            };

            txtConnectionId = new TextBox
            {
                Dock = DockStyle.Top,
                Font = Look.Body,
                BackColor = Look.Surface,
                ForeColor = Look.Ink,
                Text = item.ConnectionId ?? string.Empty
            };
            Native.StyleInput(txtConnectionId);
            var pnlText = new Panel { Dock = DockStyle.Top, Height = Look.Px(34), Padding = new Padding(Look.Px(18), Look.Px(2), Look.Px(18), 0), BackColor = Look.Page };
            pnlText.Controls.Add(txtConnectionId);

            btnOk = Ui.Primary("OK");
            btnOk.DialogResult = DialogResult.OK;
            var btnCancel = Ui.Secondary("Cancel");
            btnCancel.DialogResult = DialogResult.Cancel;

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

            Controls.Add(bottom);
            Controls.Add(pnlText);
            Controls.Add(lblCustom);
            Controls.Add(pnlCombo);
            Controls.Add(lblSource);
            Controls.Add(lblInfo);

            AcceptButton = btnOk;
            CancelButton = btnCancel;

            cmbExisting.SelectedIndexChanged += (s, e) =>
            {
                if (cmbExisting.SelectedItem is ReusableChoice choice)
                {
                    txtConnectionId.Text = choice.Item.ConnectionId;
                }
            };
            txtConnectionId.TextChanged += (s, e) => UpdateOk();

            cmbExisting.SelectedIndex = existing.Count > 0 ? 0 : cmbExisting.Items.Count - 1;
            if (existing.Count == 0) txtConnectionId.Text = item.ConnectionId ?? string.Empty;
            UpdateOk();
            Native.WatchTheme(this);
        }

        public string ConnectionId => txtConnectionId.Text.Trim();

        private void UpdateOk()
        {
            btnOk.Enabled = !string.IsNullOrWhiteSpace(txtConnectionId.Text);
            if (btnOk is FlatButton fb) fb.Apply();
        }

        private sealed class ReusableChoice
        {
            public ReusableChoice(ConnectionReferenceItem item)
            {
                Item = item;
            }

            public ConnectionReferenceItem Item { get; }

            public override string ToString()
            {
                var name = string.IsNullOrWhiteSpace(Item.DisplayName) ? Item.LogicalName : Item.DisplayName;
                return $"Reuse connection from existing reference: {name} ({Item.ConnectionId})";
            }
        }
    }
}
