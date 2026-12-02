using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace BaofengXlcFileEditor
{
    // Modal, staged editor. Nothing reaches the main buffer until Apply is clicked.
    public class ChannelsForm : UserControl
    {
        private const int BaseOffset = 0x80;
        private const int ChannelSize = 48;
        private const int Count = 640;
        private readonly byte[] staged;
        private readonly string sourcePath;
        private readonly Func<string> getComparisonPath;
        private byte[] baseline;
        private const int ZoneBase = 0x7A90;
        private const int ZoneSize = 0x98; // Inferred from the supplied file.
        private readonly DataGridView grid = new DataGridView();
        public event EventHandler ApplyRequested;
        public event EventHandler CancelRequested;
        private readonly ComboBox mode = new ComboBox();
        private readonly ComboBox zone = new ComboBox();
        private readonly Label zoneLabel = new Label();
        private readonly Label selectedZoneNameLabel = new Label();
        private bool loading;
        private int displayedZone = 0;
        private static readonly string[] Tones = new string[] {
            "Off", "67.0", "69.3", "71.9", "74.4", "77.0", "79.7", "82.5", "85.4",
            "88.5", "91.5", "94.8", "97.4", "100.0", "103.5", "107.2", "110.9",
            "114.8", "118.8", "123.0", "127.3", "131.8", "136.5", "141.3", "146.2",
            "151.4", "156.7", "159.8", "162.2", "165.5", "167.9", "171.3", "173.8",
            "177.3", "179.9", "183.5", "186.2", "189.9", "192.8", "196.6", "199.5",
            "203.5", "206.5", "210.7", "218.1", "225.7", "229.1", "233.6", "241.8",
            "250.3", "254.1" };

        public byte[] ResultBytes { get { return staged; } }

        public ChannelsForm(byte[] source, string sourceFilePath, Func<string> comparisonPathProvider)
        {
            sourcePath = sourceFilePath;
            getComparisonPath = comparisonPathProvider;
            if (source == null || source.Length < ZoneBase + 10 * ZoneSize)
                throw new ArgumentException("The file does not contain the complete zone metadata area.");
            staged = (byte[])source.Clone();
            baseline = (byte[])source.Clone();
            BuildUi();
            loading = true;
            mode.SelectedIndex = (staged[0x73] & 0x04) == 0 ? 0 : 1;
            zone.SelectedIndex = 0;
            loading = false;
            RefreshRows();
        }

        public bool FinishEdits()
        {
            return grid.EndEdit();
        }
        public bool HasPendingChanges()
        {
            if (staged.Length != baseline.Length) return true;
            for (int i = 0; i < staged.Length; i++) if (staged[i] != baseline[i]) return true;
            return false;
        }
        public void AcceptChanges(byte[] applied)
        {
            if (applied == null || applied.Length != staged.Length) throw new ArgumentException("Invalid applied data.");
            Array.Copy(applied, staged, staged.Length);
            baseline = (byte[])staged.Clone();
        }
        private void BuildUi()
        {
            Text = "Memory channels";
            Dock = DockStyle.Fill;
            Panel top = new Panel(); top.Dock = DockStyle.Top; top.Height = 77;
            Label modeLabel = new Label(); modeLabel.Text = "Memory layout:"; modeLabel.AutoSize = true;
            modeLabel.Location = new Point(10, 14);
            mode.DropDownStyle = ComboBoxStyle.DropDownList; mode.Location = new Point(105, 10);
            mode.Width = 180; mode.Items.AddRange(new object[] { "All 640 channels", "10 zones of 64" });
            mode.SelectedIndexChanged += mode_SelectedIndexChanged;
            zoneLabel.Text = "Zone:"; zoneLabel.AutoSize = true; zoneLabel.Location = new Point(305, 14);
            zone.DropDownStyle = ComboBoxStyle.DropDownList; zone.Location = new Point(350, 10); zone.Width = 100;
            for (int i = 1; i <= 10; i++) zone.Items.Add("Zone " + i.ToString(CultureInfo.InvariantCulture));
            zone.SelectedIndexChanged += zone_SelectedIndexChanged;
            selectedZoneNameLabel.AutoSize = true;
            selectedZoneNameLabel.Location = new Point(470, 14);
            selectedZoneNameLabel.Text = "Zone name:";
            Label info = new Label(); info.Location = new Point(10, 43); info.AutoSize = true;
            info.Text = "Edit cells, then Apply. Frequencies: MHz; CTCSS: Hz; empty means all 48 bytes are zero.";
            top.Controls.Add(modeLabel); top.Controls.Add(mode); top.Controls.Add(zoneLabel); top.Controls.Add(zone);
            top.Controls.Add(selectedZoneNameLabel); top.Controls.Add(info);
            Panel bottom = new Panel(); bottom.Dock = DockStyle.Bottom; bottom.Height = 75;
            Button apply = new Button(); apply.Text = "Apply to editor"; apply.Location = new Point(10, 8); apply.Size = new Size(130, 30);
            apply.Click += apply_Click;
            Button cancel = new Button(); cancel.Text = "Discard staged"; cancel.Location = new Point(150, 8); cancel.Size = new Size(90, 30);
            cancel.Click += cancel_Click;
            Button export = new Button(); export.Text = "Export CSV"; export.Location = new Point(250, 8); export.Size = new Size(110, 30);
            export.Click += export_Click;
            Button import = new Button(); import.Text = "Import CSV"; import.Location = new Point(370, 8); import.Size = new Size(110, 30);
            import.Click += import_Click;
            Label caution = new Label(); caution.Location = new Point(10, 47); caution.Size = new Size(1150, 22);
            caution.ForeColor = Color.DarkRed;
            caution.Text = "Membership and bitmap update on Apply. CTDTCS uses byte +0x11 bit 0; verify the result in CPS.";
            bottom.Controls.Add(apply); bottom.Controls.Add(cancel); bottom.Controls.Add(export); bottom.Controls.Add(import); bottom.Controls.Add(caution);
            grid.Dock = DockStyle.Fill; grid.AllowUserToAddRows = false; grid.AllowUserToDeleteRows = false;
            grid.AllowUserToResizeRows = false; grid.RowHeadersVisible = false; grid.AutoGenerateColumns = false;
            grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            grid.EditMode = DataGridViewEditMode.EditOnEnter;
            AddText("Memory", 65, true); AddText("Zone", 55, true); AddText("Zone ch", 65, true);
            AddText("RX MHz", 100, false); AddText("TX MHz", 100, false);
            AddCombo("RX CTCSS Hz", 105, Tones); AddCombo("TX CTCSS Hz", 105, Tones);
            AddCombo("Power", 75, new string[] { "Low", "High" });
            AddCombo("Bandwidth", 90, new string[] { "Narrow", "Wide" });
            AddCombo("CTDTCS", 80, new string[] { "Off", "On" });
            AddText("Name (ASCII)", 150, false); AddText("State", 85, true);
            grid.CellValidating += grid_CellValidating;
            grid.CellValueChanged += grid_CellValueChanged;
            grid.CurrentCellDirtyStateChanged += grid_CurrentCellDirtyStateChanged;
            grid.DataError += grid_DataError;
            Controls.Add(grid); Controls.Add(bottom); Controls.Add(top);
        }

        private void AddText(string header, int width, bool readOnly)
        {
            DataGridViewTextBoxColumn col = new DataGridViewTextBoxColumn();
            col.Name = "col" + grid.Columns.Count.ToString(CultureInfo.InvariantCulture);
            col.HeaderText = header; col.Width = width; col.ReadOnly = readOnly;
            col.SortMode = DataGridViewColumnSortMode.NotSortable; grid.Columns.Add(col);
        }
        private void AddCombo(string header, int width, string[] items)
        {
            DataGridViewComboBoxColumn col = new DataGridViewComboBoxColumn();
            col.Name = "col" + grid.Columns.Count.ToString(CultureInfo.InvariantCulture);
            col.HeaderText = header; col.Width = width; col.SortMode = DataGridViewColumnSortMode.NotSortable;
            foreach (string item in items) col.Items.Add(item);
            grid.Columns.Add(col);
        }
        private void SetComboCell(DataGridViewRow row, int column, string value)
        {
            DataGridViewComboBoxCell cell = (DataGridViewComboBoxCell)row.Cells[column];
            if (!cell.Items.Contains(value)) cell.Items.Add(value); // Preserve uncommon / unrecognized values.
            cell.Value = value;
        }
        private void RefreshRows()
        {
            loading = true;
            try
            {
                bool zoned = (staged[0x73] & 0x04) != 0;
                zone.Visible = zoned; zoneLabel.Visible = zoned; selectedZoneNameLabel.Visible = zoned;
                if (zoned)
                {
                    displayedZone = Math.Max(zone.SelectedIndex, 0);
                    string zoneName = DecodeZoneName(displayedZone);
                    selectedZoneNameLabel.Text = "Zone name: " + (zoneName.Length == 0 ? "(unnamed)" : zoneName);
                }
                int start = zoned ? displayedZone * 64 : 0;
                int end = zoned ? start + 64 : Count;
                grid.Rows.Clear();
                for (int i = start; i < end; i++)
                {
                    int rowIndex = grid.Rows.Add();
                    DataGridViewRow row = grid.Rows[rowIndex]; row.Tag = i;
                    int off = BaseOffset + i * ChannelSize;
                    row.Cells[0].Value = (i + 1).ToString(CultureInfo.InvariantCulture);
                    row.Cells[1].Value = (i / 64 + 1).ToString(CultureInfo.InvariantCulture);
                    row.Cells[2].Value = (i % 64 + 1).ToString(CultureInfo.InvariantCulture);
                    row.Cells[3].Value = DecodeFrequency(off);
                    row.Cells[4].Value = DecodeFrequency(off + 4);
                    SetComboCell(row, 5, DecodeTone(off + 8));
                    SetComboCell(row, 6, DecodeTone(off + 10));
                    SetComboCell(row, 7, (staged[off + 0x10] & 0x80) == 0 ? "Low" : "High");
                    SetComboCell(row, 8, (staged[off + 0x10] & 0x20) == 0 ? "Narrow" : "Wide");
                    SetComboCell(row, 9, (staged[off + 0x11] & 0x01) == 0 ? "Off" : "On");
                    row.Cells[10].Value = DecodeName(off + 0x20);
                    row.Cells[11].Value = IsEmpty(off) ? "Empty" : "Programmed";
                }
            }
            finally { loading = false; }
        }
        private string DecodeZoneName(int zoneIndex)
        {
            int off = ZoneBase + zoneIndex * ZoneSize + 0x88;
            StringBuilder text = new StringBuilder(14);
            for (int i = 0; i < 14 && staged[off + i] != 0; i++)
            {
                byte b = staged[off + i];
                text.Append(b >= 0x20 && b <= 0x7E ? (char)b : '.');
            }
            return text.ToString();
        }
        private bool IsEmpty(int off)
        {
            for (int i = 0; i < ChannelSize; i++) if (staged[off + i] != 0) return false;
            return true;
        }
        private string DecodeName(int off)
        {
            StringBuilder result = new StringBuilder(16);
            for (int i = 0; i < 16 && staged[off + i] != 0; i++)
            {
                byte b = staged[off + i]; result.Append(b >= 0x20 && b <= 0x7E ? (char)b : '.');
            }
            return result.ToString();
        }
        private string DecodeFrequency(int off)
        {
            int n = 0;
            for (int i = 3; i >= 0; i--)
            {
                int b = staged[off + i];
                if ((b >> 4) > 9 || (b & 15) > 9) return "INVALID BCD";
                n = n * 100 + (b >> 4) * 10 + (b & 15);
            }
            return (n / 100000m).ToString("F5", CultureInfo.InvariantCulture);
        }
        private bool TryFrequency(string text, out int units)
        {
            units = 0; decimal value;
            if (!Decimal.TryParse(text.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)) return false;
            if (value < 0 || value > 999.99999m) return false;
            decimal scaled = value * 100000m;
            if (Decimal.Truncate(scaled) != scaled) return false;
            units = (int)scaled; return true;
        }
        private void WriteFrequency(int off, int units)
        {
            for (int i = 0; i < 4; i++)
            {
                int pair = units % 100; staged[off + i] = (byte)(((pair / 10) << 4) | pair % 10); units /= 100;
            }
        }
        // The supplied example 11 09 => 110.9 Hz implies high-pair-first packed BCD.
        private string DecodeTone(int off)
        {
            int a = staged[off], b = staged[off + 1];
            if (a == 0 && b == 0) return "Off";
            if ((a >> 4) > 9 || (a & 15) > 9 || (b >> 4) > 9 || (b & 15) > 9)
                return "Raw " + a.ToString("X2") + " " + b.ToString("X2");
            int n = (a >> 4) * 1000 + (a & 15) * 100 + (b >> 4) * 10 + (b & 15);
            return (n / 10m).ToString("F1", CultureInfo.InvariantCulture);
        }
        private bool TryTone(string text, out int units)
        {
            units = 0; if (text == "Off") return true;
            decimal hz;
            if (!Decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out hz)) return false;
            if (hz < 0 || hz > 999.9m || Decimal.Truncate(hz * 10m) != hz * 10m) return false;
            units = (int)(hz * 10m); return true;
        }
        private void WriteTone(int off, int units)
        {
            int hi = units / 100, lo = units % 100;
            staged[off] = (byte)(((hi / 10) << 4) | hi % 10);
            staged[off + 1] = (byte)(((lo / 10) << 4) | lo % 10);
        }
        private void mode_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (loading || mode.SelectedIndex < 0) return;
            if (!FinishEdits())
            {
                loading = true; mode.SelectedIndex = (staged[0x73] & 4) != 0 ? 1 : 0; loading = false; return;
            }
            staged[0x73] = (byte)((staged[0x73] & 0xFB) | (mode.SelectedIndex == 1 ? 0x04 : 0));
            RefreshRows();
        }
        private void zone_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (loading || zone.SelectedIndex < 0 || (staged[0x73] & 4) == 0) return;
            if (!FinishEdits())
            {
                loading = true;
                zone.SelectedIndex = displayedZone;
                loading = false;
                return;
            }
            RefreshRows();
        }
        private void grid_CurrentCellDirtyStateChanged(object sender, EventArgs e)
        {
            if (!loading && grid.IsCurrentCellDirty && grid.CurrentCell is DataGridViewComboBoxCell)
                grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        }
        private void grid_CellValidating(object sender, DataGridViewCellValidatingEventArgs e)
        {
            if (loading || e.RowIndex < 0) return;
            int col = e.ColumnIndex;
            string text = Convert.ToString(e.FormattedValue, CultureInfo.InvariantCulture) ?? String.Empty;
            string old = Convert.ToString(grid.Rows[e.RowIndex].Cells[col].Value, CultureInfo.InvariantCulture) ?? String.Empty;
            if (text == old) return; // Keep untouched unknown/invalid values byte-for-byte.
            if (col == 3 || col == 4)
            {
                int n;
                if (!TryFrequency(text, out n))
                {
                    e.Cancel = true;
                    MessageBox.Show(this, "Enter 0 to 999.99999 MHz, with at most five decimal places and a decimal point.",
                        "Invalid frequency", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            else if (col == 10)
            {
                bool valid = text.Length <= 16;
                foreach (char c in text) if (c < 0x20 || c > 0x7E) valid = false;
                if (!valid)
                {
                    e.Cancel = true;
                    MessageBox.Show(this, "The name must contain no more than 16 printable ASCII characters.",
                        "Invalid name", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }
        private void grid_CellValueChanged(object sender, DataGridViewCellEventArgs e)
        {
            if (loading || e.RowIndex < 0 || e.ColumnIndex < 3 || e.ColumnIndex > 10) return;
            DataGridViewRow row = grid.Rows[e.RowIndex];
            if (!(row.Tag is int)) return;
            int off = BaseOffset + (int)row.Tag * ChannelSize;
            string text = Convert.ToString(row.Cells[e.ColumnIndex].Value, CultureInfo.InvariantCulture) ?? String.Empty;
            int value;
            switch (e.ColumnIndex)
            {
                case 3: if (text != DecodeFrequency(off) && TryFrequency(text, out value)) WriteFrequency(off, value); break;
                case 4: if (text != DecodeFrequency(off + 4) && TryFrequency(text, out value)) WriteFrequency(off + 4, value); break;
                case 5: if (text != DecodeTone(off + 8) && TryTone(text, out value)) WriteTone(off + 8, value); break;
                case 6: if (text != DecodeTone(off + 10) && TryTone(text, out value)) WriteTone(off + 10, value); break;
                case 7:
                    if (text == "High") staged[off + 0x10] |= 0x80;
                    else if (text == "Low") staged[off + 0x10] &= 0x7F;
                    break;
                case 8:
                    if (text == "Wide") staged[off + 0x10] |= 0x20;
                    else if (text == "Narrow") staged[off + 0x10] &= 0xDF;
                    break;
                case 9:
                    if (text == "On") staged[off + 0x11] |= 0x01;
                    else if (text == "Off") staged[off + 0x11] &= 0xFE;
                    break;
                case 10:
                    if (text != DecodeName(off + 0x20) && text.Length <= 16)
                    {
                        bool valid = true; foreach (char c in text) if (c < 0x20 || c > 0x7E) valid = false;
                        if (valid)
                            for (int i = 0; i < 16; i++) staged[off + 0x20 + i] = i < text.Length ? (byte)text[i] : (byte)0;
                    }
                    break;
            }
            row.Cells[11].Value = IsEmpty(off) ? "Empty" : "Programmed";
        }
        private void grid_DataError(object sender, DataGridViewDataErrorEventArgs e)
        {
            e.ThrowException = false;
            MessageBox.Show(this, "The selected cell value could not be used. The existing bytes have been preserved.",
                "Channel value", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        private bool SamePath(string a, string b)
        {
            return !String.IsNullOrEmpty(a) && !String.IsNullOrEmpty(b) &&
                String.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
        private void export_Click(object sender, EventArgs e)
        {
            if (!FinishEdits()) return;
            using (SaveFileDialog dialog = new SaveFileDialog())
            {
                dialog.Title = "Export all 640 channels to editable CSV";
                dialog.Filter = "CSV text files (*.csv)|*.csv";
                dialog.DefaultExt = "csv"; dialog.AddExtension = true; dialog.OverwritePrompt = true;
                dialog.FileName = "channels.csv";
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    if (!String.Equals(Path.GetExtension(dialog.FileName), ".csv", StringComparison.OrdinalIgnoreCase) ||
                        SamePath(dialog.FileName, sourcePath) ||
                        (getComparisonPath != null && SamePath(dialog.FileName, getComparisonPath())))
                    {
                        MessageBox.Show(this, "Choose a different .csv file; the source and comparison files cannot be overwritten.",
                            "Export channels", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    ChannelsCsv.Export(dialog.FileName, staged);
                    MessageBox.Show(this, "Exported all 640 channels, including staged channel edits.",
                        "Export channels", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "Could not export channel data:\r\n" + ex.Message,
                        "Export channels", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }
        private void import_Click(object sender, EventArgs e)
        {
            if (!FinishEdits()) return;
            using (OpenFileDialog dialog = new OpenFileDialog())
            {
                dialog.Title = "Import channel CSV into the current XLC";
                dialog.Filter = "CSV text files (*.csv)|*.csv|All files (*.*)|*.*";
                dialog.CheckFileExists = true;
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                byte[] previous = (byte[])staged.Clone();
                try
                {
                    int count;
                    byte[] result = ChannelsCsv.Import(dialog.FileName, staged, out count);
                    Array.Copy(result, staged, staged.Length);
                    RefreshRows();
                    MessageBox.Show(this, count.ToString(CultureInfo.InvariantCulture) +
                        " channel records imported into the staged editor. Apply to editor, then Save As an XLC copy.",
                        "Import channels", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    Array.Copy(previous, staged, staged.Length);
                    try { RefreshRows(); } catch { }
                    MessageBox.Show(this, "Import stopped; no CSV changes were applied:\r\n" + ex.Message,
                        "Import channels", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }
        private void apply_Click(object sender, EventArgs e)
        {
            if (!FinishEdits()) return;
            if (ApplyRequested != null) ApplyRequested(this, EventArgs.Empty);
        }
        private void cancel_Click(object sender, EventArgs e)
        {
            if (CancelRequested != null) CancelRequested(this, EventArgs.Empty);
        }
    }
}
