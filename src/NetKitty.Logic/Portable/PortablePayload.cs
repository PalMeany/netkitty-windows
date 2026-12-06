using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace NetKitty.Logic.Portable;

/// NetKitty-Portable.exe: a small launcher with the whole app appended as a zip.
///
///     [launcher exe][zip of the app folder][trailer, 64 bytes]
///     trailer = "NKPORTv1" | zip length (int64 LE) | SHA-256 of the zip | version (UTF-8, 16 bytes, zero-padded)
///
/// On start the launcher extracts the zip once into a versioned folder in
/// %LOCALAPPDATA%\NetKitty-Portable (checking its SHA-256 first), and starts NetKitty from
/// there with its data next to the exe, in NetKitty-Data. Windows ignores bytes after the
/// end of a PE image, so the exe runs as is. This file is compiled into the launcher too
/// (src/NetKitty.Portable), so it uses nothing but the BCL.
public static class PortablePayload
{
    public const int TrailerLength = 64;
    public const string DataFolderName = "NetKitty-Data";
    public const string CacheFolderName = "NetKitty-Portable";
    const string CompleteMarker = ".complete";
    static readonly byte[] Magic = "NKPORTv1"u8.ToArray();

    public sealed record Info(long Offset, long Length, byte[] Sha256, string Version)
    {
        /// The folder this payload extracts to: one per version and build.
        public string FolderName => $"app-{Version}-{Convert.ToHexString(Sha256, 0, 4).ToLowerInvariant()}";
    }

    /// Writes `output`: the launcher, then `appFolder` zipped, then the trailer.
    public static void Write(string launcher, string appFolder, string version, string output)
    {
        var versionBytes = Encoding.UTF8.GetBytes(version);
        if (versionBytes.Length is 0 or > 16) throw new ArgumentException("the version must be 1–16 bytes of UTF-8", nameof(version));
        var zip = output + ".zip.tmp";
        try
        {
            if (File.Exists(zip)) File.Delete(zip);
            ZipFile.CreateFromDirectory(appFolder, zip, CompressionLevel.SmallestSize, includeBaseDirectory: false);
            byte[] hash;
            using (var stream = File.OpenRead(zip)) hash = SHA256.HashData(stream);
            var length = new FileInfo(zip).Length;

            using var target = new FileStream(output + ".tmp", FileMode.Create, FileAccess.Write);
            using (var head = File.OpenRead(launcher)) head.CopyTo(target);
            using (var body = File.OpenRead(zip)) body.CopyTo(target);
            var trailer = new byte[TrailerLength];
            Magic.CopyTo(trailer, 0);
            BinaryPrimitives.WriteInt64LittleEndian(trailer.AsSpan(8), length);
            hash.CopyTo(trailer, 16);
            versionBytes.CopyTo(trailer, 48);
            target.Write(trailer);
            target.Close();
            File.Move(output + ".tmp", output, true);
        }
        finally
        {
            File.Delete(zip);
            File.Delete(output + ".tmp");
        }
    }

    /// The payload's place in `exe`, or null if it has none.
    public static Info? Read(string exe)
    {
        using var stream = File.OpenRead(exe);
        if (stream.Length < TrailerLength) return null;
        var trailer = new byte[TrailerLength];
        stream.Seek(-TrailerLength, SeekOrigin.End);
        stream.ReadExactly(trailer);
        if (!trailer.AsSpan(0, 8).SequenceEqual(Magic)) return null;
        var length = BinaryPrimitives.ReadInt64LittleEndian(trailer.AsSpan(8));
        var offset = stream.Length - TrailerLength - length;
        if (length <= 0 || offset < 0) return null;
        var version = Encoding.UTF8.GetString(trailer.AsSpan(48, 16)).TrimEnd('\0');
        return new Info(offset, length, trailer.AsSpan(16, 32).ToArray(), version);
    }

    /// The app folder for this payload under `cacheRoot`, extracted if it isn't yet. The
    /// zip's SHA-256 must match the trailer's, so a damaged download never runs.
    public static string Ensure(string exe, Info info, string cacheRoot)
    {
        var folder = Path.Combine(cacheRoot, info.FolderName);
        if (File.Exists(Path.Combine(folder, CompleteMarker))) return folder;

        Directory.CreateDirectory(cacheRoot);
        var staging = Path.Combine(cacheRoot, $".extract-{Environment.ProcessId}-{Guid.NewGuid():N}");
        try
        {
            using (var stream = File.OpenRead(exe))
            {
                using (var slice = new Slice(stream, info.Offset, info.Length))
                {
                    if (!SHA256.HashData(slice).AsSpan().SequenceEqual(info.Sha256))
                        throw new InvalidDataException("NetKitty-Portable.exe is damaged: download it again.");
                }
                using var zipSlice = new Slice(stream, info.Offset, info.Length);
                using var archive = new ZipArchive(zipSlice, ZipArchiveMode.Read);
                // Refuses entries that would land outside the folder.
                archive.ExtractToDirectory(staging);
            }
            File.WriteAllText(Path.Combine(staging, CompleteMarker), info.Version);
            // Another start of the same exe may have finished first; a folder without the
            // marker is a half-made one from a start that was cut off.
            if (File.Exists(Path.Combine(folder, CompleteMarker))) return folder;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            try
            {
                Directory.Move(staging, folder);
            }
            catch (IOException) when (File.Exists(Path.Combine(folder, CompleteMarker)))
            {
                // Another start of the same exe got there first.
            }
            return folder;
        }
        finally
        {
            if (Directory.Exists(staging)) TryDelete(staging);
        }
    }

    /// NetKitty-Data next to the exe when that folder can be written (a USB stick, a folder
    /// of tools); otherwise %LOCALAPPDATA%\NetKitty-Portable\Data. Never the installed app's
    /// %LOCALAPPDATA%\NetKitty, so the two never open one vault at once.
    public static string DataFolder(string exeFolder, string cacheRoot)
    {
        var beside = Path.Combine(exeFolder, DataFolderName);
        try
        {
            Directory.CreateDirectory(beside);
            var probe = Path.Combine(beside, $".write-test-{Environment.ProcessId}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return beside;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Path.Combine(cacheRoot, "Data");
        }
    }

    /// Removes the folders of other versions, except ones still in use.
    public static void CleanOld(string cacheRoot, string keep)
    {
        if (!Directory.Exists(cacheRoot)) return;
        foreach (var folder in Directory.GetDirectories(cacheRoot))
        {
            var name = Path.GetFileName(folder);
            if (!name.StartsWith("app-", StringComparison.Ordinal) && !name.StartsWith(".extract-", StringComparison.Ordinal)) continue;
            if (string.Equals(Path.GetFullPath(folder), Path.GetFullPath(keep), StringComparison.OrdinalIgnoreCase)) continue;
            TryDelete(folder);
        }
    }

    static void TryDelete(string folder)
    {
        try { Directory.Delete(folder, true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* in use: next time */ }
    }

    /// A read-only window onto part of a stream.
    sealed class Slice(Stream inner, long offset, long length) : Stream
    {
        long position;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => position; set => position = Math.Clamp(value, 0, length); }

        public override int Read(byte[] buffer, int start, int count) => Read(buffer.AsSpan(start, count));

        public override int Read(Span<byte> buffer)
        {
            var left = length - position;
            if (left <= 0) return 0;
            if (buffer.Length > left) buffer = buffer[..(int)left];
            inner.Position = offset + position;
            var read = inner.Read(buffer);
            position += read;
            return read;
        }

        public override long Seek(long to, SeekOrigin origin) => Position = origin switch
        {
            SeekOrigin.Begin => to,
            SeekOrigin.Current => position + to,
            _ => length + to,
        };

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int start, int count) => throw new NotSupportedException();
    }
}
