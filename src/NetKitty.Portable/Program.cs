using System.Diagnostics;
using System.Runtime.InteropServices;
using NetKitty.Logic.Portable;

namespace NetKitty.Portable;

/// NetKitty-Portable.exe. Extracts the app appended to this exe (once per version) into
/// %LOCALAPPDATA%\NetKitty-Portable, and starts it with its data in NetKitty-Data next to
/// this exe. `--nk-pack <launcher> <app folder> <version> <output>` builds the exe instead.
static partial class Program
{
    static int Main(string[] args)
    {
        if (args.Length == 5 && args[0] == "--nk-pack")
        {
            try
            {
                PortablePayload.Write(args[1], args[2], args[3], args[4]);
                return 0;
            }
            catch (Exception error)
            {
                File.WriteAllText(args[4] + ".error.txt", error.ToString());
                return 2;
            }
        }
        try
        {
            var exe = Environment.ProcessPath ?? throw new InvalidOperationException("can't find this exe");
            var info = PortablePayload.Read(exe)
                ?? throw new InvalidDataException("This NetKitty-Portable.exe has no app inside: download it again.");
            var cacheRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), PortablePayload.CacheFolderName);
            var app = PortablePayload.Ensure(exe, info, cacheRoot);
            var data = PortablePayload.DataFolder(Path.GetDirectoryName(exe)!, cacheRoot);

            var start = new ProcessStartInfo(Path.Combine(app, "NetKitty.exe"))
            {
                UseShellExecute = false,
                WorkingDirectory = app,
            };
            foreach (var arg in args) start.ArgumentList.Add(arg);
            start.Environment["NETKITTY_DATA_DIR"] = data;
            start.Environment["NETKITTY_PORTABLE"] = "1";
            using (Process.Start(start)) { }
            PortablePayload.CleanOld(cacheRoot, app);
            return 0;
        }
        catch (Exception error)
        {
            MessageBox(IntPtr.Zero, $"NetKitty couldn’t start.\n\n{error.Message}", "NetKitty", 0x10);
            return 1;
        }
    }

    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBox(IntPtr owner, string text, string caption, uint type);
}
