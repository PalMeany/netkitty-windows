using System.Text;

namespace NetKitty.Logic.Vault;

/// Reading a small text file the user picked or named: a key, a certificate, an SSH config or
/// a `known_hosts` file. It runs off the UI thread, because a file on a slow or network drive
/// can block, and it refuses anything too big to be one of those.
public static class ChosenFile
{
    public sealed class Failure(string message) : Exception(message);

    /// Keys and certificates are a few KB; configs and `known_hosts` rarely reach 1 MB.
    public const long KeyLimit = 64 * 1024;
    public const long ListLimit = 4 * 1024 * 1024;

    public static Task<string> ReadText(string path, long limit) => Task.Run(() => ReadNow(path, limit));

    public static string ReadNow(string path, long limit)
    {
        var name = Path.GetFileName(path);
        if (!File.Exists(path)) throw new Failure($"{name} is not there.");
        byte[] data;
        try
        {
            if (new FileInfo(path).Length > limit) throw new Failure($"{name} is too big for this.");
            data = File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new Failure($"Can’t read {name}.");
        }
        if (data.Length > limit) throw new Failure($"{name} is too big for this.");
        try
        {
            return new UTF8Encoding(false, true).GetString(data).TrimStart('﻿');
        }
        catch (DecoderFallbackException)
        {
            throw new Failure($"{name} is not a text file.");
        }
    }

    /// A path as an SSH config writes it, made absolute: `~` is the home folder, and a relative
    /// path is under `~/.ssh`, as OpenSSH reads `IdentityFile`. Backslashes and forward slashes
    /// both work on Windows.
    public static string Expand(string path, string home)
    {
        path = path.Trim();
        if (path.Length >= 2 && path.StartsWith('"') && path.EndsWith('"')) path = path[1..^1];
        path = path.Replace("%d", home);
        if (path == "~") return home;
        if (path.StartsWith("~/") || path.StartsWith("~\\")) return Path.Combine(home, path[2..]);
        if (Path.IsPathRooted(path)) return path;
        return Path.Combine(home, ".ssh", path);
    }
}
