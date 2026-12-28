using System;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Playnite.Atrio
{
    /// <summary>
    /// Shows one page of the row of tabs at a time. A page marked with <see cref="KeepProperty"/> stays mounted when
    /// the user leaves it, hidden and with its layout suspended, so that coming back doesn't mount, measure and draw
    /// all of it again. While away it is not laid out or drawn, like a page that was taken off the window. The other
    /// pages are taken off when left. A page that fades in (see <see cref="PageFade"/>) does it over the kept one that
    /// was there, which is left once the new one covers it. A kept page can also be mounted before anybody asks for
    /// it, with <see cref="Prepare"/> and <see cref="Stow"/>.
    /// </summary>
    public class PageKeeper : Grid
    {
        // The holder of one page. The page is never touched: its visibility, style and fade stay its own.
        private sealed class Slot : Border
        {
            public bool Away;
            // Mounted ahead of time and still filling: laid out under the page on screen, unseen.
            public bool Preparing;
        }

        // What WPF does to a subtree taken off the window: nothing in it is measured, arranged or drawn until it's
        // back. There is no public way to ask for that while the subtree stays on the window.
        private static readonly Action<Visual> suspendLayout = CreateInternal<Action<Visual>>("PropagateSuspendLayout");
        private static readonly Action<Visual, Visual> resumeLayout = CreateInternal<Action<Visual, Visual>>("PropagateResumeLayout");

        /// <summary>Without it no page is kept: each one is taken off when left.</summary>
        public static bool CanKeep => suspendLayout != null && resumeLayout != null;

        public static readonly DependencyProperty PageProperty = DependencyProperty.Register(
            nameof(Page), typeof(FrameworkElement), typeof(PageKeeper),
            new PropertyMetadata(null, (sender, e) => ((PageKeeper)sender).Show((FrameworkElement)e.NewValue)));

        public static readonly DependencyProperty KeepProperty = DependencyProperty.RegisterAttached(
            "Keep", typeof(bool), typeof(PageKeeper), new PropertyMetadata(false, OnKeepChanged));

        /// <summary>
        /// Raised on a kept page each time it is shown again, or mounted again by <see cref="Prepare"/>: it gets no
        /// Loaded then.
        /// </summary>
        public static readonly RoutedEvent ReturnedEvent = EventManager.RegisterRoutedEvent(
            "Returned", RoutingStrategy.Direct, typeof(RoutedEventHandler), typeof(PageKeeper));

        /// <summary>
        /// Raised on a kept page each time it is about to be hidden, while it is still on screen: at once, or when the
        /// page fading in over it has covered it.
        /// </summary>
        public static readonly RoutedEvent LeavingEvent = EventManager.RegisterRoutedEvent(
            "Leaving", RoutingStrategy.Direct, typeof(RoutedEventHandler), typeof(PageKeeper));

        private Slot current;
        // The page before it, still on screen under it while it fades in.
        private Slot covered;

        public FrameworkElement Page
        {
            get => (FrameworkElement)GetValue(PageProperty);
            set => SetValue(PageProperty, value);
        }

        public static bool GetKeep(DependencyObject page)
        {
            return (bool)page.GetValue(KeepProperty);
        }

        /// <summary>Turned off on a page that is away, the page is taken off at once.</summary>
        public static void SetKeep(DependencyObject page, bool keep)
        {
            page.SetValue(KeepProperty, keep);
        }

        /// <summary>Whether the element is in a kept page that isn't the one on screen.</summary>
        public static bool IsAway(DependencyObject element)
        {
            while (element != null)
            {
                if (element is Slot slot)
                {
                    return slot.Away;
                }

                element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
            }

            return false;
        }

        /// <summary>
        /// Mounts a kept page that isn't on screen and lays it out where it will be shown, without showing it, so that
        /// it can read what it shows and build its lists. It's hidden again with <see cref="Stow"/>, or shown as it is
        /// if the user asks for it first. One that was stowed, or left, is brought back to this where it is: hidden, it
        /// never builds what it is still missing.
        /// </summary>
        /// <returns>False if the page can't be kept, is mounted somewhere else, or is on screen or being prepared
        /// already.</returns>
        public bool Prepare(FrameworkElement page)
        {
            if (!CanKeep || page == null || !GetKeep(page))
            {
                return false;
            }

            if (page.Parent is Slot hidden && hidden.Parent == this && hidden.Away)
            {
                BeginPreparing(hidden);
                BringBack(hidden, page);
                page.RaiseEvent(new RoutedEventArgs(ReturnedEvent, page));
                return true;
            }

            if (page.Parent != null)
            {
                return false;
            }

            var slot = new Slot { Child = page };
            BeginPreparing(slot);
            Children.Insert(0, slot);
            return true;
        }

        /// <summary>Whether the page is mounted by <see cref="Prepare"/> and not yet stowed or shown.</summary>
        public bool IsPreparing(FrameworkElement page)
        {
            return page?.Parent is Slot slot && slot.Parent == this && slot.Preparing;
        }

        /// <summary>Hides a prepared page like one that was left: from here on it does no work until it's shown.</summary>
        public void Stow(FrameworkElement page)
        {
            if (IsPreparing(page))
            {
                var slot = (Slot)page.Parent;
                EndPreparing(slot);
                Hide(slot, page);
            }
        }

        private static void RefuseFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            e.Handled = true;
        }

        private void BeginPreparing(Slot slot)
        {
            slot.Preparing = true;
            slot.Opacity = 0;
            slot.IsHitTestVisible = false;
            // Nothing in it is reached with the keys or the controller.
            KeyboardNavigation.SetTabNavigation(slot, KeyboardNavigationMode.None);
            KeyboardNavigation.SetDirectionalNavigation(slot, KeyboardNavigationMode.None);
            KeyboardNavigation.SetControlTabNavigation(slot, KeyboardNavigationMode.None);
            // A page that puts the focus on one of its controls when it opens must not take it from the one in use.
            slot.PreviewGotKeyboardFocus += RefuseFocus;
            // Under the page on screen.
            SetZIndex(slot, 0);
        }

        private static void BringBack(Slot slot, FrameworkElement page)
        {
            slot.Away = false;
            resumeLayout(slot, page);
            slot.Visibility = Visibility.Visible;
        }

        private static void EndPreparing(Slot slot)
        {
            slot.Preparing = false;
            slot.PreviewGotKeyboardFocus -= RefuseFocus;
            slot.ClearValue(OpacityProperty);
            slot.ClearValue(IsHitTestVisibleProperty);
            slot.ClearValue(KeyboardNavigation.TabNavigationProperty);
            slot.ClearValue(KeyboardNavigation.DirectionalNavigationProperty);
            slot.ClearValue(KeyboardNavigation.ControlTabNavigationProperty);
        }

        private static void OnKeepChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        {
            if (!(bool)e.NewValue && sender is FrameworkElement page && page.Parent is Slot slot &&
                (slot.Away || slot.Preparing) && slot.Parent is PageKeeper keeper)
            {
                keeper.Remove(slot);
            }
        }

        private void Show(FrameworkElement page)
        {
            if (current != null && current.Child == page)
            {
                return;
            }

            Settle();
            if (current != null && current.Child == page)
            {
                // Asked back before the page that was to take its place got to be seen: it never left the screen.
                PageFade.Finish(page);
                return;
            }

            var old = current;
            current = null;
            // Only a kept page stays under the new one. The one of the browser isn't kept: it is a window of its own
            // inside the page, and would stay on top.
            var cover = old?.Child is FrameworkElement left && GetKeep(left) && PageFade.IsHeld(page);
            if (!cover)
            {
                Leave(old);
                // Fading in from nothing would leave the screen empty: after a page it can't fade over, it shows at once.
                if (old != null)
                {
                    PageFade.Finish(page);
                }
            }

            if (page == null)
            {
                return;
            }

            if (page.Parent is Slot slot && slot.Parent == this && slot.Preparing)
            {
                // Asked for before it was stowed: it's already in place.
                EndPreparing(slot);
                current = slot;
            }
            else if (page.Parent is Slot kept && kept.Parent == this)
            {
                slot = kept;
                BringBack(slot, page);
                current = slot;
                page.RaiseEvent(new RoutedEventArgs(ReturnedEvent, page));
            }
            else
            {
                current = new Slot { Child = page };
                Children.Add(current);
            }

            SetZIndex(current, 1);
            if (cover)
            {
                covered = old;
                SetZIndex(old, 0);
                old.IsHitTestVisible = false;
                ClosePopups(old);
                PageFade.Cover(page, old, () => Uncover(old));
            }
        }

        // Ends the fade under way, so that only one page is on screen: the one the user is looking at.
        private void Settle()
        {
            if (covered == null)
            {
                return;
            }

            var page = current.Child as FrameworkElement;
            if (PageFade.IsHeld(page))
            {
                // The new one hasn't been seen: the one under it is still the page on screen.
                var unseen = current;
                current = covered;
                covered = null;
                current.IsHitTestVisible = true;
                SetZIndex(current, 1);
                PageFade.Finish(page);
                Leave(unseen);
            }
            else
            {
                PageFade.Finish(page);
            }
        }

        private void Uncover(Slot slot)
        {
            if (covered == slot)
            {
                covered = null;
                Leave(slot);
            }
        }

        private void Leave(Slot slot)
        {
            if (slot == null)
            {
                return;
            }

            slot.IsHitTestVisible = true;
            if (CanKeep && slot.Child is FrameworkElement page && GetKeep(page))
            {
                Hide(slot, page);
            }
            else
            {
                Remove(slot);
            }
        }

        private static void Hide(Slot slot, FrameworkElement page)
        {
            // A popup is a window of its own: hiding the page would leave it open on top of the next one.
            ClosePopups(slot);
            page.RaiseEvent(new RoutedEventArgs(LeavingEvent, page));
            slot.Away = true;
            slot.Visibility = Visibility.Collapsed;
            suspendLayout(page);
        }

        private void Remove(Slot slot)
        {
            slot.Child = null;
            Children.Remove(slot);
        }

        private static void ClosePopups(DependencyObject parent)
        {
            var count = VisualTreeHelper.GetChildrenCount(parent);
            for (var i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is Popup popup)
                {
                    if (popup.IsOpen)
                    {
                        if (popup.TemplatedParent is ComboBox list)
                        {
                            list.IsDropDownOpen = false;
                        }
                        else
                        {
                            popup.SetCurrentValue(Popup.IsOpenProperty, false);
                        }
                    }
                }
                else
                {
                    ClosePopups(child);
                }
            }
        }

        private static T CreateInternal<T>(string name) where T : class
        {
            var parameters = typeof(T).GetGenericArguments();
            var method = typeof(UIElement).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static, null, parameters, null);
            return method == null ? null : Delegate.CreateDelegate(typeof(T), method, false) as T;
        }
    }
}
