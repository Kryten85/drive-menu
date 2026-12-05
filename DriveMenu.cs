// Drive Menu - tray icon with a cascading drive / folder / file menu (like the Windows 7 taskbar
// "Computer" toolbar). Left- or right-click the tray icon to open it. Right-click any item in the menu
// to get the normal Windows right-click menu (Delete, Properties, Send to, Open with, ...).
//
// Build with Build-DriveMenu.ps1 (uses the C# compiler that ships with Windows).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Drive Menu")]
[assembly: AssemblyProduct("Drive Menu")]
[assembly: AssemblyDescription("Tray icon with a cascading drive, folder and file menu")]
[assembly: AssemblyVersion("1.0.0.0")]

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // Test helper: DriveMenu.exe --dump-menu <path> <outfile> writes the shell context-menu entries for a path.
        if (args.Length >= 3 && args[0] == "--dump-menu")
        {
            try { File.WriteAllText(args[2], new ShellMenu().Dump(args[1])); }
            catch (Exception ex) { File.WriteAllText(args[2], ex.ToString()); }
            return;
        }

        bool created;
        using (new Mutex(true, @"Local\DriveMenuTray", out created))
        {
            if (!created) return;   // already running
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate { };   // never let a bad folder kill the tray icon
            using (TrayApp app = new TrayApp())
            {
                Application.Run();
            }
        }
    }
}

class TrayApp : IDisposable
{
    const int MaxFiles = 150;   // per folder, keeps huge folders snappy
    const string Placeholder = "__placeholder";

    readonly NotifyIcon tray;
    readonly ContextMenuStrip menu;
    readonly ShellMenu shellMenu = new ShellMenu();
    readonly HashSet<ToolStripMenuItem> actionMode = new HashSet<ToolStripMenuItem>();   // items currently showing their right-click actions
    MouseButtons lastDown = MouseButtons.Left;   // which button started the current click
    readonly Dictionary<string, Image> iconCache = new Dictionary<string, Image>();

    public TrayApp()
    {
        menu = new ContextMenuStrip();
        tray = new NotifyIcon();
        tray.Icon = ShellIcons.GetIcon(@"C:\", false, false, 0) ?? SystemIcons.Application;
        tray.Text = "Drive Menu";
        tray.ContextMenuStrip = menu;
        menu.Opening += delegate { lastDown = MouseButtons.Left; Rebuild(); };
        menu.Closing += OnDropDownClosing;   // fresh every time: drives and folders change
        tray.MouseUp += delegate(object s, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                MethodInfo mi = typeof(NotifyIcon).GetMethod("ShowContextMenu", BindingFlags.NonPublic | BindingFlags.Instance);
                mi.Invoke(tray, null);
            }
        };
        Rebuild();
        tray.Visible = true;
    }

    Image IconFor(string path, string key, bool useAttrs, uint attrs)
    {
        Image img;
        if (iconCache.TryGetValue(key, out img)) return img;
        img = ShellIcons.GetBitmap(path, useAttrs, attrs);
        iconCache[key] = img;
        return img;
    }

    void Rebuild()
    {
        menu.Items.Clear();
        foreach (DriveInfo d in DriveInfo.GetDrives())
        {
            try { if (!d.IsReady) continue; } catch { continue; }
            string label = string.IsNullOrEmpty(d.VolumeLabel) ? d.DriveType.ToString() : d.VolumeLabel;
            ToolStripMenuItem item = MakeFolderItem(label + "  (" + d.Name.TrimEnd('\\') + ")", d.RootDirectory.FullName);
            item.Image = IconFor(d.RootDirectory.FullName, "drive:" + d.Name, false, 0);
            menu.Items.Add(item);
        }
        menu.Items.Add(new ToolStripSeparator());
        AddKnown("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        AddKnown("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        AddKnown("Downloads", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
        menu.Items.Add(new ToolStripSeparator());
        ToolStripMenuItem exit = new ToolStripMenuItem("Exit Drive Menu");
        exit.Click += delegate { tray.Visible = false; Application.ExitThread(); };
        menu.Items.Add(exit);
    }

    void AddKnown(string name, string path)
    {
        if (Directory.Exists(path)) menu.Items.Add(MakeFolderItem(name, path));
    }

    ToolStripMenuItem MakeFolderItem(string text, string path)
    {
        ToolStripMenuItem item = new ToolStripMenuItem(text);
        item.Tag = path;
        item.Image = IconFor(path, "folder", true, 0x10);
        ToolStripMenuItem ph = new ToolStripMenuItem("(loading...)");
        ph.Name = Placeholder;
        item.DropDownItems.Add(ph);
        item.Name = "folder";
        item.MouseDown += delegate(object s, MouseEventArgs me) { lastDown = me.Button; };
        item.DropDown.Closing += OnDropDownClosing;
        item.DropDownOpening += OnFolderOpening;
        item.DropDownClosed += OnActionsClosed;
        item.MouseUp += OnItemMouseUp;
        return item;
    }

    ToolStripMenuItem MakeFileItem(string text, string path)
    {
        ToolStripMenuItem item = new ToolStripMenuItem(text);
        item.Tag = path;
        string ext = Path.GetExtension(path).ToLowerInvariant();
        bool own = ext == "" || ext == ".exe" || ext == ".lnk" || ext == ".ico" || ext == ".url" || ext == ".scr";
        item.Image = own ? IconFor(path, path, false, 0) : IconFor(path, "ext:" + ext, true, 0x80);
        item.MouseDown += delegate(object s, MouseEventArgs e) { lastDown = e.Button; };
        item.DropDownClosed += OnActionsClosed;
        item.Click += delegate
        {
            if (lastDown != MouseButtons.Left) return;   // right-click shows the actions instead
            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Drive Menu"); }
        };
        item.MouseUp += OnItemMouseUp;
        return item;
    }

    void OnFolderOpening(object sender, EventArgs e)
    {
        ToolStripMenuItem item = (ToolStripMenuItem)sender;
        if (item.DropDownItems.Count != 1 || item.DropDownItems[0].Name != Placeholder) return;   // already filled
        string path = (string)item.Tag;
        item.DropDownItems.Clear();

        ToolStripMenuItem open = new ToolStripMenuItem("Open this folder");
        open.Font = new Font(open.Font, FontStyle.Bold);
        open.Tag = path;
        open.MouseDown += delegate(object s2, MouseEventArgs me) { lastDown = me.Button; };
        open.DropDownClosed += OnActionsClosed;
        open.Click += delegate
        {
            if (lastDown != MouseButtons.Left) return;
            Process.Start("explorer.exe", "\"" + path + "\"");
        };
        open.MouseUp += OnItemMouseUp;
        item.DropDownItems.Add(open);
        item.DropDownItems.Add(new ToolStripSeparator());

        try
        {
            DirectoryInfo di = new DirectoryInfo(path);
            List<DirectoryInfo> dirs = di.EnumerateDirectories().Where(Visible).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
            List<FileInfo> files = di.EnumerateFiles().Where(Visible).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
            foreach (DirectoryInfo d in dirs) item.DropDownItems.Add(MakeFolderItem(d.Name, d.FullName));
            if (dirs.Count > 0 && files.Count > 0) item.DropDownItems.Add(new ToolStripSeparator());
            foreach (FileInfo f in files.Take(MaxFiles)) item.DropDownItems.Add(MakeFileItem(f.Name, f.FullName));
            if (files.Count > MaxFiles)
            {
                ToolStripMenuItem more = new ToolStripMenuItem("... " + (files.Count - MaxFiles) + " more files (use Open this folder)");
                more.Enabled = false;
                item.DropDownItems.Add(more);
            }
        }
        catch
        {
            ToolStripMenuItem err = new ToolStripMenuItem("(cannot open this folder)");
            err.Enabled = false;
            item.DropDownItems.Add(err);
        }
    }

    static bool Visible(FileSystemInfo fi)
    {
        return (fi.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0;
    }

    // ---- right-click: a short, simple actions menu that opens as a submenu next to the item ----

    void OnItemMouseUp(object sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Right) return;
        ToolStripMenuItem item = sender as ToolStripMenuItem;
        if (item == null) return;
        string path = item.Tag as string;
        if (path == null) return;
        if ((Control.ModifierKeys & Keys.Shift) == Keys.Shift)
            ShowActions(item, path);                         // Shift + right-click: the short Open / Location / Delete menu
        else
            shellMenu.Show(path, Cursor.Position, false);    // right-click: the full Windows menu
    }

    // WinForms treats a right-click on an item as a click and closes the whole cascade; stop that.
    void OnDropDownClosing(object sender, ToolStripDropDownClosingEventArgs e)
    {
        if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked && lastDown == MouseButtons.Right) e.Cancel = true;
    }

    // When the actions submenu closes, put the item back to normal (folder listing or plain file).
    void OnActionsClosed(object sender, EventArgs e)
    {
        ToolStripMenuItem item = (ToolStripMenuItem)sender;
        if (!actionMode.Remove(item)) return;
        item.DropDownItems.Clear();
        if (item.Name == "folder")
        {
            ToolStripMenuItem ph = new ToolStripMenuItem("(loading...)");
            ph.Name = Placeholder;
            item.DropDownItems.Add(ph);
        }
    }

    static bool IsProtected(string path)
    {
        string p = path.TrimEnd('\\');
        if (p.Length <= 2) return true;   // a drive root
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] guarded = {
            profile, Path.Combine(profile, "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) };
        foreach (string g in guarded)
            if (g.Length > 0 && string.Equals(g.TrimEnd('\\'), p, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    ToolStripMenuItem AddAction(ToolStripItemCollection parent, string text, Action act)
    {
        ToolStripMenuItem it = new ToolStripMenuItem(text);
        it.MouseDown += delegate(object s, MouseEventArgs me) { lastDown = me.Button; };
        it.Click += delegate
        {
            if (lastDown != MouseButtons.Left) return;
            try { act(); }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Drive Menu"); }
        };
        parent.Add(it);
        return it;
    }

    void ShowActions(ToolStripMenuItem item, string path)
    {
        bool isDir = Directory.Exists(path);
        bool limited = IsProtected(path);   // drives and key system folders: no Cut / Delete

        if (item.DropDown.Visible) item.HideDropDown();
        actionMode.Add(item);
        item.DropDownItems.Clear();
        ToolStripItemCollection c = item.DropDownItems;

        ToolStripMenuItem open = AddAction(c, "Open", delegate
        {
            if (isDir) Process.Start("explorer.exe", "\"" + path + "\"");
            else Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        });
        open.Font = new Font(open.Font, FontStyle.Bold);
        if (path.Length > 3)
            AddAction(c, isDir ? "Open folder location" : "Open file location", delegate { Process.Start("explorer.exe", "/select,\"" + path + "\""); });
        if (!limited)
        {
            c.Add(new ToolStripSeparator());
            AddAction(c, "Delete (to Recycle Bin)", delegate { DeletePath(path, isDir); });
        }

        item.ShowDropDown();
    }

    static void DeletePath(string path, bool isDir)
    {
        string name = Path.GetFileName(path.TrimEnd('\\'));
        if (MessageBox.Show("Move \"" + name + "\" to the Recycle Bin?", "Drive Menu", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        if (isDir)
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        else
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
    }

    public void Dispose()
    {
        tray.Visible = false;
        tray.Dispose();
        menu.Dispose();
    }
}

// ---------------------------------------------------------------------------------------------
// Real Windows right-click menu for any path (IContextMenu), plus an "Open file location" entry.
// ---------------------------------------------------------------------------------------------
class ShellMenu
{
    const uint CmdFirst = 1, CmdLast = 0x6FFF, OwnOpenLocation = 0x7000;

    class MsgWindow : NativeWindow
    {
        public Native.IContextMenu2 Cm2;
        public Native.IContextMenu3 Cm3;
        public MsgWindow() { CreateHandle(new CreateParams()); }
        protected override void WndProc(ref Message m)
        {
            // Lets owner-drawn items and sub-menus ("Send to", "Open with") render.
            if (m.Msg == 0x117 || m.Msg == 0x2B || m.Msg == 0x2C || m.Msg == 0x120)
            {
                try
                {
                    if (Cm3 != null)
                    {
                        IntPtr res;
                        if (Cm3.HandleMenuMsg2((uint)m.Msg, m.WParam, m.LParam, out res) == 0) { m.Result = res; return; }
                    }
                    else if (Cm2 != null && m.Msg != 0x120)
                    {
                        if (Cm2.HandleMenuMsg((uint)m.Msg, m.WParam, m.LParam) == 0) { m.Result = IntPtr.Zero; return; }
                    }
                }
                catch { }
            }
            base.WndProc(ref m);
        }
    }

    MsgWindow win;

    public string LastError = "";

    Native.IContextMenu Bind(string path)
    {
        IntPtr pidl;
        uint attrs;
        int hr = Native.SHParseDisplayName(path, IntPtr.Zero, out pidl, 0, out attrs);
        if (hr != 0) { LastError = "SHParseDisplayName 0x" + hr.ToString("X"); return null; }
        try
        {
            Guid iidFolder = Native.IID_IShellFolder;
            IntPtr pFolder, child;
            hr = Native.SHBindToParent(pidl, ref iidFolder, out pFolder, out child);
            if (hr != 0) { LastError = "SHBindToParent 0x" + hr.ToString("X"); return null; }
            Native.IShellFolder folder = (Native.IShellFolder)Marshal.GetObjectForIUnknown(pFolder);
            Marshal.Release(pFolder);
            Guid iidCm = Native.IID_IContextMenu;
            IntPtr pCm;
            hr = folder.GetUIObjectOf(IntPtr.Zero, 1, new IntPtr[] { child }, ref iidCm, IntPtr.Zero, out pCm);
            Marshal.ReleaseComObject(folder);
            if (hr != 0) { LastError = "GetUIObjectOf 0x" + hr.ToString("X"); return null; }
            Native.IContextMenu cm = (Native.IContextMenu)Marshal.GetObjectForIUnknown(pCm);
            Marshal.Release(pCm);
            return cm;
        }
        finally { Marshal.FreeCoTaskMem(pidl); }
    }

    public string Dump(string path)
    {
        Native.IContextMenu cm = Bind(path);
        if (cm == null) return "bind failed: " + LastError;
        IntPtr h = Native.CreatePopupMenu();
        int hr = cm.QueryContextMenu(h, 0, CmdFirst, CmdLast, 0);
        StringBuilder sb = new StringBuilder("hr=" + hr + "\r\n");
        int n = Native.GetMenuItemCount(h);
        for (int i = 0; i < n; i++)
        {
            StringBuilder t = new StringBuilder(256);
            Native.GetMenuString(h, (uint)i, t, 256, 0x400);
            sb.AppendLine(t.Length == 0 ? "----" : t.ToString());
        }
        Native.DestroyMenu(h);
        return sb.ToString();
    }

    static string GetVerb(Native.IContextMenu cm, uint id)
    {
        IntPtr buf = Marshal.AllocHGlobal(512);
        try
        {
            Marshal.WriteInt16(buf, 0);
            if (cm.GetCommandString((UIntPtr)id, 4, IntPtr.Zero, buf, 256) != 0) return "";   // 4 = GCS_VERBW
            return (Marshal.PtrToStringUni(buf) ?? "").ToLowerInvariant();
        }
        catch { return ""; }
        finally { Marshal.FreeHGlobal(buf); }
    }

    // 0 = cancelled, 1 = a command ran (caller closes the tray menu),
    // 2 = Delete/Cut/Copy ran (caller keeps the cascade open and refreshes it).
    public int Show(string path, Point pt, bool extended)
    {
        Native.IContextMenu cm = Bind(path);
        if (cm == null) return 0;
        if (win == null) win = new MsgWindow();
        IntPtr h = Native.CreatePopupMenu();
        try
        {
            cm.QueryContextMenu(h, 0, CmdFirst, CmdLast, extended ? 0x100u : 0u);

            bool isRoot = path.Length <= 3;
            if (!isRoot)
            {
                bool isDir = Directory.Exists(path);
                Native.InsertMenu(h, 0, 0x400, (UIntPtr)OwnOpenLocation, isDir ? "Open folder location" : "Open file location");
                Native.InsertMenu(h, 1, 0x400 | 0x800, UIntPtr.Zero, null);
            }

            win.Cm2 = cm as Native.IContextMenu2;
            win.Cm3 = cm as Native.IContextMenu3;
            uint cmd = Native.TrackPopupMenuEx(h, 0x100 | 0x2, pt.X, pt.Y, win.Handle, IntPtr.Zero);
            Native.PostMessage(win.Handle, 0, IntPtr.Zero, IntPtr.Zero);
            win.Cm2 = null; win.Cm3 = null;
            if (cmd == 0) return 0;

            if (cmd == OwnOpenLocation)
            {
                Process.Start("explorer.exe", "/select,\"" + path + "\"");
                return 1;
            }

            string verb = GetVerb(cm, cmd - CmdFirst);

            Native.CMINVOKECOMMANDINFOEX ci = new Native.CMINVOKECOMMANDINFOEX();
            ci.cbSize = Marshal.SizeOf(typeof(Native.CMINVOKECOMMANDINFOEX));
            ci.fMask = 0x4000 | 0x20000000;   // UNICODE | PTINVOKE
            ci.hwnd = win.Handle;
            ci.lpVerb = (IntPtr)(cmd - CmdFirst);
            ci.lpVerbW = (IntPtr)(cmd - CmdFirst);
            ci.nShow = 1;
            ci.ptInvoke = new Native.POINT { x = pt.X, y = pt.Y };
            cm.InvokeCommand(ref ci);
            return (verb == "delete" || verb == "cut" || verb == "copy") ? 2 : 1;
        }
        finally
        {
            Native.DestroyMenu(h);
            Marshal.ReleaseComObject(cm);
        }
    }
}

// ---------------------------------------------------------------------------------------------
static class ShellIcons
{
    public static Icon GetIcon(string path, bool small, bool useAttrs, uint attrs)
    {
        Native.SHFILEINFO fi = new Native.SHFILEINFO();
        uint flags = 0x100 | (small ? 1u : 0u) | (useAttrs ? 0x10u : 0u);   // ICON | SMALLICON | USEFILEATTRIBUTES
        Native.SHGetFileInfo(path, attrs, ref fi, (uint)Marshal.SizeOf(fi), flags);
        if (fi.hIcon == IntPtr.Zero) return null;
        Icon ico = (Icon)Icon.FromHandle(fi.hIcon).Clone();
        Native.DestroyIcon(fi.hIcon);
        return ico;
    }

    public static Image GetBitmap(string path, bool useAttrs, uint attrs)
    {
        try
        {
            Icon ico = GetIcon(path, true, useAttrs, attrs);
            if (ico == null) return null;
            Bitmap bmp = ico.ToBitmap();
            ico.Dispose();
            return bmp;
        }
        catch { return null; }
    }
}

static class Native
{
    public static readonly Guid IID_IShellFolder = new Guid("000214e6-0000-0000-c000-000000000046");
    public static readonly Guid IID_IContextMenu = new Guid("000214e4-0000-0000-c000-000000000046");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    public struct SHFILEINFO
    {
        public IntPtr hIcon; public int iIcon; public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int x, y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct CMINVOKECOMMANDINFOEX
    {
        public int cbSize, fMask;
        public IntPtr hwnd, lpVerb;
        [MarshalAs(UnmanagedType.LPStr)] public string lpParameters;
        [MarshalAs(UnmanagedType.LPStr)] public string lpDirectory;
        public int nShow, dwHotKey;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.LPStr)] public string lpTitle;
        public IntPtr lpVerbW;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpParametersW;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpDirectoryW;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpTitleW;
        public POINT ptInvoke;
    }

    [ComImport, Guid("000214e6-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellFolder
    {
        [PreserveSig] int ParseDisplayName(IntPtr hwnd, IntPtr pbc, [MarshalAs(UnmanagedType.LPWStr)] string name, out uint eaten, out IntPtr pidl, ref uint attrs);
        [PreserveSig] int EnumObjects(IntPtr hwnd, int flags, out IntPtr enumIdList);
        [PreserveSig] int BindToObject(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int BindToStorage(IntPtr pidl, IntPtr pbc, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int CompareIDs(IntPtr lparam, IntPtr pidl1, IntPtr pidl2);
        [PreserveSig] int CreateViewObject(IntPtr hwndOwner, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetAttributesOf(uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl, ref uint attrs);
        [PreserveSig] int GetUIObjectOf(IntPtr hwndOwner, uint cidl, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl, ref Guid riid, IntPtr reserved, out IntPtr ppv);
    }

    [ComImport, Guid("000214e4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX info);
        [PreserveSig] int GetCommandString(UIntPtr idCmd, uint uType, IntPtr pReserved, IntPtr pszName, uint cchMax);
    }

    [ComImport, Guid("000214f4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IContextMenu2
    {
        [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX info);
        [PreserveSig] int GetCommandString(UIntPtr idCmd, uint uType, IntPtr pReserved, IntPtr pszName, uint cchMax);
        [PreserveSig] int HandleMenuMsg(uint uMsg, IntPtr wParam, IntPtr lParam);
    }

    [ComImport, Guid("bcfce0a0-ec17-11d0-8d10-00a0c90f2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IContextMenu3
    {
        [PreserveSig] int QueryContextMenu(IntPtr hmenu, uint indexMenu, uint idCmdFirst, uint idCmdLast, uint uFlags);
        [PreserveSig] int InvokeCommand(ref CMINVOKECOMMANDINFOEX info);
        [PreserveSig] int GetCommandString(UIntPtr idCmd, uint uType, IntPtr pReserved, IntPtr pszName, uint cchMax);
        [PreserveSig] int HandleMenuMsg(uint uMsg, IntPtr wParam, IntPtr lParam);
        [PreserveSig] int HandleMenuMsg2(uint uMsg, IntPtr wParam, IntPtr lParam, out IntPtr plResult);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Auto)] public static extern IntPtr SHGetFileInfo(string path, uint attrs, ref SHFILEINFO fi, uint cb, uint flags);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHParseDisplayName(string name, IntPtr pbc, out IntPtr pidl, uint attrsIn, out uint attrsOut);
    [DllImport("shell32.dll")] public static extern int SHBindToParent(IntPtr pidl, ref Guid riid, out IntPtr ppv, out IntPtr pidlLast);
    [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] public static extern bool DestroyMenu(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool InsertMenu(IntPtr h, uint pos, uint flags, UIntPtr id, string text);
    [DllImport("user32.dll")] public static extern int GetMenuItemCount(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetMenuString(IntPtr h, uint pos, StringBuilder sb, int max, uint flags);
    [DllImport("user32.dll")] public static extern uint TrackPopupMenuEx(IntPtr h, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
}
