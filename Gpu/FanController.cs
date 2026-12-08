using System;
using System.Collections.Generic;
using System.Linq;

namespace GpuClocksmith.Gpu
{
    public static class FanModes
    {
        public const string Auto = "auto";
        public const string Fixed = "fixed";
        public const string Curve = "curve";

        public static bool IsValid(string? m) => m == Auto || m == Fixed || m == Curve;
    }

    public sealed class FanPoint
    {
        public int Temp { get; set; }
        public int Speed { get; set; }

        public FanPoint() { }
        public FanPoint(int temp, int speed) { Temp = temp; Speed = speed; }
    }

    public static class FanCurve
    {
        public static List<FanPoint> Default() => new List<FanPoint>
        {
            new FanPoint(30, 30), new FanPoint(50, 38), new FanPoint(60, 48),
            new FanPoint(70, 62), new FanPoint(80, 82), new FanPoint(88, 100)
        };

        /// <summary>Sorted by temperature, 2–12 points, values within 0–100 and rising.</summary>
        public static List<FanPoint> Sanitize(IEnumerable<FanPoint>? points)
        {
            var list = (points ?? Enumerable.Empty<FanPoint>())
                .Where(p => p != null)
                .Select(p => new FanPoint(Math.Clamp(p.Temp, 0, 100), Math.Clamp(p.Speed, 0, 100)))
                .OrderBy(p => p.Temp)
                .ToList();

            // One point per temperature.
            for (int i = list.Count - 1; i > 0; i--)
                if (list[i].Temp == list[i - 1].Temp) list.RemoveAt(i);

            if (list.Count < 2 || list.Count > 12) return Default();

            // A fan curve never goes down as the card gets hotter.
            for (int i = 1; i < list.Count; i++)
                if (list[i].Speed < list[i - 1].Speed) list[i].Speed = list[i - 1].Speed;
            return list;
        }

        /// <summary>Linear interpolation between points; flat before the first and after the last.</summary>
        public static double Evaluate(IReadOnlyList<FanPoint> pts, double temp)
        {
            if (pts.Count == 0) return 100;
            if (temp <= pts[0].Temp) return pts[0].Speed;
            for (int i = 1; i < pts.Count; i++)
            {
                if (temp <= pts[i].Temp)
                {
                    var a = pts[i - 1];
                    var b = pts[i];
                    double t = (temp - a.Temp) / (double)(b.Temp - a.Temp);
                    return a.Speed + (b.Speed - a.Speed) * t;
                }
            }
            return pts[pts.Count - 1].Speed;
        }
    }

    /// <summary>
    /// Runs the fan mode. Auto hands control to the card. Fixed holds one duty. Curve follows the
    /// user's temperature curve, with hysteresis so the fans don't hunt up and down around a point.
    /// </summary>
    public sealed class FanController
    {
        private string appliedMode = "";
        private int lastSpeed = -1;
        private double tempAtLastChange = double.NaN;

        /// <summary>The fan this controller drives (null = every fan together).</summary>
        public int? FanIndex { get; }

        public FanController(int? fanIndex = null) { FanIndex = fanIndex; }

        public string Mode { get; private set; } = FanModes.Auto;
        public int FixedSpeed { get; private set; } = 50;
        public List<FanPoint> Curve { get; private set; } = FanCurve.Default();
        public int Hysteresis { get; private set; } = 3;

        /// <summary>Highest fan stop temperature allowed, so a card is never left without airflow when warm.</summary>
        public const int MaxStopTemp = 45;

        /// <summary>Stopped fans always start again once any GPU sensor (core, hot spot, memory) is above this.</summary>
        public const int StopSafetyTemp = 60;

        private const string StoppedMode = "stopped";

        /// <summary>Curve mode: stop the fans below StopBelow.</summary>
        public bool StopFans { get; private set; }
        public int StopBelow { get; private set; } = 30;

        /// <summary>True while the fans are stopped by the fan stop setting.</summary>
        public bool Stopped => appliedMode == StoppedMode;

        /// <summary>The duty GPU Clocksmith last asked for (0 while stopped), or null when the card is on its own curve.</summary>
        public int? Commanded => Stopped ? 0 : appliedMode == FanModes.Auto || lastSpeed < 0 ? null : lastSpeed;

        public void Configure(string mode, int fixedSpeed, List<FanPoint> curve, int hysteresis, bool stopFans = false, int stopBelow = 30)
        {
            StopFans = stopFans;
            StopBelow = Math.Clamp(stopBelow, 0, MaxStopTemp);
            Mode = FanModes.IsValid(mode) ? mode : FanModes.Auto;
            FixedSpeed = Math.Clamp(fixedSpeed, 0, 100);
            Curve = FanCurve.Sanitize(curve);
            Hysteresis = Math.Clamp(hysteresis, 0, 10);
            // Force the next tick to apply the new settings.
            appliedMode = "";
            lastSpeed = -1;
            tempAtLastChange = double.NaN;
        }

        /// <summary>
        /// Called about once a second with the GPU temperature and the hottest GPU sensor (core, hot spot or
        /// memory junction, when the system sensors read them). Returns an error or null.
        /// </summary>
        public string? Tick(NvmlGpu gpu, double? temp, double? hottest = null)
        {
            // Fan stop (curve mode): stop below StopBelow; start again StopBelow + hysteresis (at least 1 °C)
            // higher, or at once when any GPU sensor passes StopSafetyTemp. Cards whose lowest manual speed is
            // above 0 % are handed back to their own control, which stops the fans on cards with a zero-RPM mode.
            if (Mode == FanModes.Curve && StopFans && temp is double t0)
            {
                bool hot = Math.Max(t0, hottest ?? t0) > StopSafetyTemp;
                if (Stopped)
                {
                    if (!hot && t0 < StopBelow + Math.Max(1, Hysteresis)) return null;
                    appliedMode = "";
                    lastSpeed = -1;
                    tempAtLastChange = double.NaN;
                }
                else if (!hot && t0 < StopBelow)
                {
                    appliedMode = StoppedMode;
                    lastSpeed = -1;
                    tempAtLastChange = double.NaN;
                    return gpu.Limits.FanMin <= 0 ? gpu.SetFan(0, FanIndex) : gpu.SetFanAuto(FanIndex);
                }
            }

            if (Mode == FanModes.Auto)
            {
                if (appliedMode == FanModes.Auto) return null;
                appliedMode = FanModes.Auto;
                lastSpeed = -1;
                return gpu.SetFanAuto(FanIndex);
            }

            int target;
            if (Mode == FanModes.Fixed)
            {
                target = FixedSpeed;
            }
            else
            {
                if (temp is not double t) return null;
                // Going down only after the card has cooled by the hysteresis amount.
                double want = FanCurve.Evaluate(Curve, t);
                if (lastSpeed >= 0 && want < lastSpeed && !double.IsNaN(tempAtLastChange) && t > tempAtLastChange - Hysteresis)
                    return null;
                target = (int)Math.Round(want);
                if (target != lastSpeed) tempAtLastChange = t;
            }

            target = Math.Clamp(target, gpu.Limits.FanMin, gpu.Limits.FanMax);
            if (appliedMode == Mode && target == lastSpeed) return null;

            string? err = gpu.SetFan(target, FanIndex);
            if (err != null)
            {
                // Don't retry every second with the same error; Configure() or a mode change retries.
                appliedMode = Mode;
                lastSpeed = target;
                return err;
            }
            appliedMode = Mode;
            lastSpeed = target;
            return null;
        }

        /// <summary>Always called on exit so the card is never left on a fixed duty.</summary>
        public void Release(NvmlGpu? gpu)
        {
            if (gpu == null) return;
            if (appliedMode != "" && appliedMode != FanModes.Auto) gpu.SetFanAuto(FanIndex);
            appliedMode = "";
            lastSpeed = -1;
        }
    }
}
