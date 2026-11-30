// ExplorerPatcher's undocumented tray preference interface. All work stays on one STA;
// callback strings are copied immediately, and only real, still-live icon identities are promoted.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;

static partial class FanaticBar
{
    [StructLayout(LayoutKind.Sequential)]
    struct NOTIFYITEM
    {
        public IntPtr exePtr, tipPtr; // borrowed, never marshal as owned strings
        public IntPtr icon, hwnd;
        public uint pref, id;
        public Guid guid;
    }
    [ComImport, Guid("D782CCBA-AFB0-43F1-94DB-FDA3779EACCB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface INotificationCB { void Notify(uint ev, ref NOTIFYITEM item); }
    [ComImport, Guid("D133CE13-3537-48BA-93A7-AFCD5D2053B4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ITrayNotify
    {
        void RegisterCallback(INotificationCB cb, out uint handle);
        void UnregisterCallback(uint handle);
        void SetPreference(ref NOTIFYITEM item);
        void EnableAutoTray([MarshalAs(UnmanagedType.Bool)] bool on);
    }
    [ComImport, Guid("25DEAD04-1EAC-4911-9E3A-AD0A4AB560FD")] class TrayNotifyObj { }

    sealed class TrayItem
    {
        public string Exe, Tip;
        public IntPtr Hwnd;
        public uint Id, Preference, Pid;
        public Guid Guid;
    }
    sealed class TrayCollector : INotificationCB
    {
        readonly List<TrayItem> items = new List<TrayItem>();
        public volatile Exception Fault;
        public TrayItem[] Snapshot() { lock (items) return items.ToArray(); }
        [HandleProcessCorruptedStateExceptions, SecurityCritical]
        public void Notify(uint ev, ref NOTIFYITEM item)
        {
            if (Fault != null) return;
            try
            {
                uint pid; GetWindowThreadProcessId(item.hwnd, out pid);
                var copy = new TrayItem { Exe = Marshal.PtrToStringUni(item.exePtr), Tip = Marshal.PtrToStringUni(item.tipPtr),
                    Hwnd = item.hwnd, Id = item.id, Preference = item.pref, Guid = item.guid, Pid = pid };
                // Freeze snapshots before iterating: callbacks can reenter COM. Do not retain callback pointers/HICONs.
                lock (items)
                {
                    int old = items.FindIndex(x => x.Hwnd == copy.Hwnd && x.Id == copy.Id && x.Guid == copy.Guid);
                    if (old >= 0) items[old] = copy; else items.Add(copy);
                }
            }
            catch (Exception ex) { Fault = ex; }
        }
    }

    static int trayPromoteBusy, trayPromotionRequested = 1, trayEpoch, expectedSpacers;
    static uint promotionOwnerPid;
    static int promotionPasses;
    static int lastPromotionWrites;
    static volatile bool trayRetry = true, spacerPreferencesReady;
    static IntPtr preferenceTray;
    static uint preferencePid;
    static int lastTrayError;
    static DateTime nextTrayMaintenance;
    static long promotionNotBefore;
    // Keep corrupted RCWs alive so their finalizers cannot release the poisoned COM object.
    static readonly List<object> abandonedTrayObjects = new List<object>();
    static void RequestTrayPromotion() { Interlocked.Exchange(ref trayPromotionRequested, 1); }
    static void InvalidateTrayPreferences()
    {
        Interlocked.Increment(ref trayEpoch); spacerPreferencesReady = false; trayRetry = true; RequestTrayPromotion();
    }
    static void TrayMaintenance()
    {
        if (DateTime.UtcNow.Ticks < Interlocked.Read(ref promotionNotBefore)) return;
        bool requested = Interlocked.Exchange(ref trayPromotionRequested, 0) != 0;
        if (!requested && !trayRetry && DateTime.UtcNow < nextTrayMaintenance) return;
        nextTrayMaintenance = DateTime.UtcNow.AddSeconds(15);
        PromoteOwnTrayIcons(() => ui.Post(__ => ArrangeTray(), null));
    }
    static void PromoteOwnTrayIcons(Action onChanged)
    {
        if (DateTime.UtcNow.Ticks < Interlocked.Read(ref promotionNotBefore) || Interlocked.CompareExchange(ref trayPromoteBusy, 1, 0) != 0) return;
        var t = new Thread(TrayPromotionProcess) { IsBackground = true, Name = "tray-promote-supervisor" };
        t.SetApartmentState(ApartmentState.STA); t.Start(onChanged);
    }
    static void TrayPromotionProcess(object state)
    {
        int epoch = Volatile.Read(ref trayEpoch);
        try
        {
            string exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fanatic-bar.exe");
            string args = "--tray-promote " + Process.GetCurrentProcess().Id + " " + Volatile.Read(ref expectedSpacers) + " " + (bigMode ? "1" : "0") + " " + lastTrayError;
            using (var child = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardOutput = true }))
            {
                if (!child.WaitForExit(10000))
                {
                    child.Kill(); child.WaitForExit();
                    PromotionFailed(new TimeoutException("tray helper timed out"), true); return;
                }
                if (child.ExitCode == 2 || child.ExitCode < 0)
                {
                    PromotionFailed(new ExternalException("tray helper exited 0x" + child.ExitCode.ToString("x"), child.ExitCode), true); return;
                }
                string[] report = child.StandardOutput.ReadToEnd().Trim().Split(','); int reportedError, writes;
                if (report.Length != 2 || !int.TryParse(report[0], out reportedError) || !int.TryParse(report[1], out writes))
                { PromotionFailed(new InvalidOperationException("tray helper returned no report"), true); return; }
                lastTrayError = reportedError;
                trayRetry = child.ExitCode != 0 || epoch != Volatile.Read(ref trayEpoch);
                if (!trayRetry)
                {
                    lastTrayError = 0;
                    if (++promotionPasses == 1 || promotionPasses % 20 == 0) Log("tray promotion: " + promotionPasses + " isolated passes completed; last writes=" + writes);
                    var onChanged = state as Action; if (onChanged != null) onChanged();
                }
            }
        }
        catch (Exception ex) { PromotionFailed(ex, false); }
        finally { Interlocked.Exchange(ref trayPromoteBusy, 0); }
    }
    static bool PromotionSessionValid(IntPtr shell, uint pid, int epoch)
    {
        uint currentPid;
        return epoch == Volatile.Read(ref trayEpoch) && shell != IntPtr.Zero && IsWindow(shell)
            && shell == FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Shell_TrayWnd", null)
            && GetWindowThreadProcessId(shell, out currentPid) != 0 && currentPid == pid;
    }
    static void PromotionFailed(Exception ex, bool corrupted)
    {
        trayRetry = true; spacerPreferencesReady = false;
        int error = ex.HResult;
        if (corrupted) Interlocked.Exchange(ref promotionNotBefore, DateTime.UtcNow.AddSeconds(60).Ticks);
        if (error != lastTrayError) Log("tray promote: " + ex.GetType().Name + " 0x" + error.ToString("x") +
            (corrupted ? "; object abandoned; retry after 60 s" : "; retrying every 2 s"));
        lastTrayError = error;
    }

    // Attribute the actual thread entry point, including its cleanup handlers, rather than a surrounding lambda.
    [HandleProcessCorruptedStateExceptions, SecurityCritical]
    static void PromoteOwnTrayIconsWorker(object state)
    {
        ITrayNotify tn = null; var c = new TrayCollector(); uint handle = 0;
        bool registered = false, corrupted = false;
        try
        {
            string root = Path.GetDirectoryName(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\')) + "\\";
            IntPtr shell = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Shell_TrayWnd", null); uint pid;
            GetWindowThreadProcessId(shell, out pid); int epoch = Volatile.Read(ref trayEpoch);
            if (shell != preferenceTray || pid != preferencePid) { preferenceTray = shell; preferencePid = pid; spacerPreferencesReady = false; }
            if (!PromotionSessionValid(shell, pid, epoch)) throw new InvalidOperationException("tray changed");
            RECT originalRect; GetWindowRect(shell, out originalRect); uint originalDpi = GetDpiForWindow(shell);
            tn = (ITrayNotify)new TrayNotifyObj();
            tn.RegisterCallback(c, out handle); registered = true;
            int seen = -1;
            for (int wait = 0; wait < 12; wait++)
            {
                int count = c.Snapshot().Length; if (seen == count) break; seen = count;
                Thread.CurrentThread.Join(250); // pumps STA COM callbacks
            }
            var snapshot = c.Snapshot(); int n = 0, spacerCount = 0;
            foreach (var item in snapshot)
            {
                if (c.Fault != null) throw c.Fault;
                if (!PromotionSessionValid(shell, pid, epoch)) throw new InvalidOperationException("tray changed");
                RECT currentRect;
                if (!GetWindowRect(shell, out currentRect) || currentRect.Left != originalRect.Left || currentRect.Right != originalRect.Right
                    || currentRect.Top != originalRect.Top || currentRect.Bottom != originalRect.Bottom || GetDpiForWindow(shell) != originalDpi)
                    throw new InvalidOperationException("tray geometry changed");
                string exe = item.Exe;
                bool systemMic = bigMode && exe != null && string.Equals(Path.GetFileName(exe), "explorer.exe", StringComparison.OrdinalIgnoreCase)
                    && item.Guid == new Guid("7820ae82-23e3-4229-82c1-e41cb67d5b9c");
                if (exe == null || (!systemMic && !exe.StartsWith(root, StringComparison.OrdinalIgnoreCase))) continue;
                uint iconPid;
                if (!IsWindow(item.Hwnd) || GetWindowThreadProcessId(item.Hwnd, out iconPid) == 0 || iconPid != item.Pid) continue;
                bool ownSpacer = string.Equals(exe, Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fanatic-bar.exe"), StringComparison.OrdinalIgnoreCase)
                    && iconPid == promotionOwnerPid && item.Id >= 7201 && item.Id <= 7230;
                uint preference = systemMic ? 0u : 2u;
                if (item.Preference != preference)
                {
                    // Use a fresh identity and owned strings; do not replay HICONs or fabricate unpublished spacer IDs.
                    IntPtr exePtr = Marshal.StringToCoTaskMemUni(exe), tipPtr = IntPtr.Zero;
                    try
                    {
                        tipPtr = Marshal.StringToCoTaskMemUni(item.Tip ?? "");
                        var x = new NOTIFYITEM { exePtr = exePtr, tipPtr = tipPtr, hwnd = item.Hwnd, id = item.Id, guid = item.Guid, pref = preference };
                        tn.SetPreference(ref x); n++;
                    }
                    catch (ArgumentException) { continue; } // removed since enumeration
                    finally { Marshal.FreeCoTaskMem(exePtr); if (tipPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(tipPtr); }
                }
                if (ownSpacer) spacerCount++;
            }
            if (c.Fault != null) throw c.Fault;
            if (!PromotionSessionValid(shell, pid, epoch)) throw new InvalidOperationException("tray changed");
            spacerPreferencesReady = !bigMode || spacerCount == Volatile.Read(ref expectedSpacers);
            bool recovered = lastTrayError != 0;
            lastTrayError = 0; trayRetry = !spacerPreferencesReady;
            lastPromotionWrites = n;
            if (n > 0) Log("tray: updated " + n + " own/microphone preference(s)");
            var onChanged = state as Action;
            if ((n > 0 || recovered || !trayRetry) && onChanged != null) onChanged();
        }
        catch (AccessViolationException ex) { corrupted = true; PromotionFailed(ex, true); }
        catch (SEHException ex) { corrupted = true; PromotionFailed(ex, true); }
        catch (Exception ex) { PromotionFailed(ex, false); }
        finally
        {
            // No further method on a poisoned object, including unregister/release. A fault in cleanup skips release too.
            if (!corrupted && tn != null)
            {
                try
                {
                    if (registered) tn.UnregisterCallback(handle);
                    if (c.Fault != null) throw c.Fault;
                    Marshal.ReleaseComObject(tn);
                }
                catch (AccessViolationException ex) { corrupted = true; PromotionFailed(ex, true); }
                catch (SEHException ex) { corrupted = true; PromotionFailed(ex, true); }
                catch (Exception ex) { corrupted = true; PromotionFailed(ex, false); }
            }
            if (corrupted) lock (abandonedTrayObjects) { if (tn != null) abandonedTrayObjects.Add(tn); abandonedTrayObjects.Add(c); }
            GC.KeepAlive(c);
            Interlocked.Exchange(ref trayPromoteBusy, 0);
        }
    }
}
