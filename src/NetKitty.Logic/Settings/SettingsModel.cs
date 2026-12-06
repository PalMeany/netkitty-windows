using System.Collections.ObjectModel;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;
using NetKitty.Logic.App;

namespace NetKitty.Logic.Settings;

/// The pages of Settings, in the order of its navigation. As `SettingsPage` on the Mac, with
/// About added: Windows has no app menu to hold it.
public enum SettingsPage { Account, Teams, Security, Terminal, AI, Shortcuts, About }

public static class SettingsPages
{
    public static string Title(SettingsPage page) => page switch
    {
        SettingsPage.AI => "AI",
        _ => page.ToString(),
    };

    /// Segoe Fluent Icons.
    public static string Glyph(SettingsPage page) => page switch
    {
        SettingsPage.Account => "",
        SettingsPage.Teams => "",
        SettingsPage.Security => "",
        SettingsPage.Terminal => "",
        SettingsPage.AI => "",
        SettingsPage.Shortcuts => "",
        _ => "",
    };

    public static SettingsPage? Parse(string? name) =>
        Enum.TryParse<SettingsPage>(name, true, out var page) ? page : null;

    /// "1.0.0", from the app's assembly (the csproj Version, or -p:Version at release).
    public static string Version =>
        (Assembly.GetEntryAssembly() ?? typeof(SettingsPages).Assembly)
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "dev";
}

public static class AccountTexts
{
    public const string LeaveExplanation =
        "Everything stays on this PC, and it stops syncing. You can register it under a new "
        + "address. Signing in to an existing account stays refused while this vault is here, "
        + "because vaults can’t merge.";
    public const string SignOutText = "The vault stays on this PC and keeps working offline. Sync stops.";
    public const string ForgetKeyText =
        "Do this only if your account no longer uses a secret key. If it still does, you’ll need the "
        + "key you saved to sign in again on this PC.";
    public const string RemoveText = "Changes that were not synced are lost for good.";
    public const string DeleteText =
        "This deletes the account and everything stored on the server, and can’t be undone. The vault stays on this PC.";
}

/// Settings → Account: the account, its devices and what can be done with them.
public sealed partial class AccountSettingsModel(AppModel app) : ObservableObject
{
    [ObservableProperty] private AccountRecord? account;
    [ObservableProperty] private string? error;
    [ObservableProperty] private bool isWorking;
    public ObservableCollection<DeviceRecord> Devices { get; } = new();

    public bool SignedIn => app.Status?.SignedIn == true;
    public bool IsLocked => app.IsLocked;
    public bool HasVault => app.Status?.HasVault == true;
    public string Email => app.Status?.Email ?? "";
    public string ServerUrl => app.ServerUrl;

    /// What the page shows: unlock first, the account, or the way to get one.
    public enum State { NeedsUnlock, SignedIn, SignedOut }
    public State Shows => SignedIn && IsLocked ? State.NeedsUnlock : SignedIn ? State.SignedIn : State.SignedOut;

    public static string Size(ulong bytes)
    {
        string[] units = ["bytes", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1000 && unit < units.Length - 1)
        {
            value /= 1000;
            unit++;
        }
        return unit == 0 ? $"{bytes} bytes" : $"{value:0.#} {units[unit]}";
    }

    public static string PlatformName(ClientPlatform platform) => platform switch
    {
        ClientPlatform.Macos => "Mac",
        ClientPlatform.Windows => "Windows",
        _ => platform.ToString(),
    };

    public async Task Load()
    {
        if (!SignedIn || IsLocked || app.Core is not { } core)
        {
            Account = null;
            Devices.Clear();
            return;
        }
        try
        {
            Account = await core.Account();
            var devices = await core.Devices();
            Devices.Clear();
            foreach (var device in devices) Devices.Add(device);
            Error = null;
        }
        catch (Exception e)
        {
            Error = e.DisplayMessage();
        }
    }

    async Task<bool> Run(Func<Task> action)
    {
        IsWorking = true;
        try
        {
            await action();
            Error = null;
            return true;
        }
        catch (Exception e)
        {
            Error = e.DisplayMessage();
            return false;
        }
        finally
        {
            IsWorking = false;
        }
    }

    public Task<bool> SignOut() => Run(app.SignOut);
    public Task<bool> Leave() => Run(app.DetachFromServer);
    public Task<bool> ForgetSecretKey() => Run(() => { app.ClearSecretKey(); return Task.CompletedTask; });
    public Task<bool> RemoveVault() => Run(app.RemoveVaultFromDevice);
    public Task<bool> DeleteAccount(string password) => Run(() => app.DeleteAccount(password));

    public Task<bool> SignOutDevice(DeviceRecord device) => Run(async () =>
    {
        if (app.Core is { } core) await core.RevokeDevice(device.Id);
        await Load();
    });
}

/// Settings → Account → Sync: what sync is doing, for the account's page.
public static class SyncStatusText
{
    public static string Line(AppModel app)
    {
        var sync = app.Sync;
        if (!app.IsSignedIn) return "This vault is only on this PC.";
        if (sync.IsSyncing) return "Syncing…";
        if (sync.LastError is { } error) return error;
        if (sync.IsPostponed) return "The server is busy. NetKitty will try again shortly.";
        var pending = app.Status?.PendingItems ?? 0;
        var when = sync.LastSyncedAt is { } at ? $"Synced {Ago(at, DateTimeOffset.Now)}" : "Not synced yet";
        return pending > 0 ? $"{when}. {pending} {(pending == 1 ? "change" : "changes")} waiting." : $"{when}.";
    }

    public static string Ago(DateTimeOffset at, DateTimeOffset now)
    {
        var span = now - at;
        if (span < TimeSpan.FromMinutes(1)) return "just now";
        if (span < TimeSpan.FromHours(1)) return $"{(int)span.TotalMinutes} min ago";
        if (span < TimeSpan.FromDays(1)) return $"{(int)span.TotalHours} h ago";
        return at.LocalDateTime.ToString("d MMM, HH:mm");
    }

    public static string? Live(AppModel app) => app.Sync.LiveState switch
    {
        LiveState.Connected => "Live: changes arrive as they happen.",
        LiveState.Polling => "Checking for changes every few minutes.",
        _ => null,
    };

    public static string? Integrity(IntegrityWarning? warning)
    {
        if (warning is null || warning.IsEmpty) return null;
        var parts = new List<string>();
        if (warning.Replays > 0) parts.Add($"{warning.Replays} replayed");
        if (warning.Tampered > 0) parts.Add($"{warning.Tampered} altered");
        if (warning.UnreadableRows > 0) parts.Add($"{warning.UnreadableRows} unreadable");
        if (warning.VaultsRefused > 0) parts.Add($"{warning.VaultsRefused} vaults refused");
        return "The server sent data NetKitty refused (" + string.Join(", ", parts)
            + "). Your vault was not changed by it. If this keeps happening, the server may be misbehaving.";
    }
}
