using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using OpenSource.UPnP;

public class DiscoveryTimerTests
{
    [Test]
    public void ExpiresWithoutFurtherTraffic()
    {
        var clock = new LifeTimeMonitor();
        using var fired = new ManualResetEventSlim();
        LifeTimeMonitor.LifeTimeHandler handler = (_, key) => { if (Equals(key, "a")) fired.Set(); };
        clock.OnExpired += handler;
        clock.Add("a", 0.1);
        Assert.That(fired.Wait(2000), Is.True);
        GC.KeepAlive(handler);
        GC.KeepAlive(clock);
    }

    [Test]
    public void RenewalRemovalAndClearRescheduleTheNextDeadline()
    {
        var clock = new LifeTimeMonitor();
        var seen = new ConcurrentQueue<object>();
        using var done = new ManualResetEventSlim();
        LifeTimeMonitor.LifeTimeHandler handler = (sender, key) =>
        {
            seen.Enqueue(key);
            if (Equals(key, "first")) sender.Add("last", 0.05);
            if (Equals(key, "last")) done.Set();
        };
        clock.OnExpired += handler;
        clock.Add("cleared", 0.15);
        clock.Clear();
        clock.Add("removed", 0.15);
        clock.Add("renewed", 0.2);
        Assert.That(clock.Remove("removed"), Is.True);
        Assert.That(clock.Remove("removed"), Is.False);
        clock.Add("renewed", 30);
        clock.Add("first", 0.35);
        Assert.That(done.Wait(3000), Is.True);
        clock.Clear();
        Assert.That(seen.ToArray(), Is.EqualTo(new[] { "first", "last" }));
        GC.KeepAlive(handler);
    }

    [Test]
    public void ConcurrentUpdatesKeepOneDeadlinePerKey()
    {
        var clock = new LifeTimeMonitor();
        var seen = new ConcurrentQueue<object>();
        LifeTimeMonitor.LifeTimeHandler handler = (_, key) => seen.Enqueue(key);
        clock.OnExpired += handler;
        Parallel.For(0, 1000, i =>
        {
            clock.Add(i % 16, 10);
            if (i % 3 == 0) clock.Remove(i % 16);
        });
        for (int i = 0; i < 16; i++) clock.Add(i, 0.1);
        clock.Add("end", 0.4);
        Assert.That(SpinWait.SpinUntil(() => seen.Contains("end"), 3000), Is.True);
        Assert.That(seen.Count, Is.EqualTo(17));
        GC.KeepAlive(handler);
        GC.KeepAlive(clock);
    }

    [Test]
    public void CallbackCanCancelAnotherDeadlineAndRearmItself()
    {
        var clock = new LifeTimeMonitor();
        var seen = new ConcurrentQueue<object>();
        using var done = new ManualResetEventSlim();
        LifeTimeMonitor.LifeTimeHandler handler = (sender, key) =>
        {
            seen.Enqueue(key);
            if (seen.Count == 1)
            {
                sender.Remove("cancel");
                sender.Add(key, 0.3);
            }
            else done.Set();
        };
        clock.OnExpired += handler;
        clock.Add("cancel", 0.2);
        clock.Add("repeat", 0.05);
        Assert.That(done.Wait(3000), Is.True);
        Assert.That(seen.ToArray(), Is.EqualTo(new[] { "repeat", "repeat" }));
        GC.KeepAlive(handler);
        GC.KeepAlive(clock);
    }

    [Test]
    public void OneSearchIsEnough()
    {
        var server = new SSDP(900, openSockets: false);
        try
        {
            var endpoint = new IPEndPoint(IPAddress.Loopback, 1900);
            using var replied = new ManualResetEventSlim();
            server.OnSearch += (st, source, local) =>
            {
                if (st == "upnp:rootdevice" && source == endpoint && local == endpoint) replied.Set();
            };
            var packet = new HTTPMessage { Directive = "M-SEARCH", DirectiveObj = "*" };
            packet.AddTag("MAN", "\"ssdp:discover\"");
            packet.AddTag("MX", "1");
            packet.AddTag("ST", "upnp:rootdevice");
            server.ProcessPacket(packet, endpoint, endpoint);
            Assert.That(replied.Wait(2000), Is.True);
        }
        finally { server.Dispose(); }
    }

    [Test]
    public void RefreshRepeatsUntilStoppedAndCanRestart()
    {
        var server = new SSDP(5, openSockets: false);
        using var refreshed = new AutoResetEvent(false);
        server.OnRefresh += () => refreshed.Set();
        try
        {
            server.StartAdvertising();
            Assert.That(refreshed.WaitOne(4000), Is.True);
            Assert.That(refreshed.WaitOne(4000), Is.True);
            server.StopAdvertising();
            Assert.That(refreshed.WaitOne(2800), Is.False);
            server.StartAdvertising();
            Assert.That(refreshed.WaitOne(4000), Is.True);
        }
        finally { server.Dispose(); }
        Assert.That(refreshed.WaitOne(2800), Is.False);
    }
}
