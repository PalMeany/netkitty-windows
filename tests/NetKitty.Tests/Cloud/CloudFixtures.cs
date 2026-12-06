using System.Text;
using NetKitty.Core.Ffi;
using NetKitty.Logic.Cloud;
using NetKitty.Tests.Vault;
using Xunit;

namespace NetKitty.Tests.Cloud;

/// Recorded cloud answers (from the Mac's tests), so nothing reaches a cloud.
static class CloudFixtures
{
    public const string Sub = "00000000-1111-2222-3333-444444444444";
    public const string AwsSecret = "wJalrXUtnFEMI/K7MDENG+bPxRfiCYEXAMPLEKEY";
    public const string DoToken = "dop_v1_exampletoken0000";
    public const string AzureSecret = "azure~client~secret~example";

    public static readonly string Ec2PageOne = """
        <?xml version="1.0" encoding="UTF-8"?>
        <DescribeInstancesResponse xmlns="http://ec2.amazonaws.com/doc/2016-11-15/">
          <requestId>8f7724cf-496f-496e-8fe3-example</requestId>
          <reservationSet>
            <item>
              <reservationId>r-1234567890abcdef0</reservationId>
              <instancesSet>
                <item>
                  <instanceId>i-0aaa1111</instanceId>
                  <imageId>ami-ubuntu</imageId>
                  <instanceState><code>16</code><name>running</name></instanceState>
                  <privateIpAddress>10.0.1.10</privateIpAddress>
                  <ipAddress>203.0.113.10</ipAddress>
                  <keyName>deploy-key</keyName>
                  <platformDetails>Linux/UNIX</platformDetails>
                  <networkInterfaceSet><item><privateIpAddress>10.9.9.9</privateIpAddress></item></networkInterfaceSet>
                  <tagSet>
                    <item><key>env</key><value>prod</value></item>
                    <item><key>Name</key><value>web-1</value></item>
                  </tagSet>
                </item>
                <item>
                  <instanceId>i-0bbb2222</instanceId>
                  <imageId>ami-gone</imageId>
                  <instanceState><code>48</code><name>terminated</name></instanceState>
                </item>
              </instancesSet>
            </item>
          </reservationSet>
          <nextToken>page-two</nextToken>
        </DescribeInstancesResponse>

        """;

    public static readonly string Ec2PageTwo = """
        <DescribeInstancesResponse xmlns="http://ec2.amazonaws.com/doc/2016-11-15/">
          <reservationSet>
            <item>
              <instancesSet>
                <item>
                  <instanceId>i-0ccc3333</instanceId>
                  <imageId>ami-amzn</imageId>
                  <instanceState><code>80</code><name>stopped</name></instanceState>
                  <privateIpAddress>10.0.1.20</privateIpAddress>
                  <platformDetails>Linux/UNIX</platformDetails>
                </item>
                <item>
                  <instanceId>i-0ddd4444</instanceId>
                  <imageId>ami-win</imageId>
                  <instanceState><code>16</code><name>running</name></instanceState>
                  <ipAddress>203.0.113.40</ipAddress>
                  <privateIpAddress>10.0.1.40</privateIpAddress>
                  <platform>windows</platform>
                  <platformDetails>Windows</platformDetails>
                  <tagSet><item><key>Name</key><value>ad-1</value></item></tagSet>
                </item>
              </instancesSet>
            </item>
          </reservationSet>
        </DescribeInstancesResponse>

        """;

    public static readonly string Ec2Images = """
        <DescribeImagesResponse xmlns="http://ec2.amazonaws.com/doc/2016-11-15/">
          <imagesSet>
            <item><imageId>ami-ubuntu</imageId><name>ubuntu/images/hvm-ssd/ubuntu-jammy-22.04-amd64-server-20240101</name></item>
            <item><imageId>ami-amzn</imageId><name>al2023-ami-2023.4.20240401.1-kernel-6.1-x86_64</name></item>
            <item><imageId>ami-win</imageId><name>Windows_Server-2022-English-Full-Base</name></item>
          </imagesSet>
        </DescribeImagesResponse>

        """;

    public static readonly string Ec2Empty = """
        <DescribeInstancesResponse xmlns="http://ec2.amazonaws.com/doc/2016-11-15/"><reservationSet/></DescribeInstancesResponse>

        """;

    public static readonly string Ec2AuthFailure = """
        <?xml version="1.0" encoding="UTF-8"?>
        <Response><Errors><Error><Code>AuthFailure</Code><Message>AWS was not able to validate the provided access credentials</Message></Error></Errors><RequestID>example</RequestID></Response>

        """;

    public static readonly string DropletsPageOne = """
        {"droplets":[{"id":3164444,"name":"api-1","status":"active","region":{"slug":"ams3"},
          "image":{"distribution":"Ubuntu","name":"24.04 (LTS) x64"},
          "networks":{"v4":[{"ip_address":"10.110.0.2","type":"private"},{"ip_address":"198.51.100.21","type":"public"}]}}],
         "links":{"pages":{"next":"https://api.digitalocean.com/v2/droplets?page=2&per_page=200"}},"meta":{"total":2}}

        """;

    public static readonly string DropletsPageTwo = """
        {"droplets":[{"id":3164445,"name":"worker","status":"off","region":{"slug":"fra1"},
          "image":{"distribution":"Debian","name":"12 x64"},
          "networks":{"v4":[{"ip_address":"198.51.100.22","type":"public"}]}}],
         "links":{"pages":{"prev":"https://api.digitalocean.com/v2/droplets?page=1&per_page=200",
                           "next":"https://evil.example.net/v2/droplets?page=3"}},"meta":{"total":2}}

        """;

    public static readonly string AzureToken = """
        {"token_type":"Bearer","expires_in":3599,"access_token":"eyJ0eXAi.example.token"}
        """;

    public static readonly string AzureBadClient = """
        {"error":"invalid_client","error_description":"AADSTS7000215: Invalid client secret provided.\r\nTrace ID: 0000\r\nCorrelation ID: 1111","error_codes":[7000215]}

        """;

    public static readonly string AzureVMs = """
        {"value":[
          {"id":"/subscriptions/00000000-1111-2222-3333-444444444444/resourceGroups/RG/providers/Microsoft.Compute/virtualMachines/app-vm","name":"app-vm","location":"westeurope",
           "properties":{"osProfile":{"adminUsername":"azureuser"},
             "storageProfile":{"imageReference":{"publisher":"Canonical","offer":"ubuntu-24_04-lts","sku":"server"},"osDisk":{"osType":"Linux"}},
             "networkProfile":{"networkInterfaces":[{"id":"/subscriptions/00000000-1111-2222-3333-444444444444/resourceGroups/RG/providers/Microsoft.Network/networkInterfaces/app-nic","properties":{"primary":true}}]}}},
          {"id":"/subscriptions/00000000-1111-2222-3333-444444444444/resourceGroups/RG/providers/Microsoft.Compute/virtualMachines/win-vm","name":"win-vm","location":"northeurope",
           "properties":{"osProfile":{"adminUsername":"winadmin"},
             "storageProfile":{"osDisk":{"osType":"Windows"}},
             "networkProfile":{"networkInterfaces":[{"id":"/subscriptions/00000000-1111-2222-3333-444444444444/resourceGroups/rg/providers/Microsoft.Network/networkInterfaces/win-nic"}]}}}
        ],"nextLink":"https://evil.example.net/next"}

        """;

    public static readonly string AzureNICs = """
        {"value":[
          {"id":"/subscriptions/00000000-1111-2222-3333-444444444444/resourceGroups/RG/providers/Microsoft.Network/networkInterfaces/APP-NIC",
           "properties":{"ipConfigurations":[{"properties":{"privateIPAddress":"10.1.0.4",
             "publicIPAddress":{"id":"/subscriptions/00000000-1111-2222-3333-444444444444/resourceGroups/RG/providers/Microsoft.Network/publicIPAddresses/app-ip"}}}]}},
          {"id":"/subscriptions/00000000-1111-2222-3333-444444444444/resourceGroups/RG/providers/Microsoft.Network/networkInterfaces/win-nic",
           "properties":{"ipConfigurations":[{"properties":{"privateIPAddress":"10.1.0.5"}}]}}
        ]}

        """;

    public static readonly string AzureIPs = """
        {"value":[{"id":"/subscriptions/00000000-1111-2222-3333-444444444444/resourceGroups/RG/providers/Microsoft.Network/publicIPAddresses/app-ip",
                   "properties":{"ipAddress":"20.50.60.70"}}]}

        """;
}

/// Answers by host, path and a piece of the body or query; records every request.
sealed class StubHttp : ICloudHttp
{
    public sealed record Route(string Method, string Host, string Path, string Matching, int Status, string Body);
    public sealed record Seen(string Method, Uri Url, string Body, Dictionary<string, string> Headers);

    readonly List<Route> routes;
    public List<Seen> Requests { get; } = [];

    public StubHttp(params Route[] routes) => this.routes = routes.ToList();

    public async Task<HttpAnswer> Send(HttpRequestMessage request)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync();
        var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value));
        if (request.Content is not null) foreach (var h in request.Content.Headers) headers[h.Key] = string.Join(",", h.Value);
        Requests.Add(new Seen(request.Method.Method, request.RequestUri!, body, headers));
        var url = request.RequestUri!;
        var route = routes.FirstOrDefault(r => r.Method == request.Method.Method && r.Host == url.Host && r.Path == url.AbsolutePath
            && (body.Contains(r.Matching) || url.Query.Contains(r.Matching)))
            ?? throw CloudException.Network(url.Host, "no route in the stub");
        return new HttpAnswer(route.Status, Encoding.UTF8.GetBytes(route.Body));
    }

    public string Everything => string.Join("\n", Requests.Select(r => $"{r.Url} {r.Body} {string.Join(";", r.Headers.Select(h => h.Key + "=" + h.Value))}"));
}
