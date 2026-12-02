using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace BaofengXlcFileEditor
{
    // Text interchange for the editable channel fields only. Unknown bytes are
    // retained from the XLC already open in the editor, not from the CSV.
    public static class ChannelsCsv
    {
        private const int BaseOffset = 0x80, ChannelSize = 48, Count = 640;
        private static readonly string[] Header = new string[] {
            "Memory", "Zone", "Zone Channel", "RX MHz", "TX MHz", "RX CTCSS Hz",
            "TX CTCSS Hz", "Power", "Bandwidth", "CTDTCS", "Name" };
        private static void CheckData(byte[] data)
        {
            if (data == null || data.Length < BaseOffset + Count * ChannelSize)
                throw new FormatException("The current file does not contain all channel records.");
        }
        private static string Frequency(byte[] d, int off)
        {
            int n = 0;
            for (int i = 3; i >= 0; i--)
            {
                int b = d[off+i];
                if ((b >> 4) > 9 || (b & 15) > 9) return "INVALID BCD";
                n = n * 100 + (b >> 4) * 10 + (b & 15);
            }
            return (n / 100000m).ToString("F5", CultureInfo.InvariantCulture);
        }
        private static string Tone(byte[] d, int off)
        {
            int a = d[off], b = d[off+1];
            if (a == 0 && b == 0) return "Off";
            if ((a >> 4) > 9 || (a & 15) > 9 || (b >> 4) > 9 || (b & 15) > 9)
                return "Raw " + a.ToString("X2") + " " + b.ToString("X2");
            int n = (a >> 4)*1000 + (a & 15)*100 + (b >> 4)*10 + (b & 15);
            return (n / 10m).ToString("F1", CultureInfo.InvariantCulture);
        }
        private static string Name(byte[] d, int off)
        {
            StringBuilder s = new StringBuilder(16);
            for (int i = 0; i < 16 && d[off+i] != 0; i++)
            {
                byte c = d[off+i]; s.Append(c >= 0x20 && c <= 0x7E ? (char)c : '.');
            }
            return s.ToString();
        }
        private static void WriteFrequency(byte[] d, int off, int units)
        {
            for (int i = 0; i < 4; i++)
            {
                int pair = units % 100; d[off+i] = (byte)(((pair/10)<<4) | pair%10); units /= 100;
            }
        }
        private static int FrequencyUnits(string text)
        {
            decimal mhz;
            if (!Decimal.TryParse(text.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out mhz) ||
                mhz < 0 || mhz > 999.99999m || Decimal.Truncate(mhz * 100000m) != mhz * 100000m)
                throw new FormatException("Frequency must be 0 to 999.99999 MHz with at most five decimal places.");
            return (int)(mhz * 100000m);
        }
        private static int ToneUnits(string text)
        {
            text = text.Trim(); if (String.Equals(text, "Off", StringComparison.OrdinalIgnoreCase)) return 0;
            decimal hz;
            if (!Decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out hz) ||
                hz < 0 || hz > 999.9m || Decimal.Truncate(hz * 10m) != hz * 10m)
                throw new FormatException("Tone must be Off or 0 to 999.9 Hz with at most one decimal place.");
            return (int)(hz * 10m);
        }
        private static void WriteTone(byte[] d, int off, int units)
        {
            int hi = units / 100, lo = units % 100;
            d[off] = (byte)(((hi/10)<<4) | hi%10); d[off+1] = (byte)(((lo/10)<<4) | lo%10);
        }
        private static string Quote(string text)
        {
            if (text.IndexOfAny(new char[] { ',', '"', '\r', '\n' }) < 0) return text;
            return "\"" + text.Replace("\"", "\"\"") + "\"";
        }
        private static void AddLine(StringBuilder output, string[] fields)
        {
            for (int i = 0; i < fields.Length; i++)
            {
                if (i > 0) output.Append(',');
                output.Append(Quote(fields[i] ?? String.Empty));
            }
            output.Append("\r\n");
        }
        public static void Export(string path, byte[] data)
        {
            CheckData(data);
            StringBuilder output = new StringBuilder(50000);
            AddLine(output, Header);
            for (int ch = 0; ch < Count; ch++)
            {
                int off = BaseOffset + ch * ChannelSize;
                AddLine(output, new string[] {
                    (ch+1).ToString(CultureInfo.InvariantCulture),
                    (ch/64+1).ToString(CultureInfo.InvariantCulture),
                    (ch%64+1).ToString(CultureInfo.InvariantCulture),
                    Frequency(data,off), Frequency(data,off+4), Tone(data,off+8), Tone(data,off+10),
                    (data[off+0x10]&0x80)==0 ? "Low" : "High",
                    (data[off+0x10]&0x20)==0 ? "Narrow" : "Wide",
                    (data[off+0x11]&0x01)==0 ? "Off" : "On", Name(data,off+0x20)
                });
            }
            File.WriteAllText(path, output.ToString(), new UTF8Encoding(true));
        }
        // RFC-style comma-separated parser. Embedded newlines are parsed but will
        // be rejected for fields, such as channel names, which cannot contain them.
        private static List<string[]> Parse(string text)
        {
            List<string[]> rows = new List<string[]>(); List<string> row = new List<string>();
            StringBuilder field = new StringBuilder(); bool quoted = false, closed = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quoted)
                {
                    if (c == '"')
                    {
                        if (i+1 < text.Length && text[i+1] == '"') { field.Append('"'); i++; }
                        else { quoted = false; closed = true; }
                    }
                    else field.Append(c);
                    continue;
                }
                if (closed && c != ',' && c != '\r' && c != '\n') throw new FormatException("Unexpected character after a quoted CSV field.");
                if (c == '"')
                {
                    if (field.Length != 0 || closed) throw new FormatException("Unexpected quotation mark in CSV field.");
                    quoted = true;
                }
                else if (c == ',')
                {
                    row.Add(field.ToString()); field.Length = 0; closed = false;
                }
                else if (c == '\r' || c == '\n')
                {
                    if (c == '\r' && i+1 < text.Length && text[i+1] == '\n') i++;
                    row.Add(field.ToString()); field.Length = 0; closed = false;
                    rows.Add(row.ToArray()); row.Clear();
                }
                else field.Append(c);
            }
            if (quoted) throw new FormatException("CSV ends inside a quoted field.");
            if (field.Length > 0 || row.Count > 0 || closed)
            { row.Add(field.ToString()); rows.Add(row.ToArray()); }
            return rows;
        }
        private static void ApplyFlag(byte[] d, int off, int mask, string text, string on, string offText)
        {
            text = text.Trim();
            if (String.Equals(text, on, StringComparison.OrdinalIgnoreCase)) d[off] = (byte)(d[off] | mask);
            else if (String.Equals(text, offText, StringComparison.OrdinalIgnoreCase)) d[off] = (byte)(d[off] & ~mask);
            else throw new FormatException("Expected " + on + " or " + offText + ".");
        }
        public static byte[] Import(string path, byte[] source, out int recordCount)
        {
            CheckData(source);
            if (new FileInfo(path).Length > 4 * 1024 * 1024) throw new FormatException("CSV file exceeds the 4 MB limit.");
            List<string[]> rows = Parse(File.ReadAllText(path, Encoding.UTF8));
            if (rows.Count == 0 || rows[0].Length != Header.Length) throw new FormatException("The CSV header does not match the exported channel format.");
            for (int i = 0; i < Header.Length; i++)
                if (rows[0][i] != Header[i]) throw new FormatException("The CSV header must match the exported format. Start with an exported file.");
            byte[] result = (byte[])source.Clone(); bool[] seen = new bool[Count]; recordCount = 0;
            for (int r = 1; r < rows.Count; r++)
            {
                string[] a = rows[r];
                if (a.Length == 1 && a[0].Trim().Length == 0) continue;
                try
                {
                    if (a.Length != Header.Length) throw new FormatException("Expected " + Header.Length.ToString(CultureInfo.InvariantCulture) + " fields.");
                    int mem, zone, within;
                    if (!Int32.TryParse(a[0].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out mem) || mem < 1 || mem > Count)
                        throw new FormatException("Memory must be a whole number from 1 to 640.");
                    int ch = mem - 1;
                    if (seen[ch]) throw new FormatException("Duplicate memory " + mem.ToString(CultureInfo.InvariantCulture) + ".");
                    if (!Int32.TryParse(a[1].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out zone) || zone != ch/64+1 ||
                        !Int32.TryParse(a[2].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out within) || within != ch%64+1)
                        throw new FormatException("Zone and Zone Channel must match the memory number.");
                    seen[ch] = true; int off = BaseOffset + ch*ChannelSize;
                    // Compare displayed values first so untouched INVALID BCD / Raw
                    // tones and unknown name bytes survive an export-import round trip.
                    if (a[3] != Frequency(result,off)) WriteFrequency(result,off,FrequencyUnits(a[3]));
                    if (a[4] != Frequency(result,off+4)) WriteFrequency(result,off+4,FrequencyUnits(a[4]));
                    if (a[5] != Tone(result,off+8)) WriteTone(result,off+8,ToneUnits(a[5]));
                    if (a[6] != Tone(result,off+10)) WriteTone(result,off+10,ToneUnits(a[6]));
                    ApplyFlag(result,off+0x10,0x80,a[7],"High","Low");
                    ApplyFlag(result,off+0x10,0x20,a[8],"Wide","Narrow");
                    ApplyFlag(result,off+0x11,0x01,a[9],"On","Off");
                    if (a[10] != Name(result,off+0x20))
                    {
                        if (a[10].Length > 16) throw new FormatException("Name is longer than 16 characters.");
                        foreach (char c in a[10]) if (c < 0x20 || c > 0x7E) throw new FormatException("Name must contain printable ASCII characters only.");
                        for (int i = 0; i < 16; i++) result[off+0x20+i] = i < a[10].Length ? (byte)a[10][i] : (byte)0;
                    }
                    recordCount++;
                }
                catch (FormatException ex)
                {
                    throw new FormatException("CSV record " + (r+1).ToString(CultureInfo.InvariantCulture) + ": " + ex.Message, ex);
                }
            }
            if (recordCount == 0) throw new FormatException("The CSV contains no channel records.");
            return result;
        }
    }
}
