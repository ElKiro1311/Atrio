using Playnite.SDK;
using System;
using System.Collections.Generic;
using System.Reflection;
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
    /// the chart is on screen, its bars of progress without an end and the glow of the rare achievements.
    /// </summary>
    public static class PageQuiet
    {
        private static readonly ILogger logger = LogManager.GetLogger();

        public static void Keep(FrameworkElement page)
        {
            var resume = new List<Action>();
            var away = false;

            void Leave(object sender, RoutedEventArgs args)
            {
                away = true;
                // Once it's hidden: hiding it is itself what wakes some of this.
                page.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    // Once quiet it isn't done again: what runs by then may be in use somewhere else.
                    if (away && resume.Count == 0)
                    {
                        Try(() => Quiet(page, resume));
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
                resume.ForEach(Try);
                resume.Clear();
            }

            page.AddHandler(PageKeeper.LeavingEvent, new RoutedEventHandler(Leave));
            page.AddHandler(PageKeeper.ReturnedEvent, new RoutedEventHandler(Return));
            // Taken off the window, it may still not be gone.
            page.Unloaded += Leave;
            page.Loaded += Return;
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
