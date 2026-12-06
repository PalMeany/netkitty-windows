using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Terminal;

/// A shell on this PC behind a pseudo console (ConPTY), as `LocalShellProcess` on the Mac:
/// PowerShell 7 when it is installed, else Windows PowerShell. It shows no window of its own;
/// its output is VT text, which the terminal page draws like a remote shell's. Windows only.
public sealed class LocalShellChannel : ITerminalChannel
{
    /// The host ID a local terminal reports. No vault item has it.
    public const string HostId = "local";
    public const string Label = "Local Terminal";

    IntPtr console;
    readonly FileStream input;
    readonly FileStream output;
    readonly SafeProcessHandle process;
    readonly TerminalDelegate @delegate;
    int closed;

    LocalShellChannel(IntPtr console, FileStream input, FileStream output, SafeProcessHandle process, TerminalDelegate @delegate)
    {
        this.console = console;
        this.input = input;
        this.output = output;
        this.process = process;
        this.@delegate = @delegate;
    }

    /// The shell to start: pwsh.exe on PATH, else Windows PowerShell, else %ComSpec%.
    public static string DefaultShell()
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            try
            {
                var pwsh = Path.Combine(dir.Trim(), "pwsh.exe");
                if (dir.Length > 0 && File.Exists(pwsh)) return pwsh;
            }
            catch (ArgumentException) { /* a broken PATH entry */ }
        }
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var windowsPowerShell = Path.Combine(system, "WindowsPowerShell", "v1.0", "powershell.exe");
        if (File.Exists(windowsPowerShell)) return windowsPowerShell;
        return Environment.GetEnvironmentVariable("ComSpec") ?? Path.Combine(system, "cmd.exe");
    }

    /// Starts `commandLine` (the default shell when null) in a pseudo console of this size.
    /// Output goes to `delegate` from a reader thread; `OnClosed` comes with the exit code.
    public static ITerminalChannel Start(uint cols, uint rows, TerminalDelegate @delegate, string? commandLine = null)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("A local terminal needs Windows.");
        commandLine ??= $"\"{DefaultShell()}\"";
        if (!CreatePipe(out var inputRead, out var inputWrite, IntPtr.Zero, 0)) throw new Win32Exception();
        if (!CreatePipe(out var outputRead, out var outputWrite, IntPtr.Zero, 0)) throw new Win32Exception();
        var size = new Coord { X = (short)Math.Clamp(cols, 2u, 1000u), Y = (short)Math.Clamp(rows, 1u, 1000u) };
        var result = CreatePseudoConsole(size, inputRead, outputWrite, 0, out var console);
        // The console holds its own ends now.
        inputRead.Dispose();
        outputWrite.Dispose();
        if (result != 0) throw new Win32Exception(result);

        var attributes = IntPtr.Zero;
        try
        {
            var listSize = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref listSize);
            attributes = Marshal.AllocHGlobal(listSize);
            if (!InitializeProcThreadAttributeList(attributes, 1, 0, ref listSize)) throw new Win32Exception();
            if (!UpdateProcThreadAttribute(attributes, 0, PseudoConsoleAttribute, console, IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                throw new Win32Exception();
            var startup = new StartupInfoEx { AttributeList = attributes };
            startup.StartupInfo.Size = Marshal.SizeOf<StartupInfoEx>();
            // Empty standard handles: without this, a shell started by a process whose own
            // output is redirected writes there instead of to the pseudo console.
            startup.StartupInfo.Flags = UseStdHandles;
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!CreateProcessW(null, commandLine, IntPtr.Zero, IntPtr.Zero, false, ExtendedStartupInfoPresent | UnicodeEnvironment,
                    IntPtr.Zero, Directory.Exists(home) ? home : null, ref startup, out var info))
                throw new Win32Exception();
            CloseHandle(info.Thread);
            var channel = new LocalShellChannel(console,
                new FileStream(inputWrite, FileAccess.Write, 1),
                new FileStream(outputRead, FileAccess.Read, 1),
                new SafeProcessHandle(info.Process, true), @delegate);
            channel.Run();
            return channel;
        }
        catch
        {
            ClosePseudoConsole(console);
            inputWrite.Dispose();
            outputRead.Dispose();
            throw;
        }
        finally
        {
            if (attributes != IntPtr.Zero)
            {
                DeleteProcThreadAttributeList(attributes);
                Marshal.FreeHGlobal(attributes);
            }
        }
    }

    void Run()
    {
        // Output until the pipe ends, which happens once the console is closed.
        var reader = new Thread(() =>
        {
            var buffer = new byte[16 * 1024];
            try
            {
                while (true)
                {
                    var read = output.Read(buffer, 0, buffer.Length);
                    if (read <= 0) break;
                    @delegate.OnOutput(buffer.AsSpan(0, read).ToArray());
                }
            }
            catch (IOException) { /* the console went */ }
            catch (ObjectDisposedException) { }
            output.Dispose();
            uint? status = GetExitCodeProcess(process, out var code) && code != StillActive ? code : null;
            @delegate.OnClosed(status);
        }) { IsBackground = true, Name = "NetKitty local shell output" };
        reader.Start();
        // The shell ending does not end the output pipe by itself: closing the console does.
        var waiter = new Thread(() =>
        {
            WaitForSingleObject(process, Infinite);
            CloseConsole();
        }) { IsBackground = true, Name = "NetKitty local shell exit" };
        waiter.Start();
    }

    public Task Write(byte[] bytes)
    {
        if (Volatile.Read(ref closed) != 0) return Task.CompletedTask;
        try
        {
            input.Write(bytes, 0, bytes.Length);
            input.Flush();
        }
        catch (IOException) { /* the shell is gone */ }
        catch (ObjectDisposedException) { }
        return Task.CompletedTask;
    }

    public Task Resize(uint cols, uint rows)
    {
        if (Volatile.Read(ref closed) == 0 && console != IntPtr.Zero)
            ResizePseudoConsole(console, new Coord { X = (short)Math.Clamp(cols, 2u, 1000u), Y = (short)Math.Clamp(rows, 1u, 1000u) });
        return Task.CompletedTask;
    }

    /// Ends the shell and everything it started in its console.
    public Task Close()
    {
        if (Volatile.Read(ref closed) == 0) TerminateProcess(process, 1);
        CloseConsole();
        return Task.CompletedTask;
    }

    void CloseConsole()
    {
        if (Interlocked.Exchange(ref closed, 1) != 0) return;
        var handle = Interlocked.Exchange(ref console, IntPtr.Zero);
        if (handle != IntPtr.Zero) ClosePseudoConsole(handle);
        try { input.Dispose(); } catch (IOException) { }
    }

    // ---- Win32 ----

    const int PseudoConsoleAttribute = 0x00020016;
    const uint ExtendedStartupInfoPresent = 0x00080000;
    const uint UnicodeEnvironment = 0x00000400;
    const uint StillActive = 259;
    const int UseStdHandles = 0x00000100;
    const uint Infinite = 0xFFFFFFFF;

    [StructLayout(LayoutKind.Sequential)]
    struct Coord { public short X; public short Y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct StartupInfo
    {
        public int Size;
        public string? Reserved, Desktop, Title;
        public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public short ShowWindow, Reserved2;
        public IntPtr Reserved2Pointer, StdInput, StdOutput, StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct StartupInfoEx { public StartupInfo StartupInfo; public IntPtr AttributeList; }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInformation { public IntPtr Process, Thread; public int ProcessId, ThreadId; }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, IntPtr attributes, int size);

    [DllImport("kernel32.dll")]
    static extern int CreatePseudoConsole(Coord size, SafeFileHandle input, SafeFileHandle output, uint flags, out IntPtr console);

    [DllImport("kernel32.dll")]
    static extern int ResizePseudoConsole(IntPtr console, Coord size);

    [DllImport("kernel32.dll")]
    static extern void ClosePseudoConsole(IntPtr console);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size,
        IntPtr previous, IntPtr returnSize);

    [DllImport("kernel32.dll")]
    static extern void DeleteProcThreadAttributeList(IntPtr list);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcessW(string? application, string commandLine, IntPtr processAttributes, IntPtr threadAttributes,
        bool inheritHandles, uint flags, IntPtr environment, string? directory, ref StartupInfoEx startup, out ProcessInformation info);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll")]
    static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint code);

    [DllImport("kernel32.dll")]
    static extern bool TerminateProcess(SafeProcessHandle process, uint code);

    [DllImport("kernel32.dll")]
    static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);
}
