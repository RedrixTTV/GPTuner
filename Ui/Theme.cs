using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace GpuClocksmith.Ui
{
    /// <summary>
    /// The accent follows the selected GPU's brand, exactly as theme.css does with [data-vendor]. Only the
    /// accent brushes are swapped (DynamicResource), so nothing else is restyled.
    /// </summary>
    internal static class Theme
    {
        private sealed record Palette(string Accent, string Hover, string Press, byte SoftAlpha, string OnAccent, string BrandA, string BrandB);

        private static readonly Dictionary<string, Palette> Palettes = new()
        {
            ["other"] = new("#FF8C1A", "#FFA64D", "#E67A0F", 0x24, "#1C1206", "#FF9E3C", "#FF6C05"),
            ["nvidia"] = new("#76B900", "#8FD11A", "#5F9600", 0x24, "#0D1600", "#8FD11A", "#5F9600"),
            ["amd"] = new("#E8262E", "#FF4D54", "#C41B22", 0x26, "#FFFFFF", "#FF4D54", "#B5161D"),
            ["intel"] = new("#2B8CFF", "#5AA6FF", "#1F74D9", 0x26, "#FFFFFF", "#5AA6FF", "#1662C4"),
        };

        private static string current = "";

        public static void SetVendor(string? vendor)
        {
            vendor = vendor != null && Palettes.ContainsKey(vendor) ? vendor : "other";
            if (vendor == current) return;
            current = vendor;
            var p = Palettes[vendor];
            var r = Application.Current.Resources;
            Color accent = C(p.Accent);
            r["AccentBrush"] = Solid(accent);
            r["AccentHoverBrush"] = Solid(C(p.Hover));
            r["AccentPressBrush"] = Solid(C(p.Press));
            r["AccentSoftBrush"] = Solid(Color.FromArgb(p.SoftAlpha, accent.R, accent.G, accent.B));
            r["OnAccentBrush"] = Solid(C(p.OnAccent));
            r["AccentGlowColor"] = accent;
            var brand = new LinearGradientBrush(C(p.BrandA), C(p.BrandB), 90);
            brand.Freeze();
            r["BrandBrush"] = brand;
        }

        public static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);

        public static SolidColorBrush Solid(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        public static Brush Res(string key) => (Brush)Application.Current.Resources[key];

        private static readonly Dictionary<string, (string Bg, string Fg, string Text)> Chips = new()
        {
            ["nvidia"] = ("#76B900", "#0D1600", "NV"),
            ["amd"] = ("#E8262E", "#FFFFFF", "AMD"),
            ["intel"] = ("#2B8CFF", "#FFFFFF", "INTEL"),
            ["other"] = ("#FF8C1A", "#1C1206", "GPU"),
        };

        /// <summary>The small brand badge (.vendor-chip). vendor null → the grey "–" placeholder.</summary>
        public static Border VendorChip(string? vendor, double minWidth = 34)
        {
            var chip = new Border { MinWidth = minWidth, Height = 22, Padding = new Thickness(6, 0, 6, 0), CornerRadius = new CornerRadius(5) };
            var text = new TextBlock { FontSize = 10, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            chip.Child = text;
            SetChip(chip, vendor);
            return chip;
        }

        public static void SetChip(Border chip, string? vendor)
        {
            var text = (TextBlock)chip.Child;
            if (vendor != null && Chips.TryGetValue(vendor, out var c))
            {
                chip.Background = Solid(C(c.Bg));
                text.Foreground = Solid(C(c.Fg));
                text.Text = c.Text;
            }
            else
            {
                chip.Background = Solid(C("#555555"));
                text.Foreground = Brushes.White;
                text.Text = vendor == null ? "–" : "GPU";
            }
        }
    }
}
