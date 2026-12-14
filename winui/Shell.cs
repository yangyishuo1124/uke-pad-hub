using Microsoft.UI.Xaml;
using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Reflection;
namespace UkePadHub;

public sealed partial class MainWindow
{
    private TrayIcon? tray;
    internal bool TrayReady => tray?.Ready == true;
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static string StartupCommand => $"\"{Environment.ProcessPath}\" --silent";
    private void InitializeShell(bool live)
    {
        string dir = AppContext.BaseDirectory;
        AppWindow.SetIcon(Path.Combine(dir,"Hub.ico"));
        Brand.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(Path.Combine(dir,"Hub.png")));
        BuildLabel.Text = $"版本 {Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)} · {RuntimeInformation.ProcessArchitecture}";
        LicenseText.Text = File.ReadAllText(Path.Combine(dir,"LICENSE.txt"));
        if (!live) { SilentStartup.IsEnabled = false; return; }
        tray = new TrayIcon(WinRT.Interop.WindowNative.GetWindowHandle(this),
            () => DispatcherQueue.TryEnqueue(ShowConsole),
            () => DispatcherQueue.TryEnqueue(() => { quitRequested = true; Close(); }));
        try {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            SilentStartup.IsOn = key?.GetValue("UkePadHub") is string;
            if (SilentStartup.IsOn && !Equals(key?.GetValue("UkePadHub"), StartupCommand)) SaveStartup();
            if (!TrayReady) Report("托盘暂不可用","请保持窗口打开或最小化。",false);
            EnsureShortcut(false);
        } catch (Exception e) { Report("无法更新启动设置",e.Message,false); }
    }
    private void SaveStartup()
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (SilentStartup.IsOn) key.SetValue("UkePadHub",StartupCommand);
        else key.DeleteValue("UkePadHub",false);
    }
    private void StartupChanged(object sender,RoutedEventArgs args)
    {
        if (!initialized || !SilentStartup.IsEnabled) return;
        try { SaveStartup(); }
        catch (Exception e) {
            SilentStartup.IsEnabled = false; SilentStartup.IsOn = !SilentStartup.IsOn;
            SilentStartup.IsEnabled = true; Report("未能保存自启设置", e.Message,false);
        }
    }
    private static void EnsureShortcut(bool force)
    {
        string exe = Environment.ProcessPath!;
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),"UkePadHub.lnk");
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\UkePadHub");
        if (!force && File.Exists(path) && Equals(key.GetValue("ShortcutTarget"),exe)) return;
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true)!)!;
        try {
            dynamic link = shell.CreateShortcut(path);
            try {
                if (File.Exists(path) && !string.Equals(Path.GetFileName((string)link.TargetPath),"UkePadHub.exe",StringComparison.OrdinalIgnoreCase)) throw new IOException("桌面已存在指向其他应用的同名快捷方式。");
                link.TargetPath = exe; link.WorkingDirectory = AppContext.BaseDirectory;
                link.IconLocation = exe + ",0"; link.Arguments = ""; link.Save();
                key.SetValue("ShortcutTarget",exe);
            } finally { Marshal.FinalReleaseComObject(link); }
        } finally { Marshal.FinalReleaseComObject(shell); }
    }
    private void CreateShortcut(object sender,RoutedEventArgs args)
    {
        try { EnsureShortcut(true); Report("桌面快捷方式已更新","UkePadHub",true); }
        catch (Exception e) { Report("未能创建快捷方式",e.Message,false); }
    }
}

internal sealed class TrayIcon : IDisposable
{
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct IconData {
        internal uint size; internal nint hwnd; internal uint id,flags,callback; internal nint icon;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] internal string tip;
        internal uint state, mask;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] internal string info;
        internal uint version;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)] internal string title;
        internal uint infoFlags; internal Guid guid; internal nint balloon;
    }
    private delegate nint Subclass(nint h,uint msg,nint w,nint l,nuint id,nuint data);
    [DllImport("comctl32.dll")] static extern bool SetWindowSubclass(nint h,Subclass proc,nuint id,nuint data);
    [DllImport("comctl32.dll")] static extern bool RemoveWindowSubclass(nint h,Subclass proc,nuint id);
    [DllImport("comctl32.dll")] static extern nint DefSubclassProc(nint h,uint msg,nint w,nint l);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern uint RegisterWindowMessage(string name);
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)] static extern bool Shell_NotifyIcon(uint cmd,ref IconData data);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern nint LoadImage(nint inst,string name,uint type,int x,int y,uint flags);
    [DllImport("user32.dll")] static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll")] static extern nint CreatePopupMenu();
    [DllImport("user32.dll")] static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool AppendMenu(nint menu,uint flags,nuint id,string title);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Windows.Graphics.PointInt32 point);
    [DllImport("user32.dll")] static extern int TrackPopupMenu(nint menu,uint flags,int x,int y,int reserved,nint hwnd,nint rect);
    private readonly Subclass handler;
    private readonly Action open, quit;
    private readonly uint restart = RegisterWindowMessage("TaskbarCreated");
    private readonly uint callback = RegisterWindowMessage("UkePadHub.Tray.v1");
    private IconData data;
    internal bool Ready { get; private set; }
    internal TrayIcon(nint hwnd,Action open,Action quit)
    {
        this.open = open; this.quit = quit;
        handler = WndProc;
        data = new() { size=(uint)Marshal.SizeOf<IconData>(), hwnd=hwnd,id=1,flags=7,callback=callback,
            icon=LoadImage(0,Path.Combine(AppContext.BaseDirectory,"Hub.ico"),1,32,32,0x10),tip="UkePadHub",info="",title="" };
        if (SetWindowSubclass(hwnd,handler,1,0)) Ready = Shell_NotifyIcon(0,ref data);
    }
    private nint WndProc(nint h,uint msg,nint w,nint l,nuint id,nuint ignored)
    {
        if (msg==restart) Ready=Shell_NotifyIcon(0,ref data);
        if (msg!=callback || w!=1) return DefSubclassProc(h,msg,w,l);
        if (l==0x202) open();
        if (l==0x205 && GetCursorPos(out var point)) {
            nint menu=CreatePopupMenu();
            try {
                AppendMenu(menu,0,1,"打开控制台"); AppendMenu(menu,0,2,"完全退出");
                SetForegroundWindow(h);
                int result=TrackPopupMenu(menu,0x102,point.X,point.Y,0,h,0);
                if (result==1) open(); else if (result==2) quit();
            } finally { DestroyMenu(menu); }
        }
        return 0;
    }
    public void Dispose()
    {
        Shell_NotifyIcon(2,ref data); RemoveWindowSubclass(data.hwnd,handler,1);
        DestroyIcon(data.icon); Ready=false;
    }
}
