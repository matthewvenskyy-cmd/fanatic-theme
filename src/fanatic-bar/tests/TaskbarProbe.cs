// Read-only diagnostics: no tray icons, COM promotion, focus changes or runtime services.
using System;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

class TaskbarProbe
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr OpenDesktop(string name, uint flags, bool inherit, uint access);
    [DllImport("user32.dll", SetLastError = true)] static extern bool SetThreadDesktop(IntPtr desktop);
    [STAThread] static int Main()
    {
        FanaticBar.ProbeWidths(); int result = 1;
        var thread = new System.Threading.Thread(() => result = Run());
        thread.SetApartmentState(System.Threading.ApartmentState.STA); thread.Start(); thread.Join();
        return result;
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void Inspect() { FanaticBar.TaskbarProbe(); }
    static int Run()
    {
        try
        {
            // Select the interactive desktop for this diagnostic thread only. Never SwitchDesktop or send input.
            IntPtr desktop = OpenDesktop("Default", 0, false, 0x0043 /*READOBJECTS | ENUMERATE | CREATEWINDOW (UIA hidden proxies)*/);
            Console.WriteLine("read desktop: {0}, error={1}", desktop != IntPtr.Zero && SetThreadDesktop(desktop), Marshal.GetLastWin32Error());
            Inspect(); return 0;
        }
        catch (Exception ex) { Console.WriteLine(ex); return 1; }
    }
}
static partial class FanaticBar
{
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    public static void ProbeWidths()
    {
        SetProcessDpiAwarenessContext((IntPtr)(-4));
        Strings.Load("en"); LoadLocalizedArrays(); bigBatShown = 75;
        using (var bar = new BigBar(true))
        {
            bar.Size = new Size(1800, 72); int count = bar.SpacerCount(48);
            Console.WriteLine("height=72 natural={0} minimum={1} spacers={2} room={3}",
                typeof(BigBar).GetField("needWidth", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(bar),
                typeof(BigBar).GetField("minimumWidth", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(bar), count, count * 48);
        }
    }
    public static void TaskbarProbe()
    {
        SetProcessDpiAwarenessContext((IntPtr)(-4));
        IntPtr tray = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Shell_TrayWnd", null);
        Console.WriteLine("taskbar dpi={0}", TaskbarDpi());
        DumpWindow(tray);
        EnumChildWindows(tray, (h, data) =>
        {
            var name = new StringBuilder(128); GetClassName(h, name, name.Capacity);
            string cls = name.ToString();
            if (cls == "ReBarWindow32" || cls == "MSTaskSwWClass" || cls == "MSTaskListWClass" || cls == "TrayNotifyWnd"
                || cls == "ControlCenterButton" || cls == "TrayInputIndicatorWClass" || cls == "TrayButton" || cls == "TrayShowDesktopButtonWClass" || cls == "ToolbarWindow32"
                || cls.StartsWith("WindowsForms", StringComparison.Ordinal)) DumpWindow(h);
            if (cls == "MSTaskListWClass")
            {
                var measured = TaskButtonRects(h);
                Console.WriteLine("MSAA count={0}", measured == null ? -1 : measured.Count);
                if (measured != null) foreach (var button in measured) Console.WriteLine("MSAA button: {0}", button);
                RECT listRect; GetWindowRect(h, out listRect);
                if (measured != null) Console.WriteLine("MSAA needed right={0}", TaskButtonsNeededRight(TaskButtonRect(), Rectangle.FromLTRB(listRect.Left,listRect.Top,listRect.Right,listRect.Bottom), measured));
                Guid iid = new Guid("618736e0-3c3d-11cf-810c-00aa00389b71"); Accessibility.IAccessible acc;
                if (AccessibleObjectFromWindow(h, 0xfffffffc, ref iid, out acc) == 0 && acc != null)
                {
                    try { DumpAccessible(acc, 0); } finally { Marshal.ReleaseComObject(acc); }
                }
                var list = AutomationElement.FromHandle(h);
                var buttons = list.FindAll(TreeScope.Descendants, Condition.TrueCondition);
                int right = 0;
                foreach (AutomationElement b in buttons)
                {
                    var r = b.Current.BoundingRectangle;
                    Console.WriteLine("  task element {0} {3} class={4}: {1} offscreen={2}", b.Current.Name, r, b.Current.IsOffscreen, b.Current.ControlType.ProgrammaticName, b.Current.ClassName);
                    if (!r.IsEmpty) right = Math.Max(right, (int)Math.Ceiling(r.Right));
                }
                Console.WriteLine("task-button count={0} last right={1}", buttons.Count, right);
            }
            return true;
        }, IntPtr.Zero);
        var tb = TrayToolbar();
        Console.WriteLine("tray toolbar buttons={0}, live-owner buttons={1}", (int)Msg(tb, TB_BUTTONCOUNT, IntPtr.Zero, IntPtr.Zero), AccountedTrayButtons(TrayButtons(tb)));
        IntPtr foreground = GetForegroundWindow(); uint foregroundPid; uint tid = GetWindowThreadProcessId(foreground, out foregroundPid);
        Console.WriteLine("foreground hwnd={0} thread={1} HKL=0x{2:X}", foreground, tid, GetKeyboardLayout(tid).ToInt64());
    }
    static void DumpAccessible(Accessibility.IAccessible acc, int depth)
    {
        if (depth > 3) return;
        int obtained, count = acc.accChildCount; var children = new object[count];
        if (count == 0 || AccessibleChildren(acc, 0, count, children, out obtained) < 0) return;
        for (int i = 0; i < obtained; i++)
        {
            var child = children[i] as Accessibility.IAccessible;
            try
            {
                var target = child ?? acc; object id = child == null ? children[i] : 0;
                int x,y,w,h; target.accLocation(out x,out y,out w,out h,id);
                Console.WriteLine("MSAA role=0x{0:X} state=0x{1:X} [{2},{3},{4},{5}] name={6}", Convert.ToInt32(target.get_accRole(id)), Convert.ToInt32(target.get_accState(id)),x,y,w,h,target.get_accName(id));
                if (child != null) DumpAccessible(child, depth+1);
            }
            finally { if (child != null) Marshal.ReleaseComObject(child); }
        }
    }
    static void DumpWindow(IntPtr h)
    {
        var name = new StringBuilder(128); GetClassName(h, name, name.Capacity); RECT r;
        GetWindowRect(h, out r);
        Console.WriteLine("{0}: [{1},{2},{3},{4}] width={5} height={6} visible={7}", name, r.Left, r.Top, r.Right, r.Bottom, r.Right-r.Left, r.Bottom-r.Top, IsWindowVisible(h));
    }
}
