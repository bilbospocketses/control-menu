using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using ControlMenu.Modules.Cameras.Network;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.Protected;

namespace ControlMenu.Tests.Modules.Cameras.Network;

public class OnvifClientTests
{
    private static OnvifClient CreateClient(HttpResponseMessage response, out List<HttpRequestMessage> sentRequests)
    {
        var captured = new List<HttpRequestMessage>();
        var handler = new Mock<HttpMessageHandler>();
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .Returns(async (HttpRequestMessage req, CancellationToken _) =>
            {
                if (req.Content is not null) await req.Content.LoadIntoBufferAsync();
                captured.Add(req);
                return response;
            });
        sentRequests = captured;
        var http = new HttpClient(handler.Object);
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(http);
        return new OnvifClient(factory.Object, NullLogger<OnvifClient>.Instance);
    }

    [Fact]
    public async Task GetDeviceInformationAsync_PostsSoapEnvelope_WithUsernameTokenDigest()
    {
        var soapResponse = """
            <?xml version="1.0" encoding="UTF-8"?>
            <soap:Envelope xmlns:soap="http://www.w3.org/2003/05/soap-envelope"
                           xmlns:tds="http://www.onvif.org/ver10/device/wsdl">
              <soap:Body>
                <tds:GetDeviceInformationResponse>
                  <tds:Manufacturer>Hikvision</tds:Manufacturer>
                  <tds:Model>DS-2CD2143G0-I</tds:Model>
                  <tds:FirmwareVersion>V5.6.5</tds:FirmwareVersion>
                  <tds:SerialNumber>ABC123</tds:SerialNumber>
                  <tds:HardwareId>88</tds:HardwareId>
                </tds:GetDeviceInformationResponse>
              </soap:Body>
            </soap:Envelope>
            """;
        var resp = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(soapResponse, Encoding.UTF8, "application/soap+xml")
        };
        var sut = CreateClient(resp, out var requests);

        var info = await sut.GetDeviceInformationAsync("http://192.168.1.50/onvif/device_service", "admin", "secret", default);

        Assert.Equal("Hikvision", info.Manufacturer);
        Assert.Equal("DS-2CD2143G0-I", info.Model);
        Assert.Single(requests);
        var body = await requests[0].Content!.ReadAsStringAsync();
        Assert.True(body.Contains("<tds:GetDeviceInformation/>") || body.Contains("<tds:GetDeviceInformation />"),
            $"Expected GetDeviceInformation element in body: {body[..Math.Min(200, body.Length)]}...");
        Assert.Contains("<wsse:UsernameToken>", body);
        Assert.Contains("<wsse:Username>admin</wsse:Username>", body);
        Assert.Contains("<wsse:Password Type=", body);
    }

    /// <summary>A Finnish time has dots, a Thai year is 2569, and a Saudi one can be 1448: a camera refuses each of them.</summary>
    [Theory]
    [InlineData("en-US")]
    [InlineData("fi-FI")]
    [InlineData("th-TH")]
    [InlineData("ar-SA")]
    public async Task TheLogin_HasTheSameTime_InEveryLanguage(string language)
    {
        var resp = new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("") };
        var sut = CreateClient(resp, out var requests);
        var before = DateTimeOffset.UtcNow.AddSeconds(-1); // the text has no fractions
        var own = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(language);
            await Record.ExceptionAsync(() => sut.GetDeviceInformationAsync("http://192.168.1.50/onvif/device_service", "admin", "secret", default));
        }
        finally
        {
            CultureInfo.CurrentCulture = own;
        }

        var token = XDocument.Parse(await Assert.Single(requests).Content!.ReadAsStringAsync()).Descendants().Single(e => e.Name.LocalName == "UsernameToken");
        string Text(string name) => token.Elements().Single(e => e.Name.LocalName == name).Value;
        var created = Text("Created");
        Assert.Matches(@"\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z\z", created);
        Assert.InRange(DateTimeOffset.Parse(created, CultureInfo.InvariantCulture), before, DateTimeOffset.UtcNow);
        byte[] signed = [.. Convert.FromBase64String(Text("Nonce")), .. Encoding.UTF8.GetBytes(created + "secret")];
        Assert.Equal(Convert.ToBase64String(SHA1.HashData(signed)), Text("Password"));
    }

    [Fact]
    public async Task GetStreamUriAsync_ParsesUriFromResponse()
    {
        var soap = """
            <soap:Envelope xmlns:soap="http://www.w3.org/2003/05/soap-envelope"
                           xmlns:trt="http://www.onvif.org/ver10/media/wsdl">
              <soap:Body>
                <trt:GetStreamUriResponse>
                  <trt:MediaUri>
                    <tt:Uri xmlns:tt="http://www.onvif.org/ver10/schema">rtsp://192.168.1.50:554/Streaming/Channels/101</tt:Uri>
                  </trt:MediaUri>
                </trt:GetStreamUriResponse>
              </soap:Body>
            </soap:Envelope>
            """;
        var resp = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(soap) };
        var sut = CreateClient(resp, out _);

        var uri = await sut.GetStreamUriAsync("http://192.168.1.50/onvif/device_service", "profile_1", "admin", "secret", default);

        Assert.Equal("rtsp://192.168.1.50:554/Streaming/Channels/101", uri);
    }

    private static HttpResponseMessage StreamUriResponse(string uri) => new(HttpStatusCode.OK)
    {
        Content = new StringContent($"""
            <soap:Envelope xmlns:soap="http://www.w3.org/2003/05/soap-envelope"
                           xmlns:tt="http://www.onvif.org/ver10/schema">
              <soap:Body><tt:Uri>{uri}</tt:Uri></soap:Body>
            </soap:Envelope>
            """)
    };

    [Theory]
    [InlineData("rtsp://203.0.113.9:554/Streaming/Channels/101", "rtsp://192.168.1.50:554/Streaming/Channels/101")]
    [InlineData("rtsp://203.0.113.9/live?channel=1&amp;subtype=0", "rtsp://192.168.1.50/live?channel=1&subtype=0")]
    [InlineData("rtsps://camera.example:322/live%20one", "rtsps://192.168.1.50:322/live%20one")]
    public async Task GetStreamUriAsync_ReplacesAForeignHost_WithTheDevicesOwn(string offered, string expected)
    {
        // The device names this address, and the camera login is later sent to it.
        var sut = CreateClient(StreamUriResponse(offered), out _);

        var uri = await sut.GetStreamUriAsync("http://192.168.1.50/onvif/device_service", "p", "admin", "secret", default);

        Assert.Equal(expected, uri);
    }

    [Theory]
    [InlineData("http://192.168.1.50/video.mjpg", "'http'")]
    [InlineData("exec://192.168.1.50/cmd", "'exec'")]
    [InlineData("not a url", "not valid")]
    public async Task GetStreamUriAsync_Refuses_AnAddressThatIsNotRtsp(string offered, string named)
    {
        var sut = CreateClient(StreamUriResponse(offered), out _);

        var ex = await Assert.ThrowsAsync<OnvifSoapFaultException>(() =>
            sut.GetStreamUriAsync("http://192.168.1.50/onvif/device_service", "p", "admin", "secret", default));

        Assert.Contains(named, ex.Message);
    }

    [Fact]
    public async Task SoapFault_AuthFailed_ThrowsOnvifAuthenticationException()
    {
        var fault = """
            <soap:Envelope xmlns:soap="http://www.w3.org/2003/05/soap-envelope">
              <soap:Body>
                <soap:Fault>
                  <soap:Code><soap:Value>soap:Sender</soap:Value>
                    <soap:Subcode><soap:Value xmlns:wsse="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd">wsse:FailedAuthentication</soap:Value></soap:Subcode>
                  </soap:Code>
                  <soap:Reason><soap:Text>Auth failed</soap:Text></soap:Reason>
                </soap:Fault>
              </soap:Body>
            </soap:Envelope>
            """;
        var resp = new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent(fault) };
        var sut = CreateClient(resp, out _);

        await Assert.ThrowsAsync<OnvifAuthenticationException>(() =>
            sut.GetDeviceInformationAsync("http://192.168.1.50/onvif/device_service", "admin", "wrong", default));
    }

    [Fact]
    public async Task Http401_ThrowsOnvifAuthenticationException()
    {
        var resp = new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("") };
        var sut = CreateClient(resp, out _);

        await Assert.ThrowsAsync<OnvifAuthenticationException>(() =>
            sut.GetDeviceInformationAsync("http://192.168.1.50/onvif/device_service", "admin", "wrong", default));
    }
}
