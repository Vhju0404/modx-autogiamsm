using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AutoGiamSM.ClientMod
{
    internal static class WindowTitleHelper
    {
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetWindowTextW(IntPtr hWnd, string lpString);

        private static long _lastApplyMs;
        private static string _appliedTitle = string.Empty;

        public static void Invalidate()
        {
            _appliedTitle = string.Empty;
            _lastApplyMs = 0;
        }

        public static void TickEnsureTitle()
        {
            if (!ModConfig.IsManaged)
            {
                return;
            }

            long now = mSystem.currentTimeMillis();
            if (!string.IsNullOrEmpty(_appliedTitle) && (now - _lastApplyMs) < 5000L)
            {
                return;
            }
            if ((now - _lastApplyMs) < 1500L)
            {
                return;
            }
            _lastApplyMs = now;

            string desired = BuildTitle();
            if (string.IsNullOrEmpty(desired) || desired == _appliedTitle)
            {
                return;
            }

            try
            {
                uint myPid = (uint)Process.GetCurrentProcess().Id;
                IntPtr found = IntPtr.Zero;
                EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
                {
                    uint pid;
                    GetWindowThreadProcessId(hWnd, out pid);
                    if (pid == myPid && IsWindowVisible(hWnd))
                    {
                        found = hWnd;
                        return false;
                    }
                    return true;
                }, IntPtr.Zero);

                if (found != IntPtr.Zero && SetWindowTextW(found, desired))
                {
                    _appliedTitle = desired;
                }
            }
            catch
            {
            }
        }

        private static string BuildTitle()
        {
            string user = ModConfig.PrivacyMode
                ? "***"
                : (!string.IsNullOrEmpty(ModConfig.Username) ? ModConfig.Username : ModConfig.AccountId);
            if (string.IsNullOrEmpty(user))
            {
                return string.Empty;
            }
            string sv = !string.IsNullOrEmpty(ModConfig.ServerName) ? ModConfig.ServerName : "NRO";
            string roleTag = ModConfig.IsKepRole ? "Acc Kẹp" : "Giảm SM";
            return user + " - " + sv + " [" + roleTag + "]";
        }
    }
}
