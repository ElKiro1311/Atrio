using Playnite.API;
using Playnite.Database;
using Playnite.Controllers;
using Playnite.Scripting;
using Playnite.SDK;
using Playnite.SDK.Plugins;
using Playnite.Settings;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Playnite.Common;
using Playnite.SDK.Models;
using Playnite.SDK.Events;

namespace Playnite.Plugins
{
    public class ExtensionsStatusBinder
    {
        public class Status : ObservableObject
        {
            private bool isInstalled;
            public bool IsInstalled { get => isInstalled; set => SetValue(ref isInstalled, value); }
        }

        public Status this[string pluginId]
        {
            get
            {
                var plugin = PlayniteApplication.Current.Extensions?.Plugins.FirstOrDefault(a => a.Value.Description.Id == pluginId).Value;
                return new Status { IsInstalled = plugin != null };
            }

            set { throw new NotSupportedException(); }
        }
    }

    public class LoadedPlugin
    {
        public Plugin Plugin { get; }
        public ExtensionManifest Description { get; }
        public string PluginIcon { get; }

        public LoadedPlugin(Plugin plugin, ExtensionManifest description)
        {
            Plugin = plugin;
            Description = description;
            if (!string.IsNullOrEmpty(description.Icon))
            {
                PluginIcon = Path.Combine(Path.GetDirectoryName(description.DescriptionPath), description.Icon);
            }
        }
    }

    public enum AddonLoadError
    {
        None,
        Uknown,
        SDKVersion
    }

    public class ExtensionFactory : ObservableObject, IDisposable
    {
        private static ILogger logger = LogManager.GetLogger();
        private readonly IGameDatabase database;
        private readonly GameControllerFactory controllers;
        private readonly Func<ExtensionManifest, IPlayniteAPI> apiGenerator;
        private readonly bool deferAddons;

        private class DeferredPlugin
        {
            public LoadedPlugin Loaded;
            public readonly List<Action> Pending = new List<Action>();
            public bool Ready;
            public bool Loading;
            public bool Disposed;
        }

        private readonly Dictionary<Guid, DeferredPlugin> deferredPlugins = new Dictionary<Guid, DeferredPlugin>();
        private readonly object deferredLock = new object();
        private readonly System.Threading.ManualResetEventSlim deferredIdle = new System.Threading.ManualResetEventSlim(true);
        private System.Windows.Threading.DispatcherTimer deferredTimer;
        private DateTime deferredLastTickUtc;
        private TimeSpan deferredLastCpu;
        private DateTime deferredQuietSinceUtc;
        // A Stopwatch timestamp: changing the clock of the computer must not move the deadline.
        private long deferredWaitStarted;
        private int activeDeferredWorkers;

        /// <summary>False when the hidden setting switches the waiting off: everything is then done as before.</summary>
        internal bool DefersAddons => deferAddons;

        /// <summary>Raised once a deferred plugin has received its start notice and all queued notices, in order.</summary>
        public event EventHandler<Guid> DeferredPluginStarted;

        public List<(ExtensionManifest manifest, AddonLoadError error)> FailedExtensions { get; } = new List<(ExtensionManifest manifest, AddonLoadError error)>();

        public Dictionary<Guid, LoadedPlugin> Plugins
        {
            get; private set;
        } = new Dictionary<Guid, LoadedPlugin>();

        public List<LibraryPlugin> LibraryPlugins
        {
            get => Plugins.Where(a => a.Value.Description.Type == ExtensionType.GameLibrary).Select(a => (LibraryPlugin)a.Value.Plugin).ToList();
        }

        public List<MetadataPlugin> MetadataPlugins
        {
            get => Plugins.Where(a => a.Value.Description.Type == ExtensionType.MetadataProvider).Select(a => (MetadataPlugin)a.Value.Plugin).ToList();
        }

        public List<GenericPlugin> GenericPlugins
        {
            get => Plugins.Where(a => a.Value.Description.Type == ExtensionType.GenericPlugin).Select(a => (GenericPlugin)a.Value.Plugin).ToList();
        }

        public  List<PlayniteScript> Scripts
        {
            get; private set;
        } =  new List<PlayniteScript>();

        public ExtensionFactory(IGameDatabase database, GameControllerFactory controllers, Func<ExtensionManifest, IPlayniteAPI> apiGenerator, bool? deferAddons = null)
        {
            this.database = database;
            this.controllers = controllers;
            this.apiGenerator = apiGenerator;
            this.deferAddons = deferAddons ?? Playnite.Atrio.AtrioSettings.Load().DeferAddons;
            controllers.Installed += Controllers_Installed;
            controllers.InstallationCancelled += Controllers_InstallationCancelled;
            controllers.Starting += Controllers_Starting;
            controllers.Started += Controllers_Started;
            controllers.Stopped += Controllers_Stopped;
            controllers.Uninstalled += Controllers_Uninstalled;
            controllers.StartupCancelled += Controllers_StartupCancelled;
        }

        public void Dispose()
        {
            CancelDeferredPlugins();
            DisposePlugins();
            DisposeScripts();
            controllers.Installed -= Controllers_Installed;
            controllers.InstallationCancelled -= Controllers_InstallationCancelled;
            controllers.Starting -= Controllers_Starting;
            controllers.Started -= Controllers_Started;
            controllers.Stopped -= Controllers_Stopped;
            controllers.Uninstalled -= Controllers_Uninstalled;
            controllers.StartupCancelled -= Controllers_StartupCancelled;
        }

        private void DisposeScripts()
        {
            if (Scripts?.Any() == true)
            {
                foreach (var script in Scripts)
                {
                    try
                    {
                        script.Dispose();
                    }
                    catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
                    {
                        logger.Error(e, $"Failed to dispose script {script.Name}");
                    }
            }
            }

            Scripts = new List<PlayniteScript>();
        }

        private void DisposePlugins()
        {
            if (Plugins?.Any() == true)
            {
                foreach (var provider in Plugins.Keys)
                {
                    try
                    {
                        Plugins[provider].Plugin.Dispose();
                    }
                    catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
                    {
                        logger.Error(e, $"Failed to dispose plugin {provider}");
                    }
                }
            }

            Plugins = new Dictionary<Guid, LoadedPlugin>();
        }

        /// <summary>True while a deferred add-on has not had its start notice and queued notices yet.</summary>
        public bool IsDeferredPluginPending(Guid pluginId)
        {
            lock (deferredLock)
            {
                return deferredPlugins.TryGetValue(pluginId, out var entry) && !entry.Ready && !entry.Disposed;
            }
        }

        /// <summary>Registers an already created plugin as deferred. Used by the tests of the switch.</summary>
        internal void RegisterDeferredPlugin(LoadedPlugin loaded)
        {
            Plugins[loaded.Plugin.Id] = loaded;
            lock (deferredLock)
            {
                deferredPlugins[loaded.Plugin.Id] = new DeferredPlugin { Loaded = loaded };
            }
        }

        /// <summary>
        /// Starts a deferred add-on right now, because the user opened something that needs it. It replays the
        /// queued notices on the calling thread, so it is meant to be called from the interface thread.
        /// </summary>
        public bool EnsureDeferredPluginStarted(Guid pluginId)
        {
            DeferredPlugin entry;
            lock (deferredLock)
            {
                if (!deferredPlugins.TryGetValue(pluginId, out entry))
                {
                    return true;
                }

                if (entry.Ready)
                {
                    return true;
                }

                if (entry.Disposed)
                {
                    return false;
                }

                if (entry.Loading)
                {
                    return false;
                }

                entry.Loading = true;
            }

            RunDeferredPlugin(entry, true);
            lock (deferredLock)
            {
                return entry.Ready;
            }
        }

        /// <summary>Starts every deferred add-on that is still waiting, on background threads.</summary>
        public void StartDeferredPluginsNow()
        {
            var toRun = new List<DeferredPlugin>();
            lock (deferredLock)
            {
                foreach (var entry in deferredPlugins.Values)
                {
                    if (!entry.Ready && !entry.Disposed && !entry.Loading)
                    {
                        entry.Loading = true;
                        toRun.Add(entry);
                    }
                }

                if (toRun.Count == 0)
                {
                    return;
                }

                if (activeDeferredWorkers == 0)
                {
                    deferredIdle.Reset();
                }

                activeDeferredWorkers += toRun.Count;
            }

            foreach (var entry in toRun)
            {
                Task.Run(() =>
                {
                    try
                    {
                        RunDeferredPlugin(entry, false);
                    }
                    finally
                    {
                        lock (deferredLock)
                        {
                            activeDeferredWorkers--;
                            if (activeDeferredWorkers <= 0)
                            {
                                activeDeferredWorkers = 0;
                                deferredIdle.Set();
                            }
                        }
                    }
                });
            }
        }

        private void RunDeferredPlugin(DeferredPlugin entry, bool onDemand)
        {
            while (true)
            {
                Action action;
                lock (deferredLock)
                {
                    if (entry.Disposed)
                    {
                        entry.Loading = false;
                        return;
                    }

                    if (entry.Pending.Count > 0)
                    {
                        action = entry.Pending[0];
                        entry.Pending.RemoveAt(0);
                    }
                    else
                    {
                        entry.Ready = true;
                        entry.Loading = false;
                        action = null;
                    }
                }

                if (action == null)
                {
                    logger.Info($"Deferred plugin started{(onDemand ? " on demand" : string.Empty)}: {entry.Loaded.Description.Name}");
                    RaiseDeferredPluginStarted(entry.Loaded.Plugin.Id);
                    return;
                }

                try
                {
                    action();
                }
                catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
                {
                    logger.Error(e, $"Failed to execute a deferred notice from {entry.Loaded.Description.Name} plugin.");
                }
            }
        }

        private void RaiseDeferredPluginStarted(Guid pluginId)
        {
            var handler = DeferredPluginStarted;
            if (handler == null)
            {
                return;
            }

            try
            {
                var dispatcher = System.Windows.Application.Current?.Dispatcher;
                if (dispatcher != null && !dispatcher.CheckAccess())
                {
                    dispatcher.BeginInvoke(new Action(() => handler(this, pluginId)));
                }
                else
                {
                    handler(this, pluginId);
                }
            }
            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                logger.Error(e, "Failed to tell the interface that a deferred plugin is ready.");
            }
        }

        private bool NotifyPluginOrQueue(LoadedPlugin loaded, string methodName, Action<Plugin> action)
        {
            DeferredPlugin entry = null;
            var queued = false;
            lock (deferredLock)
            {
                if (deferredPlugins.TryGetValue(loaded.Plugin.Id, out entry) && !entry.Ready)
                {
                    queued = true;
                    if (!entry.Disposed)
                    {
                        var plugin = loaded.Plugin;
                        var description = loaded.Description;
                        entry.Pending.Add(() =>
                        {
                            try
                            {
                                action(plugin);
                            }
                            catch (Exception e)
                            {
                                logger.Error(e, $"Failed to execute {methodName} method from {description.Name} plugin.");
                            }
                        });
                    }
                }
            }

            if (queued)
            {
                return false;
            }

            try
            {
                action(loaded.Plugin);
            }
            catch (Exception e)
            {
                logger.Error(e, $"Failed to execute {methodName} method from {loaded.Description.Name} plugin.");
            }

            return true;
        }

        private void StartDeferredScheduler()
        {
            lock (deferredLock)
            {
                if (!deferredPlugins.Values.Any(a => !a.Ready && !a.Disposed && !a.Loading))
                {
                    return;
                }
            }

            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted)
            {
                StartDeferredPluginsNow();
                return;
            }

            if (deferredTimer != null)
            {
                return;
            }

            deferredWaitStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            deferredQuietSinceUtc = DateTime.MinValue;
            deferredLastTickUtc = DateTime.UtcNow;
            deferredLastCpu = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime;
            deferredTimer = new System.Windows.Threading.DispatcherTimer(
                TimeSpan.FromMilliseconds(250),
                System.Windows.Threading.DispatcherPriority.Background,
                DeferredTimerTick,
                dispatcher);
            deferredTimer.Start();
        }

        private void DeferredTimerTick(object sender, EventArgs e)
        {
            lock (deferredLock)
            {
                if (!deferredPlugins.Values.Any(a => !a.Ready && !a.Disposed && !a.Loading))
                {
                    StopDeferredTimer();
                    return;
                }
            }

            var now = DateTime.UtcNow;
            TimeSpan cpu;
            try
            {
                cpu = System.Diagnostics.Process.GetCurrentProcess().TotalProcessorTime;
            }
            catch (Exception)
            {
                cpu = deferredLastCpu;
            }

            var gap = now - deferredLastTickUtc;
            var used = cpu - deferredLastCpu;
            deferredLastTickUtc = now;
            deferredLastCpu = cpu;

            // The interface was busy or the computer was working: wait for it to settle.
            var quiet = TimeSpan.Zero;
            if (gap.TotalMilliseconds > 400 || used.TotalMilliseconds > 90)
            {
                deferredQuietSinceUtc = DateTime.MinValue;
            }
            else if (deferredQuietSinceUtc == DateTime.MinValue)
            {
                deferredQuietSinceUtc = now;
            }
            else
            {
                quiet = now - deferredQuietSinceUtc;
            }

            var waited = TimeSpan.FromSeconds(
                (System.Diagnostics.Stopwatch.GetTimestamp() - deferredWaitStarted) / (double)System.Diagnostics.Stopwatch.Frequency);
            if (!IsTimeToStartDeferredPlugins(waited, quiet))
            {
                return;
            }

            StopDeferredTimer();
            StartDeferredPluginsNow();
        }

        /// <summary>
        /// The deferred add-ons start after a quiet moment, or anyway once they have waited long enough: a long
        /// download or sync must not keep them, and their game notices, waiting for as long as it lasts.
        /// </summary>
        internal static bool IsTimeToStartDeferredPlugins(TimeSpan waited, TimeSpan quiet)
        {
            return quiet >= TimeSpan.FromSeconds(1.2) || waited >= TimeSpan.FromSeconds(120);
        }

        private void StopDeferredTimer()
        {
            try
            {
                deferredTimer?.Stop();
            }
            catch (Exception)
            {
            }

            deferredTimer = null;
        }

        private void CancelDeferredPlugins()
        {
            StopDeferredTimer();
            lock (deferredLock)
            {
                foreach (var entry in deferredPlugins.Values)
                {
                    entry.Disposed = true;
                    entry.Pending.Clear();
                    entry.Loading = false;
                }
            }

            try
            {
                deferredIdle.Wait(TimeSpan.FromSeconds(4));
            }
            catch (Exception)
            {
            }

            lock (deferredLock)
            {
                deferredPlugins.Clear();
            }
        }

        public static void CreatePluginFolders()
        {
            FileSystem.CreateDirectory(PlaynitePaths.ExtensionsDataPath);
            FileSystem.CreateDirectory(PlaynitePaths.ExtensionsProgramPath);
            FileSystem.CreateDirectory(PlaynitePaths.ExtensionsUserDataPath);
        }

        private static IEnumerable<ExtensionManifest> GetManifestsFromPath(string path)
        {
            if (Directory.Exists(path))
            {
                var man = GetManifestFromFile(Path.Combine(path, PlaynitePaths.ExtensionManifestFileName));
                if (man != null)
                {
                    yield return man;
                }
            }
            else if (File.Exists(path))
            {
                foreach (var dirPath in File.ReadAllLines(path).Where(a => !a.IsNullOrWhiteSpace() && !a.StartsWith("#")))
                {
                    ExtensionManifest man = null;
                    try
                    {
                        if (Directory.Exists(dirPath))
                        {
                            man = GetManifestFromFile(Path.Combine(dirPath.Trim(), PlaynitePaths.ExtensionManifestFileName));
                        }
                    }
                    catch (Exception e)
                    {
                        logger.Error(e, "Failed to read extension dev file.");
                    }

                    if (man != null)
                    {
                        yield return man;
                    }
                }
            }
        }

        private static ExtensionManifest GetManifestFromFile(string file)
        {
            if (File.Exists(file))
            {
                try
                {
                    return ExtensionManifest.FromFile(file);
                }
                catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
                {
                    logger.Error(e, $"Failed to parse plugin description: {file}");
                    return null;
                }
            }

            return null;
        }

        internal static IEnumerable<BaseExtensionManifest> DeduplicateExtList(List<BaseExtensionManifest> list)
        {
            return list.GroupBy(a => a.Id).Select(g => g.OrderByDescending(x => x.Version).First());
        }

        public static List<ExtensionManifest> GetInstalledManifests(List<string> externalPaths = null)
        {
            var externals = new List<BaseExtensionManifest>();
            var user = new List<BaseExtensionManifest>();
            var install = new List<BaseExtensionManifest>();
            if (externalPaths.HasItems())
            {
                foreach (var ext in externalPaths)
                {
                    foreach (var man in GetManifestsFromPath(ext))
                    {
                        externals.Add(man);
                        man.IsExternalDev = true;
                    }
                }
            }

            if (Directory.Exists(PlaynitePaths.ExtensionsUserDataPath))
            {
                var enumerator = new SafeFileEnumerator(PlaynitePaths.ExtensionsUserDataPath, PlaynitePaths.ExtensionManifestFileName, SearchOption.AllDirectories);
                foreach (var desc in enumerator)
                {
                    var man = GetManifestFromFile(desc.FullName);
                    if (man?.Id.IsNullOrEmpty() == false)
                    {
                        if (externals.Any(a => a.Id == man.Id))
                        {
                            continue;
                        }
                        else
                        {
                            user.Add(man);
                        }
                    }
                }
            }

            if (Directory.Exists(PlaynitePaths.ExtensionsProgramPath))
            {
                var enumerator = new SafeFileEnumerator(PlaynitePaths.ExtensionsProgramPath, PlaynitePaths.ExtensionManifestFileName, SearchOption.AllDirectories);
                foreach (var desc in enumerator)
                {
                    var man = GetManifestFromFile(desc.FullName);
                    if (man?.Id.IsNullOrEmpty() == false)
                    {
                        if (externals.Any(a => a.Id == man.Id) || user.Any(a => a.Id == man.Id))
                        {
                            continue;
                        }
                        else
                        {
                            install.Add(man);
                        }
                    }
                }
            }

            var result = new List<ExtensionManifest>();
            result.AddRange(DeduplicateExtList(externals).Cast<ExtensionManifest>());
            result.AddRange(DeduplicateExtList(user).Cast<ExtensionManifest>());
            result.AddRange(DeduplicateExtList(install).Cast<ExtensionManifest>());
            return result;
        }

        private bool VerifyAssemblyReferences(Assembly asm, ExtensionManifest manifest)
        {
            var references = asm.GetReferencedAssemblies();
            // An add-on that uses the old Chromium browser (CefSharp) directly cannot work any more: Atrio
            // no longer carries those libraries. It fails on its own here, with its name in the log, and
            // the rest of the add-ons and the program go on.
            if (references.Any(a => a.Name != null && a.Name.StartsWith("CefSharp", StringComparison.OrdinalIgnoreCase)))
            {
                logger.Error($"Unsupported browser library (CefSharp) is referenced by {manifest.Name} plugin; that add-on will not load.");
                return false;
            }

            if (references.Any(a => a.Name == "Playnite" || a.Name == "Playnite.Common") &&
                !BuiltinExtensions.BuiltinExtensionIds.Contains(manifest.Id))
            {
                logger.Error($"Unsupported Playnite assemblies are referenced by {manifest.Name} plugin.");
                return false;
            }

            var sdkReference = references.FirstOrDefault(a => a.Name == "Playnite.SDK");
            if (sdkReference == null)
            {
                logger.Error($"Assembly doesn't reference Playnite SDK.");
                return false;
            }

            if (sdkReference.Version.Major != SDK.SdkVersions.SDKVersion.Major ||
                sdkReference.Version > SDK.SdkVersions.SDKVersion)
            {
                logger.Error($"Plugin doesn't support current version of Playnite SDK, supports {sdkReference.Version}");
                return false;
            }

            return true;
        }

        public bool LoadScripts(List<string> ignoreList, bool builtInOnly, List<string> externals)
        {
            var allSuccess = true;
            DisposeScripts();
            var manifests = GetInstalledManifests(externals).Where(a => a.Type == ExtensionType.Script && !ignoreList.Contains(a.Id)).ToList();
            foreach (var desc in manifests)
            {
                if (desc.Id.IsNullOrWhiteSpace())
                {
                    logger.Error($"Extension {desc.Name}, doesn't have ID.");
                    continue;
                }

                if (desc.Module.IsNullOrWhiteSpace())
                {
                    logger.Error($"Extension {desc.Name}, doesn't have module specified.");
                    continue;
                }

                if (builtInOnly && !BuiltinExtensions.BuiltinExtensionIds.Contains(desc.Id))
                {
                    logger.Warn($"Skipping load of {desc.Name}, builtInOnly is enabled.");
                    continue;
                }

                PlayniteScript script = null;
                var scriptPath = Path.Combine(Path.GetDirectoryName(desc.DescriptionPath), desc.Module);
                if (!File.Exists(scriptPath))
                {
                    logger.Error($"Cannot load script extension, {scriptPath} not found.");
                    FailedExtensions.Add((desc, AddonLoadError.Uknown));
                    continue;
                }

                try
                {
                    script = PlayniteScript.FromFile(scriptPath, $"{desc.DirectoryName}#PS");
                    if (script == null)
                    {
                        FailedExtensions.Add((desc, AddonLoadError.Uknown));
                        continue;
                    }

                    Localization.LoadAddonLocalization(desc.DirectoryPath);
                    script.SetVariable("PlayniteApi", apiGenerator(desc));
                    script.SetVariable("CurrentExtensionInstallPath", desc.DirectoryPath);
                    if (!desc.Id.IsNullOrEmpty())
                    {
                        var extDir = Path.Combine(PlaynitePaths.ExtensionsDataPath, Paths.GetSafePathName(desc.Id));
                        FileSystem.CreateDirectory(extDir);
                        script.SetVariable("CurrentExtensionDataPath", extDir);
                    }
                }
                catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
                {
                    allSuccess = false;
                    logger.Error(e, $"Failed to load script file {scriptPath}");
                    FailedExtensions.Add((desc, AddonLoadError.Uknown));
                    continue;
                }

                Scripts.Add(script);
                logger.Info($"Loaded script extension: {scriptPath}, version {desc.Version}");
            }

            return allSuccess;
        }

        public void LoadPlugins(List<string> ignoreList, bool builtInOnly, List<string> externals)
        {
            if (Plugins.HasItems())
            {
                throw new Exception("Plugin can be loaded only once!");
            }

            var manifests = GetInstalledManifests(externals).Where(a => a.Type != ExtensionType.Script && ignoreList?.Contains(a.Id) != true).ToList();
            foreach (var desc in manifests)
            {
                if (desc.Id.IsNullOrEmpty())
                {
                    logger.Error($"Extension {desc.Name}, doesn't have ID.");
                    continue;
                }

                if (desc.Module.IsNullOrWhiteSpace())
                {
                    logger.Error($"Extension {desc.Name}, doesn't have module specified.");
                    continue;
                }

                if (builtInOnly && !BuiltinExtensions.BuiltinExtensionIds.Contains(desc.Id))
                {
                    logger.Warn($"Skipping load of {desc.Name}, builtInOnly is enabled.");
                    continue;
                }

                try
                {
                    Localization.LoadAddonLocalization(desc.DirectoryPath);
                    var plugins = LoadPlugins(desc, apiGenerator);
                    foreach (var plugin in plugins)
                    {
                        if (plugin.Id == default)
                        {
                            logger.Error($"Plugin {plugin.GetType()} doesn't have plugin ID specified.");
                            continue;
                        }

                        if (Plugins.ContainsKey(plugin.Id))
                        {
                            logger.Warn($"Plugin {plugin.Id} is already loaded.");
                            continue;
                        }

                        var loaded = new LoadedPlugin(plugin, desc);
                        Plugins.Add(plugin.Id, loaded);
                        logger.Info($"Loaded plugin: {desc.Name}, version {desc.Version}");
                        if (deferAddons && Playnite.Atrio.AtrioInfo.DeferredPlugins.Contains(plugin.Id))
                        {
                            lock (deferredLock)
                            {
                                deferredPlugins[plugin.Id] = new DeferredPlugin { Loaded = loaded };
                            }
                        }
                    }
                }
                catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
                {
                    logger.Error(e.InnerException, $"Failed to load plugin: {desc.Name}");
                    if (e.InnerException == null)
                    {
                        logger.Error(e, string.Empty);
                    }

                    if (e is ReflectionTypeLoadException reflectionTypeLoadException)
                    {
                        foreach (var loaderException in reflectionTypeLoadException.LoaderExceptions)
                        {
                            logger.Error(loaderException, string.Empty);
                        }
                    }

                    FailedExtensions.Add((desc, AddonLoadError.Uknown));
                }
            }
        }

        private IEnumerable<Plugin> LoadPlugins(ExtensionManifest descriptor, Func<ExtensionManifest, IPlayniteAPI> apiGenerator)
        {
            var asmPath = Path.Combine(Path.GetDirectoryName(descriptor.DescriptionPath), descriptor.Module);
            var asmName = AssemblyName.GetAssemblyName(asmPath);
            var assembly = Assembly.Load(asmName);
            if (VerifyAssemblyReferences(assembly, descriptor))
            {
                foreach (Type type in assembly.GetTypes())
                {
                    if (type.IsInterface || type.IsAbstract)
                    {
                        continue;
                    }
                    else
                    {
                        if (typeof(GenericPlugin).IsAssignableFrom(type) || typeof(LibraryPlugin).IsAssignableFrom(type) || typeof(MetadataPlugin).IsAssignableFrom(type))
                        {
                            var ignore = Attribute.IsDefined(type, typeof(IgnorePluginAttribute));
                            var load = Attribute.IsDefined(type, typeof(LoadPluginAttribute));
                            if ((ignore && load) || !ignore)
                            {
                                yield return (Plugin)Activator.CreateInstance(type, new object[] { apiGenerator(descriptor) });
                            }
                        }
                    }
                }
            }
            else
            {
                logger.Error($"Plugin dependencices are not compatible: {descriptor.Name}");
                FailedExtensions.Add((descriptor, AddonLoadError.SDKVersion));
                // TODO: Unload assembly once Playnite switches to .NET Core
            }
        }

        public bool InvokeExtension(ExtensionFunction function, out Exception error)
        {
            try
            {
                logger.Debug($"Invoking extension function {function}");
                function.Invoke();
                error = null;
                return true;
            }
            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                logger.Error(e, $"Failed to execute extension function.");
                error = e;
                return false;
            }
        }

        private void Controllers_Uninstalled(object sender, GameUninstalledEventArgs args)
        {
            if (args.Source?.Game == null)
            {
                logger.Error("No game controller information found!");
                return;
            }

            var callbackArgs = new SDK.Events.OnGameUninstalledEventArgs { Game = args.Source.Game };
            foreach (var script in Scripts)
            {
                try
                {
                    script.OnGameUninstalled(callbackArgs);
                }
                catch (Exception e)
                {
                    logger.Error(e, $"Failed to execute OnGameUninstalled method from {script.Name} script.");
                }
            }

            foreach (var plugin in Plugins.Values.ToList())
            {
                NotifyPluginOrQueue(plugin, "OnGameUninstalled", p => p.OnGameUninstalled(callbackArgs));
            }
        }

        private void Controllers_Stopped(object sender, GameStoppedEventArgs args)
        {
            if (args.Source?.Game?.Id == null)
            {
                logger.Error("No game controller information found!");
                return;
            }
        }

        public void InvokeOnGameStopped(Game game, ulong ellapsedTime, bool manuallyStopped)
        {
            var callbackArgs = new SDK.Events.OnGameStoppedEventArgs
            {
                Game = database.Games[game.Id],
                ElapsedSeconds = ellapsedTime,
                ManuallyStopped = manuallyStopped
            };

            foreach (var script in Scripts)
            {
                try
                {
                    script.OnGameStopped(callbackArgs);
                }
                catch (Exception e)
                {
                    logger.Error(e, $"Failed to execute OnGameStopped method from {script.Name} script.");
                }
            }

            foreach (var plugin in Plugins.Values.ToList())
            {
                NotifyPluginOrQueue(plugin, "OnGameStopped", p => p.OnGameStopped(callbackArgs));
            }
        }

        private void Controllers_StartupCancelled(object sender, OnGameStartupCancelledEventArgs args)
        {
            foreach (var script in Scripts)
            {
                try
                {
                    script.OnGameStartupCancelled(args);
                }
                catch (Exception e)
                {
                    logger.Error(e, $"Failed to execute OnGameStartupCancelled method from {script.Name} script.");
                }
            }

            foreach (var plugin in Plugins.Values.ToList())
            {
                NotifyPluginOrQueue(plugin, "OnGameStartupCancelled", p => p.OnGameStartupCancelled(args));
            }
        }

        private void Controllers_Starting(object sender, OnGameStartingEventArgs args)
        {
            foreach (var script in Scripts)
            {
                try
                {
                    script.OnGameStarting(args);
                    if (args.CancelStartup)
                    {
                        return;
                    }
                }
                catch (Exception e)
                {
                    logger.Error(e, $"Failed to execute OnGameStarting method from {script.Name} script.");
                }
            }

            foreach (var plugin in Plugins.Values.ToList())
            {
                var notified = NotifyPluginOrQueue(plugin, "OnGameStarting", p => p.OnGameStarting(args));
                if (notified && args.CancelStartup)
                {
                    return;
                }
            }
        }

        private void Controllers_Started(object sender, GameStartedEventArgs args)
        {
            if (args.Source?.Game?.Id == null)
            {
                logger.Error("No game controller information found!");
                return;
            }

            var callbackArgs = new OnGameStartedEventArgs
            {
                Game = database.Games[args.Source.Game.Id],
                SourceAction = (args.Source as GenericPlayController)?.StartingArgs?.SourceAction?.GetClone(),
                SelectedRomFile = (args.Source as GenericPlayController)?.StartingArgs.SelectedRomFile,
                StartedProcessId = args.StartedProcessId
            };

            foreach (var script in Scripts)
            {
                try
                {
                    script.OnGameStarted(callbackArgs);
                }
                catch (Exception e)
                {
                    logger.Error(e, $"Failed to execute OnGameStarted method from {script.Name} script.");
                }
            }

            foreach (var plugin in Plugins.Values.ToList())
            {
                NotifyPluginOrQueue(plugin, "OnGameStarted", p => p.OnGameStarted(callbackArgs));
            }
        }

        private void Controllers_Installed(object sender, GameInstalledEventArgs args)
        {
            if (args.Source?.Game?.Id == null)
            {
                logger.Error("No game controller information found!");
                return;
            }

            var callbackArgs = new SDK.Events.OnGameInstalledEventArgs { Game = database.Games[args.Source.Game.Id] };
            foreach (var script in Scripts)
            {
                try
                {
                    script.OnGameInstalled(callbackArgs);
                }
                catch (Exception e)
                {
                    logger.Error(e, $"Failed to execute OnGameInstalled method from {script.Name} script.");
                }
            }

            foreach (var plugin in Plugins.Values.ToList())
            {
                NotifyPluginOrQueue(plugin, "OnGameInstalled", p => p.OnGameInstalled(callbackArgs));
            }
        }

        private void Controllers_InstallationCancelled(object sender, GameInstallationCancelledEventArgs args)
        {
            if (args.Source?.Game?.Id == null)
            {
                logger.Error("No game controller information found!");
                return;
            }

            var callbackArgs = new SDK.Events.OnGameInstallationCancelledEventArgs { Game = database.Games[args.Source.Game.Id] };
            foreach (var script in Scripts)
            {
                try
                {
                    script.OnGameInstallationCancelled(callbackArgs);
                }
                catch (Exception e)
                {
                    logger.Error(e, $"Failed to execute OnGameInstallationCancelled method from {script.Name} script.");
                }
            }

            foreach (var plugin in Plugins.Values.ToList())
            {
                NotifyPluginOrQueue(plugin, "OnGameInstallationCancelled", p => p.OnGameInstallationCancelled(callbackArgs));
            }
        }

        public void InvokeOnGameSelected(List<Game> oldValue, List<Game> newValue)
        {
            var args = new SDK.Events.OnGameSelectedEventArgs(oldValue, newValue);
            foreach (var script in Scripts)
            {
                try
                {
                    script.OnGameSelected(args);
                }
                catch (Exception e)
                {
                    logger.Error(e, $"Failed to execute OnGameSelected method from {script.Name} script.");
                }
            }

            foreach (var plugin in Plugins.Values.ToList())
            {
                NotifyPluginOrQueue(plugin, "OnGameSelected", p => p.OnGameSelected(args));
            }
        }

        public void NotifiyOnApplicationStarted()
        {
            foreach (var script in Scripts)
            {
                try
                {
                    script.OnApplicationStarted();
                }
                catch (Exception e)
                {
                    logger.Error(e, $"Failed to execute OnApplicationStarted method from {script.Name} script.");
                }
            }

            foreach (var loaded in Plugins.Values.ToList())
            {
                var plugin = loaded;
                NotifyPluginOrQueue(plugin, "OnApplicationStarted", p =>
                {
                    logger.Debug($"Notifying OnApplicationStarted to {plugin.Description.Name}");
                    p.OnApplicationStarted(new SDK.Events.OnApplicationStartedEventArgs());
                });
            }

            StartDeferredScheduler();
        }

        public void NotifiyOnApplicationStopped()
        {
            foreach (var script in Scripts)
            {
                try
                {
                    script.OnApplicationStopped();
                }
                catch (Exception e)
                {
                    logger.Error(e, $"Failed to execute OnApplicationStopped method from {script.Name} script.");
                }
            }

            foreach (var plugin in Plugins.Values.ToList())
            {
                if (IsDeferredPluginPending(plugin.Plugin.Id))
                {
                    // It never received its start notice: closing before it loads leaves nothing half done.
                    continue;
                }

                try
                {
                    plugin.Plugin.OnApplicationStopped(new SDK.Events.OnApplicationStoppedEventArgs());
                }
                catch (Exception e)
                {
                    logger.Error(e, $"Failed to execute OnApplicationStopped method from {plugin.Description.Name} plugin.");
                }
            }
        }

        public void NotifiyOnLibraryUpdated()
        {
            foreach (var script in Scripts)
            {
                try
                {
                    script.OnLibraryUpdated();
                }
                catch (Exception e)
                {
                    logger.Error(e, $"Failed to execute OnLibraryUpdated method from {script.Name} script.");
                }
            }

            foreach (var plugin in Plugins.Values.ToList())
            {
                NotifyPluginOrQueue(plugin, "OnLibraryUpdated", p => p.OnLibraryUpdated(new SDK.Events.OnLibraryUpdatedEventArgs()));
            }
        }

        public LibraryPlugin GetLibraryPlugin(Guid pluginId)
        {
            if (pluginId == Guid.Empty)
            {
                return null;
            }

            return LibraryPlugins.FirstOrDefault(a => a.Id == pluginId);
        }

        public List<PluginUiElementSupport> CustomElementList = new List<PluginUiElementSupport>();
        public void AddCustomElementSupport(Plugin source, AddCustomElementSupportArgs args)
        {
            if (CustomElementList.Any(a => a.Source == source))
            {
                return;
            }

            var elemSupport = args.GetClone<AddCustomElementSupportArgs, PluginUiElementSupport>();
            elemSupport.Source = source;
            CustomElementList.Add(elemSupport);
        }

        public List<PluginSettingsSupport> SettingsSupportList = new List<PluginSettingsSupport>();
        public void AddSettingsSupport(Plugin source, AddSettingsSupportArgs args)
        {
            if (SettingsSupportList.Any(a => a.Source == source))
            {
                return;
            }

            var elemSupport = args.GetClone<AddSettingsSupportArgs, PluginSettingsSupport>();
            elemSupport.Source = source;
            SettingsSupportList.Add(elemSupport);
        }

        public List<PluginConvertersSupport> ConvertersSupportList = new List<PluginConvertersSupport>();
        public void AddConvertersSupport(Plugin source, AddConvertersSupportArgs args)
        {
            if (ConvertersSupportList.Any(a => a.Source == source))
            {
                return;
            }

            ConvertersSupportList.Add(new PluginConvertersSupport
            {
                Source = source,
                Converters = args.Converters,
                SourceName = args.SourceName
            });
        }

        public List<TopPanelItem> GetTopPanelPluginItems()
        {
            var res = new List<TopPanelItem>();
            foreach (var plugin in Plugins.Values)
            {
                try
                {
                    var items = plugin.Plugin.GetTopPanelItems().ToList();
                    if (items.HasItems())
                    {
                        res.AddRange(items);
                    }
                }
                catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
                {
                    logger.Error(e, $"Failed to get top panel itesm from {plugin.Description.Id}");
                }
            }

            return res;
        }
    }

    public class PluginUiElementSupport : AddCustomElementSupportArgs
    {
        public Plugin Source { get; set; }
    }

    public class PluginSettingsSupport : AddSettingsSupportArgs
    {
        public Plugin Source { get; set; }
    }

    public class PluginConvertersSupport : AddConvertersSupportArgs
    {
        public Plugin Source { get; set; }
    }
}