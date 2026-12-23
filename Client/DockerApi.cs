using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenWigiDash.DockerPlugin.Client;

/// <summary>Versão e recursos do Engine.</summary>
public sealed record EngineInfo(string Version, string Os, int Cpus, long MemTotal);

/// <summary>Uma leitura de <c>/containers/{id}/stats</c> (one-shot): os contadores, para calcular a diferença com a anterior.</summary>
public sealed record StatsSample(DateTimeOffset Read, long CpuTotal, long Memory, long MemoryLimit, long NetRx, long NetTx);

/// <summary>O que o inspect acrescenta a um container com problema.</summary>
public sealed record InspectInfo(int RestartCount, bool OomKilled, int ExitCode, string? HealthOutput);

/// <summary>A Docker Engine API que o plugin usa. Os testes trocam por uma falsa.</summary>
public interface IDockerApi : IDisposable
{
    Task PingAsync(CancellationToken cancellationToken);
    Task<EngineInfo> InfoAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<Container>> ContainersAsync(CancellationToken cancellationToken);
    Task<StatsSample?> StatsAsync(string id, CancellationToken cancellationToken);
    Task<InspectInfo?> InspectAsync(string id, CancellationToken cancellationToken);
    Task<DiskUsage> DiskUsageAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<ImageInfo>> ImagesAsync(CancellationToken cancellationToken);
    Task<int> ImageLayersAsync(string id, CancellationToken cancellationToken);

    /// <summary>As linhas de log desde <paramref name="since"/> (ou as últimas <paramref name="tail"/>).</summary>
    Task<IReadOnlyList<LogLine>> LogsAsync(string id, DateTimeOffset? since, int tail, CancellationToken cancellationToken);

    Task StartAsync(string id, CancellationToken cancellationToken);
    Task StopAsync(string id, CancellationToken cancellationToken);
    Task RestartAsync(string id, CancellationToken cancellationToken);

    /// <summary>Apaga imagens sem tag e o cache de build sem uso; devolve os bytes liberados.</summary>
    Task<long> PruneAsync(CancellationToken cancellationToken);
}

/// <summary>Erro do Engine (status HTTP de erro), com a mensagem que ele devolveu.</summary>
public sealed class DockerApiException(HttpStatusCode status, string message) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
}

public sealed class DockerApi(HttpClient http) : IDockerApi
{
    public void Dispose() => http.Dispose();

    public async Task PingAsync(CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync("_ping", cancellationToken).ConfigureAwait(false);
        await EnsureAsync(response, cancellationToken).ConfigureAwait(false);
    }

    public async Task<EngineInfo> InfoAsync(CancellationToken cancellationToken)
    {
        using var version = await GetJsonAsync("version", cancellationToken).ConfigureAwait(false);
        using var info = await GetJsonAsync("info", cancellationToken).ConfigureAwait(false);
        return ParseInfo(version.RootElement, info.RootElement);
    }

    public async Task<IReadOnlyList<Container>> ContainersAsync(CancellationToken cancellationToken)
    {
        using var doc = await GetJsonAsync("containers/json?all=1", cancellationToken).ConfigureAwait(false);
        return ParseContainers(doc.RootElement);
    }

    public async Task<StatsSample?> StatsAsync(string id, CancellationToken cancellationToken)
    {
        try
        {
            using var doc = await GetJsonAsync($"containers/{Uri.EscapeDataString(id)}/stats?stream=false&one-shot=true", cancellationToken)
                .ConfigureAwait(false);
            return ParseStats(doc.RootElement);
        }
        catch (DockerApiException ex) when (ex.Status is HttpStatusCode.NotFound or HttpStatusCode.Conflict)
        {
            return null;
        }
    }

    public async Task<InspectInfo?> InspectAsync(string id, CancellationToken cancellationToken)
    {
        try
        {
            using var doc = await GetJsonAsync($"containers/{Uri.EscapeDataString(id)}/json", cancellationToken).ConfigureAwait(false);
            return ParseInspect(doc.RootElement);
        }
        catch (DockerApiException ex) when (ex.Status == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<DiskUsage> DiskUsageAsync(CancellationToken cancellationToken)
    {
        using var doc = await GetJsonAsync("system/df", cancellationToken).ConfigureAwait(false);
        return ParseDiskUsage(doc.RootElement);
    }

    public async Task<IReadOnlyList<ImageInfo>> ImagesAsync(CancellationToken cancellationToken)
    {
        using var doc = await GetJsonAsync("images/json", cancellationToken).ConfigureAwait(false);
        return ParseImages(doc.RootElement);
    }

    public async Task<int> ImageLayersAsync(string id, CancellationToken cancellationToken)
    {
        using var doc = await GetJsonAsync($"images/{Uri.EscapeDataString(id)}/json", cancellationToken).ConfigureAwait(false);
        return doc.RootElement.TryGetProperty("RootFS", out var root) && root.TryGetProperty("Layers", out var layers)
            && layers.ValueKind == JsonValueKind.Array ? layers.GetArrayLength() : 0;
    }

    public async Task<IReadOnlyList<LogLine>> LogsAsync(string id, DateTimeOffset? since, int tail, CancellationToken cancellationToken)
    {
        var query = "stdout=1&stderr=1&timestamps=1" + (since is { } s
            ? "&since=" + (s.ToUnixTimeMilliseconds() / 1000.0 + 0.000001).ToString("0.000000", CultureInfo.InvariantCulture)
            : "&tail=" + tail.ToString(CultureInfo.InvariantCulture));
        using var response = await http.GetAsync($"containers/{Uri.EscapeDataString(id)}/logs?{query}", HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        await EnsureAsync(response, cancellationToken).ConfigureAwait(false);
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        var lines = ParseLogs(bytes);
        return since is { } after ? lines.Where(l => l.Time > after).ToList() : lines;
    }

    public Task StartAsync(string id, CancellationToken cancellationToken) => PostAsync($"containers/{Uri.EscapeDataString(id)}/start", cancellationToken);

    public Task StopAsync(string id, CancellationToken cancellationToken) => PostAsync($"containers/{Uri.EscapeDataString(id)}/stop?t=10", cancellationToken);

    public Task RestartAsync(string id, CancellationToken cancellationToken) => PostAsync($"containers/{Uri.EscapeDataString(id)}/restart?t=10", cancellationToken);

    public async Task<long> PruneAsync(CancellationToken cancellationToken)
    {
        long freed = 0;
        var filter = Uri.EscapeDataString("{\"dangling\":[\"true\"]}");
        using (var images = await PostJsonAsync($"images/prune?filters={filter}", cancellationToken).ConfigureAwait(false))
            if (images.RootElement.TryGetProperty("SpaceReclaimed", out var s) && s.TryGetInt64(out var v))
                freed += v;
        using (var build = await PostJsonAsync("build/prune", cancellationToken).ConfigureAwait(false))
            if (build.RootElement.TryGetProperty("SpaceReclaimed", out var s) && s.TryGetInt64(out var v))
                freed += v;
        return freed;
    }

    // ---------- HTTP ----------

    private async Task<JsonDocument> GetJsonAsync(string path, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(path, cancellationToken).ConfigureAwait(false);
        await EnsureAsync(response, cancellationToken).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private async Task PostAsync(string path, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsync(path, null, cancellationToken).ConfigureAwait(false);
        // 304: já estava no estado pedido (iniciar um que já roda, parar um parado).
        if (response.StatusCode == HttpStatusCode.NotModified)
            return;
        await EnsureAsync(response, cancellationToken).ConfigureAwait(false);
    }

    private async Task<JsonDocument> PostJsonAsync(string path, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsync(path, null, cancellationToken).ConfigureAwait(false);
        await EnsureAsync(response, cancellationToken).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
    }

    private static async Task EnsureAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
            return;
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var message = body;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("message", out var m) && m.GetString() is { } text)
                message = text;
        }
        catch (JsonException)
        {
        }
        throw new DockerApiException(response.StatusCode, string.IsNullOrWhiteSpace(message) ? response.StatusCode.ToString() : message.Trim());
    }

    // ---------- Leitura do JSON (internal para os testes) ----------

    internal static EngineInfo ParseInfo(JsonElement version, JsonElement info) => new(
        Str(version, "Version") ?? "?",
        Str(info, "OperatingSystem") ?? Str(version, "Os") ?? "",
        info.TryGetProperty("NCPU", out var n) && n.TryGetInt32(out var cpus) ? cpus : 0,
        info.TryGetProperty("MemTotal", out var m) && m.TryGetInt64(out var mem) ? mem : 0);

    internal static IReadOnlyList<Container> ParseContainers(JsonElement array)
    {
        var list = new List<Container>();
        foreach (var c in array.EnumerateArray())
        {
            var status = Str(c, "Status") ?? "";
            var labels = c.TryGetProperty("Labels", out var l) && l.ValueKind == JsonValueKind.Object ? l : default;
            string? Label(string key) => labels.ValueKind == JsonValueKind.Object && labels.TryGetProperty(key, out var v) ? v.GetString() : null;
            var name = c.TryGetProperty("Names", out var names) && names.ValueKind == JsonValueKind.Array && names.GetArrayLength() > 0
                ? names[0].GetString()?.TrimStart('/') ?? "" : "";
            var ports = new SortedSet<int>();
            if (c.TryGetProperty("Ports", out var p) && p.ValueKind == JsonValueKind.Array)
                foreach (var port in p.EnumerateArray())
                    if (port.TryGetProperty("PublicPort", out var pub) && pub.TryGetInt32(out var number) && number > 0)
                        ports.Add(number);
            list.Add(new Container
            {
                Id = Str(c, "Id") ?? "",
                Name = name,
                Image = ShortImage(Str(c, "Image") ?? ""),
                State = ParseState(Str(c, "State")),
                Status = status,
                Health = ParseHealth(status),
                ExitCode = ParseExitCode(status),
                Created = c.TryGetProperty("Created", out var created) && created.TryGetInt64(out var unix)
                    ? DateTimeOffset.FromUnixTimeSeconds(unix) : default,
                Ports = [.. ports],
                ComposeProject = Label("com.docker.compose.project"),
                ComposeService = Label("com.docker.compose.service"),
                ComposeWorkingDir = Label("com.docker.compose.project.working_dir"),
                ComposeConfigFiles = Label("com.docker.compose.project.config_files"),
            });
        }
        return list;
    }

    /// <summary>"sha256:abc..." vira os 12 primeiros; "docker.io/library/redis:7" vira "redis:7".</summary>
    internal static string ShortImage(string image)
    {
        if (image.StartsWith("sha256:", StringComparison.Ordinal))
            return image[7..Math.Min(image.Length, 19)];
        foreach (var prefix in new[] { "docker.io/library/", "docker.io/" })
            if (image.StartsWith(prefix, StringComparison.Ordinal))
                return image[prefix.Length..];
        return image;
    }

    internal static RunState ParseState(string? state) => state?.ToLowerInvariant() switch
    {
        "running" => RunState.Running,
        "paused" => RunState.Paused,
        "restarting" => RunState.Restarting,
        "removing" => RunState.Removing,
        "dead" => RunState.Dead,
        "created" => RunState.Created,
        _ => RunState.Exited,
    };

    internal static Health ParseHealth(string status) =>
        status.Contains("(unhealthy)", StringComparison.OrdinalIgnoreCase) ? Health.Unhealthy
        : status.Contains("(healthy)", StringComparison.OrdinalIgnoreCase) ? Health.Healthy
        : status.Contains("health: starting", StringComparison.OrdinalIgnoreCase) ? Health.Starting
        : Health.None;

    internal static int? ParseExitCode(string status)
    {
        var m = Regex.Match(status, @"^Exited \((-?\d+)\)");
        return m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    internal static StatsSample? ParseStats(JsonElement s)
    {
        if (!s.TryGetProperty("cpu_stats", out var cpu) || !cpu.TryGetProperty("cpu_usage", out var usage)
            || !usage.TryGetProperty("total_usage", out var total) || !total.TryGetInt64(out var cpuTotal))
            return null;
        var read = s.TryGetProperty("read", out var r) && r.TryGetDateTimeOffset(out var t) && t.Year > 1 ? t : DateTimeOffset.UtcNow;
        // Windows: total_usage em 100 ns; Linux: em ns. Converte tudo para ns.
        if (s.TryGetProperty("memory_stats", out var ms0) && ms0.ValueKind == JsonValueKind.Object && ms0.TryGetProperty("privateworkingset", out _))
            cpuTotal *= 100;
        long memory = 0, limit = 0;
        if (s.TryGetProperty("memory_stats", out var mem) && mem.ValueKind == JsonValueKind.Object)
        {
            if (mem.TryGetProperty("privateworkingset", out var pws) && pws.TryGetInt64(out var p))
                memory = p;
            else if (mem.TryGetProperty("usage", out var u) && u.TryGetInt64(out var used))
            {
                // Como o docker stats: tira o cache de arquivos (cgroup v2: inactive_file; v1: total_inactive_file).
                long cache = 0;
                if (mem.TryGetProperty("stats", out var st) && st.ValueKind == JsonValueKind.Object)
                {
                    if (st.TryGetProperty("inactive_file", out var f) && f.TryGetInt64(out var v2))
                        cache = v2;
                    else if (st.TryGetProperty("total_inactive_file", out var f1) && f1.TryGetInt64(out var v1))
                        cache = v1;
                }
                memory = Math.Max(0, used - (cache < used ? cache : 0));
            }
            if (mem.TryGetProperty("limit", out var lim) && lim.TryGetInt64(out var l))
                limit = l;
        }
        long rx = 0, tx = 0;
        if (s.TryGetProperty("networks", out var nets) && nets.ValueKind == JsonValueKind.Object)
            foreach (var net in nets.EnumerateObject())
            {
                if (net.Value.TryGetProperty("rx_bytes", out var rb) && rb.TryGetInt64(out var a))
                    rx += a;
                if (net.Value.TryGetProperty("tx_bytes", out var tb) && tb.TryGetInt64(out var b))
                    tx += b;
            }
        return new StatsSample(read, cpuTotal, memory, limit, rx, tx);
    }

    /// <summary>CPU entre duas leituras, em % de um núcleo (100 = um núcleo inteiro), como o docker stats.</summary>
    internal static double? CpuPercent(StatsSample? before, StatsSample after)
    {
        if (before is null)
            return null;
        var wall = (after.Read - before.Read).TotalMilliseconds * 1_000_000;
        var used = after.CpuTotal - before.CpuTotal;
        if (wall <= 0 || used < 0)
            return null;
        return used / wall * 100;
    }

    internal static InspectInfo ParseInspect(JsonElement root)
    {
        var restarts = root.TryGetProperty("RestartCount", out var rc) && rc.TryGetInt32(out var n) ? n : 0;
        var oom = false;
        var exit = 0;
        string? output = null;
        if (root.TryGetProperty("State", out var state) && state.ValueKind == JsonValueKind.Object)
        {
            oom = state.TryGetProperty("OOMKilled", out var o) && o.ValueKind == JsonValueKind.True;
            exit = state.TryGetProperty("ExitCode", out var e) && e.TryGetInt32(out var code) ? code : 0;
            if (state.TryGetProperty("Health", out var health) && health.ValueKind == JsonValueKind.Object
                && health.TryGetProperty("Log", out var log) && log.ValueKind == JsonValueKind.Array && log.GetArrayLength() > 0)
            {
                var last = log[log.GetArrayLength() - 1];
                if (last.TryGetProperty("ExitCode", out var hc) && hc.TryGetInt32(out var hcode) && hcode != 0)
                    output = Str(last, "Output")?.Trim().Split('\n').LastOrDefault(s => s.Trim().Length > 0)?.Trim();
            }
        }
        return new InspectInfo(restarts, oom, exit, string.IsNullOrWhiteSpace(output) ? null : output);
    }

    internal static DiskUsage ParseDiskUsage(JsonElement root)
    {
        long images = root.TryGetProperty("LayersSize", out var ls) && ls.TryGetInt64(out var layers) ? layers : 0;
        long reclaim = 0;
        int imageCount = 0, dangling = 0;
        if (root.TryGetProperty("Images", out var imgs) && imgs.ValueKind == JsonValueKind.Array)
            foreach (var i in imgs.EnumerateArray())
            {
                imageCount++;
                if (!IsDangling(i))
                    continue;
                dangling++;
                var inUse = i.TryGetProperty("Containers", out var c) && c.TryGetInt32(out var cs) && cs > 0;
                if (inUse)
                    continue;
                var size = i.TryGetProperty("Size", out var sz) && sz.TryGetInt64(out var s1) ? s1 : 0;
                var shared = i.TryGetProperty("SharedSize", out var sh) && sh.TryGetInt64(out var s2) && s2 > 0 ? s2 : 0;
                reclaim += Math.Max(0, size - shared);
            }
        long containers = 0;
        if (root.TryGetProperty("Containers", out var cons) && cons.ValueKind == JsonValueKind.Array)
            foreach (var c in cons.EnumerateArray())
                if (c.TryGetProperty("SizeRw", out var rw) && rw.TryGetInt64(out var v))
                    containers += v;
        long volumes = 0;
        var volumeCount = 0;
        if (root.TryGetProperty("Volumes", out var vols) && vols.ValueKind == JsonValueKind.Array)
            foreach (var v in vols.EnumerateArray())
            {
                volumeCount++;
                if (v.TryGetProperty("UsageData", out var ud) && ud.ValueKind == JsonValueKind.Object
                    && ud.TryGetProperty("Size", out var s) && s.TryGetInt64(out var size) && size > 0)
                    volumes += size;
            }
        long build = 0;
        if (root.TryGetProperty("BuildCache", out var bc) && bc.ValueKind == JsonValueKind.Array)
            foreach (var b in bc.EnumerateArray())
            {
                var size = b.TryGetProperty("Size", out var s) && s.TryGetInt64(out var v) ? v : 0;
                build += size;
                var inUse = b.TryGetProperty("InUse", out var u) && u.ValueKind == JsonValueKind.True;
                var shared = b.TryGetProperty("Shared", out var sh) && sh.ValueKind == JsonValueKind.True;
                if (!inUse && !shared)
                    reclaim += size;
            }
        return new DiskUsage
        {
            Images = images, Volumes = volumes, BuildCache = build, Containers = containers, Reclaimable = reclaim,
            ImageCount = imageCount, DanglingImages = dangling, VolumeCount = volumeCount,
        };
    }

    private static bool IsDangling(JsonElement image) =>
        !image.TryGetProperty("RepoTags", out var tags) || tags.ValueKind != JsonValueKind.Array || tags.GetArrayLength() == 0
        || tags.EnumerateArray().All(t => t.GetString() is null or "<none>:<none>");

    internal static IReadOnlyList<ImageInfo> ParseImages(JsonElement array)
    {
        var list = new List<ImageInfo>();
        foreach (var i in array.EnumerateArray())
        {
            string? tag = null;
            if (i.TryGetProperty("RepoTags", out var tags) && tags.ValueKind == JsonValueKind.Array)
                tag = tags.EnumerateArray().Select(t => t.GetString()).FirstOrDefault(t => t is not null and not "<none>:<none>");
            list.Add(new ImageInfo
            {
                Id = Str(i, "Id") ?? "",
                Tag = tag is null ? null : ShortImage(tag),
                Created = i.TryGetProperty("Created", out var c) && c.TryGetInt64(out var unix) ? DateTimeOffset.FromUnixTimeSeconds(unix) : default,
                Size = i.TryGetProperty("Size", out var s) && s.TryGetInt64(out var size) ? size : 0,
            });
        }
        return list;
    }

    private static readonly Regex ErrorWords = new(@"\b(error|err|fatal|panic|exception|critical|crit|failed|oomkilled|traceback)\b|\[E\]|level=(error|fatal)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex WarnWords = new(@"\b(warn|warning|wrn|deprecated)\b|\[W\]|level=warn", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Nível pela palavra que o programa escreveu (ERROR, WARN, level=error, panic...).</summary>
    public static LogLevel LevelOf(string text) =>
        ErrorWords.IsMatch(text) ? LogLevel.Error : WarnWords.IsMatch(text) ? LogLevel.Warn : LogLevel.Info;

    private static readonly Regex Ansi = new(@"\x1B\[[0-9;?]*[ -/]*[@-~]", RegexOptions.Compiled);

    /// <summary>
    /// Separa o log: sem TTY ele vem em quadros (8 bytes de cabeçalho: stream, 3 zeros e o tamanho), com TTY vem cru.
    /// Cada linha começa com o horário (timestamps=1). Tira as cores ANSI e os \r.
    /// </summary>
    internal static IReadOnlyList<LogLine> ParseLogs(ReadOnlySpan<byte> data)
    {
        var lines = new List<LogLine>();
        var multiplexed = data.Length >= 8 && data[0] <= 2 && data[1] == 0 && data[2] == 0 && data[3] == 0;
        if (!multiplexed)
        {
            AddText(lines, Encoding.UTF8.GetString(data), false);
            return lines;
        }
        while (data.Length >= 8)
        {
            var stream = data[0];
            var size = (data[4] << 24) | (data[5] << 16) | (data[6] << 8) | data[7];
            if (size < 0 || 8 + size > data.Length)
                break;
            var text = Encoding.UTF8.GetString(data.Slice(8, size));
            // Linhas na ordem em que chegaram: cada quadro é uma ou mais linhas inteiras.
            AddText(lines, text, stream == 2);
            data = data[(8 + size)..];
        }
        return lines;
    }

    private static void AddText(List<LogLine> lines, string text, bool stderr)
    {
        foreach (var raw in text.Split('\n'))
        {
            var line = Ansi.Replace(raw.TrimEnd('\r'), "");
            if (line.Length == 0)
                continue;
            var time = DateTimeOffset.MinValue;
            var space = line.IndexOf(' ');
            if (space > 0 && DateTimeOffset.TryParse(line[..space], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t))
            {
                time = t;
                line = line[(space + 1)..];
            }
            line = line.Replace('\t', ' ');
            if (line.Trim().Length == 0)
                continue;
            lines.Add(new LogLine(time, LevelOf(line), line, stderr));
        }
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
