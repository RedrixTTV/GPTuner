using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace GpuClocksmith.Shell
{
    /// <summary>
    /// Readings pinned to the notification area: one small icon per reading, drawn as its current value
    /// (like "61" for 61 °C), with the full name and value in the tooltip. Right-click to open GPU Clocksmith
    /// or remove the reading. Icons are only redrawn when the shown text changes.
    /// </summary>
    internal sealed class TraySensors : IDisposable
    {
        public sealed record Item(string Key, string Name, string Short, string Unit, int Decimals, double? Value);

        private sealed class Slot
        {
            public Forms.NotifyIcon Icon = null!;
            public string Text = "";
            public Color Colour;
            public IntPtr Handle;
        }

        private readonly Dictionary<string, Slot> slots = new Dictionary<string, Slot>();
        private readonly Action open;
        private readonly Action<string> remove;

        public TraySensors(Action open, Action<string> remove)
        {
            this.open = open;
            this.remove = remove;
        }

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr handle);

        public void Update(IReadOnlyList<Item> items, Color accent)
        {
            var keep = new HashSet<string>(items.Select(i => i.Key));
            foreach (var k in slots.Keys.Where(k => !keep.Contains(k)).ToList()) Remove(k);

            foreach (var it in items)
            {
                if (!slots.TryGetValue(it.Key, out var slot))
                {
                    slot = new Slot();
                    var menu = DarkMenu.Create();
                    menu.Items.Add("Open GPU Clocksmith", null, (_, _) => open());
                    string key = it.Key;
                    menu.Items.Add("Remove from tray", null, (_, _) => remove(key));
                    DarkMenu.StyleItems(menu);
                    slot.Icon = new Forms.NotifyIcon { ContextMenuStrip = menu, Visible = true };
                    slot.Icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) open(); };
                    slots[it.Key] = slot;
                }

                string text = Short(it.Value, it.Unit);
                if (text != slot.Text || slot.Colour != accent || slot.Handle == IntPtr.Zero)
                {
                    var old = slot.Handle;
                    slot.Handle = Draw(text, accent);
                    slot.Icon.Icon = Icon.FromHandle(slot.Handle);
                    if (old != IntPtr.Zero) DestroyIcon(old);
                    slot.Text = text;
                    slot.Colour = accent;
                }

                string value = it.Value is double v
                    ? v.ToString(it.Decimals == 0 ? "0" : "0." + new string('0', it.Decimals), CultureInfo.InvariantCulture) + " " + it.Unit
                    : "no reading";
                string tip = $"{it.Name}: {value}".Trim();
                slot.Icon.Text = tip.Length > 127 ? tip.Substring(0, 127) : tip;
            }
        }

        /// <summary>At most three characters, so they fit a tray icon: 61, 100, 4.6 (4642 MHz), 12k. Units are
        /// left off; the tooltip has the full value.</summary>
        private static string Short(double? v, string unit)
        {
            if (v is not double d) return "–";
            double a = Math.Abs(d);
            if (a >= 10000) return Math.Round(d / 1000).ToString(CultureInfo.InvariantCulture) + "k";
            // Thousands as one decimal without the "k" (4642 → 4.6): "4.6k" is four characters and didn't fit.
            if (a >= 1000)
            {
                double k = Math.Round(d / 100) / 10;
                return Math.Abs(k) >= 10 ? Math.Round(d / 1000).ToString(CultureInfo.InvariantCulture) + "k"
                                         : k.ToString("0.0", CultureInfo.InvariantCulture);
            }
            if (a < 10 && unit is "V" or "A" or "GB" or "x") return d.ToString("0.0", CultureInfo.InvariantCulture);
            return Math.Round(d).ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>The value as white text on a dark rounded square with an accent line, sized for the tray.</summary>
        private static IntPtr Draw(string text, Color accent)
        {
            int size = Math.Max(16, Forms.SystemInformation.SmallIconSize.Width);
            using var bmp = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);
                float r = size * 0.2f;
                using (var path = Rounded(new RectangleF(0, 0, size - 1, size - 1), r))
                using (var back = new SolidBrush(Color.FromArgb(235, 24, 24, 24)))
                    g.FillPath(back, path);
                using (var line = new SolidBrush(accent))
                    g.FillRectangle(line, size * 0.18f, size - Math.Max(2f, size / 9f) - 1, size * 0.64f, Math.Max(2f, size / 9f));

                // The largest font that fits the width.
                float em = size * 0.72f;
                using var fmt = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                Font? font = null;
                for (; em > 5; em -= 0.5f)
                {
                    font?.Dispose();
                    font = new Font("Segoe UI", em, FontStyle.Bold, GraphicsUnit.Pixel);
                    if (g.MeasureString(text, font, size, fmt).Width <= size - 1) break;
                }
                using (font)
                using (var white = new SolidBrush(Color.White))
                    g.DrawString(text, font!, white, new RectangleF(0, -size * 0.06f, size, size), fmt);
            }
            return bmp.GetHicon();
        }

        private static GraphicsPath Rounded(RectangleF b, float r)
        {
            var p = new GraphicsPath();
            float d = r * 2;
            p.AddArc(b.X, b.Y, d, d, 180, 90);
            p.AddArc(b.Right - d, b.Y, d, d, 270, 90);
            p.AddArc(b.Right - d, b.Bottom - d, d, d, 0, 90);
            p.AddArc(b.X, b.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        private void Remove(string key)
        {
            if (!slots.Remove(key, out var slot)) return;
            slot.Icon.Visible = false;
            slot.Icon.Dispose();
            if (slot.Handle != IntPtr.Zero) DestroyIcon(slot.Handle);
        }

        public void Clear()
        {
            foreach (var k in slots.Keys.ToList()) Remove(k);
        }

        public void Dispose() => Clear();
    }
}
