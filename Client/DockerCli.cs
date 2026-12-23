using System.ComponentModel;
using System.Diagnostics;

namespace OpenWigiDash.DockerPlugin.Client;

/// <summary>Roda um programa e devolve o código de saída e o erro. Os testes trocam por um falso.</summary>
public interface ICommandRunner
{
    Task<(int ExitCode, string Error)> RunAsync(string file, IReadOnlyList<string> args, string? workingDir, TimeSpan timeout,
        CancellationToken cancellationToken);

    /// <summary>Abre um programa sem esperar (Docker Desktop).</summary>
    bool Launch(string file);
}

public sealed class ProcessRunner : ICommandRunner
{
    public async Task<(int ExitCode, string Error)> RunAsync(string file, IReadOnlyList<string> args, string? workingDir, TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        if (workingDir is not null && Directory.Exists(workingDir))
            info.WorkingDirectory = workingDir;
        foreach (var a in args)
            info.ArgumentList.Add(a);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Não abriu " + file);
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }
            return (-1, "Demorou demais");
        }
        await output.ConfigureAwait(false);
        return (process.ExitCode, (await error.ConfigureAwait(false)).Trim());
    }

    public bool Launch(string file)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            return false;
        }
    }
}

/// <summary>O que o plugin faz pela linha de comando do docker: Compose (subir e derrubar) e o Docker Desktop.</summary>
public sealed class DockerCli(ICommandRunner runner)
{
    private static readonly string DesktopDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Docker", "Docker");

    /// <summary>O docker.exe que vem com o Docker Desktop, ou o do PATH.</summary>
    public static string DockerExe
    {
        get
        {
            var bundled = Path.Combine(DesktopDir, "resources", "bin", "docker.exe");
            return OperatingSystem.IsWindows() && File.Exists(bundled) ? bundled : "docker";
        }
    }

    public static string DesktopExe => Path.Combine(DesktopDir, "Docker Desktop.exe");

    public ICommandRunner Runner { get; } = runner;

    /// <summary>
    /// <c>docker compose -p projeto up -d</c> (ou down, restart, stop) no contexto do plugin, na pasta do projeto e com os
    /// mesmos arquivos de compose que subiram os containers (as labels guardam os dois).
    /// </summary>
    public async Task ComposeAsync(DockerContext context, ComposeProject project, string verb, CancellationToken cancellationToken)
    {
        var args = new List<string> { "--context", context.Name, "compose", "-p", project.Name };
        var dir = project.WorkingDir;
        if (verb == "up" && project.ConfigFiles is { } files)
        {
            foreach (var file in files.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                args.AddRange(["-f", file]);
        }
        if (dir is not null && context.IsLocal)
            args.AddRange(["--project-directory", dir]);
        args.Add(verb);
        if (verb == "up")
            args.Add("-d");
        var (code, error) = await Runner.RunAsync(DockerExe, args, context.IsLocal ? dir : null, TimeSpan.FromMinutes(5), cancellationToken)
            .ConfigureAwait(false);
        if (code != 0)
            throw new InvalidOperationException(FirstLine(error) ?? $"docker compose {verb} falhou ({code})");
    }

    /// <summary>Abre o Docker Desktop (quando o Engine local está fechado).</summary>
    public bool StartDesktop() => File.Exists(DesktopExe) && Runner.Launch(DesktopExe);

    /// <summary><c>docker desktop restart</c> (Docker Desktop 4.37 ou mais novo).</summary>
    public async Task RestartDesktopAsync(CancellationToken cancellationToken)
    {
        var (code, error) = await Runner.RunAsync(DockerExe, ["desktop", "restart"], null, TimeSpan.FromMinutes(3), cancellationToken)
            .ConfigureAwait(false);
        if (code != 0)
            throw new InvalidOperationException(FirstLine(error) ?? "docker desktop restart falhou");
    }

    private static string? FirstLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
}
