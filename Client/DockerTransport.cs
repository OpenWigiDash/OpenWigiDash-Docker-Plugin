using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;

namespace OpenWigiDash.DockerPlugin.Client;

/// <summary>
/// Monta o <see cref="HttpClient"/> que fala com o Engine de um contexto. A API é HTTP em qualquer transporte; muda só
/// como a conexão é aberta: named pipe (Docker Desktop), socket Unix, TCP com TLS, ou SSH. No SSH cada conexão é um
/// <c>ssh host docker system dial-stdio</c>, como o próprio docker faz (precisa da chave do SSH no PC, sem senha).
/// </summary>
public static class DockerTransport
{
    /// <summary>Endereço base usado nas requisições (o host do HTTP não importa para o Engine).</summary>
    public static readonly Uri LocalBase = new("http://docker/");

    public static HttpClient Create(DockerContext context, TimeSpan? timeout = null)
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionIdleTimeout = context.Kind == EndpointKind.Ssh ? TimeSpan.FromSeconds(30) : TimeSpan.FromMinutes(2),
            ConnectTimeout = TimeSpan.FromSeconds(context.Kind == EndpointKind.Ssh ? 15 : 5),
            AutomaticDecompression = DecompressionMethods.None,
            UseProxy = false,
        };
        var baseUri = LocalBase;
        switch (context.Kind)
        {
            case EndpointKind.Pipe:
                var pipe = PipeName(context.Host);
                handler.ConnectCallback = async (_, ct) =>
                {
                    var stream = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
                    try
                    {
                        await stream.ConnectAsync(3000, ct).ConfigureAwait(false);
                    }
                    catch (TimeoutException ex)
                    {
                        await stream.DisposeAsync().ConfigureAwait(false);
                        throw new HttpRequestException("O Docker não respondeu no pipe " + pipe, ex);
                    }
                    return stream;
                };
                break;
            case EndpointKind.Unix:
                var path = context.Host["unix://".Length..];
                handler.ConnectCallback = async (_, ct) =>
                {
                    var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    try
                    {
                        await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), ct).ConfigureAwait(false);
                    }
                    catch
                    {
                        socket.Dispose();
                        throw;
                    }
                    return new NetworkStream(socket, ownsSocket: true);
                };
                break;
            case EndpointKind.Ssh:
                var ssh = SshTarget.Parse(context.Host);
                handler.ConnectCallback = (_, ct) => ValueTask.FromResult<Stream>(SshStream.Open(ssh));
                break;
            default:
                var uri = new Uri(context.Host.Replace("tcp://", "http://", StringComparison.OrdinalIgnoreCase));
                var tls = context.TlsDir is not null || uri.Port == 2376;
                baseUri = new UriBuilder(tls ? "https" : "http", uri.Host, uri.Port < 0 ? (tls ? 2376 : 2375) : uri.Port).Uri;
                if (tls)
                    handler.SslOptions = TlsOptions(context);
                break;
        }
        return new HttpClient(handler) { BaseAddress = baseUri, Timeout = timeout ?? TimeSpan.FromSeconds(20) };
    }

    /// <summary>"npipe:////./pipe/docker_engine" → "docker_engine".</summary>
    public static string PipeName(string host)
    {
        var rest = host["npipe:".Length..].TrimStart('/');
        var at = rest.IndexOf("pipe/", StringComparison.OrdinalIgnoreCase);
        return at >= 0 ? rest[(at + 5)..] : rest;
    }

    private static SslClientAuthenticationOptions TlsOptions(DockerContext context)
    {
        var options = new SslClientAuthenticationOptions();
        if (context.TlsDir is { } dir)
        {
            var cert = Path.Combine(dir, "cert.pem");
            var key = Path.Combine(dir, "key.pem");
            if (File.Exists(cert) && File.Exists(key))
            {
                // O SChannel não usa a chave de um certificado só de memória: exporta e importa de novo.
                using var pem = X509Certificate2.CreateFromPemFile(cert, key);
                options.ClientCertificates = [X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pkcs12), null)];
            }
            var ca = Path.Combine(dir, "ca.pem");
            if (File.Exists(ca) && !context.SkipTlsVerify)
            {
                var authority = X509CertificateLoader.LoadCertificateFromFile(ca);
                options.RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                {
                    if (certificate is null)
                        return false;
                    if (errors == SslPolicyErrors.None)
                        return true;
                    using var chain = new X509Chain();
                    chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                    chain.ChainPolicy.CustomTrustStore.Add(authority);
                    chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                    // Só a cadeia; o nome do host fica com o certificado do docker, que costuma usar IP.
                    return chain.Build(X509CertificateLoader.LoadCertificate(certificate.GetRawCertData()))
                           && (errors & ~(SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch)) == 0;
                };
            }
        }
        if (context.SkipTlsVerify)
            options.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        return options;
    }
}

/// <summary>Destino de um contexto ssh://usuario@host:porta.</summary>
public sealed record SshTarget(string Host, string? User, int? Port)
{
    public static SshTarget Parse(string url)
    {
        var uri = new Uri(url);
        var user = string.IsNullOrEmpty(uri.UserInfo) ? null : Uri.UnescapeDataString(uri.UserInfo.Split(':')[0]);
        return new SshTarget(uri.Host, user, uri.IsDefaultPort || uri.Port <= 0 ? null : uri.Port);
    }

    /// <summary>
    /// Os argumentos do ssh: sem perguntar nada (BatchMode, a chave precisa estar no agente ou em ~/.ssh) e o
    /// <c>docker system dial-stdio</c> no host, que liga a entrada e a saída ao socket do Engine de lá.
    /// </summary>
    public IReadOnlyList<string> Arguments()
    {
        var args = new List<string> { "-o", "BatchMode=yes", "-o", "ConnectTimeout=10", "-o", "ServerAliveInterval=15", "-T" };
        if (User is not null)
            args.AddRange(["-l", User]);
        if (Port is { } port)
            args.AddRange(["-p", port.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        args.AddRange(["--", Host, "docker", "system", "dial-stdio"]);
        return args;
    }
}

/// <summary>A conexão por SSH como um <see cref="Stream"/>: escreve na entrada do processo e lê da saída.</summary>
internal sealed class SshStream : Stream
{
    private readonly Process _process;
    private readonly Stream _input;
    private readonly Stream _output;

    private SshStream(Process process)
    {
        _process = process;
        _input = process.StandardInput.BaseStream;
        _output = process.StandardOutput.BaseStream;
    }

    public static SshStream Open(SshTarget target)
    {
        var info = new ProcessStartInfo(SshExe())
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in target.Arguments())
            info.ArgumentList.Add(a);
        var process = Process.Start(info) ?? throw new HttpRequestException("Não deu para abrir o ssh");
        // O erro do ssh (chave recusada, host desconhecido) não pode travar o processo por buffer cheio.
        _ = process.StandardError.ReadToEndAsync();
        return new SshStream(process);
    }

    /// <summary>O OpenSSH que vem com o Windows 10/11, ou o ssh do PATH.</summary>
    private static string SshExe()
    {
        if (OperatingSystem.IsWindows())
        {
            var system = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "OpenSSH", "ssh.exe");
            if (File.Exists(system))
                return system;
        }
        return "ssh";
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush() => _input.Flush();
    public override Task FlushAsync(CancellationToken cancellationToken) => _input.FlushAsync(cancellationToken);
    public override int Read(byte[] buffer, int offset, int count) => _output.Read(buffer, offset, count);

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        _output.ReadAsync(buffer, cancellationToken);

    public override void Write(byte[] buffer, int offset, int count) => _input.Write(buffer, offset, count);

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await _input.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
        await _input.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try
            {
                _input.Dispose();
                if (!_process.WaitForExit(500))
                    _process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
            {
            }
            _process.Dispose();
        }
        base.Dispose(disposing);
    }
}
