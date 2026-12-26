using Playnite.Plugins;
using Playnite.SDK;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace Playnite.Atrio
{
    /// <summary>
    /// How far each game is in its achievements, as the add-on of the achievements keeps it for themes.
    /// The add-on is not a reference of this project, so it is reached by reflection; without it, or if
    /// anything there changes, there is simply nothing.
    /// </summary>
    public static class AchievementProgress
    {
        private static readonly ILogger logger = LogManager.GetLogger();

        public class Entry
        {
            public Guid GameId { get; set; }
            public int Unlocked { get; set; }
            public int Total { get; set; }
        }

        private static readonly object libraryLoad = new object();
        // Long, because the first read of a large library takes a while and asking directly would do it again on the
        // thread of the window. The wait is on a thread of the pool.
        private static TimeSpan libraryWait = TimeSpan.FromMinutes(2);
        private static object refreshAskedOf;

        /// <summary>
        /// Has the add-on put together its lists of the whole library. Asked for them directly, it reads them on the
        /// thread of the window, which stops it for more than a second; its own refresh reads them on another thread
        /// and only hands them over on that one. So, when the add-on was made to wait for the window, that refresh is
        /// asked for and waited for first, and the direct request finds the lists ready. If a later version of the
        /// add-on changes, the direct request does it all, as before. Never call it on the thread of the window.
        /// </summary>
        internal static void LoadLibrary(ExtensionFactory extensions, object service)
        {
            var ensure = service?.GetType().GetMethod("EnsureAllGamesThemeDataLoaded");
            if (ensure == null)
            {
                return;
            }

            if (extensions.DefersAddons)
            {
                lock (libraryLoad)
                {
                    const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
                    var ready = service.GetType().GetField("_hasLoadedLibraryState", hidden);
                    var refresh = service.GetType().GetMethod("RequestLibraryRefresh", hidden, null, new[] { typeof(bool), typeof(bool) }, null);
                    if (ready != null && refresh != null && !(bool)ready.GetValue(service))
                    {
                        // Asked for only once: asking again cancels the one still running, and it would start over.
                        if (refreshAskedOf != service)
                        {
                            refreshAskedOf = service;
                            refresh.Invoke(service, new object[] { false, false });
                        }

                        var waiting = Stopwatch.StartNew();
                        while (!(bool)ready.GetValue(service) && waiting.Elapsed < libraryWait)
                        {
                            Thread.Sleep(50);
                        }
                    }
                }

                // The add-on marks them ready just before handing them over: one turn of the window thread later, they are.
                var window = System.Windows.Application.Current?.Dispatcher;
                if (window != null && !window.HasShutdownStarted)
                {
                    window.Invoke(() => { });
                }
            }

            ensure.Invoke(service, new object[] { false, false });
        }

        /// <summary>
        /// The add-on puts together its summary of every game the first time somebody asks for it: it is asked
        /// from another thread, so the page does not wait for it.
        /// </summary>
        public static async Task<List<Entry>> GetAsync(ExtensionFactory extensions)
        {
            if (extensions?.Plugins == null || extensions.IsDeferredPluginPending(AtrioInfo.AchievementsPluginId))
            {
                return new List<Entry>();
            }

            return await Task.Run(() =>
            {
                var result = new List<Entry>();
                try
                {
                    if (!extensions.Plugins.TryGetValue(AtrioInfo.AchievementsPluginId, out var loaded))
                    {
                        return result;
                    }

                    var plugin = loaded.Plugin;
                    var service = plugin.GetType().GetProperty("ThemeIntegrationService")?.GetValue(plugin);
                    LoadLibrary(extensions, service);

                    var settings = plugin.GetType().GetProperty("Settings")?.GetValue(plugin);
                    if (!(settings?.GetType().GetProperty("AllGamesWithAchievements")?.GetValue(settings) is IEnumerable games))
                    {
                        return result;
                    }

                    foreach (var game in games)
                    {
                        var type = game?.GetType();
                        if (type?.GetProperty("GameId")?.GetValue(game) is Guid id &&
                            type.GetProperty("UnlockedCount")?.GetValue(game) is int unlocked &&
                            type.GetProperty("AchievementCount")?.GetValue(game) is int total)
                        {
                            result.Add(new Entry { GameId = id, Unlocked = unlocked, Total = total });
                        }
                    }
                }
                catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
                {
                    logger.Error(e, "Failed to read the achievement progress of the games.");
                }

                return result;
            });
        }

        /// <summary>
        /// How many achievements were unlocked since then, in any game. Only the games whose last unlock is that
        /// recent are opened, so it reads a handful of games, not the whole library. Null without the add-on.
        /// </summary>
        public static async Task<int?> CountUnlockedSinceAsync(ExtensionFactory extensions, DateTime sinceUtc)
        {
            if (extensions?.Plugins == null || extensions.IsDeferredPluginPending(AtrioInfo.AchievementsPluginId))
            {
                return null;
            }

            return await Task.Run(() =>
            {
                try
                {
                    if (!extensions.Plugins.TryGetValue(AtrioInfo.AchievementsPluginId, out var loaded))
                    {
                        return null;
                    }

                    var plugin = loaded.Plugin;
                    var service = plugin.GetType().GetProperty("ThemeIntegrationService")?.GetValue(plugin);
                    LoadLibrary(extensions, service);

                    var settings = plugin.GetType().GetProperty("Settings")?.GetValue(plugin);
                    var data = plugin.GetType().GetProperty("AchievementDataService")?.GetValue(plugin);
                    var get = data?.GetType().GetMethod("GetGameAchievementData", new[] { typeof(Guid) });
                    if (get == null || !(settings?.GetType().GetProperty("AllGamesWithAchievements")?.GetValue(settings) is IEnumerable games))
                    {
                        return null;
                    }

                    // The day before, because the add-on keeps that date in local time.
                    var since = sinceUtc.ToLocalTime().Date.AddDays(-1);
                    var candidates = new List<Guid>();
                    foreach (var game in games)
                    {
                        var type = game?.GetType();
                        if (type?.GetProperty("GameId")?.GetValue(game) is Guid id &&
                            type.GetProperty("LastUnlockDate")?.GetValue(game) is DateTime last &&
                            last >= since)
                        {
                            candidates.Add(id);
                        }
                    }

                    var count = 0;
                    foreach (var id in candidates)
                    {
                        if (!(get.Invoke(data, new object[] { id }) is object gameData) ||
                            !(gameData.GetType().GetProperty("Achievements")?.GetValue(gameData) is IEnumerable achievements))
                        {
                            continue;
                        }

                        foreach (var achievement in achievements)
                        {
                            if (achievement?.GetType().GetProperty("UnlockTimeUtc")?.GetValue(achievement) is DateTime unlocked &&
                                unlocked >= sinceUtc)
                            {
                                count++;
                            }
                        }
                    }

                    return (int?)count;
                }
                catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
                {
                    logger.Error(e, "Failed to count the achievements of the week.");
                    return null;
                }
            });
        }
    }
}
