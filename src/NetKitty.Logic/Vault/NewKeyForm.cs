using CommunityToolkit.Mvvm.ComponentModel;
using NetKitty.Core.Ffi;

namespace NetKitty.Logic.Vault;

/// Making a key, or bringing one in, as the New Key inspector does it. The private key is read
/// from a file chosen here, or pasted; it never leaves this form except into the vault, and is
/// forgotten when the form closes.
public sealed partial class NewKeyForm : ObservableObject
{
    readonly VaultModel vault;
    readonly Func<string, string?, SshKeyFacts?> inspect;
    CancellationTokenSource? checking;

    [ObservableProperty] private bool importing;
    [ObservableProperty] private string label = "";
    [ObservableProperty] private SshKeyType type = KeyTypes.Default;
    [ObservableProperty] private string privateKey = "";
    [ObservableProperty] private string passphrase = "";
    /// What the core read from the pasted key, or null.
    [ObservableProperty] private SshKeyFacts? facts;
    /// The pasted key has been read (and `Facts` says whether it could be).
    [ObservableProperty] private bool @checked;
    [ObservableProperty] private bool working;
    [ObservableProperty] private string? error;
    /// Make the key on a FIDO2 security key rather than in the vault.
    [ObservableProperty] private bool onToken;
    [ObservableProperty] private SecurityKeyType tokenType = SecurityKeyType.Ed25519;
    [ObservableProperty] private bool requirePin;

    /// Whether this build of the core can use security keys at all.
    public bool TokensSupported { get; }

    public NewKeyForm(VaultModel vault, bool importing, bool? tokensSupported = null, Func<string, string?, SshKeyFacts?>? inspect = null)
    {
        this.vault = vault;
        this.importing = importing;
        this.inspect = inspect ?? Inspect;
        TokensSupported = tokensSupported ?? SecurityKeysSupported();
    }

    static bool SecurityKeysSupported()
    {
        try { return NetkittyFfiMethods.SecurityKeysSupported(); }
        catch (Exception) { return false; }
    }

    static SshKeyFacts? Inspect(string key, string? passphrase)
    {
        try { return NetkittyFfiMethods.InspectSshKey(key, passphrase); }
        catch (Exception) { return null; }
    }

    public PrivateKeyFormat Format => PrivateKeyFormats.Detect(PrivateKey);

    public bool CanSave => !Working && Label.Trim().Length > 0 && (!Importing || Facts is not null);

    public string Title => Importing ? "Import Key" : "New Key";

    public string SaveTitle => Importing ? "Import Key" : Working ? (OnToken ? "Touch your key…" : "Generating…") : "Generate Key";

    /// The line under the pasted key: its type and fingerprint, why it can't be read, or what
    /// can be read.
    public string Status
    {
        get
        {
            if (Facts is { } facts)
                return $"{KeyDescription.TypeName(facts.Algorithm, facts.PublicOpenssh)}  {facts.FingerprintSha256}";
            if (Checked && PrivateKey.Length > 0)
                return Format == PrivateKeyFormat.Unknown
                    ? "This is not a key NetKitty can read. " + PrivateKeyFormats.ReadableFormats
                    : $"Can’t read this {Format.Title()} key. Check the passphrase.";
            return PrivateKeyFormats.ReadableFormats + " Keys not in OpenSSH format are stored converted, without their passphrase.";
        }
    }

    public bool StatusIsProblem => Facts is null && Checked && PrivateKey.Length > 0;

    partial void OnPrivateKeyChanged(string value) => Check();
    partial void OnPassphraseChanged(string value) => Check();
    partial void OnFactsChanged(SshKeyFacts? value) => Raise();
    partial void OnLabelChanged(string value) => Raise();
    partial void OnWorkingChanged(bool value) => Raise();
    partial void OnImportingChanged(bool value) => Raise();

    void Raise()
    {
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(SaveTitle));
        OnPropertyChanged(nameof(Title));
    }

    /// Reads the pasted key a moment after typing stops, off the UI thread: an encrypted
    /// PKCS#8 key takes a moment to try.
    void Check()
    {
        checking?.Cancel();
        Facts = null;
        Checked = false;
        var key = LineEnds.Unix(PrivateKey);
        var phrase = Passphrase.Length == 0 ? null : Passphrase;
        if (key.Trim().Length == 0) return;
        var mine = checking = new CancellationTokenSource();
        var context = SynchronizationContext.Current;
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(250, mine.Token); }
            catch (OperationCanceledException) { return; }
            var result = inspect(key, phrase);
            void Apply(object? _)
            {
                if (mine.IsCancellationRequested) return;
                Facts = result;
                Checked = true;
            }
            if (context is null) Apply(null);
            else context.Post(Apply, null);
        });
    }

    /// Waits for the pasted key to be read, for tests.
    public async Task Checking()
    {
        for (var i = 0; i < 300 && PrivateKey.Trim().Length > 0 && !Checked; i++) await Task.Delay(10);
    }

    /// Imports or generates. Returns the new key's ID, or null with `Error` set (a cancelled PIN
    /// prompt sets none).
    public async Task<string?> Save()
    {
        if (!CanSave) return null;
        var name = Label.Trim();
        if (Importing)
        {
            try
            {
                var id = vault.ImportKey(name, LineEnds.Unix(PrivateKey), Passphrase.Length == 0 ? null : Passphrase);
                Forget();
                return id;
            }
            catch (Exception e)
            {
                Error = ErrorText.Display(e);
                return null;
            }
        }
        Working = true;
        try
        {
            var id = OnToken && TokensSupported
                ? await vault.GenerateSecurityKeyAsync(name, TokenType, RequirePin)
                : await vault.GenerateKeyAsync(name, Type);
            Forget();
            return id;
        }
        catch (Exception e)
        {
            Error = ErrorText.IsUserChoice(e) ? null : ErrorText.Display(e);
            return null;
        }
        finally
        {
            Working = false;
        }
    }

    /// Drops the private key and passphrase from memory.
    public void Forget()
    {
        checking?.Cancel();
        PrivateKey = "";
        Passphrase = "";
    }

    /// A key file the user chose: its text, and its name as the label if there is none yet.
    public void Read(string fileName, string text)
    {
        PrivateKey = text;
        if (Label.Length == 0) Label = fileName;
        Error = null;
    }
}
