// Crowded taskbar: when Explorer starts paging the app buttons (a second "page" behind white up/down arrows), switch the
// taskbar to small icons. The taskbar gets lower (60 -> 46 px at 150 %), the big bar scales with it (u = height / 66) and
// the buttons get a little narrower, so everything fits in one row again. When enough apps close, switch back.
// Only a switch made here is undone: an owner who chose small icons himself keeps them.
using System;
using System.Drawing;
using Microsoft.Win32;

static partial class FanaticBar
{
    const string AdvancedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    const string CrowdKey = @"Software\fanatic", CrowdValue = "AutoSmallIconsAt";   // button count when we switched
    const int CrowdHysteresis = 2;   // back to large icons only with this many fewer buttons than at the switch
    static System.Windows.Forms.Timer crowdTimer;
    static int crowdOverflowTicks, crowdRoomTicks;

    static void StartCrowdWatch()
    {
        crowdTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        crowdTimer.Tick += (s, e) => { try { CheckCrowding(); } catch (Exception ex) { Log("crowding: " + ex.Message); } };
        crowdTimer.Start();
    }

    static int ReadDword(string key, string name, int fallback)
    {
        using (var k = Registry.CurrentUser.OpenSubKey(key)) { var v = k == null ? null : k.GetValue(name); return v is int ? (int)v : fallback; }
    }

    static void CheckCrowding()
    {
        IntPtr tray = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Shell_TrayWnd", null);
        if (tray == IntPtr.Zero || geometryPending) { crowdOverflowTicks = crowdRoomTicks = 0; return; }
        Rectangle band = TaskButtonRect();
        TaskBandNeededRight(tray, band);   // refreshes the button sample in the background (at most every 2 s)
        var need = System.Threading.Volatile.Read(ref taskNeed);
        if (need == null || need.Tray != tray || (DateTime.UtcNow - need.At).TotalSeconds > 6 || need.Count == 0) return;

        bool small = ReadDword(AdvancedKey, "TaskbarSmallIcons", 0) == 1;
        int switchedAt = ReadDword(CrowdKey, CrowdValue, 0);
        // Crowded: Explorer pages the buttons, or the app buttons leave the bar too little room even with its optional
        // zones dropped (the bar would stay hidden).
        var b = big;
        bool starved = b != null && b.Starved && (DateTime.UtcNow - b.StarvedAt).TotalSeconds < 6;
        if (!small)
        {
            if (switchedAt > 0) ClearCrowdMark();   // large again by some other hand: forget our switch
            crowdRoomTicks = 0;
            crowdOverflowTicks = need.Overflow || starved ? crowdOverflowTicks + 1 : 0;
            if (crowdOverflowTicks >= 2) { crowdOverflowTicks = 0; SetSmallIcons(tray, true, need.Count); }
            return;
        }
        crowdOverflowTicks = 0;
        if (switchedAt == 0) return;   // the owner's own small icons
        crowdRoomTicks = !need.Overflow && !starved && need.Count <= switchedAt - CrowdHysteresis ? crowdRoomTicks + 1 : 0;
        if (crowdRoomTicks >= 3) { crowdRoomTicks = 0; SetSmallIcons(tray, false, need.Count); }
    }

    static void SetSmallIcons(IntPtr tray, bool small, int count)
    {
        using (var k = Registry.CurrentUser.CreateSubKey(AdvancedKey)) k.SetValue("TaskbarSmallIcons", small ? 1 : 0, RegistryValueKind.DWord);
        if (small) using (var k = Registry.CurrentUser.CreateSubKey(CrowdKey)) k.SetValue(CrowdValue, count, RegistryValueKind.DWord);
        else ClearCrowdMark();
        IntPtr r; SendMessageTimeout(tray, 0x001A /*WM_SETTINGCHANGE*/, IntPtr.Zero, "TraySettings", 2, 3000, out r);
        Log("taskbar " + (small ? "crowded" : "has room again") + " (" + count + " app buttons): " + (small ? "small" : "large") + " icons");
    }
    static void ClearCrowdMark()
    {
        using (var k = Registry.CurrentUser.OpenSubKey(CrowdKey, true)) if (k != null) k.DeleteValue(CrowdValue, false);
    }
}
