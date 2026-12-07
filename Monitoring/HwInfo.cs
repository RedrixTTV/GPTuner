using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Text;

namespace GpuClocksmith.Monitoring
{
    public sealed class HwReading
    {
        public string Key { get; set; } = "";
        public string Group { get; set; } = "";
        public string Name { get; set; } = "";
        public string Unit { get; set; } = "";
        public int Type { get; set; }
        public double Value { get; set; }
    }

    /// <summary>
    /// Reads every sensor HWiNFO publishes (CPU and motherboard temperatures, GPU hot spot and memory
    /// junction, VRM, fans in RPM…) from its shared memory, the same way MSI Afterburner's HWiNFO
    /// plugin does. HWiNFO must be running with "Shared Memory Support" turned on in its settings.
    /// The reader uses the sizes and offsets HWiNFO writes into its own header, so it follows layout changes.
    /// </summary>
    public static class HwInfo
    {
        private const string MapName = "Global\\HWiNFO_SENS_SM2";
        private const uint Magic = 0x53695748;   // 'SiWH'
        private const int HeaderSize = 44;
        private const int SensorNameLen = 128;
        private const int EntryNameLen = 128;
        private const int UnitLen = 16;

        // The mapping stays open between reads; it is reopened every 10 s (or when the header looks wrong) so
        // a restarted HWiNFO, which creates a new mapping, is picked up.
        private static MemoryMappedFile? mmf;
        private static MemoryMappedViewAccessor? view;
        private static long openedAt;
        private const long ReopenMs = 10_000;

        // Names and units almost never change, so each sensor and entry is decoded once and reused while its
        // bytes (everything before the value) stay the same. Only the values are read on every call.
        private static byte[][] sensorRaw = Array.Empty<byte[]>();
        private static (uint id, uint inst, string name)[] sensorText = Array.Empty<(uint, uint, string)>();
        private static byte[][] entryRaw = Array.Empty<byte[]>();
        private static HwReading?[] entryText = Array.Empty<HwReading?>();
        private const int EntryHead = 0x11C; // type, sensor index, id, names and unit come before the value

        private static void Close()
        {
            try { view?.Dispose(); } catch { /* gone */ }
            try { mmf?.Dispose(); } catch { /* gone */ }
            view = null;
            mmf = null;
        }

        public static List<HwReading>? Read(out string status)
        {
            try
            {
                long now = Environment.TickCount64;
                if (view == null || now - openedAt > ReopenMs)
                {
                    Close();
                    mmf = MemoryMappedFile.OpenExisting(MapName, MemoryMappedFileRights.Read);
                    view = mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
                    openedAt = now;
                }
                var v = view;

                var head = new byte[HeaderSize];
                v.ReadArray(0, head, 0, HeaderSize);
                if (BitConverter.ToUInt32(head, 0) != Magic)
                {
                    Close();
                    status = "HWiNFO is closing or has stopped sharing sensors.";
                    return null;
                }
                uint sOff = BitConverter.ToUInt32(head, 0x14), sSize = BitConverter.ToUInt32(head, 0x18), sCount = BitConverter.ToUInt32(head, 0x1C);
                uint eOff = BitConverter.ToUInt32(head, 0x20), eSize = BitConverter.ToUInt32(head, 0x24), eCount = BitConverter.ToUInt32(head, 0x28);
                if (sSize < 8 + 2 * SensorNameLen || eSize < 0x13C || sCount > 4096 || eCount > 16384)
                {
                    status = "HWiNFO's shared memory has an unexpected layout.";
                    return null;
                }

                long end = Math.Max((long)sOff + sSize * sCount, (long)eOff + eSize * eCount);
                if (end > v.Capacity) { Close(); status = "HWiNFO's shared memory is incomplete."; return null; }

                if (sensorRaw.Length != sCount) { sensorRaw = new byte[sCount][]; sensorText = new (uint, uint, string)[sCount]; }
                var buf = new byte[sSize];
                bool sensorsChanged = false;
                for (uint i = 0; i < sCount; i++)
                {
                    v.ReadArray(sOff + i * sSize, buf, 0, (int)sSize);
                    var known = sensorRaw[i];
                    if (known != null && known.Length == buf.Length && buf.AsSpan().SequenceEqual(known)) continue;
                    sensorRaw[i] = (byte[])buf.Clone();
                    sensorsChanged = true;
                    string orig = Str(buf, 8, SensorNameLen), user = Str(buf, 8 + SensorNameLen, SensorNameLen);
                    sensorText[i] = (BitConverter.ToUInt32(buf, 0), BitConverter.ToUInt32(buf, 4), user.Length > 0 ? user : orig);
                }

                // Entries carry their sensor's (group) name, so a changed sensor means decoding them again.
                if (entryRaw.Length != eCount || sensorsChanged) { entryRaw = new byte[eCount][]; entryText = new HwReading?[eCount]; }
                var list = new List<HwReading>((int)eCount);
                var e = new byte[eSize];
                for (uint i = 0; i < eCount; i++)
                {
                    v.ReadArray(eOff + i * eSize, e, 0, (int)eSize);
                    var headBytes = e.AsSpan(0, EntryHead);
                    var known = entryRaw[i];
                    HwReading? text = entryText[i];
                    if (known == null || !headBytes.SequenceEqual(known))
                    {
                        entryRaw[i] = headBytes.ToArray();
                        text = null;
                        uint type = BitConverter.ToUInt32(e, 0), si = BitConverter.ToUInt32(e, 4), id = BitConverter.ToUInt32(e, 8);
                        if (type != 0 && si < sCount)
                        {
                            string orig = Str(e, 0x0C, EntryNameLen), user = Str(e, 0x8C, EntryNameLen);
                            var sn = sensorText[(int)si];
                            text = new HwReading
                            {
                                Key = $"hw:{sn.id:X8}-{sn.inst}-{id:X8}",
                                Group = sn.name,
                                Name = user.Length > 0 ? user : orig,
                                Unit = Str(e, 0x10C, UnitLen),
                                Type = (int)type
                            };
                        }
                        entryText[i] = text;
                    }
                    if (text == null) continue;
                    double value = BitConverter.ToDouble(e, 0x11C);
                    if (double.IsNaN(value) || double.IsInfinity(value)) continue;
                    // A fresh reading object per call: callers keep lists from earlier calls.
                    list.Add(new HwReading { Key = text.Key, Group = text.Group, Name = text.Name, Unit = text.Unit, Type = text.Type, Value = value });
                }
                status = $"HWiNFO: {list.Count} readings from {sCount} sensors.";
                return list;
            }
            catch (FileNotFoundException)
            {
                Close();
                status = "HWiNFO isn't running, or its \"Shared Memory Support\" setting is off.";
                return null;
            }
            catch (Exception ex)
            {
                Close();
                status = "Couldn't read HWiNFO: " + ex.Message;
                return null;
            }
        }

        private static string Str(byte[] b, int at, int len)
        {
            int n = 0;
            while (n < len && at + n < b.Length && b[at + n] != 0) n++;
            return Encoding.Latin1.GetString(b, at, n).Trim();
        }
    }
}
