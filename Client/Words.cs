using System.Globalization;

namespace OpenWigiDash.DockerPlugin.Client;

/// <summary>Números e tempos em português, curtos, para caber nos tiles.</summary>
public static class Words
{
    private static readonly CultureInfo Br = CultureInfo.GetCultureInfo("pt-BR");

    /// <summary>"312 MB", "1,1 GB", "18 KB".</summary>
    public static string Bytes(double bytes)
    {
        if (bytes < 0)
            bytes = 0;
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var unit = 0;
        while (bytes >= 1000 && unit < units.Length - 1)
        {
            bytes /= 1024;
            unit++;
        }
        var format = bytes >= 100 || unit == 0 ? "0" : bytes >= 10 ? "0.#" : "0.#";
        return bytes.ToString(format, Br) + " " + units[unit];
    }

    /// <summary>O número e a unidade separados ("61,2", "GB"), para desenhar em tamanhos diferentes.</summary>
    public static (string Number, string Unit) BytesSplit(double bytes)
    {
        var text = Bytes(bytes);
        var space = text.LastIndexOf(' ');
        return (text[..space], text[(space + 1)..]);
    }

    /// <summary>"12,4 MB/s".</summary>
    public static string Rate(double bytesPerSecond) => Bytes(bytesPerSecond) + "/s";

    public static (string Number, string Unit) RateSplit(double bytesPerSecond)
    {
        var (n, u) = BytesSplit(bytesPerSecond);
        return (n, u + "/s");
    }

    /// <summary>"92%" (de um núcleo, pode passar de 100), "0,4%" abaixo de 1.</summary>
    public static string Percent(double? value) => value switch
    {
        null => "—",
        < 1 and > 0 => value.Value.ToString("0.#", Br) + "%",
        _ => Math.Round(value.Value).ToString("0", Br) + "%",
    };

    public static string Number(long n) => n.ToString("N0", Br);

    public static string Ago(TimeSpan span) => span switch
    {
        { TotalMinutes: < 1 } => "agora",
        { TotalHours: < 1 } => $"há {(int)span.TotalMinutes} min",
        { TotalDays: < 1 } => $"há {(int)span.TotalHours} h",
        { TotalDays: < 2 } => "ontem",
        _ => $"há {(int)span.TotalDays} dias",
    };

    public static string Plural(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";

    /// <summary>
    /// O Status do Engine em português: "Up 3 days (healthy)" → "up 3 dias", "Exited (137) 2 hours ago" →
    /// "parado há 2 h · exit 137".
    /// </summary>
    public static string Status(Container c)
    {
        var s = c.Status;
        if (c.State == RunState.Restarting)
            return c.RestartCount > 0 ? $"reiniciando · {Plural(c.RestartCount, "vez", "vezes")}" : "reiniciando";
        if (c.State == RunState.Paused)
            return "pausado";
        if (c.State == RunState.Created)
            return "criado, nunca iniciou";
        if (c.State == RunState.Dead)
            return "morto";
        if (c.IsRunning)
        {
            var up = s.StartsWith("Up ", StringComparison.OrdinalIgnoreCase) ? TranslateSpan(s[3..].Split('(')[0].Trim()) : "";
            var health = c.Health switch
            {
                Health.Unhealthy => "unhealthy",
                Health.Starting => "iniciando",
                _ => null,
            };
            var parts = new List<string>();
            if (health is not null)
                parts.Add(health);
            if (c.RestartCount > 0)
                parts.Add(Plural(c.RestartCount, "reinício", "reinícios"));
            if (parts.Count == 0 && up.Length > 0)
                parts.Add("up " + up);
            return string.Join(" · ", parts);
        }
        var ago = s.Contains(") ", StringComparison.Ordinal) ? s[(s.IndexOf(") ", StringComparison.Ordinal) + 2)..] : "";
        var text = "parado";
        if (ago.EndsWith(" ago", StringComparison.OrdinalIgnoreCase))
            text += " há " + TranslateSpan(ago[..^4]);
        if (c.OomKilled)
            text += " · sem memória";
        else if (c.ExitCode is { } code)
            text += " · exit " + code.ToString(CultureInfo.InvariantCulture);
        return text;
    }

    /// <summary>"3 days" → "3 dias", "About an hour" → "1 h", "Less than a second" → "1 s".</summary>
    internal static string TranslateSpan(string english)
    {
        var e = english.Trim().ToLowerInvariant();
        if (e.StartsWith("less than", StringComparison.Ordinal))
            return "1 s";
        if (e.StartsWith("about a minute", StringComparison.Ordinal))
            return "1 min";
        if (e.StartsWith("about an hour", StringComparison.Ordinal))
            return "1 h";
        var parts = e.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
            return english;
        var n = parts[0] is "a" or "an" ? "1" : parts[0];
        var unit = parts[1].TrimEnd('s') switch
        {
            "second" => "s",
            "minute" => "min",
            "hour" => "h",
            "day" => n == "1" ? "dia" : "dias",
            "week" => n == "1" ? "semana" : "semanas",
            "month" => n == "1" ? "mês" : "meses",
            "year" => n == "1" ? "ano" : "anos",
            _ => parts[1],
        };
        return $"{n} {unit}";
    }

    /// <summary>":5432", ":9000, 9001", ou o texto dado se não houver porta.</summary>
    public static string Ports(Container c, string none = "") =>
        c.Ports.Count == 0 ? none : ":" + string.Join(", ", c.Ports.Take(3).Select(p => p.ToString(CultureInfo.InvariantCulture)));
}
