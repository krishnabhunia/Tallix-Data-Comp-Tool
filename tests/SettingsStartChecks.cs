using System;
using System.Collections.Generic;
using System.Configuration;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;

namespace SPI_Data_Comp_Tool
{
    /// <summary>
    /// The real start-up path, which fixtures read through a mapped configuration cannot show: a throwaway
    /// copy of this app, in its own temporary folder, starts with a user.config that an earlier update left
    /// unreadable. Every step is a new process, as a start is, and uses the real settings provider.
    /// .NET keys a settings folder by the path of the exe, so the copy's folder is new: no settings of an
    /// installed or development copy are read or changed, and the copy's folders are removed afterwards.
    /// </summary>
    internal static class SettingsStartChecks
    {
        internal const string ChildCommand = "--check-settings-start";
        private const string FolderPrefix = "tallix-settings-start-";

        /// <summary>Exactly what the updater of 4.10.0 and earlier wrote into a user.config that already existed.</summary>
        internal static readonly string Damaged = string.Join(Environment.NewLine, new[]
        {
            "<configuration>",
            "  <userSettings>",
            "    <SPI_Data_Comp_Tool.Properties.Settings>",
            "      <setting name=\"ProfilePathUser\" serializeAs=\"String\"><value>kept profile.json</value></setting>",
            "      <setting name=\"RuleFilePath\" serializeAs=\"String\"><value></value></setting>",
            "      <setting name=\"EPPlus_Excel_Save\" serializeAs=\"String\"><value>False</value></setting>",
            "      <setting name=\"XL_Excel_Save\" serializeAs=\"String\"><value>True</value></setting>",
            "    </SPI_Data_Comp_Tool.Properties.Settings>",
            "  </userSettings>",
            "</configuration>",
        });

        public static int Run(string outputFile)
        {
            var lines = new List<string>();
            try
            {
                if (IsMono)
                {
                    // Mono keeps settings per product, not per copy of the exe, and its reader accepts the
                    // damaged layout: the steps would touch shared settings and prove nothing.
                    lines.Add("SKIP This check needs the .NET Framework settings provider; it runs on Windows.");
                    File.WriteAllLines(outputFile, lines);
                    return 0;
                }
                Check(message => lines.Add("PASS " + message));
                File.WriteAllLines(outputFile, lines);
                return 0;
            }
            catch (Exception ex)
            {
                lines.Add("FAIL " + ex);
                File.WriteAllLines(outputFile, lines);
                return 1;
            }
        }

        private static bool IsMono { get { return Type.GetType("Mono.Runtime") != null; } }

        private static void Check(Action<string> passed)
        {
            string exe = Assembly.GetExecutingAssembly().Location;
            string folder = Path.Combine(Path.GetTempPath(), FolderPrefix + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                string copy = Path.Combine(folder, Path.GetFileName(exe));
                File.Copy(exe, copy);
                if (File.Exists(exe + ".config")) File.Copy(exe + ".config", copy + ".config");
                // A build whose libraries are not embedded in the exe needs them beside the copy.
                if (!Assembly.GetExecutingAssembly().GetManifestResourceNames().Any(x => x.StartsWith("costura.", StringComparison.OrdinalIgnoreCase)))
                    foreach (string library in Directory.GetFiles(Path.GetDirectoryName(exe), "*.dll"))
                        File.Copy(library, Path.Combine(folder, Path.GetFileName(library)));

                RunStep(copy, "plant");
                try
                {
                    IList<string> probe = RunStep(copy, "probe");
                    Require(probe.Any(x => x.StartsWith("REJECTED ", StringComparison.Ordinal) && x.Contains("'setting'")),
                        "Reading a setting from the damaged user.config did not fail with \"Unrecognized element 'setting'\": " + string.Join(" | ", probe));
                    passed("A new process that reads a setting from a user.config left by an earlier update fails with \"Unrecognized element 'setting'\", as reported.");

                    IList<string> start = RunStep(copy, "start");
                    Require(HasValues(start) && start.Contains("REPAIRED True") && start.Contains("LAYOUT readable"),
                        "Start-up did not rebuild the damaged user.config and load its values: " + string.Join(" | ", start));
                    passed("Start-up rebuilds that user.config before the first setting is read: update preferences load and every saved value is unchanged.");

                    IList<string> again = RunStep(copy, "start");
                    Require(HasValues(again) && again.Contains("REPAIRED False") && again.Contains("LAYOUT readable"),
                        "The next start changed the rebuilt user.config or lost a value: " + string.Join(" | ", again));
                    passed("The next start finds nothing to rebuild and reads the same values.");
                }
                finally { RunStep(copy, "clean"); }
            }
            finally
            {
                try { Directory.Delete(folder, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static bool HasValues(IList<string> lines)
        {
            return lines.Contains("INITIALIZED True") && lines.Contains("PROFILE [kept profile.json]") && lines.Contains("RULES []")
                && lines.Contains("EPPLUS False") && lines.Contains("EXCEL True");
        }

        private static IList<string> RunStep(string copy, string step)
        {
            string log = Path.Combine(Path.GetDirectoryName(copy), step + "-" + Guid.NewGuid().ToString("N") + ".txt");
            var start = new ProcessStartInfo(copy, ChildCommand + " \"" + log + "\" " + step)
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(copy),
            };
            using (var process = Process.Start(start))
            {
                if (!process.WaitForExit(60000))
                {
                    try { process.Kill(); }
                    catch (InvalidOperationException) { }
                    throw new InvalidOperationException("The start-up copy did not finish its \"" + step + "\" step.");
                }
                string[] lines = File.Exists(log) ? File.ReadAllLines(log) : new string[0];
                Require(process.ExitCode == 0 && lines.Length > 0,
                    "The \"" + step + "\" step of the start-up copy failed (exit " + process.ExitCode + "): " + string.Join(" | ", lines));
                return lines;
            }
        }

        /// <summary>One step inside the throwaway copy. It refuses to run anywhere else, so it can never
        /// write to or remove the settings of a real copy of the app.</summary>
        public static int RunChild(string log, string step)
        {
            var lines = new List<string>();
            int exit = 1;
            try
            {
                string folder = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                string name = Path.GetFileName(folder);
                char[] separators = { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };
                if (name.Length != FolderPrefix.Length + 32 || !name.StartsWith(FolderPrefix, StringComparison.Ordinal) ||
                    !string.Equals(Path.GetFullPath(Path.GetDirectoryName(folder)).TrimEnd(separators),
                        Path.GetFullPath(Path.GetTempPath()).TrimEnd(separators), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("This step runs only in the temporary copy made by --check-settings-repair.");
                if (IsMono) throw new InvalidOperationException("This step needs the .NET Framework settings provider.");
                // Opening does not read any setting; it only says where this copy keeps them.
                string config = ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoamingAndLocal).FilePath;
                string identity = Path.GetDirectoryName(Path.GetDirectoryName(config));
                lines.Add("CONFIG " + config);
                // The settings folder must be the one .NET derives from this copy's own path, under the
                // user's local application data; anything else could belong to another copy.
                string local = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)).TrimEnd(separators);
                if (Path.GetFileName(identity).IndexOf("_Url_", StringComparison.Ordinal) < 0 ||
                    !Path.GetFullPath(identity).StartsWith(local + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(Path.GetFileName(config), "user.config", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The copy's settings folder is not keyed by its own path: " + config);
                if (step == "plant")
                {
                    if (Directory.Exists(identity)) throw new InvalidOperationException("The copy already has a settings folder.");
                    Directory.CreateDirectory(Path.GetDirectoryName(config));
                    File.WriteAllText(config, Damaged);
                    exit = 0;
                }
                else if (step == "probe")
                {
                    // What 4.10.0 does first: read a setting.
                    try { lines.Add("READ [" + Properties.Settings.Default.ProfilePathUser + "]"); }
                    catch (Exception ex)
                    {
                        var messages = new List<string>();
                        for (Exception current = ex; current != null; current = current.InnerException)
                            messages.Add(current.GetType().Name + ": " + current.Message.Replace("\r", " ").Replace("\n", " "));
                        lines.Add("REJECTED " + string.Join(" <- ", messages));
                    }
                    exit = 0;
                }
                else if (step == "start")
                {
                    // The same call normal start-up makes, before anything else has read a setting.
                    UpdatePreferences.Initialize();
                    lines.Add("INITIALIZED " + UpdatePreferences.IsInitialized);
                    lines.Add("REPAIRED " + UpdatePreferences.LayoutRepaired);
                    lines.Add("PROFILE [" + Properties.Settings.Default.ProfilePathUser + "]");
                    lines.Add("RULES [" + Properties.Settings.Default.RuleFilePath + "]");
                    lines.Add("EPPLUS " + Properties.Settings.Default.EPPlus_Excel_Save);
                    lines.Add("EXCEL " + Properties.Settings.Default.XL_Excel_Save);
                    lines.Add("LAYOUT " + (UpdatePreferences.HasUnreadableLayout(UpdatePreferences.ParseXml(File.ReadAllText(config))) ? "unreadable" : "readable"));
                    exit = 0;
                }
                else if (step == "clean")
                {
                    // Only the two folders that belong to this copy: its settings and its update preferences.
                    Version version;
                    if (Directory.Exists(identity) && Version.TryParse(Path.GetFileName(Path.GetDirectoryName(config)), out version))
                        Directory.Delete(identity, true);
                    string storage = UpdatePreferences.GetStorageDirectory(folder);
                    if (Directory.Exists(storage)) Directory.Delete(storage, true);
                    exit = 0;
                }
                else throw new InvalidOperationException("Unknown step.");
            }
            catch (Exception ex)
            {
                exit = 1;
                lines.Add("FAIL " + ex.ToString().Replace("\r", " ").Replace("\n", " "));
            }
            File.WriteAllLines(log, lines);
            return exit;
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
