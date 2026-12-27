using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace GameDumper.Setup;

/// The few things that only Windows itself can do: its folder window, shortcuts and signatures.
static class Shell
{
    // ---- Windows' own window for choosing a folder
    public static string PickFolder(IntPtr owner, string title, string at)
    {
        var d = (IFileOpenDialog)new FileOpenDialog(); d.GetOptions(out var o); d.SetOptions(o | 0x20 | 0x40); d.SetTitle(title); // folders only, real places only
        for (var p = at; !string.IsNullOrEmpty(p); p = Up(p)) if (Directory.Exists(p)) { var id = typeof(IShellItem).GUID; if (SHCreateItemFromParsingName(p, IntPtr.Zero, ref id, out var i) == 0) d.SetFolder(i); break; }
        if (d.Show(owner) != 0) return null; d.GetResult(out var r); r.GetDisplayName(0x80058000, out var name); return name;
    }
    static string Up(string p) { try { return Path.GetDirectoryName(p); } catch { return null; } }

    [DllImport("shell32", CharSet = CharSet.Unicode)] static extern int SHCreateItemFromParsingName(string path, IntPtr bind, ref Guid id, out IShellItem item);
    [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")] class FileOpenDialog { }
    [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOpenDialog
    {
        [PreserveSig] int Show(IntPtr owner);
        void SetFileTypes(); void SetFileTypeIndex(); void GetFileTypeIndex(); void Advise(); void Unadvise();
        void SetOptions(uint o); void GetOptions(out uint o); void SetDefaultFolder(IShellItem i); void SetFolder(IShellItem i); void GetFolder(out IShellItem i); void GetCurrentSelection(out IShellItem i);
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string n); void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string n); void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string t);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string t); void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string t); void GetResult(out IShellItem i);
    }
    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem { void BindToHandler(); void GetParent(); void GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string name); }

    // ---- shortcuts
    public static void MakeLink(string link, string target, string about)
    {
        var l = (IShellLinkW)new ShellLink(); l.SetPath(target); l.SetWorkingDirectory(Path.GetDirectoryName(target)); l.SetIconLocation(target, 0); l.SetDescription(about);
        Directory.CreateDirectory(Path.GetDirectoryName(link)); ((System.Runtime.InteropServices.ComTypes.IPersistFile)l).Save(link, true);
    }
    /// Where a shortcut leads, or null.
    public static string LinkTarget(string link)
    {
        if (!File.Exists(link)) return null;
        try { var l = (IShellLinkW)new ShellLink(); ((System.Runtime.InteropServices.ComTypes.IPersistFile)l).Load(link, 0); var s = new StringBuilder(1024); l.GetPath(s, s.Capacity, IntPtr.Zero, 4); return s.ToString(); } catch { return null; }
    }
    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] class ShellLink { }
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder f, int n, IntPtr find, uint flags); void GetIDList(out IntPtr p); void SetIDList(IntPtr p);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int n); void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string s);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int n); void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string s);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int n); void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string s);
        void GetHotkey(out short k); void SetHotkey(short k); void GetShowCmd(out int c); void SetShowCmd(int c);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int n, out int i); void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string s, int i);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string s, uint r); void Resolve(IntPtr w, uint f); void SetPath([MarshalAs(UnmanagedType.LPWStr)] string s);
    }

    // ---- signatures: whole, trusted by Windows, and really Microsoft's
    public static bool SignedByMicrosoft(string file)
    {
        var f = new FileInfo_ { Size = Marshal.SizeOf(typeof(FileInfo_)), Path = file }; var pf = Marshal.AllocHGlobal(f.Size);
        try
        {
            Marshal.StructureToPtr(f, pf, false);
            var d = new TrustData { Size = Marshal.SizeOf(typeof(TrustData)), Ui = 2, Choice = 1, File = pf, State = 0, Flags = 0x10 }; var act = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            if (WinVerifyTrust(new IntPtr(-1), ref act, ref d) != 0) return false;
            return new X509Certificate2(X509Certificate.CreateFromSignedFile(file)).Subject.Contains("O=Microsoft Corporation,");
        }
        catch { return false; }
        finally { Marshal.DestroyStructure(pf, typeof(FileInfo_)); Marshal.FreeHGlobal(pf); }
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct FileInfo_ { public int Size; [MarshalAs(UnmanagedType.LPWStr)] public string Path; public IntPtr Handle, Known; }
    [StructLayout(LayoutKind.Sequential)] struct TrustData { public int Size; public IntPtr Policy, Sip; public uint Ui, Revoke, Choice; public IntPtr File; public uint State; public IntPtr StateData, Url; public uint Flags, Context; public IntPtr Settings; }
    [DllImport("wintrust")] static extern int WinVerifyTrust(IntPtr w, ref Guid action, ref TrustData d);

    [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int s);
    public static void DarkTitle(IntPtr h) { try { int on = 1, c = 0x181818; DwmSetWindowAttribute(h, 20, ref on, 4); DwmSetWindowAttribute(h, 35, ref c, 4); } catch { } }
}
