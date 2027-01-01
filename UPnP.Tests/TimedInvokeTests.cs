using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using OpenSource.UPnP;

public class TimedInvokeTests
{
    [TestCase(200, 0)]
    [TestCase(500, 0)]
    [TestCase(200, 900)]
    public async Task Invoke(int status, int delay)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var service = UPnPService.FromSCPD("""
            <scpd xmlns="urn:schemas-upnp-org:service-1-0">
            <specVersion><major>1</major><minor>0</minor></specVersion>
            <actionList><action><name>Test</name><argumentList><argument>
            <name>Value</name><direction>out</direction><relatedStateVariable>Data</relatedStateVariable>
            </argument></argumentList></action></actionList>
            <serviceStateTable><stateVariable sendEvents="no"><name>Data</name><dataType>string</dataType></stateVariable></serviceStateTable>
            </scpd>
            """);
        service.ControlURL = "http://" + listener.LocalEndpoint + "/control";
        service.ServiceURN = "urn:schemas-upnp-org:service:Probe:1";
        var args = new[] { new UPnPArgument("Value", "initial") };
        var server = Task.Run(async () => {
            using var socket = await listener.AcceptTcpClientAsync();
            using var stream = socket.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII);
            int length = 0;
            bool soap = false;
            while (await reader.ReadLineAsync() is { Length: > 0 } line)
                if (line.Contains("Probe:1#Test")) soap = true;
                else if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    length = int.Parse(line.Split(':')[1]);
            Assert.That(soap, Is.True);
            Assert.That(length, Is.Positive);
            await reader.ReadBlockAsync(new char[length], 0, length);
            string body = status == 200
                ? "<u:TestResponse xmlns:u=\"urn:schemas-upnp-org:service:Probe:1\"><Value>ok</Value></u:TestResponse>"
                : "<s:Fault><detail><UPnPError xmlns=\"urn:schemas-upnp-org:control-1-0\"><errorCode>714</errorCode><errorDescription>Illegal MIME type</errorDescription></UPnPError></detail></s:Fault>";
            body = "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\"><s:Body>" + body + "</s:Body></s:Envelope>";
            await Task.Delay(delay);
            try {
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status} Test\r\nConnection: close\r\nContent-Length: {body.Length}\r\n\r\n{body}"));
            } catch (IOException) when (delay > 0) { }
        });
        if (delay > 0)
            Assert.Throws<TimeoutException>(() => service.InvokeSync("Test", args, 400));
        else if (status == 500)
            Assert.Throws<UPnPInvokeException>(() => service.InvokeSync("Test", args, 3000));
        else
            service.InvokeSync("Test", args, 3000);
        await server.WaitAsync(TimeSpan.FromSeconds(4));
        Assert.That(args[0].DataValue, Is.EqualTo(status == 200 && delay == 0 ? "ok" : "initial"));
    }
}
