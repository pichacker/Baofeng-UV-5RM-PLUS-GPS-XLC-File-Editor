using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace BaofengXlcFileEditor
{
    public partial class EditorForm : Form
    {
        private const int BytesPerRow = 16;
        private const int SettingsEnd = 0x50;
        private const long MaximumFileBytes = 8L * 1024 * 1024;
        private byte[] fileBytes = new byte[0];
        private byte[] originalBytes = new byte[0];
        private byte[] highlightBaseline = new byte[0];
        private byte[] comparisonBytes = null;
        private bool showingComparison = false;
        private string comparisonPath = null;
        private int comparisonDifferences = 0;
        // Last selected byte / visited difference; -1 starts at a file boundary.
        private int navigationIndex = -1;
        private bool[,] fieldDirty = new bool[8, 2];
        private bool[] authorizedBytes = new bool[0];
        private string sourcePath = null;
        private bool bytesChanged = false;
        private bool settingsDirty = false;
        private bool loadingSettings = false;

        public EditorForm()
        {
            InitializeComponent();
            SetSettingsEnabled(false);
            UpdateComparisonInfo();
        }

        private void channelsMenuItem_Click(object sender, EventArgs e) { OpenChannels(); }
        private void channelsButton_Click(object sender, EventArgs e) { OpenChannels(); }

        private ChannelsForm memoryEditor;
        private ZoneNamesControl zoneNamesEditor;
        private const int ZoneBase = 0x7A90;
        private const int ZoneSize = 0x98;
        private const int ZoneEnd = ZoneBase + 10 * ZoneSize;

        private void OpenChannels()
        {
            if (sourcePath == null)
            {
                MessageBox.Show(this, "Open an XLC file first.", "Memory channels",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            tabControl.SelectedTab = memoryTab;
        }

        private void CreateMemoryEditor()
        {
            if (memoryEditor != null)
            {
                memoryTab.Controls.Remove(memoryEditor);
                memoryEditor.Dispose();
            }
            memoryEditor = new ChannelsForm(fileBytes, sourcePath, delegate { return comparisonPath; });
            memoryEditor.ApplyRequested += memoryEditor_ApplyRequested;
            memoryEditor.CancelRequested += memoryEditor_CancelRequested;
            memoryTab.Controls.Add(memoryEditor);
        }
        private void memoryEditor_ApplyRequested(object sender, EventArgs e) { CommitMemoryEdits(); }
        private void memoryEditor_CancelRequested(object sender, EventArgs e)
        {
            if (!memoryEditor.FinishEdits()) return;
            if (memoryEditor.HasPendingChanges() && MessageBox.Show(this, "Discard staged memory and zone edits?",
                "Discard staged edits", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            CreateMemoryEditor();
        }
        private bool ResolveMemoryPending()
        {
            if (memoryEditor == null || tabControl.SelectedTab != memoryTab) return true;
            if (!memoryEditor.FinishEdits()) return false;
            if (!memoryEditor.HasPendingChanges()) return true;
            DialogResult choice = MessageBox.Show(this,
                "Apply staged memory and zone edits?\r\n\r\nYes: apply. No: discard. Cancel: return to memory settings.",
                "Pending memory edits", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (choice == DialogResult.Cancel) return false;
            if (choice == DialogResult.Yes) return CommitMemoryEdits();
            CreateMemoryEditor();
            return true;
        }
        private void CreateZoneNamesEditor()
        {
            if (zoneNamesEditor != null)
            {
                zoneNamesTab.Controls.Remove(zoneNamesEditor);
                zoneNamesEditor.Dispose();
            }
            zoneNamesEditor = new ZoneNamesControl(fileBytes);
            zoneNamesEditor.ApplyRequested += zoneNamesEditor_ApplyRequested;
            zoneNamesEditor.CancelRequested += zoneNamesEditor_CancelRequested;
            zoneNamesTab.Controls.Add(zoneNamesEditor);
        }
        private void zoneNamesEditor_ApplyRequested(object sender, EventArgs e) { CommitZoneNames(); }
        private void zoneNamesEditor_CancelRequested(object sender, EventArgs e)
        {
            if (!zoneNamesEditor.FinishEdits()) return;
            if (zoneNamesEditor.HasPendingChanges() && MessageBox.Show(this, "Discard staged zone-name edits?",
                "Discard staged edits", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            CreateZoneNamesEditor();
        }
        private bool ResolveZoneNamesPending()
        {
            if (zoneNamesEditor == null || tabControl.SelectedTab != zoneNamesTab) return true;
            if (!zoneNamesEditor.FinishEdits()) return false;
            if (!zoneNamesEditor.HasPendingChanges()) return true;
            DialogResult choice = MessageBox.Show(this,
                "Apply staged zone-name edits?\r\n\r\nYes: apply. No: discard. Cancel: return to zone names.",
                "Pending zone-name edits", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (choice == DialogResult.Cancel) return false;
            if (choice == DialogResult.Yes) return CommitZoneNames();
            CreateZoneNamesEditor();
            return true;
        }
        private bool CommitZoneNames()
        {
            if (zoneNamesEditor == null || !zoneNamesEditor.FinishEdits()) return false;
            byte[] result = zoneNamesEditor.ResultBytes;
            if (result.Length != fileBytes.Length) return false;
            // Check every changed byte before writing any: names only, never counts or membership.
            for (int i = 0; i < result.Length; i++)
            {
                if (result[i] == fileBytes[i]) continue;
                bool allowed = i >= ZoneBase && i < ZoneEnd &&
                    (i - ZoneBase) % ZoneSize >= 0x88 && (i - ZoneBase) % ZoneSize <= 0x95;
                if (!allowed)
                {
                    MessageBox.Show(this, "No zone names were applied: an unexpected byte changed.",
                        "Zone safety check", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return false;
                }
            }
            for (int i = 0; i < result.Length; i++)
            {
                if (result[i] == fileBytes[i]) continue;
                UpdateComparisonCount(i, fileBytes[i], result[i]);
                fileBytes[i] = result[i];
                authorizedBytes[i] = true;
                bytesChanged = true;
            }
            zoneNamesEditor.AcceptChanges(fileBytes);
            hexGrid.Invalidate();
            UpdateComparisonInfo();
            UpdateStatus();
            return true;
        }

        // Based on the supplied CPS before/after pair. Preserve entry order and
        // every untouched zone; do not guess how to repair inconsistent lists.
        private bool CommitMemoryEdits()
        {
            const int firstChannel = 0x80;
            const int channelSize = 48;
            const int channelEnd = firstChannel + channelSize * 640;
            const int bitmapBase = 0x7A20;
            const int bitmapLength = 80;
            const int zoneTotalAddress = 0x7A80;
            if (memoryEditor == null || !memoryEditor.FinishEdits()) return false;
            byte[] result = (byte[])memoryEditor.ResultBytes.Clone();
            if (result.Length != fileBytes.Length) return false;
            bool[] touched = new bool[640];
            bool[] metadataChanged = new bool[10];
            byte[] permittedBitmapBits = new byte[bitmapLength];

            // Reject any unexpected staged changes before generating metadata.
            for (int i = 0; i < result.Length; i++)
            {
                if (result[i] == fileBytes[i]) continue;
                bool allowed = false;
                if (i == 0x73) allowed = ((result[i] ^ fileBytes[i]) & 0xFB) == 0;
                else if (i >= firstChannel && i < channelEnd)
                {
                    int sub = (i - firstChannel) % channelSize;
                    if (sub <= 0x0B || (sub >= 0x20 && sub <= 0x2F)) allowed = true;
                    else if (sub == 0x10) allowed = ((result[i] ^ fileBytes[i]) & 0x5F) == 0;
                    else if (sub == 0x11) allowed = ((result[i] ^ fileBytes[i]) & 0xFE) == 0;
                }
                else if (i >= ZoneBase && i < ZoneEnd)
                {
                    int sub = (i - ZoneBase) % ZoneSize;
                    allowed = sub >= 0x88 && sub <= 0x95;
                }
                if (!allowed)
                {
                    MessageBox.Show(this, "No memory edits were applied: an unexpected staged byte or bit changed.",
                        "Memory safety check", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return false;
                }
            }
            for (int ch = 0; ch < 640; ch++)
            {
                int off = firstChannel + ch * channelSize;
                bool changed = false, before = false, after = false;
                for (int n = 0; n < channelSize; n++)
                {
                    if (fileBytes[off + n] != result[off + n]) changed = true;
                    if (fileBytes[off + n] != 0) before = true;
                    if (result[off + n] != 0) after = true;
                }
                if (!changed) continue;
                touched[ch] = true;
                int bm = ch / 8, mask = 1 << (ch % 8);
                permittedBitmapBits[bm] |= (byte)mask;
                if (after) result[bitmapBase + bm] = (byte)(result[bitmapBase + bm] & ~mask);
                else result[bitmapBase + bm] = (byte)(result[bitmapBase + bm] | mask);
                if (before == after) continue; // Keep existing membership/order for ordinary edits.
                int z = ch / 64, zoneStart = ZoneBase + z * ZoneSize;
                int found = -1, free = -1, entryCount = 0, matchingEntries = 0;
                for (int slot = 0; slot < 64; slot++)
                {
                    int p = zoneStart + 2 + 2 * slot;
                    int id = (result[p] << 8) | result[p + 1];
                    if (id == 0xFFFF) { if (free < 0) free = slot; }
                    else
                    {
                        entryCount++;
                        if (id == ch) { matchingEntries++; if (found < 0) found = slot; }
                    }
                }
                if (matchingEntries > 1)
                {
                    MessageBox.Show(this, "This channel occurs more than once in the zone membership list. No edits were applied; inspect it in CPS first.",
                        "Duplicate zone entry", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
                if (result[zoneStart] != entryCount)
                {
                    MessageBox.Show(this, "Zone " + (z + 1).ToString() +
                        " has a count that does not match its membership list. No edits were applied; reconcile it in CPS first.",
                        "Inconsistent zone metadata", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
                if (after && found < 0)
                {
                    if (free < 0)
                    {
                        MessageBox.Show(this, "Zone " + (z + 1).ToString() + " has no free membership slot.",
                            "Zone full", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return false;
                    }
                    int p = zoneStart + 2 + 2 * free;
                    result[p] = (byte)(ch >> 8); result[p + 1] = (byte)(ch & 0xFF);
                    result[zoneStart] = (byte)(entryCount + 1);
                    metadataChanged[z] = true;
                }
                else if (!after && found >= 0)
                {
                    // Compact the remaining entries without reordering them.
                    for (int slot = found; slot < 63; slot++)
                    {
                        int p = zoneStart + 2 + 2 * slot;
                        result[p] = result[p + 2]; result[p + 1] = result[p + 3];
                    }
                    result[zoneStart + 0x80] = 0xFF;
                    result[zoneStart + 0x81] = 0xFF;
                    result[zoneStart] = (byte)(entryCount - 1);
                    metadataChanged[z] = true;
                }
            }
            int oldZoneTotal = 0, newZoneTotal = 0;
            for (int z = 0; z < 10; z++)
            {
                if (fileBytes[ZoneBase + z * ZoneSize] != 0) oldZoneTotal++;
                if (result[ZoneBase + z * ZoneSize] != 0) newZoneTotal++;
            }
            bool zoneTotalChanged = oldZoneTotal != newZoneTotal;
            if (zoneTotalChanged)
            {
                // This byte changed 08 -> 09 in the CPS clean-pair sample.
                if (fileBytes[zoneTotalAddress] != oldZoneTotal)
                {
                    MessageBox.Show(this, "The observed zone-total byte does not match the existing nonempty zones. No edits were applied; inspect this file in CPS first.",
                        "Unrecognized zone total", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
                result[zoneTotalAddress] = (byte)newZoneTotal;
            }
            // Final, independent byte/bit allowlist, including only generated metadata.
            for (int i = 0; i < result.Length; i++)
            {
                if (result[i] == fileBytes[i]) continue;
                bool allowed = false;
                if (i == 0x73) allowed = ((result[i] ^ fileBytes[i]) & 0xFB) == 0;
                else if (i >= firstChannel && i < channelEnd)
                {
                    int sub = (i - firstChannel) % channelSize;
                    if (sub <= 0x0B || (sub >= 0x20 && sub <= 0x2F)) allowed = true;
                    else if (sub == 0x10) allowed = ((result[i] ^ fileBytes[i]) & 0x5F) == 0;
                    else if (sub == 0x11) allowed = ((result[i] ^ fileBytes[i]) & 0xFE) == 0;
                }
                else if (i >= bitmapBase && i < bitmapBase + bitmapLength)
                    allowed = ((result[i] ^ fileBytes[i]) & ~permittedBitmapBits[i - bitmapBase]) == 0;
                else if (i == zoneTotalAddress) allowed = zoneTotalChanged;
                else if (i >= ZoneBase && i < ZoneEnd)
                {
                    int z = (i - ZoneBase) / ZoneSize, sub = (i - ZoneBase) % ZoneSize;
                    allowed = (sub >= 0x88 && sub <= 0x95) ||
                        (metadataChanged[z] && (sub == 0 || (sub >= 2 && sub <= 0x81)));
                }
                if (!allowed)
                {
                    MessageBox.Show(this, "No memory edits were applied: a generated change failed the byte/bit allowlist.",
                        "Memory safety check", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return false;
                }
            }
            for (int i = 0; i < result.Length; i++)
            {
                if (result[i] == fileBytes[i]) continue;
                UpdateComparisonCount(i, fileBytes[i], result[i]);
                fileBytes[i] = result[i];
                authorizedBytes[i] = true;
                bytesChanged = true;
            }
            memoryEditor.AcceptChanges(result);
            LoadSettings();
            hexGrid.Invalidate();
            UpdateComparisonInfo();
            UpdateStatus();
            return true;
        }

        private void openMenuItem_Click(object sender, EventArgs e)
        {
            using (OpenFileDialog dialog = new OpenFileDialog())
            {
                dialog.Title = "Open an XLC file";
                dialog.Filter = "XLC files (*.xlc)|*.xlc|All files (*.*)|*.*";
                dialog.CheckFileExists = true;
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    if (!ConfirmDiscard()) return;
                    OpenFile(dialog.FileName);
                }
            }
        }

        private void OpenFile(string path)
        {
            try
            {
                if (new FileInfo(path).Length > MaximumFileBytes)
                {
                    MessageBox.Show(this, "This viewer supports files up to 8 MiB.",
                        "File too large", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                byte[] bytes = File.ReadAllBytes(path);
                if (bytes.LongLength > MaximumFileBytes)
                {
                    MessageBox.Show(this, "The file grew beyond the 8 MiB limit while opening.",
                        "File too large", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                hexGrid.RowCount = 0;
                fileBytes = bytes;
                originalBytes = (byte[])bytes.Clone();
                highlightBaseline = (byte[])bytes.Clone();
                comparisonBytes = null;
                comparisonPath = null;
                comparisonDifferences = 0;
                navigationIndex = -1;
                showingComparison = false;
                hexGrid.ReadOnly = false;
                authorizedBytes = new bool[bytes.Length];
                sourcePath = Path.GetFullPath(path);
                hexGrid.RowCount = (fileBytes.Length + BytesPerRow - 1) / BytesPerRow;
                hexGrid.Invalidate();
                bytesChanged = false;
                settingsDirty = false;
                LoadSettings();
                UpdateStatus();
                UpdateComparisonInfo();
                // A newly opened file must never reuse staged data from the prior file.
                if (memoryEditor != null)
                {
                    memoryTab.Controls.Remove(memoryEditor);
                    memoryEditor.Dispose();
                    memoryEditor = null;
                }
                if (zoneNamesEditor != null)
                {
                    zoneNamesTab.Controls.Remove(zoneNamesEditor);
                    zoneNamesEditor.Dispose();
                    zoneNamesEditor = null;
                }
                if (tabControl.SelectedTab == memoryTab || tabControl.SelectedTab == zoneNamesTab)
                {
                    if (bytes.Length < ZoneEnd) tabControl.SelectedTab = settingsTab;
                    else if (tabControl.SelectedTab == memoryTab) CreateMemoryEditor();
                    else CreateZoneNamesEditor();
                }
                if (bytes.Length < SettingsEnd)
                    MessageBox.Show(this, "The file is shorter than 80 bytes. It can be viewed as hex, but it does not contain all specified settings.",
                        "Incomplete settings", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not open the file:\r\n" + ex.Message,
                    "Open file", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void SetSettingsEnabled(bool enabled)
        {
            frequencyGrid.Enabled = enabled;
            applyButton.Enabled = enabled;
            resetButton.Enabled = enabled;
            saveAsMenuItem.Enabled = enabled && !showingComparison;
            saveAsButton.Enabled = enabled && !showingComparison;
        }

        private void LoadSettings()
        {
            loadingSettings = true;
            try
            {
                frequencyGrid.Rows.Clear();
                bool complete = sourcePath != null && fileBytes.Length >= SettingsEnd;
                SetSettingsEnabled(complete);
                if (!complete)
                {
                    modelValueLabel.Text = "(not available)";
                    return;
                }
                StringBuilder model = new StringBuilder();
                for (int i = 0; i < 16 && fileBytes[i] != 0; i++)
                    model.Append(fileBytes[i] >= 0x20 && fileBytes[i] <= 0x7E ? (char)fileBytes[i] : '.');
                modelValueLabel.Text = model.ToString();
                for (int row = 0; row < 8; row++)
                {
                    int offset = 0x10 + row * 8;
                    frequencyGrid.Rows.Add(row < 4 ? "Receive" : "Transmit",
                        "Band " + ((row % 4) + 1).ToString(CultureInfo.InvariantCulture),
                        DecodeFrequency(fileBytes, offset), DecodeFrequency(fileBytes, offset + 4));
                }
                settingsDirty = false;
                fieldDirty = new bool[8, 2];
            }
            finally { loadingSettings = false; }
        }

        // Four packed-BCD bytes, least significant byte first; units are 0.00001 MHz.
        private static string DecodeFrequency(byte[] data, int offset)
        {
            int value = 0;
            for (int i = 3; i >= 0; i--)
            {
                int b = data[offset + i];
                if ((b >> 4) > 9 || (b & 15) > 9)
                    return "INVALID BCD";
                value = value * 100 + (b >> 4) * 10 + (b & 15);
            }
            return (value / 100000m).ToString("F5", CultureInfo.InvariantCulture);
        }

        private static bool TryEncodeFrequency(object cellValue, byte[] data, int offset, out decimal mhz)
        {
            mhz = 0m;
            string text = Convert.ToString(cellValue, CultureInfo.InvariantCulture);
            if (text == null || !decimal.TryParse(text.Trim(), NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out mhz)) return false;
            if (mhz < 0m || mhz > 999.99999m) return false;
            decimal units = mhz * 100000m;
            if (units != Decimal.Truncate(units)) return false;
            int value = (int)units;
            for (int i = 0; i < 4; i++)
            {
                int pair = value % 100;
                data[offset + i] = (byte)(((pair / 10) << 4) | (pair % 10));
                value /= 100;
            }
            return true;
        }

        private bool ApplySettings()
        {
            if (sourcePath == null || fileBytes.Length < SettingsEnd) return false;
            if (!frequencyGrid.EndEdit()) return false;
            byte[] updated = (byte[])fileBytes.Clone();
            bool[] touched = new bool[16];
            for (int row = 0; row < 8; row++)
            {
                int offset = 0x10 + row * 8;
                for (int bound = 0; bound < 2; bound++)
                {
                    if (!fieldDirty[row, bound]) continue;
                    decimal mhz;
                    if (!TryEncodeFrequency(frequencyGrid.Rows[row].Cells[2 + bound].Value,
                            updated, offset + bound * 4, out mhz))
                    {
                        ShowFrequencyError(row, bound == 0 ? "lower" : "upper");
                        return false;
                    }
                    touched[row * 2 + bound] = true;
                }
                // Check ordering only when an edited range has two valid BCD values.
                // An unrelated, unrecognized BCD field is never silently rewritten.
                if (fieldDirty[row, 0] || fieldDirty[row, 1])
                {
                    decimal lower, upper;
                    bool lowerValid = Decimal.TryParse(DecodeFrequency(updated, offset),
                        NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out lower);
                    bool upperValid = Decimal.TryParse(DecodeFrequency(updated, offset + 4),
                        NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out upper);
                    if (lowerValid && upperValid && lower > upper)
                    {
                        MessageBox.Show(this, "In row " + (row + 1).ToString(CultureInfo.InvariantCulture) +
                            ", the lower frequency cannot exceed the upper frequency.",
                            "Invalid frequency range", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return false;
                    }
                }
            }
            for (int i = 0; i < touched.Length; i++)
                if (touched[i])
                    for (int j = 0; j < 4; j++) authorizedBytes[0x10 + i * 4 + j] = true;
            for (int i = 0x10; i < SettingsEnd; i++)
            {
                if (updated[i] != fileBytes[i])
                {
                    UpdateComparisonCount(i, fileBytes[i], updated[i]);
                    bytesChanged = true;
                }
            }
            fileBytes = updated;
            UpdateComparisonInfo();
            LoadSettings();
            hexGrid.Invalidate();
            UpdateStatus();
            return true;
        }

        // Fail closed if any byte differs without explicit user authorization.
        private bool ChangesAreRestricted()
        {
            if (fileBytes.Length != originalBytes.Length) return false;
            for (int i = 0; i < fileBytes.Length; i++)
            {
                if (fileBytes[i] == originalBytes[i]) continue;
                if (!authorizedBytes[i]) return false;
            }
            return true;
        }

        private void ShowFrequencyError(int row, string bound)
        {
            MessageBox.Show(this, "Row " + (row + 1).ToString(CultureInfo.InvariantCulture) +
                ", " + bound + ": enter a frequency from 0 to 999.99999 MHz, with no more than five decimal places. Use a decimal point, for example 136.00010.\r\n\r\n" +
                "INVALID BCD means the original bytes do not match the specified encoding. Unedited invalid values are preserved.",
                "Invalid frequency", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void applyButton_Click(object sender, EventArgs e) { ApplySettings(); }
        private void resetButton_Click(object sender, EventArgs e)
        {
            frequencyGrid.EndEdit();
            if (settingsDirty && MessageBox.Show(this, "Discard changes not yet applied to the hex view?",
                "Reset values", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            LoadSettings();
            UpdateStatus();
        }
        private void frequencyGrid_CellValueChanged(object sender, DataGridViewCellEventArgs e)
        {
            if (!loadingSettings && e.RowIndex >= 0 && e.ColumnIndex >= 2)
            {
                if (e.RowIndex < 8 && e.ColumnIndex <= 3)
                    fieldDirty[e.RowIndex, e.ColumnIndex - 2] = true;
                settingsDirty = true;
                UpdateStatus();
            }
        }

        private void saveAsMenuItem_Click(object sender, EventArgs e) { SaveAs(); }
        private void saveAsButton_Click(object sender, EventArgs e) { SaveAs(); }
        private void SaveAs()
        {
            if (!ResolveMemoryPending() || !ResolveZoneNamesPending()) return;
            if (!hexGrid.EndEdit()) return;
            if (!ApplySettings()) return;
            if (!ChangesAreRestricted())
            {
                MessageBox.Show(this, "Save stopped: one or more bytes changed without an explicit edit. No file was written.",
                    "Safety check failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            using (SaveFileDialog dialog = new SaveFileDialog())
            {
                dialog.Title = "Save a modified copy";
                dialog.Filter = "XLC files (*.xlc)|*.xlc|All files (*.*)|*.*";
                dialog.DefaultExt = "xlc";
                dialog.AddExtension = true;
                dialog.OverwritePrompt = true;
                dialog.FileName = Path.GetFileNameWithoutExtension(sourcePath) + "_edited.xlc";
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    string destination = Path.GetFullPath(dialog.FileName);
                    if (String.Equals(destination, sourcePath, StringComparison.OrdinalIgnoreCase) ||
                        (comparisonPath != null && String.Equals(destination, comparisonPath, StringComparison.OrdinalIgnoreCase)))
                    {
                        MessageBox.Show(this, "Choose a different filename to preserve the source and comparison files.",
                            "Save a copy", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }

                    File.WriteAllBytes(destination, fileBytes);
                    bytesChanged = false;
                    settingsDirty = false;
                    UpdateStatus();
                    MessageBox.Show(this, "Modified copy saved. The source file was not changed by this save.",
                        "Save complete", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "Could not save the copy:\r\n" + ex.Message,
                        "Save failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private bool ConfirmDiscard()
        {
            if (!ResolveMemoryPending() || !ResolveZoneNamesPending()) return false;
            if (!hexGrid.EndEdit()) return false;
            if (!frequencyGrid.EndEdit()) return false;
            return (!bytesChanged && !settingsDirty) || MessageBox.Show(this,
                "Discard unsaved changes?", "Unsaved changes", MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning) == DialogResult.Yes;
        }
        private void EditorForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (!ConfirmDiscard()) e.Cancel = true;
        }
        private void exitMenuItem_Click(object sender, EventArgs e) { Close(); }
        private void UpdateStatus()
        {
            if (sourcePath == null) { fileStatusLabel.Text = "Open an XLC file to begin."; return; }
            string change = (bytesChanged || settingsDirty) ? " | Unsaved changes" : "";
            fileStatusLabel.Text = Path.GetFileName(sourcePath) + " | " + fileBytes.Length.ToString("N0") + " bytes" + change;
            Text = "Baofeng XLC File Editor - " + Path.GetFileName(sourcePath) + ((bytesChanged || settingsDirty) ? " *" : "");
        }
        private bool ResolvePendingSettings()
        {
            if (!frequencyGrid.EndEdit()) return false;
            if (!settingsDirty) return true;
            DialogResult choice = MessageBox.Show(this,
                "Apply pending radio-settings edits?\r\n\r\n" +
                "Yes: apply. No: discard pending field edits. Cancel: return without changing them.",
                "Pending settings", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (choice == DialogResult.Cancel) return false;
            if (choice == DialogResult.Yes) return ApplySettings();
            LoadSettings();
            UpdateStatus();
            return true;
        }

        private void tabControl_Selecting(object sender, TabControlCancelEventArgs e)
        {
            if (tabControl.SelectedTab == memoryTab && e.TabPage != memoryTab && !ResolveMemoryPending())
            { e.Cancel = true; return; }
            if (tabControl.SelectedTab == zoneNamesTab && e.TabPage != zoneNamesTab && !ResolveZoneNamesPending())
            { e.Cancel = true; return; }
            if (e.TabPage == zoneNamesTab)
            {
                if (sourcePath == null || fileBytes.Length < ZoneEnd)
                {
                    MessageBox.Show(this, "Open a file containing the zone records first.",
                        "Zone names", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    e.Cancel = true; return;
                }
                if (!hexGrid.EndEdit() || !ResolvePendingSettings()) { e.Cancel = true; return; }
                if (showingComparison) SetComparisonView(false);
                CreateZoneNamesEditor();
            }
            else if (e.TabPage == memoryTab)
            {
                if (sourcePath == null || fileBytes.Length < ZoneEnd)
                {
                    MessageBox.Show(this, "Open a file containing all channel and zone records first.",
                        "Memory settings", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    e.Cancel = true; return;
                }
                if (!hexGrid.EndEdit() || !ResolvePendingSettings()) { e.Cancel = true; return; }
                if (showingComparison) SetComparisonView(false);
                CreateMemoryEditor();
            }
            else if (e.TabPage == hexTab && !ResolvePendingSettings()) e.Cancel = true;
            else if (e.TabPage == settingsTab)
            {
                if (!hexGrid.EndEdit()) e.Cancel = true;
                else if (showingComparison) SetComparisonView(false);
            }
        }

        private void hexGrid_CellBeginEdit(object sender, DataGridViewCellCancelEventArgs e)
        {
            if (showingComparison || e.RowIndex < 0 || e.ColumnIndex < 1 || sourcePath == null)
            { e.Cancel = true; return; }
            int start = e.RowIndex * BytesPerRow;
            if (start >= fileBytes.Length) { e.Cancel = true; return; }
            if (e.ColumnIndex <= BytesPerRow && start + e.ColumnIndex - 1 >= fileBytes.Length)
                e.Cancel = true;
        }

        private bool IsValidHexEdit(int row, int column, object input, out string error)
        {
            error = null;
            if (row < 0 || column < 1 || sourcePath == null) return true;
            int start = row * BytesPerRow;
            string text = Convert.ToString(input, CultureInfo.InvariantCulture) ?? String.Empty;
            if (column <= BytesPerRow)
            {
                byte value;
                if (start + column - 1 >= fileBytes.Length)
                { error = "There is no byte at this position."; return false; }
                if (text.Length != 2 || !Byte.TryParse(text, NumberStyles.AllowHexSpecifier,
                        CultureInfo.InvariantCulture, out value))
                { error = "Enter exactly two hexadecimal digits (00 through FF)."; return false; }
            }
            else if (column == BytesPerRow + 1)
            {
                int length = Math.Min(BytesPerRow, fileBytes.Length - start);
                if (text.Length != length)
                {
                    error = "Keep exactly " + length.ToString(CultureInfo.InvariantCulture) +
                        " characters in this ASCII row. The file length cannot be changed.";
                    return false;
                }
                for (int i = 0; i < text.Length; i++)
                    if (text[i] < 0x20 || text[i] > 0x7E)
                    { error = "Use printable ASCII characters only. Use hex cells for other bytes."; return false; }
            }
            return true;
        }

        private void hexGrid_CellValidating(object sender, DataGridViewCellValidatingEventArgs e)
        {
            if (!hexGrid.IsCurrentCellInEditMode) return;
            string error;
            if (!IsValidHexEdit(e.RowIndex, e.ColumnIndex, e.FormattedValue, out error))
            {
                e.Cancel = true;
                MessageBox.Show(this, error + "\r\n\r\nCorrect the value or press Esc to cancel the edit.",
                    "Invalid hex-view edit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private static char DisplayAscii(byte value)
        { return value >= 0x20 && value <= 0x7E ? (char)value : '.'; }

        private void hexGrid_CellValuePushed(object sender, DataGridViewCellValueEventArgs e)
        {
            if (showingComparison) return;
            string error;
            if (!IsValidHexEdit(e.RowIndex, e.ColumnIndex, e.Value, out error)) return;
            int start = e.RowIndex * BytesPerRow;
            string text = Convert.ToString(e.Value, CultureInfo.InvariantCulture) ?? String.Empty;
            bool changed = false;
            bool settingsAffected = false;
            if (e.ColumnIndex >= 1 && e.ColumnIndex <= BytesPerRow)
            {
                int index = start + e.ColumnIndex - 1;
                byte value = Byte.Parse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
                if (fileBytes[index] != value)
                {
                    UpdateComparisonCount(index, fileBytes[index], value);
                    fileBytes[index] = value;
                    authorizedBytes[index] = true;
                    changed = true;
                    settingsAffected = index < SettingsEnd;
                }
            }
            else if (e.ColumnIndex == BytesPerRow + 1)
            {
                for (int i = 0; i < text.Length; i++)
                {
                    int index = start + i;
                    // A displayed dot is also the placeholder for a nonprintable byte.
                    // Preserve the original byte if its displayed character is unchanged.
                    if (text[i] == DisplayAscii(fileBytes[index])) continue;
                    UpdateComparisonCount(index, fileBytes[index], (byte)text[i]);
                    fileBytes[index] = (byte)text[i];
                    authorizedBytes[index] = true;
                    changed = true;
                    if (index < SettingsEnd) settingsAffected = true;
                }
            }
            if (changed)
            {
                bytesChanged = true;
                if (settingsAffected) LoadSettings();
                UpdateComparisonInfo();
                hexGrid.InvalidateRow(e.RowIndex);
                UpdateStatus();
            }
        }

        private void nextDifferenceButton_Click(object sender, EventArgs e) { NavigateDifference(true); }
        private void previousDifferenceButton_Click(object sender, EventArgs e) { NavigateDifference(false); }

        private void EditorForm_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.F3 && !e.Control && !e.Alt)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                NavigateDifference(!e.Shift);
            }
        }

        // A direct user click establishes the point from which the next/previous search starts.
        private void hexGrid_CellClick(object sender, DataGridViewCellEventArgs e)
        {
            if (comparisonBytes == null || e.RowIndex < 0) return;
            byte[] shown = showingComparison ? comparisonBytes : fileBytes;
            int index = e.RowIndex * BytesPerRow;
            if (e.ColumnIndex >= 1 && e.ColumnIndex <= BytesPerRow)
                index += e.ColumnIndex - 1;
            if (index >= 0 && index < shown.Length)
            {
                navigationIndex = index;
                UpdateComparisonInfo();
            }
        }

        private bool IsDifferenceAt(int index)
        {
            if (comparisonBytes == null || index < 0) return false;
            bool inWorking = index < fileBytes.Length;
            bool inComparison = index < comparisonBytes.Length;
            if (!inWorking && !inComparison) return false;
            if (!inWorking || !inComparison) return true;
            return fileBytes[index] != comparisonBytes[index];
        }

        private void NavigateDifference(bool forward)
        {
            if (comparisonBytes == null)
            {
                MessageBox.Show(this, "Load a comparison file first.", "Find differences",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!hexGrid.EndEdit() || !ResolvePendingSettings()) return;
            if (tabControl.SelectedTab != hexTab) tabControl.SelectedTab = hexTab;
            if (tabControl.SelectedTab != hexTab) return; // A pending memory edit may cancel the tab change.
            if (comparisonDifferences == 0)
            {
                UpdateComparisonInfo();
                MessageBox.Show(this, "No differences found.", "Find differences",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            int length = Math.Max(fileBytes.Length, comparisonBytes.Length);
            int start = navigationIndex;
            if (start < 0 || start >= length) start = forward ? -1 : length;
            int found = -1;
            if (forward)
            {
                for (int i = start + 1; i < length; i++)
                    if (IsDifferenceAt(i)) { found = i; break; }
                if (found < 0)
                    for (int i = 0; i <= start; i++)
                        if (IsDifferenceAt(i)) { found = i; break; }
            }
            else
            {
                for (int i = start - 1; i >= 0; i--)
                    if (IsDifferenceAt(i)) { found = i; break; }
                if (found < 0)
                    for (int i = length - 1; i >= start; i--)
                        if (IsDifferenceAt(i)) { found = i; break; }
            }
            if (found < 0)
            {
                // Defensive recount should the summary ever be out of sync.
                RecountComparison();
                UpdateComparisonInfo();
                MessageBox.Show(this, "No differences found.", "Find differences",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            byte[] shown = showingComparison ? comparisonBytes : fileBytes;
            if (found >= shown.Length)
            {
                // The offset exists only in the other file: switch so it can be displayed.
                SetComparisonView(!showingComparison);
            }
            int row = found / BytesPerRow;
            int column = 1 + found % BytesPerRow;
            hexGrid.CurrentCell = hexGrid.Rows[row].Cells[column];
            hexGrid.FirstDisplayedScrollingRowIndex = Math.Max(0, row - 2);
            hexGrid.Focus();
            navigationIndex = found;
            UpdateComparisonInfo();
        }

        private void swapViewButton_Click(object sender, EventArgs e)
        {
            if (comparisonBytes == null || !hexGrid.EndEdit()) return;
            SetComparisonView(!showingComparison);
        }

        // Display only: this never swaps, writes, or replaces either byte buffer.
        private void SetComparisonView(bool showComparison)
        {
            if (showComparison && comparisonBytes == null) return;
            int firstRow = hexGrid.RowCount > 0 ? hexGrid.FirstDisplayedScrollingRowIndex : 0;
            hexGrid.RowCount = 0;
            showingComparison = showComparison;
            hexGrid.ReadOnly = showComparison;
            byte[] shown = showComparison ? comparisonBytes : fileBytes;
            hexGrid.RowCount = (shown.Length + BytesPerRow - 1) / BytesPerRow;
            if (hexGrid.RowCount > 0 && firstRow >= 0)
                hexGrid.FirstDisplayedScrollingRowIndex = Math.Min(firstRow, hexGrid.RowCount - 1);
            SetSettingsEnabled(sourcePath != null && fileBytes.Length >= SettingsEnd);
            UpdateComparisonInfo();
            hexGrid.Invalidate();
        }

        private void loadComparisonButton_Click(object sender, EventArgs e) { LoadComparison(); }
        private void loadComparisonMenuItem_Click(object sender, EventArgs e) { LoadComparison(); }
        private void clearComparisonButton_Click(object sender, EventArgs e) { ClearComparison(); }
        private void clearComparisonMenuItem_Click(object sender, EventArgs e) { ClearComparison(); }

        private void LoadComparison()
        {
            if (sourcePath == null || !hexGrid.EndEdit() || !ResolvePendingSettings()) return;
            using (OpenFileDialog dialog = new OpenFileDialog())
            {
                dialog.Title = "Load comparison file";
                dialog.Filter = "XLC files (*.xlc)|*.xlc|All files (*.*)|*.*";
                dialog.CheckFileExists = true;
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    if (new FileInfo(dialog.FileName).Length > MaximumFileBytes)
                    {
                        MessageBox.Show(this, "Comparison files are limited to 8 MiB.", "File too large",
                            MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                    byte[] bytes = File.ReadAllBytes(dialog.FileName);
                    if (bytes.LongLength > MaximumFileBytes)
                    {
                        MessageBox.Show(this, "The file grew beyond the 8 MiB limit while opening.",
                            "File too large", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                    string path = Path.GetFullPath(dialog.FileName);
                    if (showingComparison) SetComparisonView(false);
                    comparisonBytes = bytes;
                    comparisonPath = path;
                    navigationIndex = -1;
                    RecountComparison();
                    UpdateComparisonInfo();
                    hexGrid.Invalidate();
                    tabControl.SelectedTab = hexTab;
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "Could not load comparison file:\r\n" + ex.Message,
                        "Load comparison", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void ClearComparison()
        {
            if (!hexGrid.EndEdit()) return;
            if (showingComparison) SetComparisonView(false);
            comparisonBytes = null;
            comparisonPath = null;
            comparisonDifferences = 0;
            navigationIndex = -1;
            UpdateComparisonInfo();
            hexGrid.Invalidate();
        }

        private void RecountComparison()
        {
            if (comparisonBytes == null) { comparisonDifferences = 0; return; }
            int common = Math.Min(fileBytes.Length, comparisonBytes.Length);
            int differences = Math.Abs(fileBytes.Length - comparisonBytes.Length);
            for (int i = 0; i < common; i++)
                if (fileBytes[i] != comparisonBytes[i]) differences++;
            comparisonDifferences = differences;
        }

        // Positions beyond the comparison file count as different regardless of the new value.
        private void UpdateComparisonCount(int index, byte oldValue, byte newValue)
        {
            if (comparisonBytes == null || index >= comparisonBytes.Length || oldValue == newValue) return;
            if (oldValue != comparisonBytes[index]) comparisonDifferences--;
            if (newValue != comparisonBytes[index]) comparisonDifferences++;
        }

        private void UpdateComparisonInfo()
        {
            loadComparisonButton.Enabled = sourcePath != null;
            loadComparisonMenuItem.Enabled = sourcePath != null;
            clearComparisonButton.Enabled = comparisonBytes != null;
            clearComparisonMenuItem.Enabled = comparisonBytes != null;
            swapViewButton.Enabled = comparisonBytes != null;
            previousDifferenceButton.Enabled = comparisonBytes != null && comparisonDifferences > 0;
            nextDifferenceButton.Enabled = comparisonBytes != null && comparisonDifferences > 0;
            if (comparisonBytes == null)
                differenceLocationLabel.Text = "Load a comparison file to find differences.";
            else if (comparisonDifferences == 0)
                differenceLocationLabel.Text = "No differences found.";
            else if (navigationIndex >= 0)
                differenceLocationLabel.Text = "Navigation position: 0x" + navigationIndex.ToString("X8");
            else
                differenceLocationLabel.Text = "Use Next / Previous difference (F3 / Shift+F3).";
            swapViewButton.Text = showingComparison ? "Show working file" : "Show comparison file";
            viewInfoLabel.Text = sourcePath == null ? "No file open." :
                (showingComparison ? "Viewing COMPARISON (read-only): " + Path.GetFileName(comparisonPath) :
                                     "Viewing WORKING file (editable): " + Path.GetFileName(sourcePath));
            if (comparisonBytes == null)
            {
                comparisonInfoLabel.Text = "No comparison loaded. Red shows edits since opening or the last Update.";
                return;
            }
            int additional = Math.Max(0, comparisonBytes.Length - fileBytes.Length);
            int currentOnly = Math.Max(0, fileBytes.Length - comparisonBytes.Length);
            comparisonInfoLabel.Text = "Comparing: " + Path.GetFileName(comparisonPath) + " | " +
                comparisonDifferences.ToString("N0") + " different byte positions" +
                " | Working-only bytes: " + currentOnly.ToString("N0") +
                " | Comparison-only bytes: " + additional.ToString("N0");
        }

        private void clearHighlightsButton_Click(object sender, EventArgs e)
        {
            if (!hexGrid.EndEdit()) return;
            // This changes the display baseline only; it does not save or alter file bytes.
            highlightBaseline = (byte[])fileBytes.Clone();
            hexGrid.Invalidate();
        }

        private void hexGrid_CellFormatting(object sender, DataGridViewCellFormattingEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 1 || e.ColumnIndex > BytesPerRow) return;
            int index = e.RowIndex * BytesPerRow + e.ColumnIndex - 1;
            bool red = false;
            byte[] shown = showingComparison ? comparisonBytes : fileBytes;
            if (shown != null && index >= 0 && index < shown.Length)
            {
                if (comparisonBytes != null)
                {
                    byte[] other = showingComparison ? fileBytes : comparisonBytes;
                    red = index >= other.Length || shown[index] != other[index];
                }
                else if (index < highlightBaseline.Length)
                    red = shown[index] != highlightBaseline[index];
            }
            if (red)
            {
                e.CellStyle.ForeColor = System.Drawing.Color.Red;
                e.CellStyle.SelectionForeColor = System.Drawing.Color.Red;
            }
        }

        private void hexGrid_CellValueNeeded(object sender, DataGridViewCellValueEventArgs e)
        {
            byte[] shown = showingComparison ? comparisonBytes : fileBytes;
            int start = e.RowIndex * BytesPerRow;
            if (shown == null || start < 0 || start >= shown.Length) return;
            if (e.ColumnIndex == 0) e.Value = start.ToString("X8");
            else if (e.ColumnIndex <= BytesPerRow)
            {
                int index = start + e.ColumnIndex - 1;
                e.Value = index < shown.Length ? shown[index].ToString("X2") : String.Empty;
            }
            else
            {
                StringBuilder text = new StringBuilder(BytesPerRow);
                int end = Math.Min(start + BytesPerRow, shown.Length);
                for (int i = start; i < end; i++)
                    text.Append(DisplayAscii(shown[i]));
                e.Value = text.ToString();
            }
        }
    }
}
