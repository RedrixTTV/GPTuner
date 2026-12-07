using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace GpuClocksmith.Ui
{
    /// <summary>
    /// Forgiving readers for the host's JSON messages (the same ones the web page receives): a missing or
    /// null field gives the default instead of throwing, like reading an undefined property in JavaScript.
    /// </summary>
    internal static class J
    {
        public static JsonElement? Get(this JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null && v.ValueKind != JsonValueKind.Undefined
                ? v : null;

        public static JsonElement Obj(this JsonElement e, string name) =>
            e.Get(name) is { ValueKind: JsonValueKind.Object } v ? v : default;

        public static bool Has(this JsonElement e, string name) => e.Get(name) != null;

        public static string Str(this JsonElement e, string name, string def = "") =>
            e.Get(name) is { } v ? (v.ValueKind == JsonValueKind.String ? v.GetString() ?? def : v.ToString()) : def;

        public static bool Bool(this JsonElement e, string name) =>
            e.Get(name) is { } v && (v.ValueKind == JsonValueKind.True || (v.ValueKind == JsonValueKind.Number && v.GetDouble() != 0)
                                     || (v.ValueKind == JsonValueKind.String && (v.GetString() ?? "").Length > 0)
                                     || v.ValueKind == JsonValueKind.Object || v.ValueKind == JsonValueKind.Array);

        public static double? Num(this JsonElement e, string name) =>
            e.Get(name) is { ValueKind: JsonValueKind.Number } v ? v.GetDouble() : null;

        public static int Int(this JsonElement e, string name, int def = 0) =>
            e.Num(name) is double d ? (int)System.Math.Round(d) : def;

        public static List<JsonElement> Arr(this JsonElement e, string name) =>
            e.Get(name) is { ValueKind: JsonValueKind.Array } v ? v.EnumerateArray().ToList() : new List<JsonElement>();

        public static bool IsSet(this JsonElement e) =>
            e.ValueKind != JsonValueKind.Undefined && e.ValueKind != JsonValueKind.Null && e.ValueKind != JsonValueKind.False;
    }
}
