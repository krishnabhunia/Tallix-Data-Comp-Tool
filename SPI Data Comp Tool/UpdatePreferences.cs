using System;
using System.Collections.Generic;
using System.Configuration;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Newtonsoft.Json;

namespace SPI_Data_Comp_Tool
{
    // Only preferences are retained here. Connection profiles and database passwords are never copied.
    internal sealed class UpdatePreferenceSnapshot
    {
        [JsonProperty(Required = Required.Always)] public int Schema { get; set; } = 1;
        [JsonProperty(Required = Required.AllowNull)] public string ProfilePathUser { get; set; }
        [JsonProperty(Required = Required.AllowNull)] public string RuleFilePath { get; set; }
        [JsonProperty(Required = Required.Always)] public bool EPPlus_Excel_Save { get; set; } = true;
        [JsonProperty(Required = Required.Always)] public bool XL_Excel_Save { get; set; }
        [JsonProperty(Required = Required.Always)] public UpdateChannel Channel { get; set; }
    }

    internal static class UpdatePreferences
    {
        internal const string SettingsSection = "SPI_Data_Comp_Tool.Properties.Settings";
        internal const int MaximumLegacyPreferenceBytes = 16384;
        internal static readonly string[] MigratedNames = { "ProfilePathUser", "RuleFilePath", "EPPlus_Excel_Save", "XL_Excel_Save" };
        private static bool initialized;
        private static UpdateChannel channel = UpdateChannel.Normal;
        private static string storageDirectory;
        private static string currentUserConfig;
        private static bool channelChanged;
        private static UpdatePreferenceSnapshot lastSaved;
        internal static bool IsInitialized { get { return initialized; } }
        /// <summary>True when start-up rebuilt the spacing of a user.config that an earlier update left unreadable.</summary>
        internal static bool LayoutRepaired { get; private set; }
        internal static string InitializationWarning { get; private set; } = string.Empty;

        public static UpdateChannel Channel
        {
            get { return channel; }
            set
            {
                if (!Enum.IsDefined(typeof(UpdateChannel), value)) throw new ArgumentOutOfRangeException(nameof(value));
                var previous = channel;
                bool previouslyChanged = channelChanged;
                channel = value;
                channelChanged = true;
                try
                {
                    SaveCurrent();
                    if (initialized) InitializationWarning = string.Empty;
                }
                catch { channel = previous; channelChanged = previouslyChanged; throw; }
            }
        }

        // Called on normal startup only, never by the helper or CI's UI smoke checks.
        public static void Initialize()
        {
            if (initialized) return;
            storageDirectory = ResolveStorageDirectory();
            string stableFile = Path.Combine(storageDirectory, "preferences.json");
            // Opening only locates the file: no setting is read until CaptureInMemory below.
            string currentConfig = ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoamingAndLocal).FilePath;
            currentUserConfig = currentConfig;
            // That first read fails on a user.config an earlier update left unreadable, and the
            // settings provider must not see the file in that state, so it is rebuilt before any read.
            RepairBeforeReading(currentConfig);
            // Existing current-version settings are authoritative. Never replace them by comparing
            // mtimes: another running instance may have saved a newer value during startup.
            if (!File.Exists(currentConfig) && File.Exists(stableFile))
            {
                Apply(ReadSnapshot(stableFile));
            }
            else if (!File.Exists(currentConfig))
            {
                // ApplicationSettingsBase.Upgrade would migrate every setting. Keep an explicit whitelist.
                foreach (string name in MigratedNames)
                {
                    object previous = ReadRepairing(() => Properties.Settings.Default.GetPreviousVersion(name));
                    if (previous != null) Properties.Settings.Default[name] = previous;
                }
            }
            string warning;
            channel = ResolveInitialChannel(stableFile, Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "SPI Data Comparison Tool", "updates.json"), out warning);
            InitializationWarning = warning;
            // A failed initialization must not later overwrite the last-good snapshot on exit.
            lastSaved = SavePersistedSnapshot(stableFile, currentUserConfig, CaptureInMemory(), null);
            // Reload the whitelist observed under the snapshot read handle. If a second instance
            // created user.config during migration, its actual persisted values win. Initialization
            // does not write user.config; normal edits already Save(), and apply bridges it prelaunch.
            if (File.Exists(currentUserConfig))
            {
                // Assigning even an equal Settings value marks it dirty. Reload keeps unrelated
                // preferences clean, so a later one-field save cannot publish stale startup fields.
                Properties.Settings.Default.Reload();
                channel = lastSaved.Channel;
            }
            else Apply(lastSaved);
            initialized = true;
        }

        // The earlier updater used one roaming file shared by all copies. Import its filter once,
        // only when this installation has no canonical snapshot. Its Beta meant stable + beta,
        // so that choice maps to All; its silent-install flag never enables the new manual flow.
        internal static UpdateChannel ResolveInitialChannel(string stableFile, string legacyFile, out string warning)
        {
            warning = string.Empty;
            UpdateApplyWorker.RejectReparsePoints(stableFile);
            bool exists;
            FileAttributes attributes = 0;
            try { attributes = File.GetAttributes(stableFile); exists = true; }
            catch (FileNotFoundException) { exists = false; }
            catch (DirectoryNotFoundException) { exists = false; }
            if (exists)
            {
                if ((attributes & FileAttributes.Directory) != 0)
                    throw new InvalidDataException("The saved update preferences path is not a file.");
                // A corrupt, locked, inaccessible or disappearing canonical file is an error,
                // not permission to replace a user's explicit choice with older defaults.
                return ReadSnapshot(stableFile).Channel;
            }
            try
            {
                UpdateApplyWorker.RejectReparsePoints(legacyFile);
                using (var file = new FileStream(legacyFile, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (file.Length > MaximumLegacyPreferenceBytes)
                        throw new InvalidDataException("The previous updater preferences exceed the size limit.");
                    using (var input = new StreamReader(file, new UTF8Encoding(false, true), true))
                    {
                        var text = new char[MaximumLegacyPreferenceBytes + 1];
                        int count = input.ReadBlock(text, 0, text.Length);
                        if (count > MaximumLegacyPreferenceBytes)
                            throw new InvalidDataException("The previous updater preferences exceed the size limit.");
                        return ParseLegacyChannel(new string(text, 0, count));
                    }
                }
            }
            catch (FileNotFoundException) { return UpdateChannel.Normal; }
            catch (DirectoryNotFoundException) { return UpdateChannel.Normal; }
            catch (Exception ex) when (ex is InvalidDataException || ex is IOException || ex is UnauthorizedAccessException ||
                ex is SecurityException || ex is JsonException || ex is DecoderFallbackException)
            {
                warning = "Previous updater preferences could not be read safely. New Release (Normal) is the fallback; " +
                    "check the filter in Settings > Update. The previous file was not changed.";
                return UpdateChannel.Normal;
            }
        }

        private static UpdateChannel ParseLegacyChannel(string text)
        {
            // Only the two original, scalar fields are accepted. Reject duplicate/unknown fields,
            // comments, arrays, malformed values and extra documents; never materialize a type name.
            if (Regex.IsMatch(text, @",\s*\}\s*\z"))
                throw new InvalidDataException("A trailing comma is not a valid previous updater preference.");
            using (var input = new StringReader(text))
            using (var reader = new JsonTextReader(input) { MaxDepth = 2, DateParseHandling = DateParseHandling.None })
            {
                if (!reader.Read() || reader.TokenType != JsonToken.StartObject)
                    throw new InvalidDataException("Previous updater preferences must be an object.");
                var names = new HashSet<string>(StringComparer.Ordinal);
                UpdateChannel? selected = null;
                while (reader.Read() && reader.TokenType != JsonToken.EndObject)
                {
                    if (reader.TokenType != JsonToken.PropertyName || reader.QuoteChar != '"')
                        throw new InvalidDataException("Invalid previous updater preference name.");
                    string name = (string)reader.Value;
                    if (!names.Add(name) || (name != "Channel" && name != "InstallSilently") || !reader.Read())
                        throw new InvalidDataException("Unexpected previous updater preference.");
                    if (name == "InstallSilently")
                    {
                        if (reader.TokenType != JsonToken.Boolean)
                            throw new InvalidDataException("Invalid previous automatic-install preference.");
                        // Deliberately do not persist, queue or execute this legacy automation flag.
                        continue;
                    }
                    string value = Convert.ToString(reader.Value, System.Globalization.CultureInfo.InvariantCulture);
                    // Json.NET also understands hexadecimal/octal integers. Only a literal JSON
                    // 0 or 1 is a previous enum value; the only other allowed field is Boolean.
                    bool integer = reader.TokenType == JsonToken.Integer &&
                        Regex.IsMatch(text, @":\s*[01]\s*[,}]", RegexOptions.CultureInvariant);
                    if (integer && value == "0") selected = UpdateChannel.Normal;
                    else if (integer && value == "1") selected = UpdateChannel.All;
                    else if (reader.TokenType == JsonToken.String && reader.QuoteChar == '"' &&
                        string.Equals(value, "Stable", StringComparison.OrdinalIgnoreCase)) selected = UpdateChannel.Normal;
                    else if (reader.TokenType == JsonToken.String && reader.QuoteChar == '"' &&
                        string.Equals(value, "Beta", StringComparison.OrdinalIgnoreCase)) selected = UpdateChannel.All;
                    else throw new InvalidDataException("Unsupported previous updater channel.");
                }
                if (reader.TokenType != JsonToken.EndObject || !selected.HasValue || reader.Read())
                    throw new InvalidDataException("Incomplete or additional previous updater preferences.");
                return selected.Value;
            }
        }

        public static void SaveCurrent()
        {
            if (!initialized) return;
            lastSaved = SavePersistedSnapshot(Path.Combine(storageDirectory, "preferences.json"), currentUserConfig,
                CaptureInMemory(), channelChanged ? (UpdateChannel?)channel : null);
            channel = lastSaved.Channel;
            channelChanged = false;
        }

        internal static UpdatePreferenceSnapshot Capture()
        {
            return lastSaved ?? CaptureInMemory();
        }

        private static UpdatePreferenceSnapshot CaptureInMemory()
        {
            return new UpdatePreferenceSnapshot
            {
                ProfilePathUser = Properties.Settings.Default.ProfilePathUser,
                RuleFilePath = Properties.Settings.Default.RuleFilePath,
                EPPlus_Excel_Save = Properties.Settings.Default.EPPlus_Excel_Save,
                XL_Excel_Save = Properties.Settings.Default.XL_Excel_Save,
                Channel = channel,
            };
        }

        // Settings forms already persist their four fields immediately. An idle second instance
        // must read that current disk state instead of publishing its stale Settings.Default cache.
        internal static UpdatePreferenceSnapshot SavePersistedSnapshot(string stableFile, string userConfig,
            UpdatePreferenceSnapshot fallback, UpdateChannel? explicitChannel)
        {
            UpdateApplyWorker.RejectReparsePoints(stableFile);
            Directory.CreateDirectory(Path.GetDirectoryName(stableFile));
            string lockPath = stableFile + ".lock";
            UpdateApplyWorker.RejectReparsePoints(lockPath);
            // Contention is reported safely, never handled by overwriting another instance's file.
            using (var gate = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                UpdatePreferenceSnapshot latest = File.Exists(stableFile) ? ReadSnapshot(stableFile) : null;
                UpdatePreferenceSnapshot result;
                UpdateApplyWorker.RejectReparsePoints(userConfig);
                if (File.Exists(userConfig))
                {
                    // Deny concurrent replacement while taking and publishing this short snapshot.
                    // This avoids a newer user.config being followed by an older preferences.json.
                    using (var input = new FileStream(userConfig, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        if (input.Length > 1048576) throw new InvalidDataException("The user configuration is unexpectedly large.");
                        using (var reader = new StreamReader(input, Encoding.UTF8, true, 4096, true))
                            result = ReadPersistedPreferences(reader.ReadToEnd());
                        result.Channel = explicitChannel ?? (latest == null ? fallback.Channel : latest.Channel);
                        WriteSnapshot(stableFile, result);
                    }
                }
                else
                {
                    result = latest ?? fallback;
                    result.Channel = explicitChannel ?? result.Channel;
                    WriteSnapshot(stableFile, result);
                }
                return result;
            }
        }

        private static UpdatePreferenceSnapshot ReadPersistedPreferences(string text)
        {
            var xml = ParseXml(text);
            if (xml.Root == null || xml.Root.Name != "configuration") throw new InvalidDataException("Invalid user configuration document.");
            var sections = xml.Root.Elements("userSettings").SelectMany(x => x.Elements(SettingsSection)).ToList();
            if (sections.Count > 1) throw new InvalidDataException("Duplicate preference sections are not supported.");
            var snapshot = new UpdatePreferenceSnapshot();
            var section = sections.SingleOrDefault();
            if (section == null) return snapshot;
            foreach (string name in MigratedNames)
            {
                var entries = section.Elements("setting").Where(x => (string)x.Attribute("name") == name).ToList();
                if (entries.Count > 1) throw new InvalidDataException("Duplicate preference values are not supported.");
                if (entries.Count == 0) continue;
                var value = entries[0].Element("value");
                if (value == null || value.Elements().Any()) throw new InvalidDataException("A preference value is malformed.");
                if (name == "ProfilePathUser") snapshot.ProfilePathUser = value.Value;
                else if (name == "RuleFilePath") snapshot.RuleFilePath = value.Value;
                else
                {
                    bool enabled;
                    if (!bool.TryParse(value.Value, out enabled)) throw new InvalidDataException("An Excel preference is not a Boolean value.");
                    if (name == "EPPlus_Excel_Save") snapshot.EPPlus_Excel_Save = enabled;
                    else snapshot.XL_Excel_Save = enabled;
                }
            }
            ValidateSnapshot(snapshot);
            return snapshot;
        }

        private static void Apply(UpdatePreferenceSnapshot snapshot)
        {
            ValidateSnapshot(snapshot);
            Properties.Settings.Default.ProfilePathUser = snapshot.ProfilePathUser ?? string.Empty;
            Properties.Settings.Default.RuleFilePath = snapshot.RuleFilePath ?? string.Empty;
            Properties.Settings.Default.EPPlus_Excel_Save = snapshot.EPPlus_Excel_Save;
            Properties.Settings.Default.XL_Excel_Save = snapshot.XL_Excel_Save;
            channel = snapshot.Channel;
        }

        internal static void ValidateSnapshot(UpdatePreferenceSnapshot snapshot)
        {
            if (snapshot == null || snapshot.Schema != 1 || !Enum.IsDefined(typeof(UpdateChannel), snapshot.Channel))
                throw new InvalidDataException("The saved update preferences have an unsupported format.");
            foreach (string value in new[] { snapshot.ProfilePathUser, snapshot.RuleFilePath })
                if (value != null && (value.Length > 32760 || value.IndexOf('\0') >= 0))
                    throw new InvalidDataException("A saved preference path is invalid.");
        }

        /// <summary>A Microsoft Store copy moves to a new versioned folder on every Store update, so its
        /// preferences are keyed by the package family instead of the folder; other copies keep the folder key.</summary>
        internal static string ResolveStorageDirectory()
        {
            string family = PackagedApp.FamilyName;
            return family != null ? GetPackageStorageDirectory(family)
                : GetStorageDirectory(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location));
        }

        internal static string GetPackageStorageDirectory(string packageFamilyName)
        {
            using (var sha = SHA256.Create())
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "SPI Data Comp Tool", "Updates", "package-" + BitConverter.ToString(
                        sha.ComputeHash(Encoding.UTF8.GetBytes(packageFamilyName.ToUpperInvariant()))).Replace("-", string.Empty).ToLowerInvariant());
        }

        internal static string GetStorageDirectory(string installationDirectory)
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SPI Data Comp Tool", "Updates", InstallationIdentity(installationDirectory));
        }

        internal static string InstallationIdentity(string installationDirectory)
        {
            string canonical = Path.GetFullPath(installationDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToUpperInvariant();
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(canonical))).Replace("-", string.Empty).ToLowerInvariant();
        }

        internal static UpdatePreferenceSnapshot ReadSnapshot(string path)
        {
            UpdateApplyWorker.RejectReparsePoints(path);
            var value = JsonConvert.DeserializeObject<UpdatePreferenceSnapshot>(ReadBoundedText(path, 131072),
                new JsonSerializerSettings { MissingMemberHandling = MissingMemberHandling.Error, MaxDepth = 8 });
            ValidateSnapshot(value);
            return value;
        }

        internal static void WriteSnapshot(string path, UpdatePreferenceSnapshot snapshot)
        {
            ValidateSnapshot(snapshot);
            string json = JsonConvert.SerializeObject(snapshot, Newtonsoft.Json.Formatting.Indented);
            if (Encoding.UTF8.GetByteCount(json) > 131072)
                throw new InvalidDataException("The preference snapshot exceeds its safe size limit; the previous file was retained.");
            AtomicWrite(path, json);
        }

        internal static void AtomicWrite(string path, string content)
        {
            UpdateApplyWorker.RejectReparsePoints(path);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(file, new UTF8Encoding(false))) writer.Write(content);
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        // Version-directory bridging also supports releases that predate the updater. No assumptions
        // about an Inno AppId or a new version's startup code are needed: the executable path is stable.
        internal static UpdateSettingsMigration PrepareMigration(string sourceConfig, string currentVersion,
            UpdateVersion target, UpdatePreferenceSnapshot snapshot, string backupDirectory, string allowedRoot = null,
            bool declareSettingsSections = false)
        {
            ValidateSnapshot(snapshot);
            string root = Path.GetFullPath(allowedRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            string source = Path.GetFullPath(sourceConfig);
            UpdateApplyWorker.RequireContained(root, source);
            UpdateApplyWorker.RejectReparsePoints(source);
            if (!string.Equals(Path.GetFileName(source), "user.config", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Path.GetFileName(Path.GetDirectoryName(source)), currentVersion, StringComparison.Ordinal))
                throw new InvalidDataException("The .NET preference location could not be validated; update was not applied.");
            string identity = Path.GetDirectoryName(Path.GetDirectoryName(source));
            string product = new string(Path.GetFileName(identity).Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
            if (!product.Contains("spidatacomp"))
                throw new InvalidDataException("The .NET preference location is not a Tallix application identity.");
            Version parsedCurrent;
            if (!Version.TryParse(currentVersion, out parsedCurrent) || parsedCurrent.ToString() != currentVersion || target == null)
                throw new InvalidDataException("The preference version is invalid.");
            string targetVersion = new Version(target.Major, target.Minor, target.Patch, 0).ToString();
            string destination = Path.Combine(identity, targetVersion, "user.config");
            UpdateApplyWorker.RequireContained(root, destination);
            UpdateApplyWorker.RejectReparsePoints(destination);
            string original = File.Exists(destination) ? ReadBoundedXmlText(destination) : null;
            var xml = original == null ? new XDocument(new XElement("configuration")) : ParseXml(original);
            if (xml.Root == null || xml.Root.Name != "configuration") throw new InvalidDataException("Invalid user configuration document.");
            // A single-exe portable copy has no .exe.config, so its user.config must declare its own
            // settings section, as .NET does when it writes settings without an exe configuration.
            if (declareSettingsSections) DeclareSettingsSections(xml.Root);
            var userGroups = xml.Root.Elements("userSettings").ToList();
            if (userGroups.Count > 1) throw new InvalidDataException("Duplicate user-settings groups are not supported.");
            var group = userGroups.SingleOrDefault();
            if (group == null) { group = new XElement("userSettings"); xml.Root.Add(group); }
            var sections = group.Elements(SettingsSection).ToList();
            if (sections.Count > 1) throw new InvalidDataException("Duplicate application-settings sections are not supported.");
            var section = sections.SingleOrDefault();
            if (section == null) { section = new XElement(SettingsSection); group.Add(section); }
            // Back up only the four known fields. Unknown fields remain in the destination document
            // but are never copied into a backup which could inadvertently contain a secret.
            var previous = new Dictionary<string, string>();
            string[] values = { snapshot.ProfilePathUser ?? string.Empty, snapshot.RuleFilePath ?? string.Empty,
                snapshot.EPPlus_Excel_Save.ToString(), snapshot.XL_Excel_Save.ToString() };
            for (int i = 0; i < MigratedNames.Length; i++)
            {
                string name = MigratedNames[i];
                var matches = section.Elements("setting").Where(x => (string)x.Attribute("name") == name).ToList();
                if (matches.Count > 1) throw new InvalidDataException("Duplicate preference values are not supported.");
                var setting = matches.SingleOrDefault();
                previous[name] = setting == null ? null : (string)setting.Element("value");
                if (setting == null) { setting = new XElement("setting", new XAttribute("name", name)); section.Add(setting); }
                setting.SetAttributeValue("serializeAs", "String");
                setting.ReplaceNodes(new XElement("value", values[i]));
            }
            AtomicWrite(Path.Combine(backupDirectory, "previous-target-preferences.json"), JsonConvert.SerializeObject(previous, Newtonsoft.Json.Formatting.Indented));
            // An existing file keeps its own line breaks while the replaced settings get none.
            // Rebuild the spacing so that the file is the same whether or not it existed.
            NormalizeLayout(xml);
            string replacement = xml.ToString();
            if (HasUnreadableLayout(ParseXml(replacement)))
                throw new InvalidDataException("The migrated preferences could not be written in a layout .NET can read; update was not applied.");
            return new UpdateSettingsMigration(destination, original, replacement);
        }

        // The .NET Framework settings reader leaves </value> one node early. With "</value></setting>"
        // on one line it then skips the closing tag and reads the next setting as a child of the
        // first: "Unrecognized element 'setting'". A line break after </value> is what it expects.
        internal static bool HasUnreadableLayout(XDocument xml)
        {
            return xml.Descendants("setting").Any(x => x.LastNode is XElement);
        }

        /// <summary>Removes the spacing between elements (never inside a value) so that writing the
        /// document indents every element again, as the .NET settings writer does.</summary>
        internal static void NormalizeLayout(XDocument xml)
        {
            var spacing = xml.Nodes().OfType<XText>().ToList();
            foreach (var element in xml.Descendants().Where(x => !x.AncestorsAndSelf("value").Any()))
                spacing.AddRange(element.Nodes().OfType<XText>().Where(x => !(x is XCData) && string.IsNullOrWhiteSpace(x.Value)));
            foreach (var text in spacing) text.Remove();
        }

        /// <summary>Rebuilds the spacing of a user.config that an update made by 4.10.0 or earlier left
        /// unreadable (it rewrote settings in a file that already existed: a beta followed by the normal
        /// release with the same number, or a version used before). Values are not changed; a file
        /// that is not in exactly that state, or that changed meanwhile, is left alone.</summary>
        internal static bool RepairLayout(string userConfig, string allowedRoot = null)
        {
            string root = Path.GetFullPath(allowedRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            string path = Path.GetFullPath(userConfig);
            if (!string.Equals(Path.GetFileName(path), "user.config", StringComparison.OrdinalIgnoreCase)) return false;
            UpdateApplyWorker.RequireContained(root, path);
            UpdateApplyWorker.RejectReparsePoints(path);
            if (!File.Exists(path)) return false;
            string original = ReadBoundedXmlText(path);
            var xml = ParseXml(original);
            if (xml.Root == null || xml.Root.Name != "configuration" || !HasUnreadableLayout(xml)) return false;
            NormalizeLayout(xml);
            string repaired = xml.ToString();
            // Only spacing between elements may differ: compare both documents without it.
            var before = ParseXml(original);
            var after = ParseXml(repaired);
            if (HasUnreadableLayout(after)) return false;
            NormalizeLayout(before);
            NormalizeLayout(after);
            if (!XNode.DeepEquals(before.Root, after.Root)) return false;
            // Do not overwrite a settings change another copy saved while this one was reading.
            if (!string.Equals(ReadBoundedXmlText(path), original, StringComparison.Ordinal)) return false;
            AtomicWrite(path, repaired);
            return true;
        }

        /// <summary>Runs a settings read. When .NET rejects a user.config that <see cref="RepairLayout"/>
        /// can rebuild, the file is rebuilt once and the read runs again; any other error is unchanged.</summary>
        internal static T ReadRepairing<T>(Func<T> read, string allowedRoot = null)
        {
            try { return read(); }
            catch (ConfigurationErrorsException ex) when (TryRepair(ex, allowedRoot)) { return read(); }
        }

        private static bool TryRepair(Exception error, string allowedRoot)
        {
            for (Exception current = error; current != null; current = current.InnerException)
            {
                var rejected = current as ConfigurationErrorsException;
                if (rejected == null || string.IsNullOrEmpty(rejected.Filename)) continue;
                try
                {
                    if (!RepairLayout(rejected.Filename, allowedRoot)) continue;
                    LayoutRepaired = true;
                    return true;
                }
                // A file that cannot be rebuilt safely keeps the original error and its warning.
                catch (Exception ex) when (IsRepairFailure(ex)) { }
            }
            return false;
        }

        /// <summary>Rebuilds this version's user.config when it has the layout .NET cannot read. It is
        /// decided from the file itself, before the settings provider reads it; a file that cannot be
        /// rebuilt safely is left alone, and start-up then reports it as before.</summary>
        internal static void RepairBeforeReading(string userConfig, string allowedRoot = null)
        {
            try { if (RepairLayout(userConfig, allowedRoot)) LayoutRepaired = true; }
            catch (Exception ex) when (IsRepairFailure(ex)) { }
        }

        private static bool IsRepairFailure(Exception ex)
        {
            return ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException ||
                ex is InvalidDataException || ex is XmlException || ex is ArgumentException || ex is NotSupportedException;
        }

        private const string SystemAssembly = "System, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";

        internal static void DeclareSettingsSections(XElement configuration)
        {
            var declarations = configuration.Elements("configSections").ToList();
            if (declarations.Count > 1) throw new InvalidDataException("Duplicate configuration declarations are not supported.");
            XElement sections = declarations.SingleOrDefault();
            if (sections == null) { sections = new XElement("configSections"); configuration.AddFirst(sections); }
            else if (configuration.Elements().First() != sections) throw new InvalidDataException("Configuration declarations must come first.");
            var groups = sections.Elements("sectionGroup").Where(x => (string)x.Attribute("name") == "userSettings").ToList();
            if (groups.Count > 1) throw new InvalidDataException("Duplicate user-settings declarations are not supported.");
            XElement group = groups.SingleOrDefault();
            if (group == null)
            {
                group = new XElement("sectionGroup", new XAttribute("name", "userSettings"),
                    new XAttribute("type", "System.Configuration.UserSettingsGroup, " + SystemAssembly));
                sections.Add(group);
            }
            if (!group.Elements("section").Any(x => (string)x.Attribute("name") == SettingsSection))
                group.Add(new XElement("section", new XAttribute("name", SettingsSection),
                    new XAttribute("type", "System.Configuration.ClientSettingsSection, " + SystemAssembly),
                    new XAttribute("allowExeDefinition", "MachineToLocalUser"), new XAttribute("requirePermission", "false")));
        }

        internal static string ReadBoundedXmlText(string path)
        {
            return ReadBoundedText(path, 1048576);
        }

        internal static string ReadBoundedText(string path, int maximumBytes)
        {
            RejectMissingPath(path);
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (file.Length > maximumBytes) throw new InvalidDataException("The update configuration is unexpectedly large.");
                using (var reader = new StreamReader(file, Encoding.UTF8, true))
                {
                    var buffer = new char[maximumBytes + 1];
                    int count = reader.ReadBlock(buffer, 0, buffer.Length);
                    if (count > maximumBytes) throw new InvalidDataException("The update configuration exceeds its size limit.");
                    return new string(buffer, 0, count);
                }
            }
        }

        private static void RejectMissingPath(string path)
        {
            UpdateApplyWorker.RejectReparsePoints(path);
            if (!File.Exists(path)) throw new FileNotFoundException("The update configuration is unavailable.");
        }

        internal static XDocument ParseXml(string text)
        {
            using (var input = new StringReader(text))
            using (var reader = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1048576,
            })) return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        }
    }

    internal sealed class UpdateSettingsMigration
    {
        private readonly string destination;
        private readonly string original;
        private readonly string replacement;
        private bool applied;
        internal UpdateSettingsMigration(string destination, string original, string replacement)
        { this.destination = destination; this.original = original; this.replacement = replacement; }
        internal void Apply()
        {
            // Do not overwrite a concurrent settings edit made after the migration was prepared.
            string current = File.Exists(destination) ? UpdatePreferences.ReadBoundedXmlText(destination) : null;
            if (!string.Equals(current, original, StringComparison.Ordinal)) throw new IOException("Settings changed while the update was prepared.");
            UpdatePreferences.AtomicWrite(destination, replacement);
            applied = true;
        }
        internal void Rollback()
        {
            if (!applied) return;
            if (!File.Exists(destination) || UpdatePreferences.ReadBoundedXmlText(destination) != replacement)
                throw new IOException("Settings were changed after migration; the update did not overwrite that change.");
            if (original == null) File.Delete(destination);
            else UpdatePreferences.AtomicWrite(destination, original);
            applied = false;
        }
    }
}
