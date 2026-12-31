using System;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Playnite.Atrio
{
    /// <summary>
    /// A page fades in rising a few pixels, and only once it is placed: <see cref="Prepare"/> holds it invisible
    /// from before it goes on screen and <see cref="Play"/> starts the fade after its layout, outside of the pass
    /// that draws it for the first time. Started inside that pass, the clock of the animation would run while a
    /// heavy page is still being placed, and the page would show up all at once. While the fade runs, the frames
    /// follow the pace of the screen; when it ends, the page is left with no animation and no transform. What was on
    /// screen may stay under it meanwhile (<see cref="Cover"/>), so that no frame is left without a page. With the
    /// animations of Windows off nothing fades.
    /// </summary>
    public static class PageFade
    {
        private const double Offset = 12;
        // Short: a page that was kept is ready at once, and the fade is all there is left to wait for.
        private static readonly TimeSpan duration = TimeSpan.FromMilliseconds(150);

        // A page nobody places (the window is not being laid out) is not left invisible for longer than this.
        private static readonly TimeSpan patience = TimeSpan.FromSeconds(1);

        private sealed class State
        {
            public int Generation;
            public TranslateTransform Raise;
            public bool Fading;
            public bool CachedView;
            public bool CachedUnder;
            // What stays on screen under the page while it shows up, and who is told when it isn't needed anymore.
            public UIElement Under;
            public Action Done;
        }

        private static readonly ConditionalWeakTable<FrameworkElement, State> states =
            new ConditionalWeakTable<FrameworkElement, State>();

        // Views that show at once, whole: a saved picture of a page, which is already the drawing of the page.
        private static readonly ConditionalWeakTable<FrameworkElement, object> shownAtOnce =
            new ConditionalWeakTable<FrameworkElement, object>();

        /// <summary>The animations of Windows, for tests.</summary>
        public static Func<bool> Animates { get; set; } = () => SystemParameters.ClientAreaAnimation;

        /// <summary>Marks a view to show whole at once, with no fade: it is already drawn.</summary>
        public static void ShowAtOnce(FrameworkElement view)
        {
            if (view != null)
            {
                shownAtOnce.GetOrCreateValue(view);
            }
        }

        /// <summary>Holds the page invisible and a few pixels low, from before it is put on screen.</summary>
        public static void Prepare(FrameworkElement view)
        {
            if (view == null || shownAtOnce.TryGetValue(view, out _))
            {
                return;
            }

            if (!Animates())
            {
                Finish(view);
                return;
            }

            var state = states.GetOrCreateValue(view);
            state.Generation++;
            StopAnimations(view, state);
            Release(state);
            state.Raise = new TranslateTransform(0, Offset);

            // Current values leave the styles and bindings of the page alone: invalidating brings them back.
            view.SetCurrentValue(UIElement.OpacityProperty, 0d);
            view.SetCurrentValue(UIElement.RenderTransformProperty, state.Raise);
        }

        /// <summary>Whether the page is prepared and has not begun to show up.</summary>
        public static bool IsHeld(FrameworkElement view)
        {
            return view != null && states.TryGetValue(view, out var state) && state.Raise != null && !state.Fading;
        }

        /// <summary>Whether the page is not whole on screen yet: waiting to show up, or showing up.</summary>
        public static bool IsShowing(FrameworkElement view)
        {
            return view != null && states.TryGetValue(view, out var state) && state.Raise != null;
        }

        /// <summary>
        /// Keeps <paramref name="under"/>, what is on screen now, below a prepared page until that one has shown up:
        /// it goes out as the page comes in. <paramref name="done"/> is called once, when it isn't needed anymore.
        /// </summary>
        public static void Cover(FrameworkElement view, UIElement under, Action done)
        {
            if (view == null || !states.TryGetValue(view, out var state) || state.Raise == null)
            {
                done();
                return;
            }

            Release(state);
            state.Under = under;
            state.Done = done;
        }

        /// <summary>Shows the page whole at once, ending its wait or its fade.</summary>
        public static void Finish(FrameworkElement view)
        {
            if (view != null && states.TryGetValue(view, out var state) && state.Raise != null)
            {
                // The start or the end that may still be on its way is not for this page anymore.
                state.Generation++;
                Finish(view, state, state.Generation);
            }
        }

        /// <summary>Starts the fade of a prepared page as soon as it has been placed and laid out.</summary>
        public static void Play(FrameworkElement view)
        {
            if (view == null || !states.TryGetValue(view, out var state) || state.Raise == null)
            {
                return;
            }

            var generation = state.Generation;
            var waiting = true;
            DispatcherTimer timer = null;
            EventHandler laidOut = null;

            void Go()
            {
                if (!waiting)
                {
                    return;
                }

                waiting = false;
                timer.Stop();
                view.LayoutUpdated -= laidOut;
                if (state.Generation != generation)
                {
                    return;
                }

                if (IsPlaced(view))
                {
                    Start(view, state, generation);
                }
                else
                {
                    Finish(view, state, generation);
                }
            }

            // Loaded goes after the render pass under way and after the Loaded handlers of the page.
            void GoAfterRender() => view.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(Go));

            laidOut = (_, __) =>
            {
                if (IsPlaced(view))
                {
                    view.LayoutUpdated -= laidOut;
                    GoAfterRender();
                }
            };

            timer = new DispatcherTimer(patience, DispatcherPriority.Background, (_, __) => Go(), view.Dispatcher);
            if (IsPlaced(view))
            {
                // The same page was already on screen: no layout is going to come.
                GoAfterRender();
            }
            else
            {
                view.LayoutUpdated += laidOut;
            }
        }

        private static bool IsPlaced(FrameworkElement view)
        {
            return VisualTreeHelper.GetParent(view) != null && view.IsMeasureValid && view.IsArrangeValid;
        }

        private static void Start(FrameworkElement view, State state, int generation)
        {
            state.Fading = true;
            FramePacer.Current.KeepFor(duration + TimeSpan.FromMilliseconds(50));

            // Composite each page from one cached surface while it fades and rises, instead of redrawing its
            // whole visual tree (and any effects inside it) into an intermediate surface on every frame.
            if (view.CacheMode == null)
            {
                view.SetCurrentValue(UIElement.CacheModeProperty, new BitmapCache());
                state.CachedView = true;
            }

            if (state.Under != null && state.Under.CacheMode == null)
            {
                state.Under.SetCurrentValue(UIElement.CacheModeProperty, new BitmapCache());
                state.CachedUnder = true;
            }

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var fade = new DoubleAnimation(0, 1, duration) { EasingFunction = ease };
            fade.Completed += (_, __) => Finish(view, state, generation);
            view.BeginAnimation(UIElement.OpacityProperty, fade);
            state.Raise.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(Offset, 0, duration) { EasingFunction = ease });
            // The same curve the other way round: the two add up to a whole page all along.
            state.Under?.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0, duration) { EasingFunction = ease });
        }

        private static void Finish(FrameworkElement view, State state, int generation)
        {
            // A newer change may have taken this page over: its own fade owns it now.
            if (state.Generation != generation)
            {
                return;
            }

            StopAnimations(view, state);
            state.Raise = null;
            view.InvalidateProperty(UIElement.OpacityProperty);
            view.InvalidateProperty(UIElement.RenderTransformProperty);
            if (state.CachedView)
            {
                state.CachedView = false;
                view.InvalidateProperty(UIElement.CacheModeProperty);
            }

            Release(state);
        }

        private static void Release(State state)
        {
            var under = state.Under;
            var done = state.Done;
            var cachedUnder = state.CachedUnder;
            state.Under = null;
            state.Done = null;
            state.CachedUnder = false;
            // Taken off the screen first, and only then left without its fade.
            done?.Invoke();
            under?.BeginAnimation(UIElement.OpacityProperty, null);
            if (cachedUnder)
            {
                under?.InvalidateProperty(UIElement.CacheModeProperty);
            }
        }

        private static void StopAnimations(FrameworkElement view, State state)
        {
            if (!state.Fading)
            {
                return;
            }

            state.Fading = false;
            view.BeginAnimation(UIElement.OpacityProperty, null);
            state.Raise.BeginAnimation(TranslateTransform.YProperty, null);
            if (state.CachedView)
            {
                state.CachedView = false;
                view.InvalidateProperty(UIElement.CacheModeProperty);
            }
        }
    }
}
