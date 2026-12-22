using System.Buffers.Binary;
using System.Net;
using System.Net.Quic;
using System.Net.Sockets;
using System.Text;
using BD.WTTS.Models;
using Moq;

namespace BD.WTTS.UnitTest;

public sealed class AcceleratorProxyHandshakeTest
{
    [TestCase("one.example.test", true)]
    [TestCase("ONE.EXAMPLE.TEST", true)]
    [TestCase("two.one.example.test", false)]
    [TestCase("example.test", false)]
    public void CustomSniChecksTheOriginalHostAgainstCertificateNames(string host, bool accepted)
    {
        using var key = ECDsa.Create();
        var csr = new CertificateRequest("CN=irrelevant.test", key, HashAlgorithmName.SHA256);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("*.example.test");
        csr.CertificateExtensions.Add(san.Build());
        using var cert = csr.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(10));
        using var handler = new ReverseProxyHttpClientHandler(new DomainConfig { TlsIgnoreNameMismatch = false },
            new Mock<IDomainResolver>().Object, HttpNoProxy.Instance);
        const System.Net.Security.SslPolicyErrors mismatch = System.Net.Security.SslPolicyErrors.RemoteCertificateNameMismatch;
        Assert.That(handler.ValidateServerCertificate(host, cert, mismatch), Is.EqualTo(accepted));
        Assert.That(handler.ValidateServerCertificate(host, cert, mismatch | System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors), Is.False);
    }

    [TestCase(1)]
    [TestCase(3)]
    [TestCase(4)]
    public async Task Socks5FragmentedReplyWithEachAddressTypeLeavesTunnelClean(byte addressType)
    {
        await RunProxyAsync("socks5", "http://example.test/", async (stream, token) =>
        {
            var hello = new byte[3];
            await stream.ReadExactlyAsync(hello, token);
            await stream.WriteAsync(new byte[] { 5 }, token);
            await Task.Delay(30, token);
            await stream.WriteAsync(new byte[] { 0 }, token);
            var header = new byte[4];
            await stream.ReadExactlyAsync(header, token);
            var addressLength = header[3] switch
            {
                1 => 4,
                4 => 16,
                3 => await ReadByteAsync(stream, token),
                _ => throw new InvalidDataException(),
            };
            await stream.ReadExactlyAsync(new byte[addressLength + 2], token);
            var boundAddress = addressType switch
            {
                1 => new byte[] { 127, 0, 0, 1 },
                4 => new byte[16],
                3 => new byte[] { 3, (byte)'d', (byte)'n', (byte)'s' },
                _ => throw new InvalidDataException(),
            };
            await stream.WriteAsync(new byte[] { 5, 0, 0, addressType }, token);
            await Task.Delay(30, token);
            await stream.WriteAsync(boundAddress, token);
            await stream.WriteAsync(new byte[] { 0, 80 }, token);
        });
    }

    [Test]
    public async Task Socks5FragmentedAuthenticationCanEstablishTunnel()
    {
        await RunProxyAsync("socks5", "http://example.test/", async (stream, token) =>
        {
            var hello = new byte[3];
            await stream.ReadExactlyAsync(hello, token);
            Assert.That(hello, Is.EqualTo(new byte[] { 5, 1, 2 }));
            await stream.WriteAsync(new byte[] { 5 }, token);
            await Task.Delay(30, token);
            await stream.WriteAsync(new byte[] { 2 }, token);
            var version = await ReadByteAsync(stream, token);
            var userLength = await ReadByteAsync(stream, token);
            var user = new byte[userLength];
            await stream.ReadExactlyAsync(user, token);
            var passwordLength = await ReadByteAsync(stream, token);
            var password = new byte[passwordLength];
            await stream.ReadExactlyAsync(password, token);
            Assert.That(version, Is.EqualTo(1));
            Assert.That(Encoding.ASCII.GetString(user), Is.EqualTo("user"));
            Assert.That(Encoding.ASCII.GetString(password), Is.EqualTo("secret"));
            await stream.WriteAsync(new byte[] { 1 }, token);
            await Task.Delay(30, token);
            await stream.WriteAsync(new byte[] { 0 }, token);
            var header = new byte[4];
            await stream.ReadExactlyAsync(header, token);
            var addressLength = header[3] == 3 ? await ReadByteAsync(stream, token) : 4;
            await stream.ReadExactlyAsync(new byte[addressLength + 2], token);
            await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 127, 0, 0, 1, 0, 80 }, token);
        }, credentials: new NetworkCredential("user", "secret"));
    }

    [Test]
    public async Task Socks4FragmentedReplyLeavesTunnelClean()
    {
        await RunProxyAsync("socks4", "http://192.0.2.12/", async (stream, token) =>
        {
            await stream.ReadExactlyAsync(new byte[9], token);
            await stream.WriteAsync(new byte[] { 0, 0x5a }, token);
            await Task.Delay(30, token);
            await stream.WriteAsync(new byte[6], token);
        });
    }

    [Test]
    public async Task HttpConnectFragmentedHeadersLeaveTunnelClean()
    {
        await RunProxyAsync("http", "http://example.test:18400/", async (stream, token) =>
        {
            await ReadHeadersAsync(stream, token);
            await stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n"u8.ToArray(), token);
            await Task.Delay(30, token);
            await stream.WriteAsync("Proxy-Agent: test\r\n\r\n"u8.ToArray(), token);
        }, "example.test:18400");
    }

    [Test]
    public async Task HttpConnectPreservesDataCoalescedAfterResponseHeaders()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var proxyPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var socket = await listener.AcceptTcpClientAsync(cancel.Token);
            using var stream = socket.GetStream();
            await ReadHeadersAsync(stream, cancel.Token);
            await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n" +
                "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK"), cancel.Token);
            await ReadHeadersAsync(stream, cancel.Token);
        }, cancel.Token);
        var proxy = new WebProxy($"http://127.0.0.1:{proxyPort}");
        using var client = new HttpClient(new ReverseProxyHttpClientHandler(
            new DomainConfig(), new Mock<IDomainResolver>().Object, proxy));

        var result = await client.GetStringAsync("http://example.test/", cancel.Token);

        Assert.That(result, Is.EqualTo("OK"));
        await server;
    }

    [Test]
    public async Task HttpOnPort443StaysPlaintextInsideConnectTunnel()
    {
        await RunProxyAsync("http", "http://example.test:443/", async (stream, token) =>
        {
            var connect = await ReadHeadersAsync(stream, token);
            Assert.That(connect, Does.StartWith("CONNECT example.test:443 HTTP/1.1\r\n"));
            await stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), token);
        }, "example.test:443");
    }

    [TestCase("http")]
    [TestCase("socks4")]
    [TestCase("socks5")]
    public async Task StrictHttp3CannotBypassATcpProxy(string scheme)
    {
        using var proxy = new TcpListener(IPAddress.Loopback, 0);
        proxy.Start();
        var webProxy = new WebProxy($"{scheme}://{proxy.LocalEndpoint}");
        using var client = new HttpMessageInvoker(new ReverseProxyHttpClientHandler(
            new DomainConfig { TlsSni = true }, new Mock<IDomainResolver>().Object, webProxy));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://{proxy.LocalEndpoint}/")
        {
            Version = HttpVersion.Version30,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
        };
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var error = await Assert.ThrowsAsync<HttpRequestException>(async () => await client.SendAsync(request, cancel.Token));
        Assert.That(error!.HttpRequestError, Is.EqualTo(HttpRequestError.VersionNegotiationError));
        Assert.That(proxy.Pending(), Is.False);
    }

    [TestCase(null, true)]
    [TestCase("h3=\":443\"; ma=60", true)]
    [TestCase("h3=\":443\"; ma=3600, h3-29=\":443\"", true)]
    [TestCase("h3=\":8443\"", false)]
    [TestCase("h3=\"other.test:443\"", false)]
    [TestCase("h3=\":443\", h3=\"other.test:443\"", false)]
    [TestCase("clear", false)]
    public void Http3ReusesOnlyTheConfiguredEndpoint(string? advertisement, bool expected)
    {
        using var response = new HttpResponseMessage();
        if (advertisement != null)
            response.Headers.TryAddWithoutValidation("Alt-Svc", advertisement);
        Assert.That(ReverseProxyHttpClientHandler.CanReuseHttp3Route(response, 443), Is.EqualTo(expected));
    }

    [Test]
    public async Task ServerRejectingQuicAlpnCanStillServeHttp2()
    {
        if (!QuicListener.IsSupported || !QuicConnection.IsSupported)
            Assert.Ignore("QUIC is unavailable.");

        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        var endpoint = (IPEndPoint)tcp.LocalEndpoint;
        await using var udp = await QuicListener.ListenAsync(new QuicListenerOptions
        {
            ListenEndPoint = endpoint,
            ApplicationProtocols = [new SslApplicationProtocol("non-http")],
            ConnectionOptionsCallback = (_, _, _) => throw new InvalidOperationException("ALPN mismatch expected."),
        });
        using var client = new HttpMessageInvoker(new ReverseProxyHttpClientHandler(
            new DomainConfig { TlsSni = true, IPAddress = IPAddress.Loopback },
            new Mock<IDomainResolver>().Object, HttpNoProxy.Instance));
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://target.test:{endpoint.Port}/")
        {
            Version = HttpVersion.Version30,
            VersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
        };
        var send = client.SendAsync(request, cancel.Token);
        try
        {
            var accept = tcp.AcceptTcpClientAsync(cancel.Token).AsTask();
            if (await Task.WhenAny(accept, send) == send)
                await send;
            using var connection = await accept;
            var protocols = await ReadClientHelloAlpnAsync(connection.GetStream(), cancel.Token);
            Assert.That(protocols, Is.EqualTo(new[] { "h2", "http/1.1" }));
        }
        finally
        {
            await cancel.CancelAsync();
            await ObserveHandshakeAsync(send);
        }
    }

    [Test]
    public async Task RejectedQuicCertificateDoesNotTriggerTcpRetry()
    {
        if (!QuicListener.IsSupported || !QuicConnection.IsSupported)
            Assert.Ignore("QUIC is unavailable.");

        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        var endpoint = (IPEndPoint)tcp.LocalEndpoint;
        using var key = RSA.Create(2048);
        var csr = new CertificateRequest("CN=untrusted.test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var leaf = csr.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(10));
        using var certificate = X509CertificateLoader.LoadPkcs12(leaf.Export(X509ContentType.Pfx), null);
        await using var udp = await QuicListener.ListenAsync(new QuicListenerOptions
        {
            ListenEndPoint = endpoint,
            ApplicationProtocols = [SslApplicationProtocol.Http3],
            ConnectionOptionsCallback = (_, _, _) => ValueTask.FromResult(new QuicServerConnectionOptions
            {
                DefaultCloseErrorCode = 0,
                DefaultStreamErrorCode = 0,
                ServerAuthenticationOptions = new SslServerAuthenticationOptions
                {
                    ServerCertificate = certificate,
                    ApplicationProtocols = [SslApplicationProtocol.Http3],
                },
            }),
        });
        using var client = new HttpMessageInvoker(new ReverseProxyHttpClientHandler(
            new DomainConfig { TlsSni = true, IPAddress = IPAddress.Loopback },
            new Mock<IDomainResolver>().Object, HttpNoProxy.Instance));
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://target.test:{endpoint.Port}/")
        {
            Version = HttpVersion.Version30,
            VersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
        };
        var error = await Assert.ThrowsAsync<HttpRequestException>(async () => await client.SendAsync(request, cancel.Token));
        Assert.That(error!.HttpRequestError, Is.EqualTo(HttpRequestError.SecureConnectionError));
        Assert.That(tcp.Pending(), Is.False);
    }

    [Test]
    public async Task UnresponsiveQuicFallsBackToTcpWithoutWaitingForNativeShutdown()
    {
        if (!QuicConnection.IsSupported)
            Assert.Ignore("QUIC is unavailable.");

        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        var endpoint = (IPEndPoint)tcp.LocalEndpoint;
        using var udp = new UdpClient(endpoint);
        var resolver = new Mock<IDomainResolver>();
        var target = new DnsEndPoint("target.test", endpoint.Port);
        resolver.Setup(x => x.ResolveAsync(target, It.IsAny<CancellationToken>()))
            .Returns(new[] { IPAddress.Loopback }.ToAsyncEnumerable());
        using var client = new HttpMessageInvoker(new ReverseProxyHttpClientHandler(
            new DomainConfig { TlsSni = true }, resolver.Object, HttpNoProxy.Instance));
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://target.test:{endpoint.Port}/")
        {
            Version = HttpVersion.Version30,
            VersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
        };

        var send = client.SendAsync(request, cancel.Token);
        try
        {
            _ = await udp.ReceiveAsync(cancel.Token);
            using var connection = await tcp.AcceptTcpClientAsync(cancel.Token);
            var protocols = await ReadClientHelloAlpnAsync(connection.GetStream(), cancel.Token);
            resolver.Verify(x => x.ResolveAsync(target, It.IsAny<CancellationToken>()), Times.Once);
            Assert.That(protocols, Is.EqualTo(new[] { "h2", "http/1.1" }));
        }
        finally
        {
            await cancel.CancelAsync();
            await ObserveHandshakeAsync(send);
        }
    }

    [Test]
    public async Task Http3UsesAcceleratorDnsAndPreservesAuthority()
    {
        if (!QuicConnection.IsSupported)
            Assert.Ignore("QUIC is unavailable.");

        using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
        var resolver = new Mock<IDomainResolver>();
        resolver.Setup(x => x.ResolveAsync(new DnsEndPoint("localhost", port), It.IsAny<CancellationToken>()))
            .Returns(new[] { IPAddress.Loopback }.ToAsyncEnumerable());
        using var client = new HttpMessageInvoker(new ReverseProxyHttpClientHandler(
            new DomainConfig { TlsSni = true }, resolver.Object, HttpNoProxy.Instance));
        var uri = new Uri($"https://localhost:{port}/path%2Ffile?q=a%2Bb");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri)
        {
            Version = HttpVersion.Version30,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
        };
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var send = client.SendAsync(request, cancel.Token);
        try
        {
            _ = await udp.ReceiveAsync(cancel.Token);
            resolver.Verify(x => x.ResolveAsync(new DnsEndPoint("localhost", port), It.IsAny<CancellationToken>()), Times.Once);
            Assert.That(request.Headers.Host, Is.EqualTo($"localhost:{port}"));
        }
        finally
        {
            await cancel.CancelAsync();
            await Assert.ThatAsync(async () => await send, Throws.InstanceOf<OperationCanceledException>());
        }
        Assert.That(request.RequestUri, Is.EqualTo(uri));
    }

    [TestCase(true, 3, HttpVersionPolicy.RequestVersionOrLower, "h2,http/1.1")]
    [TestCase(false, 3, HttpVersionPolicy.RequestVersionOrLower, "h2,http/1.1")]
    [TestCase(false, 2, HttpVersionPolicy.RequestVersionOrLower, "h2,http/1.1")]
    [TestCase(true, 2, HttpVersionPolicy.RequestVersionOrLower, "h2,http/1.1")]
    [TestCase(false, 2, HttpVersionPolicy.RequestVersionExact, "h2")]
    [TestCase(true, 2, HttpVersionPolicy.RequestVersionOrHigher, "h2")]
    [TestCase(true, 1, HttpVersionPolicy.RequestVersionOrHigher, "h2,http/1.1")]
    [TestCase(true, 1, HttpVersionPolicy.RequestVersionExact, "")]
    [TestCase(false, 1, HttpVersionPolicy.RequestVersionExact, "")]
    [TestCase(false, 1, HttpVersionPolicy.RequestVersionOrHigher, "h2,http/1.1")]
    public async Task UpstreamTlsOffersAlpnForRequestedHttpVersion(
        bool throughProxy, int majorVersion, HttpVersionPolicy versionPolicy, string expectedProtocols)
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        IWebProxy proxy = throughProxy ? new WebProxy($"http://127.0.0.1:{port}") : HttpNoProxy.Instance;
        var handler = new ReverseProxyHttpClientHandler(new DomainConfig(), new Mock<IDomainResolver>().Object, proxy);
        using var client = new HttpMessageInvoker(handler);
        using var request = new HttpRequestMessage(HttpMethod.Get, throughProxy ? "https://example.test/" : $"https://127.0.0.1:{port}/")
        {
            Version = majorVersion == 1 ? HttpVersion.Version11 : new Version(majorVersion, 0),
            VersionPolicy = versionPolicy,
        };

        var send = client.SendAsync(request, cancel.Token);
        try
        {
            using var connection = await listener.AcceptTcpClientAsync(cancel.Token);
            using var stream = connection.GetStream();
            if (throughProxy)
            {
                await ReadHeadersAsync(stream, cancel.Token);
                await stream.WriteAsync("HTTP/1.1 200 Connection Established\r\n\r\n"u8.ToArray(), cancel.Token);
            }

            Assert.That(string.Join(',', await ReadClientHelloAlpnAsync(stream, cancel.Token)), Is.EqualTo(expectedProtocols));
        }
        finally
        {
            await cancel.CancelAsync();
            await ObserveHandshakeAsync(send);
        }
    }

    static async Task ObserveHandshakeAsync(Task<HttpResponseMessage> send)
    {
        try
        {
            using var response = await send;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            // The test server closes the connection after inspecting the ClientHello.
        }
    }

    static async Task<IReadOnlyList<string>> ReadClientHelloAlpnAsync(Stream stream, CancellationToken token)
    {
        var recordHeader = new byte[5];
        await stream.ReadExactlyAsync(recordHeader, token);
        Assert.That(recordHeader[0], Is.EqualTo(0x16), "TLS handshake record");
        var hello = new byte[BinaryPrimitives.ReadUInt16BigEndian(recordHeader.AsSpan(3))];
        await stream.ReadExactlyAsync(hello, token);
        Assert.That(hello[0], Is.EqualTo(1), "ClientHello");

        // Skip the handshake header, legacy version, random, session ID, cipher suites and compression.
        var offset = 4 + 2 + 32;
        offset += 1 + hello[offset];
        offset += 2 + BinaryPrimitives.ReadUInt16BigEndian(hello.AsSpan(offset));
        offset += 1 + hello[offset];
        if (offset == hello.Length)
            return [];

        var extensionsEnd = offset + 2 + BinaryPrimitives.ReadUInt16BigEndian(hello.AsSpan(offset));
        offset += 2;
        while (offset < extensionsEnd)
        {
            var type = BinaryPrimitives.ReadUInt16BigEndian(hello.AsSpan(offset));
            var length = BinaryPrimitives.ReadUInt16BigEndian(hello.AsSpan(offset + 2));
            offset += 4;
            if (type == 16)
            {
                var protocols = new List<string>();
                var namesEnd = offset + length;
                offset += 2; // ProtocolNameList length
                while (offset < namesEnd)
                {
                    var nameLength = hello[offset++];
                    protocols.Add(Encoding.ASCII.GetString(hello, offset, nameLength));
                    offset += nameLength;
                }
                return protocols;
            }
            offset += length;
        }
        return [];
    }

    static async Task RunProxyAsync(string scheme, string destination, Func<NetworkStream, CancellationToken, Task> handshake, string? expectedHost = null, NetworkCredential? credentials = null)
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        string? forwardedHeaders = null;
        var server = ServeAsync();
        var proxy = new WebProxy($"{scheme}://127.0.0.1:{port}") { Credentials = credentials };
        var handler = new ReverseProxyHttpClientHandler(new DomainConfig(), new Mock<IDomainResolver>().Object, proxy);
        using var client = new HttpClient(handler);
        try
        {
            var result = await client.GetStringAsync(destination, cancel.Token);
            Assert.That(result, Is.EqualTo("OK"));
            await server;
            if (expectedHost != null)
                Assert.That(forwardedHeaders, Does.Contain($"Host: {expectedHost}\r\n"));
        }
        finally
        {
            await cancel.CancelAsync();
        }

        async Task ServeAsync()
        {
            using var socket = await listener.AcceptTcpClientAsync(cancel.Token);
            using var stream = socket.GetStream();
            await handshake(stream, cancel.Token);
            forwardedHeaders = await ReadHeadersAsync(stream, cancel.Token);
            await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK"u8.ToArray(), cancel.Token);
        }
    }

    static async Task<int> ReadByteAsync(NetworkStream stream, CancellationToken token)
    {
        var data = new byte[1];
        await stream.ReadExactlyAsync(data, token);
        return data[0];
    }

    static async Task<string> ReadHeadersAsync(NetworkStream stream, CancellationToken token)
    {
        var recent = 0;
        using var bytes = new MemoryStream();
        for (var i = 0; i < 8192; i++)
        {
            var value = await ReadByteAsync(stream, token);
            bytes.WriteByte((byte)value);
            recent = (recent << 8) | value;
            if (recent == 0x0d0a0d0a)
                return Encoding.ASCII.GetString(bytes.ToArray());
        }
        throw new InvalidDataException("HTTP headers are too long.");
    }
}
