using Playnite.SDK;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Playnite.Atrio
{
    /// <summary>
    /// Stops what goes on working in a kept page that nobody sees, and starts it again when it's shown. WPF doesn't:
    /// a hidden page keeps its timers and animations, which keep the thread of the window busy for as long as the
    /// program runs. In the page of the achievements add-on those are its charts, whose timer ticks every 10 ms until
    /// the chart is on screen, its bars of progress without an end and the glow of the rare achievements. That page
    /// is also stopped and started with the add-on's own <c>Deactivate</c> and <c>Activate</c>: hidden, it would go on
    /// rebuilding its lists and charts for every change of its cache or its settings.
    /// </summary>
    public static class PageQuiet
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        private const string OverviewType = "PlayniteAchievements.Views.OverviewControl";
        private const string HostType = "PlayniteAchievements.Views.OverviewHostControl";
        // The host hands its page to this presenter while the page may be hidden and never laid out.
        private static readonly ConditionalWeakTable<ContentPresenter, EventHandler> hosts =
            new ConditionalWeakTable<ContentPresenter, EventHandler>();
        // Watches of the add-on's own services while its page is away, to know whether it has to read again.
        private static readonly ConditionalWeakTable<FrameworkElement, Watcher> awayWatchers =
            new ConditionalWeakTable<FrameworkElement, Watcher>();

        private sealed class Watcher
        {
            public readonly List<Action> Stops = new List<Action>();
            // The source each event name is watched on, so a service or a settings object the add-on swaps for
            // another one while the page is shown gets watched too, not only the first it ever had.
            public readonly Dictionary<string, object> WatchedSources = new Dictionary<string, object>();
            public int Events;
            public int SettingsEvents;
            // What was true when the page was last hidden, taken before deactivating it (see QuietOverview). Taken
            // only on the way out: taking it again while already hidden would count a change that arrived while
            // away as the new starting point, and the page would wake with the snapshot from before it.
            public bool BaselineTaken;
            public int EventsAtLeave;
            public int SettingsAtLeave;
            public bool PendingAtLeave;
            public object SnapshotAtLeave;
            public object VersionAtLeave;
            public object SettingsRefAtLeave;
            public object ControlSettingsAtLeave;
            // The values of the settings when the page was hidden, so a save that changes a value without raising
            // PropertyChanged is still seen when the page comes back.
            public string SettingsValuesAtLeave;
            public string ControlSettingsValuesAtLeave;

            public void OnChanged<T>(object sender, T args)
            {
                Interlocked.Increment(ref Events);
            }

            public void OnSettingsChanged(object sender, PropertyChangedEventArgs args)
            {
                Interlocked.Increment(ref SettingsEvents);
            }
        }

        public static void Keep(FrameworkElement page)
        {
            var resume = new List<Action>();
            var hostPresenters = new List<ContentPresenter>();
            var away = false;

            void Leave(object sender, RoutedEventArgs args)
            {
                away = true;
                // The add-on may have put its host in after this page was kept.
                Try(() => WatchHosts(page, hostPresenters));
                // Once it's hidden: hiding it is itself what wakes some of this.
                page.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    // Once quiet it isn't done again: what runs by then may be in use somewhere else.
                    if (away && resume.Count == 0)
                    {
                        Try(() => WatchHosts(page, hostPresenters));
                        Try(() => Quiet(page, resume));
                        foreach (var overview in Overviews(page, hostPresenters))
                        {
                            QuietOverview(overview);
                        }
                    }
                }));
            }

            void Return(object sender, RoutedEventArgs args)
            {
                // Loaded is told late, and the page may be away again by then.
                if (PageKeeper.IsAway(page))
                {
                    return;
                }

                away = false;
                Try(() => WatchHosts(page, hostPresenters));
                resume.ForEach(Try);
                resume.Clear();
                foreach (var overview in Overviews(page, hostPresenters))
                {
                    Try(() => Wake(overview));
                }
            }

            page.AddHandler(PageKeeper.LeavingEvent, new RoutedEventHandler(Leave));
            page.AddHandler(PageKeeper.ReturnedEvent, new RoutedEventHandler(Return));
            // Taken off the window, it may still not be gone.
            page.Unloaded += Leave;
            page.Loaded += Return;
            WatchHosts(page, hostPresenters);
        }

        // The add-on's host gives its page to a content presenter. While the page is hidden and its layout is
        // suspended the page never gets Loaded, so it is caught here as soon as the host puts it in.
        private static void WatchHosts(FrameworkElement page, List<ContentPresenter> presenters)
        {
            var seen = new HashSet<FrameworkElement>();
            var elements = ElementTreeHelper.FindLogicalChildren(page)
                .Concat(ElementTreeHelper.FindVisualChildren<DependencyObject>(page));
            foreach (var element in elements)
            {
                if (!(element is FrameworkElement host) || host.GetType().FullName != HostType || !seen.Add(host))
                {
                    continue;
                }

                var presenter = host.GetType()
                    .GetField("PART_Content", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(host) as ContentPresenter;
                if (presenter == null || presenters.Contains(presenter))
                {
                    continue;
                }

                var descriptor = DependencyPropertyDescriptor.FromProperty(
                    ContentPresenter.ContentProperty, typeof(ContentPresenter));
                if (descriptor == null)
                {
                    continue;
                }

                EventHandler changed = (_, __) =>
                {
                    if (presenter.Content is FrameworkElement overview)
                    {
                        // The host may still have no visual parent while the layout of the kept page is suspended.
                        Hold(overview, page);
                    }
                };
                hosts.Remove(presenter);
                hosts.Add(presenter, changed);
                descriptor.AddValueChanged(presenter, changed);
                presenters.Add(presenter);
                if (presenter.Content is FrameworkElement already)
                {
                    changed(presenter, EventArgs.Empty);
                }
            }
        }

        private static void Try(Action action)
        {
            try
            {
                action();
            }
            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                logger.Error(e, "Failed to quiet or to wake a page.");
            }
        }

        /// <summary>
        /// The add-on's page is made hidden after it was created, like when it is built ahead of time and stowed, or
        /// when it is built after leaving the tab within its own delay. Its own <c>Activate</c> and <c>Deactivate</c>
        /// stop and start it; only the add-on knows its view model is still working while the page is away.
        /// </summary>
        public static void Hold(FrameworkElement overview, DependencyObject awayFrom = null)
        {
            var place = awayFrom ?? overview;
            if (overview == null || overview.GetType().FullName != OverviewType)
            {
                return;
            }

            // Watched from the first time it is seen, shown or not: a change the model handles while it is
            // still active has to be counted before the page is hidden, not only from its first hiding on.
            WatcherFor(overview);
            if (!PageKeeper.IsAway(place))
            {
                return;
            }

            QuietOverview(overview);
            // Its host activates it once it has put it in, in the same turn: stop it before the refresh it asks
            // for gets to run, which would otherwise start on the next turn of the dispatcher.
            overview.Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(() =>
            {
                if (PageKeeper.IsAway(place))
                {
                    QuietOverview(overview);
                }
            }));
        }

        private static void QuietOverview(FrameworkElement overview)
        {
            // Watched and measured before deactivating: a change the model has handled while still active, whose
            // refresh deactivating cancels, and a refresh already pending, are both lost by deciding afterwards.
            // The measure is taken only on the way out. This runs more than once for one hiding (when the host
            // puts the page in, again on the next turn, and again when the kept page is left), and taking it again
            // while already hidden would re-baseline events and settings changes that arrived while away, so the
            // page would wake showing the snapshot from before them.
            var watcher = WatcherFor(overview);
            var viewModel = Field(overview, "_viewModel");
            if (watcher != null && viewModel != null)
            {
                var wasActive = IsTrue(Field(overview, "_isActive")) || IsTrue(Field(viewModel, "_isActive"));
                if (!watcher.BaselineTaken || wasActive)
                {
                    watcher.PendingAtLeave = PendingRefresh(viewModel);
                    watcher.EventsAtLeave = watcher.Events;
                    watcher.SettingsAtLeave = watcher.SettingsEvents;
                    watcher.SnapshotAtLeave = Field(viewModel, "_latestSnapshot");
                    watcher.VersionAtLeave = Field(viewModel, "_refreshVersion");
                    watcher.SettingsRefAtLeave = Field(viewModel, "_settings");
                    watcher.ControlSettingsAtLeave = Field(overview, "_settings");
                    watcher.SettingsValuesAtLeave = ValuesOf(watcher.SettingsRefAtLeave);
                    watcher.ControlSettingsValuesAtLeave = ValuesOf(watcher.ControlSettingsAtLeave);
                    watcher.BaselineTaken = true;
                }
                else
                {
                    watcher.PendingAtLeave |= PendingRefresh(viewModel);
                }
            }

            Call(overview, "Deactivate");
        }

        private static bool IsTrue(object value)
        {
            return value is bool active && active;
        }

        // What the settings hold, by name. A settings save asks the hidden page to refresh and the model
        // discards it without leaving a trace in its services; the values themselves are the trace that is
        // left, whether or not the settings raised PropertyChanged for the change.
        private static string ValuesOf(object settings)
        {
            if (settings == null)
            {
                return null;
            }

            var type = settings.GetType();
            var values = new StringBuilder();
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!property.CanRead || property.GetIndexParameters().Length > 0)
                {
                    continue;
                }

                values.Append(property.Name).Append('=');
                try
                {
                    values.Append(Show(property.GetValue(settings, null)));
                }
                catch (Exception) when (!PlayniteEnvironment.ThrowAllErrors)
                {
                    values.Append("<error>");
                }

                values.Append(';');
            }

            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                values.Append(field.Name).Append('=');
                try
                {
                    values.Append(Show(field.GetValue(settings)));
                }
                catch (Exception) when (!PlayniteEnvironment.ThrowAllErrors)
                {
                    values.Append("<error>");
                }

                values.Append(';');
            }

            return values.ToString();
        }

        private static string Show(object value)
        {
            if (value == null)
            {
                return "<null>";
            }

            var type = value.GetType();
            if (type.IsPrimitive || type.IsValueType || value is string || value is decimal || value is DateTime)
            {
                return Convert.ToString(value, CultureInfo.InvariantCulture);
            }

            if (value is System.Collections.IEnumerable items)
            {
                var shown = new StringBuilder("[");
                var count = 0;
                foreach (var item in items)
                {
                    if (count++ > 64)
                    {
                        shown.Append("...");
                        break;
                    }

                    shown.Append(Show(item)).Append(',');
                }

                return shown.Append(']').ToString();
            }

            // Something else: only whether it is the same one can be told from here.
            return "<" + RuntimeHelpers.GetHashCode(value).ToString(CultureInfo.InvariantCulture) + ">";
        }

        // Hidden, the add-on's view model ignores its own cache and custom data events, and the refresh its host
        // asks for when its settings are saved. Watched here, either of them makes the page read its data once
        // when it is shown again; without one, it keeps the snapshot it has. The watch stays for the life of the
        // page, counting always: what it counts is compared against what there was when the page was hidden.
        private static Watcher WatcherFor(FrameworkElement overview)
        {
            var viewModel = Field(overview, "_viewModel");
            if (viewModel == null)
            {
                return null;
            }

            if (!awayWatchers.TryGetValue(overview, out var watcher))
            {
                watcher = new Watcher();
                awayWatchers.Add(overview, watcher);
            }

            // Every time it is asked: if the add-on has swapped a service or its settings for another object
            // since, the new one is watched from now on, and the old one's events stop counting alone. Watching
            // only the first objects meant a change on a swapped-in settings object was never counted.
            WatchSlot(watcher, "refreshService", Field(viewModel, "_refreshService"));
            WatchSlot(watcher, "gameCustomDataStore", Field(viewModel, "_gameCustomDataStore"));
            WatchSlot(watcher, "achievementDataService", Field(viewModel, "_achievementDataService"));
            WatchSlot(watcher, "captureLibrary", Field(viewModel, "_captureLibrary"));
            WatchSettings(watcher, "settings", Field(viewModel, "_settings"));
            var controlSettings = Field(overview, "_settings");
            if (controlSettings != null && !ReferenceEquals(controlSettings, Field(viewModel, "_settings")))
            {
                WatchSettings(watcher, "controlSettings", controlSettings);
            }

            return watcher;
        }

        private static void WatchSlot(Watcher watcher, string slot, object source)
        {
            if (source == null ||
                (watcher.WatchedSources.TryGetValue(slot, out var watched) && ReferenceEquals(watched, source)))
            {
                return;
            }

            watcher.WatchedSources[slot] = source;
            switch (slot)
            {
                case "refreshService":
                    WatchEvent(source, "CacheInvalidated", watcher);
                    WatchEvent(source, "CacheDeltaUpdated", watcher);
                    break;
                case "gameCustomDataStore":
                    WatchEvent(source, "CustomDataChanged", watcher);
                    break;
                case "achievementDataService":
                    WatchEvent(source, "TalliesChanged", watcher);
                    break;
                case "captureLibrary":
                    WatchEvent(source, "CapturesChanged", watcher);
                    break;
            }
        }

        private static void WatchSettings(Watcher watcher, string slot, object settings)
        {
            if (settings == null ||
                (watcher.WatchedSources.TryGetValue(slot, out var watched) && ReferenceEquals(watched, settings)))
            {
                return;
            }

            watcher.WatchedSources[slot] = settings;
            WatchEvent(settings, "PropertyChanged", watcher, nameof(Watcher.OnSettingsChanged));
            WatchEvent(settings, "DynamicThemeDefaultsChanged", watcher);
        }

        // A refresh the model has accepted but not yet read into its snapshot: its debounce or delta timer is on,
        // deltas are waiting, a game is loading, or its refresh lock is held by the refresh that is running. The
        // refresh it started and finished leaves none of this behind, and deactivating it would lose the pending one.
        private static bool PendingRefresh(object viewModel)
        {
            if (TimerOn(Field(viewModel, "_refreshDebounceTimer")) || TimerOn(Field(viewModel, "_deltaBatchTimer")))
            {
                return true;
            }

            if (Field(viewModel, "_pendingFullResetFromDelta") is bool fullReset && fullReset)
            {
                return true;
            }

            if (Field(viewModel, "_selectedGameLoadInProgress") is bool loading && loading)
            {
                return true;
            }

            if (Field(viewModel, "_pendingDeltaKeys") is System.Collections.ICollection keys && keys.Count > 0)
            {
                return true;
            }

            var refreshLock = Field(viewModel, "_refreshLock");
            return refreshLock?.GetType().GetProperty("CurrentCount")?.GetValue(refreshLock) is int held && held == 0;
        }

        private static bool TimerOn(object timer)
        {
            return timer is DispatcherTimer active && active.IsEnabled;
        }

        private static void WatchEvent(object source, string name, Watcher watcher, string handlerName = nameof(Watcher.OnChanged))
        {
            if (source == null)
            {
                return;
            }

            try
            {
                var ev = source.GetType().GetEvent(name, BindingFlags.Public | BindingFlags.Instance);
                var parameters = ev?.EventHandlerType.GetMethod("Invoke")?.GetParameters();
                if (parameters == null || parameters.Length != 2)
                {
                    return;
                }

                var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
                var method = handlerName == nameof(Watcher.OnChanged) ?
                    typeof(Watcher).GetMethod(handlerName, flags).MakeGenericMethod(parameters[1].ParameterType) :
                    typeof(Watcher).GetMethod(handlerName, flags);
                if (method == null)
                {
                    return;
                }

                var handler = Delegate.CreateDelegate(ev.EventHandlerType, watcher, method);
                ev.AddEventHandler(source, handler);
                watcher.Stops.Add(() =>
                {
                    try
                    {
                        ev.RemoveEventHandler(source, handler);
                    }
                    catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
                    {
                        logger.Error(e, "Failed to stop watching the achievements data.");
                    }
                });
            }
            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                logger.Error(e, "Failed to watch the achievements data.");
            }
        }

        private static IEnumerable<FrameworkElement> Overviews(FrameworkElement page, List<ContentPresenter> presenters)
        {
            var seen = new HashSet<FrameworkElement>();
            // In an attached presenter the page may still have no visual parent while its layout is suspended.
            foreach (var element in ElementTreeHelper.FindVisualChildren<FrameworkElement>(page)
                .Concat(presenters.Select(presenter => presenter.Content).OfType<FrameworkElement>()))
            {
                if (element.GetType().FullName == OverviewType && seen.Add(element))
                {
                    yield return element;
                }
            }
        }

        // What the add-on's Activate does except reading the whole library again: with nothing changed while the
        // page was away, the data it already has is the one to show. A page that never got to read its data is
        // loaded now.
        private static void Wake(FrameworkElement overview)
        {
            if (Field(overview, "_isActive") is bool active && active)
            {
                return;
            }

            var watcher = WatcherFor(overview);
            var viewModel = Field(overview, "_viewModel");
            if (viewModel == null || Field(viewModel, "_latestSnapshot") == null || watcher == null ||
                !watcher.BaselineTaken || ChangedSinceLeave(overview, viewModel, watcher))
            {
                Call(overview, "Activate");
                return;
            }

            watcher.BaselineTaken = false;

            SetField(viewModel, "_isActive", true);
            Call(viewModel, "AttachSharedSnapshotPublisher", BindingFlags.NonPublic | BindingFlags.Instance);
            Call(Field(viewModel, "_progressTracker"), "SyncToCurrentState");
            SetField(overview, "_isActive", true);
            Call(overview, "FocusInitialFullscreenControllerTarget", BindingFlags.NonPublic | BindingFlags.Instance);
        }

        // Anything that makes the snapshot on show older than the data: an event or a settings change while away,
        // a refresh that was pending when the page was hidden and deactivating cancelled, one that ran its course
        // after that without applying, or a settings object swapped for another meanwhile.
        private static bool ChangedSinceLeave(FrameworkElement overview, object viewModel, Watcher watcher)
        {
            return watcher.PendingAtLeave ||
                watcher.Events != watcher.EventsAtLeave ||
                watcher.SettingsEvents != watcher.SettingsAtLeave ||
                !ReferenceEquals(Field(viewModel, "_latestSnapshot"), watcher.SnapshotAtLeave) ||
                !Equals(Field(viewModel, "_refreshVersion"), watcher.VersionAtLeave) ||
                !ReferenceEquals(Field(viewModel, "_settings"), watcher.SettingsRefAtLeave) ||
                !ReferenceEquals(Field(overview, "_settings"), watcher.ControlSettingsAtLeave) ||
                !Equals(ValuesOf(Field(viewModel, "_settings")), watcher.SettingsValuesAtLeave) ||
                !Equals(ValuesOf(Field(overview, "_settings")), watcher.ControlSettingsValuesAtLeave);
        }

        private static object Field(object target, string name)
        {
            return target?.GetType()
                .GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?
                .GetValue(target);
        }

        private static void SetField(object target, string name, object value)
        {
            target?.GetType()
                .GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?
                .SetValue(target, value);
        }

        private static void Call(object target, string method, BindingFlags flags = BindingFlags.Public | BindingFlags.Instance)
        {
            if (target == null)
            {
                return;
            }

            try
            {
                var call = target.GetType().GetMethod(method, flags, null, Type.EmptyTypes, null);
                call?.Invoke(target, null);
            }
            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                logger.Error(e, "Failed to wake or quiet the achievements page.");
            }
        }

        private static void Quiet(FrameworkElement page, List<Action> resume)
        {
            Type glows = null;
            foreach (var element in ElementTreeHelper.FindVisualChildren<FrameworkElement>(page))
            {
                if (element is ProgressBar bar && bar.IsIndeterminate)
                {
                    bar.SetCurrentValue(ProgressBar.IsIndeterminateProperty, false);
                    resume.Add(() =>
                    {
                        var binding = bar.GetBindingExpression(ProgressBar.IsIndeterminateProperty);
                        if (binding != null)
                        {
                            binding.UpdateTarget();
                        }
                        else
                        {
                            bar.SetCurrentValue(ProgressBar.IsIndeterminateProperty, true);
                        }
                    });
                }

                var timer = GetChartTimer(element);
                if (timer?.IsEnabled == true)
                {
                    timer.Stop();
                    resume.Add(timer.Start);
                }

                if (glows == null && element.GetType().Namespace?.StartsWith("PlayniteAchievements.", StringComparison.Ordinal) == true)
                {
                    glows = element.GetType().Assembly.GetType("PlayniteAchievements.Views.Helpers.RarityGlowPulse");
                }
            }

            if (glows != null)
            {
                QuietGlows(page, glows, resume);
            }
        }

        // A chart of LiveCharts, which the add-on brings and Atrio has no reference to.
        private static DispatcherTimer GetChartTimer(FrameworkElement element)
        {
            object Value(object of, Type type, string name) => type?.GetProperty(name)?.GetValue(of);

            for (var type = element.GetType(); type != null; type = type.BaseType)
            {
                if (type.FullName == "LiveCharts.Wpf.Charts.Base.Chart")
                {
                    var model = Value(element, type, "Model");
                    var updater = Value(model, model?.GetType(), "Updater");
                    return Value(updater, updater?.GetType(), "Timer") as DispatcherTimer;
                }
            }

            return null;
        }

        // The pulses of the add-on are endless animation clocks. A paused one still has every frame drawn: they are
        // stopped, and begun again. Each element holds the one that drives it, shared with others or its own, and the
        // add-on holds for good the one it gives out to those that share.
        private static void QuietGlows(FrameworkElement page, Type glows, List<Action> resume)
        {
            const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Static;
            var effect = glows.GetField("EffectClockProperty", hidden)?.GetValue(null) as DependencyProperty;
            var pulse = glows.GetField("ElementPulseProperty", hidden)?.GetValue(null) as DependencyProperty;
            var inPage = new HashSet<AnimationClock>();
            foreach (var element in ElementTreeHelper.FindVisualChildren<FrameworkElement>(page))
            {
                if (effect != null && element.GetValue(effect) is AnimationClock own)
                {
                    inPage.Add(own);
                }

                var held = pulse == null ? null : element.GetValue(pulse);
                if (held?.GetType().GetField("Clock", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(held) is AnimationClock drives)
                {
                    inPage.Add(drives);
                }
            }

            var shared = glows.GetField("_sharedElementClock", hidden);
            var common = shared?.GetValue(null) as AnimationClock;
            var clocks = new HashSet<AnimationClock>(inPage);
            if (common != null)
            {
                clocks.Add(common);
                // Whoever asks for a pulse meanwhile gets a new one, which runs.
                shared.SetValue(null, null);
                // Handed back when shown, unless there is a new one by then.
                resume.Add(() =>
                {
                    if (shared.GetValue(null) == null)
                    {
                        shared.SetValue(null, common);
                    }
                });
            }

            foreach (var clock in clocks)
            {
                var controller = clock.Controller;
                if (controller != null)
                {
                    controller.Stop();
                    resume.Add(() =>
                    {
                        // One that nothing holds any more would run with nobody able to stop it.
                        if (inPage.Contains(clock) || ReferenceEquals(shared.GetValue(null), clock))
                        {
                            controller.Begin();
                        }
                    });
                }
            }
        }
    }
}
