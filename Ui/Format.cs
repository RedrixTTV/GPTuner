using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GpuClocksmith.Ui
{
    /// <summary>Text helpers ported one-to-one from app.js, so native and web pages word things the same way.</summary>
    internal static class Format
    {
        public static readonly Dictionary<string, string> VendorNames = new()
        {
            ["nvidia"] = "NVIDIA", ["amd"] = "AMD", ["intel"] = "Intel", ["other"] = "GPU"
        };

        /// <summary>shortName(): drops the brand prefix and (TM)/(R).</summary>
        public static string ShortName(string? name)
        {
            string s = Regex.Replace(name ?? "", @"^(NVIDIA|AMD|Intel\(R\))\s+", "", RegexOptions.IgnoreCase);
            return Regex.Replace(s, @"\(TM\)|\(R\)", "", RegexOptions.IgnoreCase);
        }

        /// <summary>gpuSubtitle(): "NVIDIA · Discrete · 16 GB", plus " · monitor only" for cards GPU Clocksmith can't tune.</summary>
        public static string GpuSubtitle(JsonElement g, bool forceTunable = false)
        {
            string kind = g.Bool("integrated") ? "Integrated" : "Discrete";
            string mem = "";
            if (g.Num("vramMb") is double mb && mb > 0)
                mem = mb >= 1024 ? $" · {Math.Round(mb / 1024)} GB" : $" · {Math.Round(mb)} MB";
            string vendor = VendorNames.TryGetValue(g.Str("vendor"), out var v) ? v : "GPU";
            return $"{vendor} · {kind}{mem}" + (forceTunable || g.Bool("tunable") ? "" : " · monitor only");
        }

        /// <summary>fmt(v, d): "–" for no value.</summary>
        public static string Num(double? v, int decimals = 0) =>
            v is double d && !double.IsNaN(d) ? d.ToString("F" + decimals, CultureInfo.InvariantCulture) : "–";

        /// <summary>fmtDur(): m:ss, or h:mm:ss from an hour.</summary>
        public static string Duration(double seconds)
        {
            int sec = (int)Math.Max(0, Math.Round(seconds));
            int m = sec / 60, s = sec % 60;
            return m >= 60 ? $"{m / 60}:{m % 60:00}:{s:00}" : $"{m}:{s:00}";
        }

        public static string Signed(double v)
        {
            long r = (long)Math.Floor(v + 0.5); // JavaScript's Math.round
            return (r > 0 ? "+" : "") + r.ToString(CultureInfo.InvariantCulture);
        }
    }
}
