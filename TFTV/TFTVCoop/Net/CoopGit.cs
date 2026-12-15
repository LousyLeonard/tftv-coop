using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace TFTV.TFTVCoop.Net
{
    /// <summary>
    /// Runs git: a MinGit bundled in BundledFolder (mingit\cmd\git.exe) if present, otherwise git on PATH.
    /// SSH uses this player's key only (Windows' own OpenSSH client), so no agent or global SSH setup is involved.
    /// Also this player's key, and the connection test of COOP SETTINGS.
    /// </summary>
    internal static class CoopGit
    {
        internal sealed class Result
        {
            public int ExitCode;
            public string Output;
            public bool Ok => ExitCode == 0;
        }

        /// <summary>Where a bundled mingit folder may be: the mod's folder in the game, the tool's folder in coop-cli.</summary>
        public static string BundledFolder = AppDomain.CurrentDomain.BaseDirectory;

        public static string Executable
        {
            get
            {
                string bundled = Path.Combine(BundledFolder ?? "", "mingit", "cmd", "git.exe");
                return File.Exists(bundled) && !IsTestMod ? bundled : "git";
            }
        }

        /// <summary>
        /// The mod runs from the game's TestMod folder (a development build). That folder is under AppData\LocalLow, whose
        /// files are labelled Low integrity; Windows runs a Low-labelled exe at low integrity, so a MinGit there can write
        /// nowhere ("Permission denied" on .git\FETCH_HEAD). Development builds use the installed git instead.
        /// </summary>
        private static bool IsTestMod
        {
            get
            {
                string folder = (BundledFolder ?? "").Replace('/', '\\').TrimEnd('\\');
                return folder.EndsWith(@"\WorkshopTool\TestMod", StringComparison.OrdinalIgnoreCase);
            }
        }

        private static string WindowsTool(string name)
        {
            string windows = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "OpenSSH", name + ".exe");
            return File.Exists(windows) ? windows : name;
        }

        public static string Ssh => WindowsTool("ssh");
        public static string SshKeygen => WindowsTool("ssh-keygen");

        private static string SshPath(string path) => "\"" + path.Replace('\\', '/') + "\"";

        /// <summary>Quotes one argument the way Windows programs (MSVCRT rules) split their command line.</summary>
        internal static string QuoteArg(string arg)
        {
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0)
            {
                return arg;
            }
            StringBuilder quoted = new StringBuilder("\"");
            int backslashes = 0;
            foreach (char c in arg)
            {
                if (c == '\\')
                {
                    backslashes++;
                    continue;
                }
                if (c == '"')
                {
                    quoted.Append('\\', backslashes * 2 + 1);
                }
                else
                {
                    quoted.Append('\\', backslashes);
                }
                backslashes = 0;
                quoted.Append(c);
            }
            quoted.Append('\\', backslashes * 2);
            quoted.Append('"');
            return quoted.ToString();
        }

        /// <summary>Runs a program, hidden, and returns its exit code and output (stdout and stderr together).</summary>
        internal static Result RunProcess(string exe, string workingDirectory, IEnumerable<string> args, IDictionary<string, string> environment, TimeSpan timeout)
        {
            ProcessStartInfo info = new ProcessStartInfo(exe)
            {
                Arguments = string.Join(" ", args.Select(QuoteArg)),
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true, // nothing ever waits on a prompt
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            if (environment != null)
            {
                foreach (KeyValuePair<string, string> pair in environment)
                {
                    info.EnvironmentVariables[pair.Key] = pair.Value;
                }
            }
            StringBuilder output = new StringBuilder();
            using (Process process = new Process { StartInfo = info })
            {
                process.OutputDataReceived += (s, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
                process.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
                process.Start();
                process.StandardInput.Close();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                if (!process.WaitForExit((int)timeout.TotalMilliseconds))
                {
                    try
                    {
                        process.Kill();
                    }
                    catch (Exception)
                    {
                    }
                    return new Result { ExitCode = -1, Output = Path.GetFileName(exe) + " timed out" };
                }
                process.WaitForExit(); // lets the output events finish
                lock (output)
                {
                    return new Result { ExitCode = process.ExitCode, Output = output.ToString().Trim() };
                }
            }
        }

        public static Result Run(string workingDirectory, CoopNetSettings settings, params string[] args)
        {
            List<string> all = new List<string>
            {
                // identity for commits: the player's name only, no personal email
                "-c", "user.name=" + settings.PlayerName,
                "-c", "user.email=player@tftv-coop.invalid",
                "-c", "core.autocrlf=false",
            };
            all.AddRange(args);
            Dictionary<string, string> environment = new Dictionary<string, string> { { "GIT_TERMINAL_PROMPT", "0" } };
            if (File.Exists(CoopNetSettings.KeyPath))
            {
                environment["GIT_SSH_COMMAND"] =
                    $"{SshPath(Ssh)} -i {SshPath(CoopNetSettings.KeyPath)} -o IdentitiesOnly=yes -o BatchMode=yes " +
                    $"-o StrictHostKeyChecking=accept-new -o UserKnownHostsFile={SshPath(CoopNetSettings.KnownHostsPath)}";
            }
            try
            {
                return RunProcess(Executable, workingDirectory ?? CoopNetSettings.Home, all, environment, TimeSpan.FromMinutes(2));
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return new Result { ExitCode = -1, Output = "git not found: install Git for Windows, or put MinGit in the mod's mingit folder" };
            }
        }

        // ------------------------------------------------------------ key

        public static string PublicKey => File.Exists(CoopNetSettings.KeyPath + ".pub") ? File.ReadAllText(CoopNetSettings.KeyPath + ".pub").Trim() : null;

        public static void EnsureKey(CoopNetSettings settings)
        {
            if (File.Exists(CoopNetSettings.KeyPath))
            {
                return;
            }
            Directory.CreateDirectory(CoopNetSettings.Home);
            Result result = RunProcess(SshKeygen, CoopNetSettings.Home,
                new[] { "-q", "-t", "ed25519", "-N", "", "-C", "tftv-coop " + settings.PlayerName, "-f", CoopNetSettings.KeyPath },
                null, TimeSpan.FromSeconds(30));
            if (!result.Ok)
            {
                throw new InvalidOperationException("ssh-keygen failed: " + result.Output);
            }
        }

        /// <summary>Moves the key aside (id_ed25519.old-&lt;time&gt;) and makes a new one: a deploy key can be on only one repo.</summary>
        public static void ReplaceKey(CoopNetSettings settings)
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            foreach (string file in new[] { CoopNetSettings.KeyPath, CoopNetSettings.KeyPath + ".pub" })
            {
                if (File.Exists(file))
                {
                    File.Move(file, file.Replace("id_ed25519", "id_ed25519.old-" + stamp));
                }
            }
            EnsureKey(settings);
        }

        // ------------------------------------------------------------ connection test

        /// <summary>Checks that the repo can be read, and written (a dry-run push: GitHub refuses it for a read-only key).</summary>
        public static bool TestConnection(CoopNetSettings settings, out string message)
        {
            if (string.IsNullOrWhiteSpace(settings.RepoUrl))
            {
                message = "Enter the campaign repo address.";
                return false;
            }
            Directory.CreateDirectory(CoopNetSettings.Home);
            Result read = Run(CoopNetSettings.Home, settings, "ls-remote", "--heads", settings.RepoUrl);
            if (!read.Ok)
            {
                message = "Can't reach the repo. " + Explain(read.Output);
                return false;
            }
            string temp = Path.Combine(Path.GetTempPath(), "tftv-coop-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(temp);
                // a copy of the repo, not a new one, so the test commit has the repo's own hash format (SHA-1 or SHA-256)
                Result clone = Run(temp, settings, "clone", "-q", "--depth", "1", settings.RepoUrl, "r");
                if (!clone.Ok)
                {
                    message = "Can't copy the repo. " + Explain(clone.Output);
                    return false;
                }
                string work = Path.Combine(temp, "r");
                Run(work, settings, "commit", "-q", "--allow-empty", "-m", "write test");
                Result write = Run(work, settings, "push", "--dry-run", "-q", settings.RepoUrl, "HEAD:refs/heads/tftv-coop-write-test");
                message = write.Ok ? "Connected: the repo can be read and written." : "The repo can be read but not written. " + Explain(write.Output);
                return write.Ok;
            }
            finally
            {
                try
                {
                    CoopNetFiles.DeleteFolder(temp);
                }
                catch (Exception)
                {
                }
            }
        }

        /// <summary>Turns git and ssh errors into something a player can act on.</summary>
        public static string Explain(string output)
        {
            string o = (output ?? "").ToLowerInvariant();
            if (o.Contains("git not found"))
            {
                return output;
            }
            if (o.Contains("hash algorithm") || o.Contains("object format") || o.Contains("object-format"))
            {
                return "The repo uses SHA-256 hashes, which aren't supported: create the campaign repo again without the SHA-256 option.";
            }
            if (o.Contains("repository not found") || o.Contains("does not appear to be a git repository") || o.Contains("not found"))
            {
                return "The repo wasn't found: check the address.";
            }
            if (o.Contains("permission denied (publickey)") || o.Contains("access denied") || o.Contains("could not read from remote"))
            {
                return "This player's key isn't added to the repo yet: send the public key to the campaign owner.";
            }
            if (o.Contains("read only") || o.Contains("read-only") || o.Contains("write access"))
            {
                return "The key was added without write access: the owner should tick 'Allow write access'.";
            }
            if (o.Contains("could not resolve hostname") || o.Contains("network is unreachable") || o.Contains("timed out"))
            {
                return "No connection to the server.";
            }
            return (output ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).FirstOrDefault() ?? "";
        }
    }
}
