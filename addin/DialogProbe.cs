using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace ClaudeBridge
{
    // When the RobotStudio UI thread does not answer, the usual cause is a dialog waiting for the
    // user (a modified module, a newer RAPID module after a restore...). This lists the visible
    // dialogs of the RobotStudio process so the error can name them. It only reads window texts:
    // it never answers or closes a dialog, that stays the user's decision.
    public partial class ClaudeBridgeAddIn
    {
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder s, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder s, int max);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);
        private const uint GW_OWNER = 4;

        private static string WindowText(IntPtr h)
        {
            var sb = new StringBuilder(1024);
            GetWindowText(h, sb, sb.Capacity);
            return sb.ToString().Trim();
        }

        private static string WindowClass(IntPtr h)
        {
            var sb = new StringBuilder(256);
            GetClassName(h, sb, sb.Capacity);
            return sb.ToString();
        }

        // Visible windows of this process that have an owner (dialogs) or are standard dialogs (#32770),
        // with their title and, for standard dialogs, the static texts they show.
        private static List<string> OpenDialogs()
        {
            var list = new List<string>();
            try
            {
                uint me = (uint)Process.GetCurrentProcess().Id;
                EnumWindows((h, _) =>
                {
                    if (!IsWindowVisible(h)) return true;
                    GetWindowThreadProcessId(h, out var pid);
                    if (pid != me) return true;
                    var cls = WindowClass(h);
                    bool standard = cls == "#32770";
                    if (!standard && GetWindow(h, GW_OWNER) == IntPtr.Zero) return true;   // main window, tool windows
                    var title = WindowText(h);
                    var texts = new List<string>();
                    if (standard)
                        EnumChildWindows(h, (c, __) =>
                        {
                            var ccls = WindowClass(c);
                            var t = WindowText(c);
                            if (t.Length > 0 && IsWindowVisible(c) && (ccls == "Static" || ccls.Contains("DirectUIHWND") || ccls == "Edit"))
                                texts.Add(t);
                            return true;
                        }, IntPtr.Zero);
                    if (title.Length == 0 && texts.Count == 0) return true;
                    list.Add("\"" + title + "\"" + (texts.Count > 0 ? ": " + string.Join(" / ", texts.Distinct()) : ""));
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
            return list;
        }

        private static string UiBlockedMessage(int timeoutSeconds)
        {
            var dialogs = OpenDialogs();
            if (dialogs.Count == 0)
                return "RobotStudio's UI thread did not respond within " + timeoutSeconds + " seconds (busy with a long " +
                       "operation, or a dialog that could not be identified).";
            return "RobotStudio's UI thread did not respond within " + timeoutSeconds + " seconds: a dialog is waiting for " +
                   "an answer in RobotStudio. Answer it there (Claude does not answer RobotStudio dialogs), then retry. Open dialog" +
                   (dialogs.Count > 1 ? "s" : "") + ": " + string.Join(" | ", dialogs);
        }
    }
}
