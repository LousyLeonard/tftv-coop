using System.Diagnostics;
using System.Text;

namespace TftvCoopLauncher;

/// <summary>
/// Runs git: the MinGit bundled next to the launcher (mingit\cmd\git.exe) if present, otherwise git on PATH.
/// SSH uses this player's key only (Windows' own OpenSSH client), so no agent or global SSH setup is involved.
/// </summary>
internal static class Git
{
    internal sealed record Result(int ExitCode, string Output)
    {
        public bool Ok => ExitCode == 0;
    }

    public static string Executable
    {
        get
        {
            string bundled = Path.Combine(AppContext.BaseDirectory, "mingit", "cmd", "git.exe");
            return File.Exists(bundled) ? bundled : "git";
        }
    }

    public static string Ssh
    {
        get
        {
            string windows = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "OpenSSH", "ssh.exe");
            return File.Exists(windows) ? windows : "ssh";
        }
    }

    public static string SshKeygen
    {
        get
        {
            string windows = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "OpenSSH", "ssh-keygen.exe");
            return File.Exists(windows) ? windows : "ssh-keygen";
        }
    }

    private static string Quote(string path) => "\"" + path.Replace('\\', '/') + "\"";

    public static Result Run(string? workingDirectory, Settings settings, params string[] args)
    {
        ProcessStartInfo info = new(Executable)
        {
            WorkingDirectory = workingDirectory ?? Settings.Home,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        // identity for commits: the player's name only, no personal email
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add($"user.name={settings.PlayerName}");
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add("user.email=player@tftv-coop.invalid");
        foreach (string arg in args)
        {
            info.ArgumentList.Add(arg);
        }
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        if (File.Exists(Settings.KeyPath))
        {
            info.Environment["GIT_SSH_COMMAND"] =
                $"{Quote(Ssh)} -i {Quote(Settings.KeyPath)} -o IdentitiesOnly=yes -o BatchMode=yes " +
                $"-o StrictHostKeyChecking=accept-new -o UserKnownHostsFile={Quote(Settings.KnownHostsPath)}";
        }

        using Process process = Process.Start(info) ?? throw new InvalidOperationException("could not start git");
        StringBuilder output = new();
        process.OutputDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        if (!process.WaitForExit(TimeSpan.FromMinutes(2)))
        {
            process.Kill(entireProcessTree: true);
            return new Result(-1, $"git {string.Join(' ', args)} timed out");
        }
        process.WaitForExit();
        return new Result(process.ExitCode, output.ToString().Trim());
    }
}
