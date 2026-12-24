using Playnite.Common;
using Playnite.SDK;
using Playnite.SDK.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Playnite.Emulators
{
    public class Emulation : IEmulationAPI
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        private static string emulatorDefDir => Path.Combine(PlaynitePaths.ProgramPath, "Emulation", "Emulators");

        internal static T ReadYamlFileOrArchive<T>(string programPath, string relativePath) where T : class
        {
            var loosePath = Path.Combine(programPath, relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(loosePath))
            {
                return Serialization.FromYamlFile<T>(loosePath);
            }

            var archivePath = ArchivedFiles.ArchivePath(programPath, ArchivedFiles.EmulatorSheetsFileName);
            if (ArchivedFiles.TryReadText(archivePath, relativePath, out var yaml))
            {
                return Serialization.FromYaml<T>(yaml);
            }

            return null;
        }

        internal static List<EmulatedPlatform> ReadPlatforms(string programPath)
        {
            return ReadYamlFileOrArchive<List<EmulatedPlatform>>(programPath, "Emulation/Platforms.yaml");
        }

        internal static List<EmulatedRegion> ReadRegions(string programPath)
        {
            return ReadYamlFileOrArchive<List<EmulatedRegion>>(programPath, "Emulation/Regions.yaml");
        }

        public const string StartupScriptFileName = "startGame.ps1";
        public const string GameImportScriptFileName = "importGames.ps1";

        #region IEmulationAPI

        IList<EmulatedPlatform> IEmulationAPI.Platforms => Platforms.GetClone();
        IList<EmulatedRegion> IEmulationAPI.Regions => Regions.GetClone();
        IList<EmulatorDefinition> IEmulationAPI.Emulators => Definitions.GetClone();

        EmulatedPlatform IEmulationAPI.GetPlatform(string platformsId)
        {
            return GetPlatform(platformsId).GetClone();
        }

        EmulatedRegion IEmulationAPI.GetRegion(string regionId)
        {
            return GetRegion(regionId).GetClone();
        }

        EmulatorDefinition IEmulationAPI.GetEmulator(string emulatorDefinitionId)
        {
            return GetDefition(emulatorDefinitionId).GetClone();
        }

        #endregion IEmulationAPI

        private static List<EmulatedPlatform> platforms;
        public static IList<EmulatedPlatform> Platforms
        {
            get
            {
                if (platforms != null)
                {
                    return platforms;
                }

                try
                {
                    platforms = ReadPlatforms(PlaynitePaths.ProgramPath);
                    if (platforms == null)
                    {
                        logger.Error("Emulation platforms file not found!");
                        platforms = new List<EmulatedPlatform>();
                    }
                }
                catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
                {
                    platforms = new List<EmulatedPlatform>();
                    logger.Error(e, $"Failed to emulated platforms list.");
                }

                return platforms.AsReadOnly();
            }
        }

        public static EmulatedPlatform GetPlatform(string platformsId)
        {
            return Platforms.FirstOrDefault(a => a.Id == platformsId);
        }

        public static EmulatedPlatform GetPlatformByDatabase(string databaseName)
        {
            return Platforms.FirstOrDefault(a => a.Databases?.ContainsString(databaseName, StringComparison.OrdinalIgnoreCase) == true);
        }

        private static List<EmulatedRegion> regions;
        public static IList<EmulatedRegion> Regions
        {
            get
            {
                if (regions != null)
                {
                    return regions;
                }

                try
                {
                    regions = ReadRegions(PlaynitePaths.ProgramPath);
                    if (regions == null)
                    {
                        logger.Error("Emulation regions file not found!");
                        regions = new List<EmulatedRegion>();
                    }
                }
                catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
                {
                    regions = new List<EmulatedRegion>();
                    logger.Error(e, $"Failed to emulated regions list.");
                }

                return regions.AsReadOnly();
            }
        }

        public static EmulatedRegion GetRegion(string regionsId)
        {
            return Regions.FirstOrDefault(a => a.Id == regionsId);
        }

        public static EmulatedRegion GetRegionByCode(string code)
        {
            return Regions.FirstOrDefault(a => a.Codes.ContainsString(code, StringComparison.OrdinalIgnoreCase));
        }

        private static List<EmulatorDefinition> definitions;
        public static IList<EmulatorDefinition> Definitions
        {
            get
            {
                if (definitions != null)
                {
                    return definitions;
                }

                definitions = new List<EmulatorDefinition>();
                var archivePath = ArchivedFiles.ArchivePath(PlaynitePaths.ProgramPath, ArchivedFiles.EmulatorSheetsFileName);
                var entryPrefix = "Emulation/Emulators/";
                try
                {
                    // A loose emulator.yaml (the user's own emulator or a sheet they changed) wins over the zip.
                    var manifests = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    if (Directory.Exists(emulatorDefDir))
                    {
                        foreach (var dir in Directory.GetDirectories(emulatorDefDir))
                        {
                            var name = Path.GetFileName(dir);
                            var manifest = Path.Combine(dir, "emulator.yaml");
                            manifests[name] = File.Exists(manifest) ? manifest : null;
                        }
                    }

                    foreach (var entry in ArchivedFiles.EntryNames(archivePath))
                    {
                        var normal = entry.Replace('\\', '/');
                        if (!normal.StartsWith(entryPrefix, StringComparison.OrdinalIgnoreCase) ||
                            !normal.EndsWith("/emulator.yaml", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var rest = normal.Substring(entryPrefix.Length);
                        var slash = rest.IndexOf('/');
                        if (slash > 0 && rest.Length == slash + "/emulator.yaml".Length)
                        {
                            var name = rest.Substring(0, slash);
                            if (!manifests.ContainsKey(name))
                            {
                                manifests[name] = null;
                            }
                        }
                    }

                    foreach (var pair in manifests)
                    {
                        var name = pair.Key;
                        var manifest = pair.Value;
                        var entry = entryPrefix + name + "/emulator.yaml";
                        try
                        {
                            EmulatorDefinition data;
                            if (manifest != null)
                            {
                                data = Serialization.FromYamlFile<EmulatorDefinition>(manifest);
                            }
                            else if (ArchivedFiles.TryReadText(archivePath, entry, out var yaml))
                            {
                                data = Serialization.FromYaml<EmulatorDefinition>(yaml);
                            }
                            else
                            {
                                logger.Error($"Failed to load emulator definition file {Path.Combine(emulatorDefDir, name, "emulator.yaml")}");
                                continue;
                            }

                            data.DirectoryName = name;
                            definitions.Add(data);
                        }
                        catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
                        {
                            logger.Error(e, $"Failed to load emulator definition file {manifest ?? entry}");
                        }
                    }
                }
                catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
                {
                    definitions = new List<EmulatorDefinition>();
                    logger.Error(e, "Failed to load emulator definitions.");
                }

                return definitions.AsReadOnly();
            }
        }

        public static EmulatorDefinition GetDefition(string emulatorId)
        {
            if (emulatorId.IsNullOrEmpty())
            {
                return null;
            }

            return Definitions.FirstOrDefault(a => a.Id == emulatorId);
        }

        public static EmulatorDefinitionProfile GetProfile(string emulatorId, string profileName)
        {
            if (emulatorId.IsNullOrEmpty())
            {
                return null;
            }

            return Definitions.FirstOrDefault(a => a.Id == emulatorId)?.Profiles?.FirstOrDefault(a => a.Name == profileName);
        }

        public static bool IsEmuProfileValid(SDK.Models.Emulator emulator, string profileId)
        {
            if (profileId.StartsWith(SDK.Models.CustomEmulatorProfile.ProfilePrefix))
            {
                return emulator.CustomProfiles?.Any(a => a.Id == profileId) == true;
            }
            else
            {
                return GetProfile(emulator.BuiltInConfigId, profileId) != null;
            }
        }

        public static string GetExecutable(string directory, EmulatorDefinitionProfile profile, bool relative)
        {
            if (!Directory.Exists(directory))
            {
                throw new Exception($"{directory} not found.");
            }

            var fileEnumerator = new SafeFileEnumerator(directory, "*.*", SearchOption.AllDirectories);
            foreach (var file in fileEnumerator)
            {
                if (file.Attributes.HasFlag(FileAttributes.Directory))
                {
                    continue;
                }

                var relativePath = file.FullName.Replace(Path.GetDirectoryName(file.FullName), "").Trim(Path.DirectorySeparatorChar);
                var regex = new Regex(profile.StartupExecutable, RegexOptions.IgnoreCase);
                if (regex.IsMatch(relativePath))
                {
                    if (relative)
                    {
                        return relativePath;
                    }
                    else
                    {
                        return file.FullName;
                    }
                }
            }

            return null;
        }

        public static string GetStartupScriptPath(EmulatorDefinition emulator)
        {
            return Path.Combine(emulatorDefDir, emulator.DirectoryName, "startGame.ps1");
        }

        public static string GetGameImportScriptPath(EmulatorDefinition emulator)
        {
            return Path.Combine(emulatorDefDir, emulator.DirectoryName, "importGames.ps1");
        }
    }
}
