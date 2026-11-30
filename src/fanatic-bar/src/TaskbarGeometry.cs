// Read the classic task list's occupied buttons, rather than its elastic allocated width.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using Accessibility;
using System.Threading;

static partial class FanaticBar
{
    struct BarGeometry : IEquatable<BarGeometry>
    {
        public IntPtr Tray;
        public uint Dpi;
        public Rectangle Rect;
        public int ButtonWidth;
        public bool Equals(BarGeometry other) { return Tray == other.Tray && Dpi == other.Dpi && Rect == other.Rect && ButtonWidth == other.ButtonWidth; }
        public string Key { get { return Dpi + "x" + Rect.Width; } }
    }
    static BarGeometry geometry, geometryCandidate;
    static bool geometryPending;
    static DateTime geometrySince;
    static string BarGeometryKey { get { return geometry.Key; } }
    static bool IsGeometryMessage(int msg) { return msg == 0x007e || msg == 0x02e0 || msg == 0x001a; }
    static void QueueGeometryCheck() { if (ui != null) ui.Post(_ => CheckIconSize(), null); }
    static BarGeometry CaptureGeometry()
    {
        IntPtr tray = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Shell_TrayWnd", null); RECT r;
        if (tray == IntPtr.Zero || !GetWindowRect(tray, out r)) return new BarGeometry();
        int bw = 0;
        foreach (var s in spacers)
        {
            var rect = ShellIconRect(s.Ni);
            if (!rect.IsEmpty && rect.Top >= r.Top && rect.Bottom <= r.Bottom && rect.Width >= 8 && rect.Width <= 200) { bw = rect.Width; break; }
        }
        uint dpi = TaskbarDpi();
        // No laid-out icons yet: keep a width already observed at this DPI, otherwise use the classic 32-DIP button.
        if (bw == 0) bw = geometryCandidate.Dpi == dpi && geometryCandidate.ButtonWidth > 0 ? geometryCandidate.ButtonWidth : (int)(32 * dpi / 96);
        return new BarGeometry { Tray = tray, Dpi = dpi, Rect = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom), ButtonWidth = bw };
    }
    static void InitializeGeometry() { geometry = geometryCandidate = CaptureGeometry(); shownIconSize = IconSize(); }
    static void CheckGeometry()
    {
        var sample = CaptureGeometry();
        if (sample.Tray == IntPtr.Zero)
        {
            if (!geometryPending) { geometryPending = true; InvalidateTrayPreferences(); if (big != null) big.HideForLayout(); }
            geometryCandidate = sample; geometrySince = DateTime.UtcNow; return;
        }
        if (!geometryPending && sample.Equals(geometry)) return;
        if (!geometryPending || !sample.Equals(geometryCandidate))
        {
            geometryPending = true; geometryCandidate = sample; geometrySince = DateTime.UtcNow;
            InvalidateTrayPreferences();
            if (big != null) big.ResetGeometry(sample.Rect.Height);
            return;
        }
        if ((DateTime.UtcNow - geometrySince).TotalSeconds < 2) return;
        geometry = sample;
        taskBandFloorRight = 0;
        shownIconSize = IconSize();
        if (big != null)
        {
            big.ResetGeometry(sample.Rect.Height);
            PurgeGhostSpacers("display change", false);
            int count = ReadSpacerCount(sample.Key);
            RecreateSpacers(count > 0 ? count : big.SpacerCount(sample.ButtonWidth));
        }
        geometryPending = false;
        if (gear != null) { var old = gear.Ni.Icon; using (var b = DrawGear(shownIconSize)) gear.Ni.Icon = ToIcon(b); if (old != null) old.Dispose(); }
        RefreshAllIcons();
        Log("bar geometry: " + sample.Key + ", height " + sample.Rect.Height + ", button " + sample.ButtonWidth + ", icon " + shownIconSize + "; rebuilt");
    }

    sealed class TaskNeed
    {
        public IntPtr Tray;
        public Rectangle Band;
        public int Right;
        public DateTime At;
        public int Count;        // task buttons (groups), visible or paged out
        public bool Overflow;    // Explorer pages the buttons (the white up/down arrows)
    }
    static TaskNeed taskNeed;
    static int taskNeedBusy;
    static DateTime nextTaskNeed;
    static int TaskBandNeededRight(IntPtr tray, Rectangle band)
    {
        var cached = Volatile.Read(ref taskNeed);
        if (DateTime.UtcNow >= nextTaskNeed && Interlocked.CompareExchange(ref taskNeedBusy, 1, 0) == 0)
        {
            nextTaskNeed = DateTime.UtcNow.AddSeconds(2);
            var thread = new Thread(() =>
            {
                try
                {
                    IntPtr list = IntPtr.Zero;
                    EnumChildWindows(tray, (h, data) =>
                    {
                        var cls = new System.Text.StringBuilder(64); GetClassName(h, cls, cls.Capacity);
                        if (cls.ToString() == "MSTaskListWClass") list = h;
                        return true;
                    }, IntPtr.Zero);
                    RECT lr;
                    if (list == IntPtr.Zero || !GetWindowRect(list, out lr)) return;
                    var buttons = TaskButtonRects(list);
                    if (buttons == null) return;
                    int edge = TaskButtonsNeededRight(band, Rectangle.FromLTRB(lr.Left, lr.Top, lr.Right, lr.Bottom), buttons);
                    // Paging: Explorer stacks the buttons in rows inside a list window taller than the band (122 px in a
                    // 60 px taskbar at 150 %) and scrolls it behind white up/down arrows.
                    int minTop = int.MaxValue, maxTop = int.MinValue, rowH = 0;
                    foreach (var b in buttons) { minTop = Math.Min(minTop, b.Top); maxTop = Math.Max(maxTop, b.Top); rowH = Math.Max(rowH, b.Height); }
                    bool overflow = (buttons.Count > 0 && maxTop - minTop >= rowH / 2) || (!band.IsEmpty && lr.Bottom - lr.Top > band.Height + 4);
                    Volatile.Write(ref taskNeed, new TaskNeed { Tray = tray, Band = band, Right = edge, At = DateTime.UtcNow, Count = buttons.Count, Overflow = overflow });
                }
                catch (Exception) { /* Inaccessible/replaced shell: retain the conservative allocated-width fallback. */ }
                finally { Interlocked.Exchange(ref taskNeedBusy, 0); }
            }) { IsBackground = true, Name = "taskbar-need" };
            thread.SetApartmentState(ApartmentState.STA); thread.Start();
        }
        return cached != null && cached.Tray == tray && cached.Band == band && (DateTime.UtcNow - cached.At).TotalSeconds < 6 ? cached.Right : band.IsEmpty ? int.MaxValue : band.Right;
    }
    static int TaskButtonsNeededRight(Rectangle band, Rectangle list, List<Rectangle> buttons)
    {
        int right = list.Left;
        foreach (var r in buttons) right = Math.Max(right, r.Right);
        return right + Math.Max(0, band.Right - list.Right) + 2; // keep the band's trailing border
    }
    [DllImport("oleacc.dll")] static extern int AccessibleObjectFromWindow(IntPtr hwnd, uint id, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IAccessible obj);
    [DllImport("oleacc.dll")] static extern int AccessibleChildren(IAccessible obj, int start, int count, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] object[] children, out int obtained);

    static List<Rectangle> TaskButtonRects(IntPtr list)
    {
        var rects = new List<Rectangle>();
        Guid iid = new Guid("618736e0-3c3d-11cf-810c-00aa00389b71"); IAccessible obj;
        if (AccessibleObjectFromWindow(list, 0xfffffffc /*OBJID_CLIENT*/, ref iid, out obj) != 0 || obj == null) return null;
        try { ReadTaskButtons(obj, rects, 0); }
        finally { Marshal.ReleaseComObject(obj); }
        return rects;
    }
    static void ReadTaskButtons(IAccessible obj, List<Rectangle> rects, int depth)
    {
        if (depth > 4) return;
        int count = Math.Min(512, obj.accChildCount), obtained;
        var children = new object[count];
        if (count == 0 || AccessibleChildren(obj, 0, count, children, out obtained) < 0) return;
        for (int i = 0; i < obtained; i++)
        {
            var child = children[i] as IAccessible;
            try
            {
                IAccessible target = child ?? obj; object id = child == null ? children[i] : 0;
                int role = Convert.ToInt32(target.get_accRole(id));
                if (IsTaskButtonRole(role))
                {
                    int x, y, w, h; target.accLocation(out x, out y, out w, out h, id);
                    // Offscreen buttons can still provide their required widths; never use invisible zero rectangles.
                    var rect = new Rectangle(x, y, w, h);
                    if (w > 0 && h > 0 && (Convert.ToInt32(target.get_accState(id)) & 0x8000 /*INVISIBLE*/) == 0 && !rects.Contains(rect)) rects.Add(rect);
                }
                else if (child != null) ReadTaskButtons(child, rects, depth + 1);
            }
            finally { if (child != null) Marshal.ReleaseComObject(child); }
        }
    }
    static bool IsTaskButtonRole(int role)
    {
        // Explorer exposes grouped apps as menu/dropdown buttons, not PUSHBUTTON.
        return role == 0x2b || role == 0x0c || role == 0x38 || role == 0x39 || role == 0x3a;
    }
}
