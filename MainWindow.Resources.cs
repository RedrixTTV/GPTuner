using System;
using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace GpuClocksmith
{
    /// <summary>
    /// Keeps memory and CPU down while GPU Clocksmith is in the background, without changing what it does:
    /// fans, the overlay, recording, logging and the settings check keep running (they live in this
    /// process, not in the web page).
    /// - Minimised or in the tray: the page stops drawing and is suspended (its timers stop) unless the Memory
    ///   test is running, so it hands DWM no frames at all; it is asked to use less memory, and the process
    ///   trims its working set once, then every 10 minutes.
    /// </summary>
    public partial class MainWindow
    {
        [DllImport("psapi.dll")]
        private static extern bool EmptyWorkingSet(IntPtr hProcess);

        private DispatcherTimer? trimTimer;
        private bool inBackground;
        /// <summary>Minimised or in the tray, for the sampler thread. Starts true: a window that starts hidden
        /// never raises a change, one that shows does.</summary>
        private volatile bool backgroundNow = true;

        private void InitResourceSaving()
        {
            IsVisibleChanged += (_, _) => UpdateBackgroundState();
            StateChanged += (_, _) => UpdateBackgroundState();
            trimTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(10) };
            trimTimer.Tick += (_, _) => TrimMemory();
        }

        private async void UpdateBackgroundState()
        {
            bool background = !IsVisible || WindowState == WindowState.Minimized;
            backgroundNow = background;
            // The web view is only needed on screen for the pages it still draws. Hidden (minimised, in the
            // tray, or a native page showing) it draws nothing and is suspended, unless the Memory test runs in it.
            bool webShown = !background && !IsNativePage(currentPage);
            var core = Web?.CoreWebView2;
            if (Web != null && !memTestActive) Web.Visibility = webShown ? Visibility.Visible : Visibility.Hidden;
            if (core != null)
            {
                try
                {
                    core.MemoryUsageTargetLevel = webShown ? CoreWebView2MemoryUsageTargetLevel.Normal : CoreWebView2MemoryUsageTargetLevel.Low;
                    if (!webShown && !memTestActive)
                    {
                        if (!core.IsSuspended) await core.TrySuspendAsync();
                    }
                    else if (core.IsSuspended)
                    {
                        core.Resume();
                        PushState();
                        PushHistory();
                    }
                }
                catch { /* older WebView2 runtime: keep running normally */ }
            }

            if (background && !inBackground)
            {
                inBackground = true;
                // Give the page a moment to settle, then hand unused memory back to Windows.
                var once = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                once.Tick += (_, _) => { once.Stop(); if (inBackground) TrimMemory(); };
                once.Start();
                trimTimer?.Start();
            }
            else if (!background && inBackground)
            {
                inBackground = false;
                trimTimer?.Stop();
            }
        }

        private static void TrimMemory()
        {
            try
            {
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                using var p = Process.GetCurrentProcess();
                EmptyWorkingSet(p.Handle);
            }
            catch { /* best effort */ }
        }
    }
}
