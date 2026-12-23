using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OpenWigiDash.DockerPlugin.Client;

/// <summary>
/// Lê os contextos do Docker do mesmo lugar que o <c>docker context ls</c>: <c>%USERPROFILE%\.docker\contexts</c>.
/// O plugin não cria nem apaga contextos; para adicionar um host remoto, <c>docker context create</c> no PC.
/// </summary>
public sealed class DockerContexts(string? dockerDir = null)
{
    /// <summary>O pipe do Docker Desktop no Windows (contexto "default" e "desktop-linux").</summary>
    public const string DefaultPipe = "npipe:////./pipe/docker_engine";

    public const string DesktopLinuxPipe = "npipe:////./pipe/dockerDesktopLinuxEngine";

    public string DockerDir { get; } = dockerDir ?? Environment.GetEnvironmentVariable("DOCKER_CONFIG")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".docker");

    /// <summary>O contexto "default": DOCKER_HOST se estiver definido, senão o pipe (Windows) ou o socket (Linux).</summary>
    public DockerContext Default
    {
        get
        {
            var host = Environment.GetEnvironmentVariable("DOCKER_HOST");
            if (string.IsNullOrWhiteSpace(host))
                host = OperatingSystem.IsWindows() ? DefaultPipe : "unix:///var/run/docker.sock";
            return new DockerContext { Name = "default", Host = host, Kind = KindOf(host), Description = "Docker local" };
        }
    }

    /// <summary>O contexto em uso no <c>docker</c> do PC (currentContext do config.json), ou "default".</summary>
    public string CurrentName
    {
        get
        {
            var env = Environment.GetEnvironmentVariable("DOCKER_CONTEXT");
            if (!string.IsNullOrWhiteSpace(env))
                return env;
            try
            {
                var path = Path.Combine(DockerDir, "config.json");
                if (!File.Exists(path))
                    return "default";
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                return doc.RootElement.TryGetProperty("currentContext", out var c) && c.GetString() is { Length: > 0 } name ? name : "default";
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                return "default";
            }
        }
    }

    /// <summary>Todos os contextos: o default primeiro, depois os criados com <c>docker context create</c>, por nome.</summary>
    public IReadOnlyList<DockerContext> List()
    {
        var list = new List<DockerContext> { Default };
        var meta = Path.Combine(DockerDir, "contexts", "meta");
        if (!Directory.Exists(meta))
            return list;
        var found = new List<DockerContext>();
        foreach (var dir in Directory.EnumerateDirectories(meta))
        {
            try
            {
                var file = Path.Combine(dir, "meta.json");
                if (File.Exists(file) && Parse(File.ReadAllText(file), Path.GetFileName(dir)) is { } context)
                    found.Add(context);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
            }
        }
        list.AddRange(found.Where(c => c.Name != "default").OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase));
        return list;
    }

    public DockerContext? Find(string name) => List().FirstOrDefault(c => c.Name == name);

    /// <summary>Lê um meta.json de contexto. <paramref name="hash"/> é o nome da pasta (sha256 do nome).</summary>
    internal DockerContext? Parse(string json, string hash)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("Name", out var nameProp) || nameProp.GetString() is not { Length: > 0 } name)
            return null;
        if (!root.TryGetProperty("Endpoints", out var endpoints) || !endpoints.TryGetProperty("docker", out var docker)
            || !docker.TryGetProperty("Host", out var hostProp) || hostProp.GetString() is not { Length: > 0 } host)
            return null;
        var skip = docker.TryGetProperty("SkipTLSVerify", out var s) && s.ValueKind == JsonValueKind.True;
        string? description = null;
        if (root.TryGetProperty("Metadata", out var metadata) && metadata.ValueKind == JsonValueKind.Object
            && metadata.TryGetProperty("Description", out var d))
            description = d.GetString();
        var tls = Path.Combine(DockerDir, "contexts", "tls", hash, "docker");
        return new DockerContext
        {
            Name = name,
            Host = host,
            Kind = KindOf(host),
            Description = string.IsNullOrWhiteSpace(description) ? null : description,
            SkipTlsVerify = skip,
            TlsDir = Directory.Exists(tls) ? tls : null,
        };
    }

    /// <summary>A pasta do contexto é o sha256 do nome, em hexa minúsculo (como o docker grava).</summary>
    public static string HashOf(string name) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name)));

    public static EndpointKind KindOf(string host) => host switch
    {
        _ when host.StartsWith("npipe://", StringComparison.OrdinalIgnoreCase) => EndpointKind.Pipe,
        _ when host.StartsWith("unix://", StringComparison.OrdinalIgnoreCase) => EndpointKind.Unix,
        _ when host.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase) => EndpointKind.Ssh,
        _ => EndpointKind.Tcp,
    };
}
