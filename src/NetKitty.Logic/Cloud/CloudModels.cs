using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace NetKitty.Logic.Cloud;

public enum CloudProvider { Aws, DigitalOcean, Azure }

public static class CloudProviders
{
    public static string Title(this CloudProvider provider) => provider switch
    {
        CloudProvider.Aws => "AWS",
        CloudProvider.DigitalOcean => "DigitalOcean",
        _ => "Azure",
    };

    /// The tag on every host imported from this cloud.
    public static string Tag(this CloudProvider provider) => provider switch
    {
        CloudProvider.Aws => "aws",
        CloudProvider.DigitalOcean => "do",
        _ => "azure",
    };
}

/// A cloud account as this PC knows it. Nothing secret: the credentials are in the secret
/// store under `SecretKey`.
public sealed record CloudAccount
{
    public string Id { get; init; } = Guid.NewGuid().ToString();
    public CloudProvider Provider { get; init; }
    public string Name { get; init; } = "";
    /// AWS regions to list, such as `eu-west-1`.
    public IReadOnlyList<string> Regions { get; init; } = [];
    /// The Azure subscription to list.
    public string? SubscriptionId { get; init; }
    /// Import and refresh with private addresses, for a VPN or a bastion in the network.
    public bool UsePrivateAddress { get; init; }

    public string SecretKey => $"cloud_credentials.{Id}";

    /// What the account list shows under the name.
    public string Detail => Provider switch
    {
        CloudProvider.Aws => Regions.Count == 0 ? "AWS" : "AWS · " + string.Join(", ", Regions),
        CloudProvider.DigitalOcean => "DigitalOcean",
        _ => "Azure · " + (SubscriptionId ?? ""),
    };
}

/// The user's own credentials for one account. Kept in the secret store as JSON and never
/// printed: `ToString` names the kind only.
public abstract record CloudCredentials
{
    public sealed record Aws(string AccessKeyId, string SecretAccessKey) : CloudCredentials
    {
        public override string ToString() => "AWS access key";
    }

    public sealed record DigitalOcean(string Token) : CloudCredentials
    {
        public override string ToString() => "DigitalOcean token";
    }

    public sealed record Azure(string TenantId, string ClientId, string ClientSecret) : CloudCredentials
    {
        public override string ToString() => "Azure service principal";
    }

    public CloudProvider Provider => this switch
    {
        Aws => CloudProvider.Aws,
        DigitalOcean => CloudProvider.DigitalOcean,
        _ => CloudProvider.Azure,
    };
}

/// A machine in a cloud account, as the list shows it.
public sealed record CloudInstance
{
    /// The provider's own ID: `i-…`, a droplet number, or an Azure resource ID.
    public required string Id { get; init; }
    public string Name { get; init; } = "";
    public string Region { get; init; } = "";
    public string? PublicAddress { get; init; }
    public string? PrivateAddress { get; init; }
    /// `running`, `stopped`, `active`… Empty where the list does not say (Azure).
    public string State { get; init; } = "";
    /// The image's usual login, when the image says what it is.
    public string? Username { get; init; }
    /// The key pair it was launched with, on AWS.
    public string? KeyName { get; init; }
    /// The image or OS, in words.
    public string? Image { get; init; }
    public bool IsWindows { get; init; }

    public string Label => Name.Length == 0 ? Id : Name;

    public string? Address(bool preferPrivate) =>
        preferPrivate ? PrivateAddress ?? PublicAddress : PublicAddress ?? PrivateAddress;
}

/// Lists one account's machines.
public interface ICloudInventory
{
    Task<IReadOnlyList<CloudInstance>> ListInstances();
}

public static class CloudUsernames
{
    static readonly (string Word, string User)[] Rules =
    [
        ("ubuntu", "ubuntu"), ("canonical", "ubuntu"), ("debian", "admin"),
        ("amzn", "ec2-user"), ("amazon linux", "ec2-user"), ("al2023", "ec2-user"),
        ("rhel", "ec2-user"), ("red hat", "ec2-user"), ("suse", "ec2-user"), ("sles", "ec2-user"),
        ("centos", "centos"), ("fedora", "fedora"), ("rocky", "rocky"), ("almalinux", "ec2-user"),
        ("bitnami", "bitnami"), ("freebsd", "ec2-user"),
    ];

    /// The login an image's name points to, as the clouds document them.
    public static string? Guess(string? image)
    {
        if (string.IsNullOrEmpty(image)) return null;
        var lower = image.ToLowerInvariant();
        return Rules.FirstOrDefault(r => lower.Contains(r.Word)).User;
    }
}

/// Values the user types: checked before they become part of a URL.
public static class CloudField
{
    /// AWS region names: `us-east-1`, `eu-central-2`, `us-gov-west-1`.
    public static bool IsRegion(string value) =>
        value.Length is > 0 and <= 32 && value.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');

    /// A tenant (an ID or a domain) or a subscription ID: letters, digits, dots and dashes.
    public static bool IsAzureId(string value) =>
        value.Length is > 0 and <= 128 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.');

    /// Regions from a comma- or space-separated list, cleaned up.
    public static List<string> Regions(string text) =>
        text.ToLowerInvariant().Split([',', ' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries).Distinct().ToList();
}

/// What went wrong, in words for the dialog. Never carries a credential: the messages come from
/// the provider's error body or from the network, not from the request.
public sealed class CloudException(string message) : Exception(message)
{
    public static CloudException Network(string host, string reason) => new($"Could not reach {host}: {reason}");
    public static CloudException Provider(string message) => new(message);
    public static CloudException BadAnswer(string provider) => new($"{provider} sent an answer NetKitty could not read.");
    public static CloudException MissingCredentials() =>
        new("This account's credentials are not in the credential store. Remove it and add it again.");
    public static CloudException InvalidField(string message) => new(message);
}

/// An answer from a cloud: status and body.
public sealed record HttpAnswer(int Status, byte[] Body)
{
    public string Text => Encoding.UTF8.GetString(Body);
    public bool Ok => Status is >= 200 and < 300;
}

/// Where cloud requests go. The app sends them with an `HttpClient` that keeps no cookies;
/// tests answer from fixtures, so nothing reaches a cloud.
public interface ICloudHttp
{
    Task<HttpAnswer> Send(HttpRequestMessage request);
}

public sealed class CloudHttp : ICloudHttp
{
    static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        UseCookies = false,
        Credentials = null,
        AllowAutoRedirect = false,
    })
    { Timeout = TimeSpan.FromSeconds(30) };

    public async Task<HttpAnswer> Send(HttpRequestMessage request)
    {
        try
        {
            using var response = await Client.SendAsync(request);
            return new HttpAnswer((int)response.StatusCode, await response.Content.ReadAsByteArrayAsync());
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            throw CloudException.Network(request.RequestUri?.Host ?? "the server", e is TaskCanceledException ? "it took too long to answer" : e.Message);
        }
    }
}

/// Form bodies and queries the way the clouds expect: RFC 3986 unreserved characters as they
/// are, everything else percent-encoded.
public static class FormEncoding
{
    public static string Encode(string value)
    {
        var builder = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            var c = (char)b;
            if (char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '~') builder.Append(c);
            else builder.Append('%').Append(b.ToString("X2"));
        }
        return builder.ToString();
    }

    public static string Body(IEnumerable<(string Name, string Value)> pairs) =>
        string.Join("&", pairs.Select(p => $"{Encode(p.Name)}={Encode(p.Value)}"));
}

/// Reads cloud XML answers by local names, so namespaces do not matter. No DTD is processed.
public static class CloudXml
{
    public static XElement? Parse(byte[] data)
    {
        try
        {
            using var stream = new MemoryStream(data);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            return XDocument.Load(reader).Root;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    public static XElement? Child(this XElement? node, params string[] path)
    {
        foreach (var name in path) node = node?.Elements().FirstOrDefault(e => e.Name.LocalName == name);
        return node;
    }

    public static IEnumerable<XElement> All(this XElement? node, string name) =>
        node?.Elements().Where(e => e.Name.LocalName == name) ?? [];

    /// The trimmed text of a child, or null when it is missing or blank.
    public static string? Value(this XElement? node, params string[] path)
    {
        var text = node.Child(path)?.Value.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    public static XElement? First(this XElement? node, string name) =>
        node?.Descendants().FirstOrDefault(e => e.Name.LocalName == name);
}

/// AWS Signature Version 4, for the EC2 Query API.
public static class SigV4
{
    public sealed record Credentials(string AccessKeyId, string SecretAccessKey, string? SessionToken = null)
    {
        /// Never the secret, wherever a value ends up printed.
        public override string ToString() => $"AWS credentials {AccessKeyId[..Math.Min(4, AccessKeyId.Length)]}…";
    }

    /// Every step, so each can be checked against AWS's published examples.
    public sealed record Signed(string CanonicalRequest, string StringToSign, string Signature, string Authorization);

    /// `20150830T123600Z`, the form of `X-Amz-Date`.
    public static string AmzDate(DateTimeOffset date) =>
        date.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", System.Globalization.CultureInfo.InvariantCulture);

    /// Signs a request whose headers already hold everything to sign, including `host` and
    /// `x-amz-date`.
    public static Signed Sign(string method, Uri url, IReadOnlyDictionary<string, string> headers, byte[] body,
        Credentials credentials, string region, string service, string amzDate)
    {
        var canonicalHeaders = headers.Select(h => (Name: h.Key.ToLowerInvariant(), Value: Normalize(h.Value)))
            .OrderBy(h => h.Name, StringComparer.Ordinal).ToList();
        var signedHeaders = string.Join(";", canonicalHeaders.Select(h => h.Name));
        var canonicalRequest = string.Join("\n",
            method.ToUpperInvariant(),
            CanonicalPath(url),
            CanonicalQuery(url),
            string.Concat(canonicalHeaders.Select(h => $"{h.Name}:{h.Value}\n")),
            signedHeaders,
            Hex(SHA256.HashData(body)));
        var dateStamp = amzDate[..8];
        var scope = $"{dateStamp}/{region}/{service}/aws4_request";
        var stringToSign = string.Join("\n", "AWS4-HMAC-SHA256", amzDate, scope, Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest))));
        var key = SigningKey(credentials.SecretAccessKey, dateStamp, region, service);
        var signature = Hex(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(stringToSign)));
        var authorization = $"AWS4-HMAC-SHA256 Credential={credentials.AccessKeyId}/{scope}, SignedHeaders={signedHeaders}, Signature={signature}";
        return new Signed(canonicalRequest, stringToSign, signature, authorization);
    }

    public static byte[] SigningKey(string secret, string dateStamp, string region, string service)
    {
        var key = Encoding.UTF8.GetBytes("AWS4" + secret);
        foreach (var part in new[] { dateStamp, region, service, "aws4_request" })
            key = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(part));
        return key;
    }

    /// A signed POST of an AWS Query API form, ready to send.
    public static HttpRequestMessage QueryRequest(Uri endpoint, IEnumerable<(string, string)> form, Credentials credentials,
        string region, string service, DateTimeOffset date)
    {
        var body = Encoding.UTF8.GetBytes(FormEncoding.Body(form));
        var stamp = AmzDate(date);
        var headers = new Dictionary<string, string>
        {
            ["host"] = endpoint.Host,
            ["content-type"] = "application/x-www-form-urlencoded; charset=utf-8",
            ["x-amz-date"] = stamp,
        };
        if (credentials.SessionToken is { } token) headers["x-amz-security-token"] = token;
        var signed = Sign("POST", endpoint, headers, body, credentials, region, service, stamp);
        var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new ByteArrayContent(body) };
        request.Content.Headers.TryAddWithoutValidation("Content-Type", headers["content-type"]);
        request.Headers.TryAddWithoutValidation("X-Amz-Date", stamp);
        if (credentials.SessionToken is { } session) request.Headers.TryAddWithoutValidation("X-Amz-Security-Token", session);
        request.Headers.TryAddWithoutValidation("Authorization", signed.Authorization);
        return request;
    }

    static string Normalize(string value) =>
        string.Join(' ', value.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries));

    static string CanonicalPath(Uri url)
    {
        var path = url.AbsolutePath;
        if (path.Length == 0) return "/";
        return string.Join("/", path.Split('/').Select(s => FormEncoding.Encode(WebUtility.UrlDecode(s))));
    }

    static string CanonicalQuery(Uri url)
    {
        var query = url.Query.TrimStart('?');
        if (query.Length == 0) return "";
        var pairs = query.Split('&').Select(pair =>
        {
            var parts = pair.Split('=', 2);
            return (Name: FormEncoding.Encode(Uri.UnescapeDataString(parts[0])),
                Value: FormEncoding.Encode(Uri.UnescapeDataString(parts.Length > 1 ? parts[1] : "")));
        }).OrderBy(p => p.Name, StringComparer.Ordinal).ThenBy(p => p.Value, StringComparer.Ordinal);
        return string.Join("&", pairs.Select(p => $"{p.Name}={p.Value}"));
    }

    static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);
}
