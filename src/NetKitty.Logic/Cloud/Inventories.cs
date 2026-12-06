using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace NetKitty.Logic.Cloud;

/// EC2 instances through the Query API: DescribeInstances in each region, then DescribeImages for
/// the images' names, which say what login the image has.
public sealed class AwsInventory(ICloudHttp http, SigV4.Credentials credentials, IReadOnlyList<string> regions, Func<DateTimeOffset>? now = null) : ICloudInventory
{
    public const string ApiVersion = "2016-11-15";
    /// Pages, per region, before giving up on a runaway answer.
    public const int MaxPages = 50;

    public static Uri? Endpoint(string region) => CloudField.IsRegion(region) ? new Uri($"https://ec2.{region}.amazonaws.com/") : null;

    public async Task<IReadOnlyList<CloudInstance>> ListInstances()
    {
        if (regions.Count == 0) throw CloudException.InvalidField("Add at least one region, such as us-east-1.");
        var all = new List<CloudInstance>();
        foreach (var region in regions) all.AddRange(await Instances(region));
        return all;
    }

    public async Task<List<CloudInstance>> Instances(string region)
    {
        var endpoint = Endpoint(region) ?? throw CloudException.InvalidField($"{region} is not a region name, such as us-east-1.");
        var instances = new List<CloudInstance>();
        var imageIds = new Dictionary<string, List<int>>();
        string? token = null;
        var pages = 0;
        do
        {
            var form = new List<(string, string)> { ("Action", "DescribeInstances"), ("Version", ApiVersion), ("MaxResults", "1000") };
            if (token is not null) form.Add(("NextToken", token));
            var root = await Call(endpoint, form, region);
            foreach (var reservation in root.Child("reservationSet").All("item"))
            foreach (var item in reservation.Child("instancesSet").All("item"))
            {
                if (Instance(item, region) is not { } instance) continue;
                if (item.Value("imageId") is { } image)
                {
                    if (!imageIds.TryGetValue(image, out var list)) imageIds[image] = list = [];
                    list.Add(instances.Count);
                }
                instances.Add(instance);
            }
            token = root.Value("nextToken");
            pages++;
        } while (token is not null && pages < MaxPages);

        // Image names give the login. A failure here costs only the guess.
        if (imageIds.Count > 0)
        {
            Dictionary<string, string>? names = null;
            try { names = await ImageNames(imageIds.Keys.ToList(), endpoint, region); } catch (Exception) { }
            foreach (var (image, indexes) in imageIds)
            {
                if (names?.GetValueOrDefault(image) is not { } name) continue;
                foreach (var index in indexes)
                    instances[index] = instances[index] with
                    {
                        Image = name,
                        Username = instances[index].IsWindows ? null : CloudUsernames.Guess(name) ?? instances[index].Username,
                    };
            }
        }
        return instances;
    }

    public static CloudInstance? Instance(XElement item, string region)
    {
        if (item.Value("instanceId") is not { } id) return null;
        var state = item.Value("instanceState", "name") ?? "unknown";
        // Gone, or going; nothing to connect to.
        if (state is "terminated" or "shutting-down") return null;
        var name = item.Child("tagSet").All("item").FirstOrDefault(t => t.Value("key") == "Name")?.Value("value");
        var platform = item.Value("platformDetails") ?? item.Value("platform");
        var windows = item.Value("platform") == "windows" || (platform?.Contains("windows", StringComparison.OrdinalIgnoreCase) ?? false);
        return new CloudInstance
        {
            Id = id,
            Name = name ?? "",
            Region = region,
            PublicAddress = item.Value("ipAddress"),
            PrivateAddress = item.Value("privateIpAddress"),
            State = state,
            Username = windows ? null : CloudUsernames.Guess(platform),
            KeyName = item.Value("keyName"),
            Image = platform,
            IsWindows = windows,
        };
    }

    async Task<Dictionary<string, string>> ImageNames(List<string> ids, Uri endpoint, string region)
    {
        var form = new List<(string, string)> { ("Action", "DescribeImages"), ("Version", ApiVersion) };
        form.AddRange(ids.OrderBy(i => i, StringComparer.Ordinal).Select((id, i) => ($"ImageId.{i + 1}", id)));
        var root = await Call(endpoint, form, region);
        var names = new Dictionary<string, string>();
        foreach (var item in root.Child("imagesSet").All("item"))
            if (item.Value("imageId") is { } id && (item.Value("name") ?? item.Value("description")) is { } name) names[id] = name;
        return names;
    }

    async Task<XElement> Call(Uri endpoint, List<(string, string)> form, string region)
    {
        var request = SigV4.QueryRequest(endpoint, form, credentials, region, "ec2", (now ?? (() => DateTimeOffset.UtcNow))());
        var answer = await http.Send(request);
        if (!answer.Ok) throw Failure(answer.Body, answer.Status, region);
        return CloudXml.Parse(answer.Body) ?? throw CloudException.BadAnswer("AWS");
    }

    /// `<Response><Errors><Error><Code>…<Message>…`, in a sentence.
    public static CloudException Failure(byte[] body, int status, string region)
    {
        var error = CloudXml.Parse(body).First("Error");
        var code = error.Value("Code");
        return code switch
        {
            "AuthFailure" or "InvalidClientTokenId" or "SignatureDoesNotMatch" =>
                CloudException.Provider("AWS did not accept this access key. Check the key ID and secret."),
            "UnauthorizedOperation" =>
                CloudException.Provider($"This access key may not list instances in {region}. It needs ec2:DescribeInstances."),
            "OptInRequired" => CloudException.Provider($"{region} is not enabled for this account."),
            _ => CloudException.Provider($"AWS ({region}): {(code is null ? "" : code + ". ")}{error.Value("Message") ?? $"HTTP {status}"}"),
        };
    }
}

/// Droplets, from `GET /v2/droplets` with a personal access token. Every DigitalOcean image logs
/// in as root.
public sealed class DigitalOceanInventory(ICloudHttp http, string token) : ICloudInventory
{
    public const string Host = "api.digitalocean.com";
    public static readonly Uri FirstPage = new("https://api.digitalocean.com/v2/droplets?page=1&per_page=200");
    public const int MaxPages = 50;

    public async Task<IReadOnlyList<CloudInstance>> ListInstances()
    {
        var instances = new List<CloudInstance>();
        Uri? next = FirstPage;
        var pages = 0;
        while (next is not null && pages < MaxPages)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, next);
            request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
            request.Headers.TryAddWithoutValidation("Accept", "application/json");
            var answer = await http.Send(request);
            if (!answer.Ok) throw Failure(answer.Body, answer.Status);
            JsonElement root;
            try { root = JsonDocument.Parse(answer.Body).RootElement; }
            catch (JsonException) { throw CloudException.BadAnswer("DigitalOcean"); }
            if (!root.TryGetProperty("droplets", out var droplets) || droplets.ValueKind != JsonValueKind.Array)
                throw CloudException.BadAnswer("DigitalOcean");
            instances.AddRange(droplets.EnumerateArray().Select(Instance));
            // The token goes only to DigitalOcean's API, whatever a next link says.
            next = Json.Str(root, "links", "pages", "next") is { } link && Uri.TryCreate(link, UriKind.Absolute, out var url)
                && url.Scheme == "https" && url.Host == Host ? url : null;
            pages++;
        }
        return instances;
    }

    public static CloudInstance Instance(JsonElement droplet)
    {
        var v4 = Json.Path(droplet, "networks", "v4") is { ValueKind: JsonValueKind.Array } list ? list.EnumerateArray().ToList() : [];
        var image = string.Join(" ", new[] { Json.Str(droplet, "image", "distribution"), Json.Str(droplet, "image", "name") }.Where(s => s is not null));
        return new CloudInstance
        {
            Id = Json.Path(droplet, "id")?.ToString() ?? "",
            Name = Json.Str(droplet, "name") ?? "",
            Region = Json.Str(droplet, "region", "slug") ?? "",
            PublicAddress = v4.FirstOrDefault(a => Json.Str(a, "type") == "public") is { ValueKind: JsonValueKind.Object } pub ? Json.Str(pub, "ip_address") : null,
            PrivateAddress = v4.FirstOrDefault(a => Json.Str(a, "type") == "private") is { ValueKind: JsonValueKind.Object } priv ? Json.Str(priv, "ip_address") : null,
            State = Json.Str(droplet, "status") ?? "unknown",
            Username = "root",
            Image = image.Length == 0 ? null : image,
        };
    }

    public static CloudException Failure(byte[] body, int status)
    {
        if (status == 401) return CloudException.Provider("DigitalOcean did not accept this token. Make a new one with read access.");
        string? message = null;
        try { message = Json.Str(JsonDocument.Parse(body).RootElement, "message"); } catch (JsonException) { }
        return CloudException.Provider($"DigitalOcean: {message ?? $"HTTP {status}"}");
    }
}

/// Virtual machines in one subscription, through a service principal: an OAuth client-
/// credentials token, then the VMs, their network interfaces and the public IPs, joined by
/// resource ID. The principal needs Reader on the subscription.
public sealed class AzureInventory(ICloudHttp http, string tenantId, string clientId, string clientSecret, string subscriptionId) : ICloudInventory
{
    public const string LoginHost = "login.microsoftonline.com";
    public const string ManagementHost = "management.azure.com";
    public const int MaxPages = 50;

    public async Task<IReadOnlyList<CloudInstance>> ListInstances()
    {
        if (!CloudField.IsAzureId(tenantId)) throw CloudException.InvalidField("The tenant ID is not valid.");
        if (!CloudField.IsAzureId(subscriptionId)) throw CloudException.InvalidField("The subscription ID is not valid.");
        var token = await AccessToken();
        var root = $"https://{ManagementHost}/subscriptions/{subscriptionId}/providers";
        var vms = await List($"{root}/Microsoft.Compute/virtualMachines?api-version=2024-07-01", token);
        var nics = await List($"{root}/Microsoft.Network/networkInterfaces?api-version=2024-05-01", token);
        var ips = await List($"{root}/Microsoft.Network/publicIPAddresses?api-version=2024-05-01", token);
        return Join(vms, nics, ips);
    }

    public static List<CloudInstance> Join(List<JsonElement> vms, List<JsonElement> nics, List<JsonElement> ips)
    {
        var nicById = new Dictionary<string, JsonElement>();
        foreach (var nic in nics) if (Json.Str(nic, "id") is { } id) nicById.TryAdd(id.ToLowerInvariant(), nic);
        var ipById = new Dictionary<string, string?>();
        foreach (var ip in ips) if (Json.Str(ip, "id") is { } id) ipById.TryAdd(id.ToLowerInvariant(), Json.Str(ip, "properties", "ipAddress"));
        return vms.Select(vm =>
        {
            var references = Json.Path(vm, "properties", "networkProfile", "networkInterfaces") is { ValueKind: JsonValueKind.Array } refs
                ? refs.EnumerateArray().ToList() : [];
            // The primary interface first, then the rest in order.
            var ordered = references.Where(r => Json.Path(r, "properties", "primary")?.ValueKind == JsonValueKind.True)
                .Concat(references.Where(r => Json.Path(r, "properties", "primary")?.ValueKind != JsonValueKind.True));
            var configurations = ordered
                .Select(r => Json.Str(r, "id") is { } id && nicById.TryGetValue(id.ToLowerInvariant(), out var nic) ? nic : (JsonElement?)null)
                .Where(n => n is not null)
                .SelectMany(n => Json.Path(n!.Value, "properties", "ipConfigurations") is { ValueKind: JsonValueKind.Array } c ? c.EnumerateArray() : [])
                .ToList();
            var publicAddress = configurations
                .Select(c => Json.Str(c, "properties", "publicIPAddress", "id") is { } id ? ipById.GetValueOrDefault(id.ToLowerInvariant()) : null)
                .FirstOrDefault(a => a is not null);
            var privateAddress = configurations.Select(c => Json.Str(c, "properties", "privateIPAddress")).FirstOrDefault(a => a is not null);
            var image = string.Join(" ", new[] { "publisher", "offer", "sku" }
                .Select(k => Json.Str(vm, "properties", "storageProfile", "imageReference", k)).Where(s => s is not null));
            var windows = string.Equals(Json.Str(vm, "properties", "storageProfile", "osDisk", "osType"), "windows", StringComparison.OrdinalIgnoreCase);
            return new CloudInstance
            {
                Id = Json.Str(vm, "id") ?? "",
                Name = Json.Str(vm, "name") ?? "",
                Region = Json.Str(vm, "location") ?? "",
                PublicAddress = publicAddress,
                PrivateAddress = privateAddress,
                Username = windows ? null : Json.Str(vm, "properties", "osProfile", "adminUsername") ?? CloudUsernames.Guess(image),
                Image = image.Length == 0 ? null : image,
                IsWindows = windows,
            };
        }).ToList();
    }

    async Task<string> AccessToken()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://{LoginHost}/{tenantId}/oauth2/v2.0/token")
        {
            Content = new StringContent(FormEncoding.Body([
                ("grant_type", "client_credentials"), ("client_id", clientId), ("client_secret", clientSecret),
                ("scope", "https://management.azure.com/.default"),
            ]), Encoding.UTF8, "application/x-www-form-urlencoded"),
        };
        var answer = await http.Send(request);
        JsonElement? root = null;
        try { root = JsonDocument.Parse(answer.Body).RootElement; } catch (JsonException) { }
        if (!answer.Ok)
        {
            var error = root is { } r ? Json.Str(r, "error") : null;
            var description = root is { } d ? Json.Str(d, "error_description") : null;
            if (error is "invalid_client" or "unauthorized_client") throw CloudException.Provider("Azure did not accept this client ID and secret.");
            if (error == "invalid_request" && description?.Contains("AADSTS90002") == true) throw CloudException.Provider("Azure does not know this tenant.");
            // The first line only: the rest is trace and correlation IDs.
            var line = description?.Split('\r', '\n')[0];
            throw CloudException.Provider($"Azure sign-in failed: {line ?? $"HTTP {answer.Status}"}");
        }
        return root is { } ok && Json.Str(ok, "access_token") is { } token ? token : throw CloudException.BadAnswer("Azure");
    }

    async Task<List<JsonElement>> List(string first, string token)
    {
        var items = new List<JsonElement>();
        Uri? next = new(first);
        var pages = 0;
        while (next is not null && pages < MaxPages)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, next);
            request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {token}");
            var answer = await http.Send(request);
            if (!answer.Ok) throw Failure(answer.Body, answer.Status);
            JsonElement root;
            try { root = JsonDocument.Parse(answer.Body).RootElement; }
            catch (JsonException) { throw CloudException.BadAnswer("Azure"); }
            if (!root.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array) throw CloudException.BadAnswer("Azure");
            items.AddRange(value.EnumerateArray().Select(e => e.Clone()));
            // The token goes only to Azure Resource Manager, whatever a next link says.
            next = Json.Str(root, "nextLink") is { } link && Uri.TryCreate(link, UriKind.Absolute, out var url)
                && url.Scheme == "https" && url.Host == ManagementHost ? url : null;
            pages++;
        }
        return items;
    }

    public static CloudException Failure(byte[] body, int status)
    {
        string? code = null, message = null;
        try
        {
            var root = JsonDocument.Parse(body).RootElement;
            code = Json.Str(root, "error", "code");
            message = Json.Str(root, "error", "message");
        }
        catch (JsonException) { }
        return code switch
        {
            "AuthorizationFailed" => CloudException.Provider("This service principal may not read the subscription. Give it the Reader role."),
            "SubscriptionNotFound" or "InvalidSubscriptionId" => CloudException.Provider("Azure does not know this subscription."),
            _ => CloudException.Provider($"Azure: {message ?? $"HTTP {status}"}"),
        };
    }
}

static class Json
{
    public static JsonElement? Path(JsonElement element, params string[] path)
    {
        foreach (var name in path)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var next)) return null;
            element = next;
        }
        return element;
    }

    public static string? Str(JsonElement element, params string[] path) =>
        Path(element, path) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
}
