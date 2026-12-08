using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace FlowsAsCode.AppCode
{
    /// <summary>
    /// What a build run produced
    /// </summary>
    public class BuildResult
    {
        /// <summary>
        /// The command as typed by the user or read from the links file
        /// </summary>
        public string Command { get; set; }
        /// <summary>
        /// Exit code of the shell: 0 means the build succeeded
        /// </summary>
        public int ExitCode { get; set; }
        /// <summary>
        /// Folder the command ran in
        /// </summary>
        public string Folder { get; set; }
        /// <summary>
        /// Standard output and standard error, interleaved as they were printed
        /// </summary>
        public string Output { get; set; }
        /// <summary>
        /// True when the command ended with exit code 0 before the timeout
        /// </summary>
        public bool Succeeded => ExitCode == 0 && !TimedOut;
        /// <summary>
        /// True when the command was stopped after <see cref="BuildRunner.Timeout"/>
        /// </summary>
        public bool TimedOut { get; set; }
    }

    /// <summary>Runs the build command of the repo (npm run build, python build.py...) and captures what it prints</summary>
    public static class BuildRunner
    {
        public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(10);

        /// <summary>
        /// Runs a command through cmd.exe (sh outside Windows) in a folder and waits for it.
        /// Throws <see cref="System.IO.DirectoryNotFoundException"/> when the folder doesn't exist.
        /// </summary>
        /// <param name="onOutputLine">Called on a background thread for each line printed, to show progress</param>
        public static BuildResult Run(string command, string folder, Action<string> onOutputLine = null)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                throw new DirectoryNotFoundException($"The build folder '{folder}' doesn't exist. Set it in Settings > Build folder...");
            }

            var output = new StringBuilder();
            var isWindows = Environment.OSVersion.Platform == PlatformID.Win32NT;
            var startInfo = new ProcessStartInfo
            {
                FileName = isWindows ? "cmd.exe" : "/bin/sh",
                Arguments = isWindows ? $"/d /s /c \"{command}\"" : $"-c \"{command.Replace("\"", "\\\"")}\"",
                WorkingDirectory = folder,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            using (var process = new Process { StartInfo = startInfo })
            {
                void Append(string line)
                {
                    if (line == null) return;
                    lock (output) output.AppendLine(line);
                    onOutputLine?.Invoke(line);
                }

                process.OutputDataReceived += (s, e) => Append(e.Data);
                process.ErrorDataReceived += (s, e) => Append(e.Data);
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                var timedOut = !process.WaitForExit((int)Timeout.TotalMilliseconds);
                if (timedOut)
                {
                    try { process.Kill(); } catch (Exception) { /* already exited */ }
                }
                else
                {
                    // Lets the asynchronous readers finish
                    process.WaitForExit();
                }

                lock (output)
                {
                    return new BuildResult
                    {
                        Command = command,
                        Folder = folder,
                        ExitCode = timedOut ? -1 : process.ExitCode,
                        TimedOut = timedOut,
                        Output = output.ToString()
                    };
                }
            }
        }
    }
}
