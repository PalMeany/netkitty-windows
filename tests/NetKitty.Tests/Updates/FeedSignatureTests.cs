using System.Text;
using NetKitty.Logic.Updates;
using Xunit;

namespace NetKitty.Tests.Updates;

public class FeedSignatureTests
{
    static readonly byte[] Feed = Encoding.UTF8.GetBytes("""{"Assets":[]}""");

    [Fact]
    public void ASignatureByThePinnedKeyVerifies()
    {
        var key = new TestKey();
        Assert.Equal(FeedCheck.Valid, FeedSignature.Check(Feed, key.Sign(Feed), [key.Public]));
    }

    [Fact]
    public void ATamperedFeedIsRefused()
    {
        var key = new TestKey();
        var signature = key.Sign(Feed);
        var tampered = (byte[])Feed.Clone();
        tampered[^2] ^= 1;
        Assert.Equal(FeedCheck.Invalid, FeedSignature.Check(tampered, signature, [key.Public]));
        Assert.Equal(FeedCheck.Invalid, FeedSignature.Check([.. Feed, (byte)'\n'], signature, [key.Public]));
    }

    [Fact]
    public void ASignatureByAnotherKeyIsRefused()
    {
        var pinned = new TestKey();
        var other = new TestKey();
        Assert.Equal(FeedCheck.Invalid, FeedSignature.Check(Feed, other.Sign(Feed), [pinned.Public]));
    }

    [Fact]
    public void NoSignatureIsRefused()
    {
        var key = new TestKey();
        Assert.Equal(FeedCheck.Missing, FeedSignature.Check(Feed, null, [key.Public]));
        Assert.Equal(FeedCheck.Missing, FeedSignature.Check(Feed, " \n", [key.Public]));
    }

    [Fact]
    public void ADamagedSignatureIsRefused()
    {
        var key = new TestKey();
        Assert.Equal(FeedCheck.Malformed, FeedSignature.Check(Feed, "not base64!", [key.Public]));
        Assert.Equal(FeedCheck.Malformed, FeedSignature.Check(Feed, Convert.ToBase64String(new byte[63]), [key.Public]));
        Assert.Equal(FeedCheck.Invalid, FeedSignature.Check(Feed, Convert.ToBase64String(new byte[64]), [key.Public]));
    }

    [Fact]
    public void NoPinnedKeyMeansNothingVerifies()
    {
        var key = new TestKey();
        Assert.Equal(FeedCheck.Invalid, FeedSignature.Check(Feed, key.Sign(Feed), []));
    }

    /// Rotation: a release pins the old and the new key, and either one verifies.
    [Fact]
    public void AnyPinnedKeyVerifies()
    {
        var old = new TestKey();
        var next = new TestKey();
        Assert.Equal(FeedCheck.Valid, FeedSignature.Check(Feed, old.Sign(Feed), [old.Public, next.Public]));
        Assert.Equal(FeedCheck.Valid, FeedSignature.Check(Feed, next.Sign(Feed), [old.Public, next.Public]));
    }

    /// publish-windows.sh signs with `openssl pkeyutl -sign -rawin`. This fixture was made that
    /// way with a throwaway key (OpenSSL 3.6), so C# and openssl agree on the format.
    [Fact]
    public void ASignatureMadeByOpensslVerifies()
    {
        var feed = Encoding.UTF8.GetBytes("""{"Assets":[{"PackageId":"NetKitty.App","Version":"1.0.0","Type":"Full","FileName":"NetKitty.App-1.0.0-full.nupkg","SHA1":"0000000000000000000000000000000000000000","SHA256":"0000000000000000000000000000000000000000000000000000000000000000","Size":1,"NotesMarkdown":"","NotesHTML":""}]}""");
        var key = FeedSignature.ParsePublicKey("+Ax13834kUN/9ww6iHzZmaMb683vOomr3UNt0Yduvmg=");
        const string signature = "WESVFX3hmWBwFdYYxmpWHLI/EEVo5BMUn3+CwJOqAUT9Jglx7u9wve4r060lYzQqkBvTlLHPPqRJHNNZFTH7DA==";
        Assert.Equal(FeedCheck.Valid, FeedSignature.Check(feed, signature, [key]));
        feed[^3] ^= 1;
        Assert.Equal(FeedCheck.Invalid, FeedSignature.Check(feed, signature, [key]));
    }

    /// RFC 8032 §7.1, test 2: the verifier is plain Ed25519.
    [Fact]
    public void Rfc8032TestVectorVerifies()
    {
        var key = Convert.FromHexString("3d4017c3e843895a92b70aa74d1b7ebc9c982ccf2ec4968cc0cd55f12af4660c");
        var signature = Convert.FromHexString(
            "92a009a9f0d4cab8720e820b5f642540a2b27b5416503f8fb3762223ebdb69da"
            + "085ac1e43e15996e458f3613d0f11d8c387b2eaeb4302aeeb00d291612bb0c00");
        Assert.Equal(FeedCheck.Valid, FeedSignature.Check([0x72], Convert.ToBase64String(signature), [key]));
    }

    [Fact]
    public void ThePinnedKeysAreWellFormed()
    {
        var keys = UpdateChannel.PinnedKeys();
        Assert.NotEmpty(keys);
        Assert.All(keys, k => Assert.Equal(32, k.Length));
        Assert.Throws<ArgumentException>(() => FeedSignature.ParsePublicKey(Convert.ToBase64String(new byte[31])));
    }
}
