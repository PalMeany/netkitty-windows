using System.Text;
using NetKitty.Logic.Cloud;
using NetKitty.Logic.Vault;
using NetKitty.Tests.Vault;
using Xunit;

namespace NetKitty.Tests.Cloud;

/// AWS's published Signature Version 4 examples. Example credentials only.
public class SigV4Tests
{
    static readonly SigV4.Credentials Suite = new("AKIDEXAMPLE", CloudFixtures.AwsSecret);
    const string Date = "20150830T123600Z";

    static Dictionary<string, string> Headers(params (string, string)[] extra)
    {
        var headers = new Dictionary<string, string> { ["Host"] = "example.amazonaws.com", ["X-Amz-Date"] = Date };
        foreach (var (k, v) in extra) headers[k] = v;
        return headers;
    }

    [Fact]
    public void GetVanilla()
    {
        var signed = SigV4.Sign("GET", new Uri("https://example.amazonaws.com/"), Headers(), [], Suite, "us-east-1", "service", Date);
        Assert.Equal("GET\n/\n\nhost:example.amazonaws.com\nx-amz-date:20150830T123600Z\n\nhost;x-amz-date\ne3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", signed.CanonicalRequest);
        Assert.Equal("AWS4-HMAC-SHA256\n20150830T123600Z\n20150830/us-east-1/service/aws4_request\nbb579772317eb040ac9ed261061d46c1f17a8133879d6129b6e1c25292927e63", signed.StringToSign);
        Assert.Equal("AWS4-HMAC-SHA256 Credential=AKIDEXAMPLE/20150830/us-east-1/service/aws4_request, SignedHeaders=host;x-amz-date, Signature=5fa00fa31553b73ebf1942676e86291e8372ff2a2260956d9b8aae1d763fbf31", signed.Authorization);
    }

    [Fact]
    public void QueryOrderKeyCase()
    {
        var signed = SigV4.Sign("GET", new Uri("https://example.amazonaws.com/?Param2=value2&Param1=value1"), Headers(), [], Suite, "us-east-1", "service", Date);
        Assert.Contains("\nParam1=value1&Param2=value2\n", signed.CanonicalRequest);
        Assert.Equal("b97d918cfa904a5beff61c982a1b6f458b799221646efd99d3219ec94cdf2500", signed.Signature);
    }

    [Fact]
    public void PostFormBody()
    {
        var signed = SigV4.Sign("POST", new Uri("https://example.amazonaws.com/"), Headers(("Content-Type", "application/x-www-form-urlencoded")),
            "Param1=value1"u8.ToArray(), Suite, "us-east-1", "service", Date);
        Assert.Equal("ff11897932ad3f4e8b18135d722051e5ac45fc38421b1da7b9d196a0fe09473a", signed.Signature);
    }

    [Fact]
    public void IamListUsersExample()
    {
        var signed = SigV4.Sign("GET", new Uri("https://iam.amazonaws.com/?Action=ListUsers&Version=2010-05-08"),
            new Dictionary<string, string> { ["Content-Type"] = "application/x-www-form-urlencoded; charset=utf-8", ["Host"] = "iam.amazonaws.com", ["X-Amz-Date"] = Date },
            [], Suite, "us-east-1", "iam", Date);
        Assert.EndsWith("f536975d06c0309214f805bb90ccff089219ecd68b2577efef23edd43b7e1a59", signed.StringToSign);
        Assert.Equal("5d672d79c15b13162d9279b0855cfba6789a8edb4c82c400e06b5924a6f2b5d7", signed.Signature);
    }

    [Fact]
    public void DerivedSigningKeyAndDate()
    {
        Assert.Equal("f4780e2d9f65fa895f9c67b32ce1baf0b0d8a43505a000a1a9e090d414db404d",
            Convert.ToHexStringLower(SigV4.SigningKey(CloudFixtures.AwsSecret, "20120215", "us-east-1", "iam")));
        Assert.Equal(Date, SigV4.AmzDate(DateTimeOffset.FromUnixTimeSeconds(1_440_938_160)));
    }

    [Fact]
    public async Task QueryRequestCarriesTheSignatureNotTheSecret()
    {
        using var request = SigV4.QueryRequest(new Uri("https://ec2.eu-west-1.amazonaws.com/"),
            [("Action", "DescribeInstances"), ("Version", "2016-11-15")], Suite, "eu-west-1", "ec2", DateTimeOffset.FromUnixTimeSeconds(1_440_938_160));
        Assert.Equal(HttpMethod.Post, request.Method);
        var authorization = string.Join("", request.Headers.GetValues("Authorization"));
        Assert.StartsWith("AWS4-HMAC-SHA256 Credential=AKIDEXAMPLE/20150830/eu-west-1/ec2/aws4_request, SignedHeaders=content-type;host;x-amz-date, Signature=", authorization);
        var everything = request.Headers.ToString() + await request.Content!.ReadAsStringAsync();
        Assert.DoesNotContain(CloudFixtures.AwsSecret, everything);
        Assert.DoesNotContain(CloudFixtures.AwsSecret, Suite.ToString());
    }
}

public class CloudInventoryTests
{
    static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_440_938_160);

    static StubHttp AwsRoutes() => new(
        new("POST", "ec2.eu-west-1.amazonaws.com", "/", "NextToken=page-two", 200, CloudFixtures.Ec2PageTwo),
        new("POST", "ec2.eu-west-1.amazonaws.com", "/", "Action=DescribeInstances", 200, CloudFixtures.Ec2PageOne),
        new("POST", "ec2.eu-west-1.amazonaws.com", "/", "Action=DescribeImages", 200, CloudFixtures.Ec2Images),
        new("POST", "ec2.us-east-1.amazonaws.com", "/", "Action=DescribeInstances", 200, CloudFixtures.Ec2Empty));

    [Fact]
    public async Task ListsEveryPageAndRegionAndReadsImages()
    {
        var http = AwsRoutes();
        var inventory = new AwsInventory(http, new SigV4.Credentials("AKIDEXAMPLE", CloudFixtures.AwsSecret), ["eu-west-1", "us-east-1"], () => Now);
        var instances = await inventory.ListInstances();
        Assert.Equal(["i-0aaa1111", "i-0ccc3333", "i-0ddd4444"], instances.Select(i => i.Id));
        var web = instances[0];
        Assert.Equal(("web-1", "203.0.113.10", "10.0.1.10", "ubuntu", "deploy-key"), (web.Name, web.PublicAddress, web.PrivateAddress, web.Username, web.KeyName));
        Assert.Equal("ec2-user", instances[1].Username);
        Assert.Null(instances[1].PublicAddress);
        Assert.True(instances[2].IsWindows);
        Assert.Null(instances[2].Username);
        Assert.Equal(4, http.Requests.Count);
        Assert.DoesNotContain(CloudFixtures.AwsSecret, http.Everything);
    }

    [Fact]
    public async Task ARejectedKeySaysSoAndABadRegionSendsNothing()
    {
        var http = new StubHttp(new StubHttp.Route("POST", "ec2.eu-west-1.amazonaws.com", "/", "Action", 401, CloudFixtures.Ec2AuthFailure));
        var error = await Assert.ThrowsAsync<CloudException>(() =>
            new AwsInventory(http, new SigV4.Credentials("AKIDEXAMPLE", CloudFixtures.AwsSecret), ["eu-west-1"]).ListInstances());
        Assert.Equal("AWS did not accept this access key. Check the key ID and secret.", error.Message);
        var none = new StubHttp();
        await Assert.ThrowsAsync<CloudException>(() =>
            new AwsInventory(none, new SigV4.Credentials("AKIDEXAMPLE", CloudFixtures.AwsSecret), ["eu-west-1/../x"]).ListInstances());
        Assert.Empty(none.Requests);
    }

    [Fact]
    public async Task FollowsPagesOnlyOnDigitalOcean()
    {
        var http = new StubHttp(
            new("GET", "api.digitalocean.com", "/v2/droplets", "?page=2", 200, CloudFixtures.DropletsPageTwo),
            new("GET", "api.digitalocean.com", "/v2/droplets", "?page=1", 200, CloudFixtures.DropletsPageOne));
        var instances = await new DigitalOceanInventory(http, CloudFixtures.DoToken).ListInstances();
        Assert.Equal(["api-1", "worker"], instances.Select(i => i.Name));
        Assert.Equal(("3164444", "198.51.100.21", "10.110.0.2", "ams3", "root"),
            (instances[0].Id, instances[0].PublicAddress, instances[0].PrivateAddress, instances[0].Region, instances[0].Username));
        Assert.Equal(2, http.Requests.Count); // the evil next link is not followed
        Assert.Equal($"Bearer {CloudFixtures.DoToken}", http.Requests[0].Headers["Authorization"]);
    }

    [Fact]
    public async Task JoinsAzureMachinesInterfacesAndAddresses()
    {
        var root = $"/subscriptions/{CloudFixtures.Sub}/providers";
        var http = new StubHttp(
            new("POST", "login.microsoftonline.com", "/tenant.example/oauth2/v2.0/token", "client_credentials", 200, CloudFixtures.AzureToken),
            new("GET", "management.azure.com", root + "/Microsoft.Compute/virtualMachines", "api-version", 200, CloudFixtures.AzureVMs),
            new("GET", "management.azure.com", root + "/Microsoft.Network/networkInterfaces", "api-version", 200, CloudFixtures.AzureNICs),
            new("GET", "management.azure.com", root + "/Microsoft.Network/publicIPAddresses", "api-version", 200, CloudFixtures.AzureIPs));
        var instances = await new AzureInventory(http, "tenant.example", "client", CloudFixtures.AzureSecret, CloudFixtures.Sub).ListInstances();
        var app = instances.Single(i => i.Name == "app-vm");
        Assert.Equal(("20.50.60.70", "10.1.0.4", "azureuser", "westeurope"), (app.PublicAddress, app.PrivateAddress, app.Username, app.Region));
        var win = instances.Single(i => i.Name == "win-vm");
        Assert.True(win.IsWindows);
        Assert.Null(win.PublicAddress);
        Assert.Equal("10.1.0.5", win.PrivateAddress);
        Assert.Equal(4, http.Requests.Count);
        Assert.Equal("Bearer eyJ0eXAi.example.token", http.Requests[1].Headers["Authorization"]);
    }

    [Fact]
    public async Task AzureSaysWhenTheSecretIsWrong()
    {
        var http = new StubHttp(new StubHttp.Route("POST", "login.microsoftonline.com", "/t/oauth2/v2.0/token", "client_credentials", 401, CloudFixtures.AzureBadClient));
        var error = await Assert.ThrowsAsync<CloudException>(() => new AzureInventory(http, "t", "c", CloudFixtures.AzureSecret, CloudFixtures.Sub).ListInstances());
        Assert.Equal("Azure did not accept this client ID and secret.", error.Message);
    }
}

public class CloudImportTests : IDisposable
{
    readonly VaultFixture f = new();
    public void Dispose() => f.Dispose();

    [Fact]
    public void AccountFormSaysWhatIsMissing()
    {
        Assert.Equal("Enter the access key ID and secret.", new CloudAccountForm().Problem);
        Assert.Equal("eu_west is not a region name.", new CloudAccountForm { AccessKeyId = "a", SecretAccessKey = "s", Regions = "eu-west-1, eu_west" }.Problem);
        Assert.Equal("Enter a personal access token.", new CloudAccountForm { Provider = CloudProvider.DigitalOcean }.Problem);
        var azure = new CloudAccountForm { Provider = CloudProvider.Azure, TenantId = "t/../x", ClientId = "c", ClientSecret = "s", SubscriptionId = "s" };
        Assert.Equal("The tenant ID is not valid.", azure.Problem);
        var form = new CloudAccountForm { AccessKeyId = "AKID", SecretAccessKey = CloudFixtures.AwsSecret, Regions = "eu-west-1 us-east-1" };
        var (account, credentials) = form.Make()!.Value;
        Assert.Equal(["eu-west-1", "us-east-1"], account.Regions);
        Assert.Equal("AWS", account.Name);
        Assert.DoesNotContain(CloudFixtures.AwsSecret, form.ToString());
        Assert.DoesNotContain(CloudFixtures.AwsSecret, credentials.ToString());
    }

    [Fact]
    public async Task ImportsRefreshesAndForgets()
    {
        var secrets = new MemorySecretStore();
        var path = Path.Combine(f.Dir, "cloud-accounts.json");
        var store = new CloudAccountStore(path, secrets);
        var http = new StubHttp(
            new("GET", "api.digitalocean.com", "/v2/droplets", "?page=2", 200, CloudFixtures.DropletsPageTwo),
            new("GET", "api.digitalocean.com", "/v2/droplets", "?page=1", 200, CloudFixtures.DropletsPageOne));
        var model = new CloudImportModel(store, http);
        Assert.True(model.Add(new CloudAccountForm { Provider = CloudProvider.DigitalOcean, Name = "Lab", Token = CloudFixtures.DoToken }));
        Assert.DoesNotContain(CloudFixtures.DoToken, File.ReadAllText(path)); // the token is only in the secret store
        await model.Load(f.Vault);
        Assert.Equal(2, model.ChosenCount);
        model.ImportChosen(f.Vault);
        Assert.Equal("Imported 2 hosts, 3 groups and 1 identity.", model.Status);
        var api = f.Vault.Hosts.Single(h => h.Label == "api-1");
        Assert.Equal("198.51.100.21", api.Address);
        Assert.Equal(["do"], api.Tags);
        Assert.Equal(["Lab", "ams3"], f.Vault.GroupPath(api.GroupId).Select(g => g.Name));
        Assert.Equal(0, model.ChosenCount);

        // Private addresses: imported hosts follow.
        model.SetUsePrivateAddress(true, f.Vault);
        Assert.Equal("10.110.0.2", f.Vault.Host(api.Id)!.Address);
        Assert.Equal("Updated 1 address.", model.Status);

        // A new store on the same file finds the account and its credentials.
        var again = new CloudAccountStore(path, secrets);
        Assert.IsType<CloudCredentials.DigitalOcean>(again.Credentials(again.Accounts.Single()));
        model.Remove(model.SelectedId!);
        Assert.Empty(secrets.Items);
        Assert.Equal(2, f.Vault.Hosts.Count); // imported hosts stay
    }
}
