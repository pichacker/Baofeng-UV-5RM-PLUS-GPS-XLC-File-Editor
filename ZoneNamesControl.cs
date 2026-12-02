using System;
using System.Drawing;
using System.Globalization;
using System.Text;
using System.Windows.Forms;

namespace BaofengXlcFileEditor
{
    // Independent staging area: only 14-byte zone-name fields may be edited.
    public class ZoneNamesControl : UserControl
    {
        private const int ZoneBase = 0x7A90;
        private const int ZoneSize = 0x98;
        private const int NameOffset = 0x88;
        private readonly byte[] staged;
        private byte[] baseline;
        private readonly DataGridView grid = new DataGridView();
        private bool loading;
        public event EventHandler ApplyRequested;
        public event EventHandler CancelRequested;
        public byte[] ResultBytes { get { return staged; } }

        public ZoneNamesControl(byte[] source)
        {
            if (source == null || source.Length < ZoneBase + 10 * ZoneSize)
                throw new ArgumentException("The file does not contain all ten zone records.");
            staged = (byte[])source.Clone();
            baseline = (byte[])source.Clone();
            BuildUi();
            Populate();
        }
        private void BuildUi()
        {
            Dock = DockStyle.Fill;
            Panel top = new Panel(); top.Dock = DockStyle.Top; top.Height = 60;
            Label info = new Label(); info.Location = new Point(12, 12); info.AutoSize = true;
            info.Text = "Edit zone names below (up to 14 printable ASCII characters).";
            Label hint = new Label(); hint.Location = new Point(12, 34); hint.AutoSize = true;
            hint.Text = "Apply to editor, then use Save As to write a copy.";
            top.Controls.Add(info); top.Controls.Add(hint);
            Panel bottom = new Panel(); bottom.Dock = DockStyle.Bottom; bottom.Height = 50;
            Button apply = new Button(); apply.Text = "Apply to editor";
            apply.Location = new Point(12, 10); apply.Size = new Size(130, 30);
            apply.Click += apply_Click;
            Button discard = new Button(); discard.Text = "Discard staged";
            discard.Location = new Point(152, 10); discard.Size = new Size(120, 30);
            discard.Click += discard_Click;
            bottom.Controls.Add(apply); bottom.Controls.Add(discard);
            grid.Dock = DockStyle.Fill; grid.AllowUserToAddRows = false; grid.AllowUserToDeleteRows = false;
            grid.AllowUserToResizeRows = false; grid.RowHeadersVisible = false; grid.AutoGenerateColumns = false;
            grid.EditMode = DataGridViewEditMode.EditOnEnter;
            AddColumn("Zone", 80, true);
            AddColumn("Zone name", 260, false);
            AddColumn("Stored channel count", 150, true);
            grid.CellValidating += grid_CellValidating;
            grid.CellValueChanged += grid_CellValueChanged;
            Controls.Add(grid); Controls.Add(bottom); Controls.Add(top);
        }
        private void AddColumn(string header, int width, bool readOnly)
        {
            DataGridViewTextBoxColumn column = new DataGridViewTextBoxColumn();
            column.HeaderText = header; column.Width = width; column.ReadOnly = readOnly;
            column.SortMode = DataGridViewColumnSortMode.NotSortable; grid.Columns.Add(column);
        }
        private string DecodeName(int z)
        {
            int off = ZoneBase + z * ZoneSize + NameOffset;
            StringBuilder text = new StringBuilder(14);
            for (int i = 0; i < 14 && staged[off + i] != 0; i++)
            {
                byte b = staged[off + i];
                text.Append(b >= 0x20 && b <= 0x7E ? (char)b : '.');
            }
            return text.ToString();
        }
        private void Populate()
        {
            loading = true;
            try
            {
                grid.Rows.Clear();
                for (int z = 0; z < 10; z++)
                {
                    int r = grid.Rows.Add();
                    grid.Rows[r].Tag = z;
                    grid.Rows[r].Cells[0].Value = (z + 1).ToString(CultureInfo.InvariantCulture);
                    grid.Rows[r].Cells[1].Value = DecodeName(z);
                    grid.Rows[r].Cells[2].Value = staged[ZoneBase + z * ZoneSize].ToString(CultureInfo.InvariantCulture);
                }
            }
            finally { loading = false; }
        }
        private void grid_CellValidating(object sender, DataGridViewCellValidatingEventArgs e)
        {
            if (loading || e.RowIndex < 0 || e.ColumnIndex != 1) return;
            string text = Convert.ToString(e.FormattedValue, CultureInfo.InvariantCulture) ?? String.Empty;
            string old = Convert.ToString(grid.Rows[e.RowIndex].Cells[1].Value, CultureInfo.InvariantCulture) ?? String.Empty;
            if (text == old) return; // Preserve untouched non-ASCII bytes as-is.
            bool valid = text.Length <= 14;
            foreach (char c in text) if (c < 0x20 || c > 0x7E) valid = false;
            if (!valid)
            {
                e.Cancel = true;
                MessageBox.Show(this, "Zone names must contain no more than 14 printable ASCII characters.",
                    "Invalid zone name", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        private void grid_CellValueChanged(object sender, DataGridViewCellEventArgs e)
        {
            if (loading || e.RowIndex < 0 || e.ColumnIndex != 1) return;
            if (!(grid.Rows[e.RowIndex].Tag is int)) return;
            int z = (int)grid.Rows[e.RowIndex].Tag;
            string text = Convert.ToString(grid.Rows[e.RowIndex].Cells[1].Value, CultureInfo.InvariantCulture) ?? String.Empty;
            if (text == DecodeName(z) || text.Length > 14) return;
            foreach (char c in text) if (c < 0x20 || c > 0x7E) return;
            int off = ZoneBase + z * ZoneSize + NameOffset;
            for (int i = 0; i < 14; i++) staged[off + i] = i < text.Length ? (byte)text[i] : (byte)0;
        }
        public bool FinishEdits() { return grid.EndEdit(); }
        public bool HasPendingChanges()
        {
            for (int i = 0; i < staged.Length; i++) if (staged[i] != baseline[i]) return true;
            return false;
        }
        public void AcceptChanges(byte[] applied)
        {
            if (applied == null || applied.Length != staged.Length) throw new ArgumentException("Invalid applied data.");
            Array.Copy(applied, staged, staged.Length);
            baseline = (byte[])staged.Clone();
            Populate();
        }
        private void apply_Click(object sender, EventArgs e)
        {
            if (!FinishEdits()) return;
            if (ApplyRequested != null) ApplyRequested(this, EventArgs.Empty);
        }
        private void discard_Click(object sender, EventArgs e)
        {
            if (CancelRequested != null) CancelRequested(this, EventArgs.Empty);
        }
    }
}
