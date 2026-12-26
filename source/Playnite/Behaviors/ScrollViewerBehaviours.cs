using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using Playnite.Atrio;

namespace Playnite.Behaviors
{
    /// <summary>
    /// Moves the content towards where the wheel asked to go. Each notch moves the target and the movement goes on
    /// from where it is and at the speed it has, so turning the wheel without stopping is a single glide.
    /// </summary>
    public class ScrollAnimationData
    {
        private readonly ScrollViewer scroller;
        private readonly Func<double, bool> step;
        private double position;
        private double lastSet;
        private double lastObserved;
        private double speed;

        public bool IsAnimating { get; private set; }
        public FrameworkElement ScrollOwner { get; set; }
        public double TargetOffset { get; set; }

        public ScrollAnimationData(ScrollViewer scroller, FrameworkElement owner)
        {
            this.scroller = scroller;
            ScrollOwner = owner;
            step = Step;
        }

        public void BeginAnimation(double to, TimeSpan time)
        {
            TargetOffset = to;

            // What is left goes down exponentially: after four times this only 2 % is left.
            speed = 4 / Math.Max(0.02, time.TotalSeconds);
            if (!IsAnimating)
            {
                IsAnimating = true;
                position = scroller.VerticalOffset;
                lastSet = position;
                lastObserved = position;
            }

            // Every notch asks again, even mid-glide: if the glide stalled, this is what wakes it.
            FramePacer.Current.Add(step);
        }

        public void Stop()
        {
            IsAnimating = false;
        }

        private bool Step(double seconds)
        {
            // Its own Visibility stops the glide, not IsVisible: a scroller outside a window (or under
            // a hidden ancestor) reports IsVisible false, and that used to abandon a glide in flight.
            if (!IsAnimating || scroller.Visibility != Visibility.Visible)
            {
                IsAnimating = false;
                return false;
            }

            // Only the part of the change outside what our own last ScrollTo asked for counts as
            // external: with the PC loaded that ScrollTo applies late, and counting the lag as an
            // external move kept subtracting it from the target, so the glide landed short.
            var current = scroller.VerticalOffset;
            var low = Math.Min(lastObserved, lastSet);
            var high = Math.Max(lastObserved, lastSet);
            var moved = current > high ? current - high : current < low ? current - low : 0;
            lastObserved = current;
            if (Math.Abs(moved) > Math.Max(50, scroller.ViewportHeight / 2))
            {
                // Something else took the content to another place (another list, back to the top): it stays there.
                IsAnimating = false;
                return false;
            }

            // A virtualized list corrects its offset when it learns the real height of what comes in.
            position += moved;
            TargetOffset = Math.Max(0, Math.Min(TargetOffset + moved, scroller.ScrollableHeight));
            position += (TargetOffset - position) * (1 - Math.Exp(-speed * seconds));
            if (Math.Abs(TargetOffset - position) < 0.5)
            {
                position = TargetOffset;
                IsAnimating = false;
            }

            lastSet = Math.Max(0, Math.Min(position, scroller.ScrollableHeight));
            scroller.ScrollToVerticalOffset(lastSet);
            return IsAnimating;
        }
    }

    public class ScrollViewerBehaviours
    {
        // ---------------- VerticalOffset
        // This is "internal" property only, should NOT be used in any other place.
        public static DependencyProperty ScrollDataProperty = DependencyProperty.RegisterAttached(
            "ScrollData",
            typeof(ScrollAnimationData),
            typeof(ScrollViewerBehaviours),
            new PropertyMetadata(null));

        public static void SetScrollData(FrameworkElement target, ScrollAnimationData value)
        {
            target.SetValue(ScrollDataProperty, value);
        }

        public static ScrollAnimationData GetScrollData(FrameworkElement target)
        {
            return (ScrollAnimationData)target.GetValue(ScrollDataProperty);
        }

        // ---------------- ScrollAmount
        public static readonly DependencyProperty SensitivityProperty = DependencyProperty.RegisterAttached(
            "Sensitivity",
            typeof(double),
            typeof(ScrollViewerBehaviours),
            new PropertyMetadata(0.0));

        public static void SetSensitivity(DependencyObject obj, double value)
        {
            obj.SetValue(SensitivityProperty, value);
        }

        public static double GetSensitivity(DependencyObject obj)
        {
            return (double)obj.GetValue(SensitivityProperty);
        }

        // ---------------- TimeDuration
        public static DependencyProperty SpeedProperty = DependencyProperty.RegisterAttached(
            "Speed",
            typeof(TimeSpan),
            typeof(ScrollViewerBehaviours),
            new PropertyMetadata(new TimeSpan(0, 0, 0, 0, 250)));

        public static void SetSpeed(FrameworkElement target, TimeSpan value)
        {
            target.SetValue(SpeedProperty, value);
        }

        public static TimeSpan GetSpeed(FrameworkElement target)
        {
            return (TimeSpan)target.GetValue(SpeedProperty);
        }

        // ---------------- SmoothScrollEnabled
        public static DependencyProperty SmoothScrollEnabledProperty = DependencyProperty.RegisterAttached(
            "SmoothScrollEnabled",
            typeof(bool),
            typeof(ScrollViewerBehaviours),
            new PropertyMetadata(false));

        public static void SetSmoothScrollEnabled(FrameworkElement target, bool value)
        {
            target.SetValue(SmoothScrollEnabledProperty, value);
        }

        public static bool GetSmoothScrollEnabled(FrameworkElement target)
        {
            return (bool)target.GetValue(SmoothScrollEnabledProperty);
        }

        // ---------------- CustomScrollEnabled
        public static DependencyProperty CustomScrollEnabledProperty = DependencyProperty.RegisterAttached(
            "CustomScrollEnabled",
            typeof(bool),
            typeof(ScrollViewerBehaviours),
            new PropertyMetadata(false, OnCustomScrollEnabledChanged));

        public static void SetCustomScrollEnabled(FrameworkElement target, bool value)
        {
            target.SetValue(CustomScrollEnabledProperty, value);
        }

        public static bool GetCustomScrollEnabled(FrameworkElement target)
        {
            return (bool)target.GetValue(CustomScrollEnabledProperty);
        }

        private static void OnCustomScrollEnabledChanged(DependencyObject obj, DependencyPropertyChangedEventArgs args)
        {
            if (DesignerProperties.GetIsInDesignMode(obj))
            {
                return;
            }

            var control = (FrameworkElement)obj;
            if (obj is ScrollViewer scr)
            {
                SetScrollerEvents(control, scr, (bool)args.NewValue);
            }
            else
            {
                if (control.IsLoaded)
                {
                    var scroll = ElementTreeHelper.FindVisualChildren<ScrollViewer>(obj).FirstOrDefault();
                    if (scroll != null)
                    {
                        SetScrollerEvents(control, scroll, (bool)args.NewValue);
                    }
                }
                else
                {
                    void controlLoaded(object a, RoutedEventArgs e)
                    {
                        var ctrl = (FrameworkElement)a;
                        ctrl.Loaded -= controlLoaded;
                        var scroll = ElementTreeHelper.FindVisualChildren<ScrollViewer>(ctrl).FirstOrDefault();
                        if (scroll != null)
                        {
                            SetScrollerEvents(control, scroll, (bool)args.NewValue);
                        }
                    }

                    control.Loaded += controlLoaded;
                }
            }
        }

        private static void SetScrollerEvents(FrameworkElement owner, ScrollViewer scroller, bool hook)
        {
            if (hook)
            {
                SetScrollData(scroller, new ScrollAnimationData(scroller, owner));
                scroller.PreviewMouseWheel += PreviewMouseWheel;
                scroller.PreviewMouseDown += PreviewMouseDown;
            }
            else
            {
                SetScrollData(scroller, null);
                scroller.PreviewMouseWheel -= PreviewMouseWheel;
                scroller.PreviewMouseDown -= PreviewMouseDown;
            }
        }

        private static void PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            // Taking the scroll bar, or choosing something, stops it.
            GetScrollData((FrameworkElement)sender)?.Stop();
        }

        /// <summary>The wheel belongs to a list inside of this one, such as the one of an open combo box.</summary>
        private static bool IsForInnerScroll(ScrollViewer scroller, object source)
        {
            var element = source as DependencyObject;
            while (element != null && element != scroller)
            {
                if (element is ScrollViewer inner && inner.ComputedVerticalScrollBarVisibility == Visibility.Visible)
                {
                    return true;
                }

                element = (element is Visual || element is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(element) : null) ??
                          LogicalTreeHelper.GetParent(element);
            }

            return false;
        }

        private static void PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Handled)
            {
                return;
            }

            var mouseDelta = (double)e.Delta;
            var scrollData = GetScrollData(sender as FrameworkElement);
            var sensitivity = GetSensitivity(scrollData.ScrollOwner);
            var scroll = sender as ScrollViewer;
            if (scroll.ComputedVerticalScrollBarVisibility != Visibility.Visible || IsForInnerScroll(scroll, e.OriginalSource))
            {
                return;
            }

            if (GetSmoothScrollEnabled(scrollData.ScrollOwner))
            {
                var targetOffset = scrollData.TargetOffset;
                if (!scrollData.IsAnimating)
                {
                    targetOffset = scroll.VerticalOffset;
                }

                var newOffset = targetOffset - (mouseDelta * sensitivity);
                if (newOffset < 0)
                {
                    newOffset = 0;
                }
                if (newOffset > scroll.ScrollableHeight)
                {
                    newOffset = scroll.ScrollableHeight;
                }

                scrollData.BeginAnimation(newOffset, GetSpeed(scrollData.ScrollOwner));
            }
            else
            {
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset - e.Delta * sensitivity);
            }

            e.Handled = true;
        }
    }
}
