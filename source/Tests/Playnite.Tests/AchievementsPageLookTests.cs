using NUnit.Framework;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Playnite.Tests
{
    public sealed class DateDisplayModeConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            return values?.FirstOrDefault();
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }

    [TestFixture]
    [Apartment(ApartmentState.STA)]
    public class AchievementsPageLookTests
    {
        private static Type Look()
        {
            var app = typeof(AchievementsPageLookTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .Single(a => a.Key == "AtrioApp").Value;
            return Assembly.LoadFrom(Path.Combine(app, "Atrio.exe"))
                .GetType("Playnite.DesktopApp.Atrio.AchievementsPageLook", true);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference[] MakeLookedAtPage()
        {
            var home = new Grid();
            var buttons = new StackPanel();
            home.Children.Add(buttons);
            var cell = new TextBlock();
            home.Children.Add(cell);
            var original = new DateDisplayModeConverter();
            var binding = new MultiBinding { Converter = original };
            binding.Bindings.Add(new Binding("Tag") { Source = cell });
            BindingOperations.SetBinding(cell, TextBlock.TextProperty, binding);

            var look = Look();
            look.GetMethod("Register", BindingFlags.Public | BindingFlags.Static)
                .Invoke(null, new object[] { home, buttons });
            look.GetMethod("Rebind", BindingFlags.NonPublic | BindingFlags.Static)
                .Invoke(null, new object[] { cell, TextBlock.TextProperty });

            return new[] { new WeakReference(home), new WeakReference(buttons), new WeakReference(original) };
        }

        [Test]
        public void ThePageItStyledIsLetGoOfTest()
        {
            var weak = MakeLookedAtPage();

            for (var i = 0; i < 3; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            Assert.IsFalse(weak[0].IsAlive, "the page of the add-on is let go of");
            Assert.IsFalse(weak[1].IsAlive, "the buttons of the page are let go of");
            Assert.IsFalse(weak[2].IsAlive, "the converter of the page is let go of");
        }

        [Test]
        public void WatchColumnsStopsScanningOnLayoutUpdatedOnceTableIsFoundTest()
        {
            var look = Look();
            var dressingType = look.GetNestedType("Dressing", BindingFlags.NonPublic);
            var dressing = Activator.CreateInstance(dressingType, true);
            var watchColumns = look.GetMethod("WatchColumns", BindingFlags.NonPublic | BindingFlags.Static);
            var attachCallsField = look.GetField("attachCalls", BindingFlags.NonPublic | BindingFlags.Static);

            // Start with an empty container so LayoutUpdated has to be attached to catch the table when it arrives.
            var list = new ContentControl();
            watchColumns.Invoke(null, new object[] { list, "GameSummariesGridControl", dressing });

            list.Measure(new Size(400, 300));
            list.Arrange(new Rect(0, 0, 400, 300));
            list.UpdateLayout();

            // Now add the table and run a layout pass so WatchColumns finds it and detaches LayoutUpdated.
            list.Content = new DataGrid();
            list.Measure(new Size(400, 300));
            list.Arrange(new Rect(0, 0, 400, 300));
            list.UpdateLayout();

            var callsAfterFound = (int)attachCallsField.GetValue(null);

            // Many subsequent layout passes must not re-scan the table.
            for (var i = 0; i < 30; i++)
            {
                list.InvalidateMeasure();
                list.InvalidateArrange();
                list.UpdateLayout();
            }

            var callsAfterManyLayouts = (int)attachCallsField.GetValue(null);
            Assert.AreEqual(callsAfterFound, callsAfterManyLayouts,
                "LayoutUpdated must be detached once the DataGrid is found and watched");
        }

        private static void DrainDispatcher(Dispatcher dispatcher)
        {
            var frame = new DispatcherFrame();
            dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new DispatcherOperationCallback(_ =>
            {
                frame.Continue = false;
                return null;
            }), null);
            Dispatcher.PushFrame(frame);
        }

        [Test]
        public void WatchColumnsSchedulesOnceWhenWatchedListBecomesVisibleAgainTest()
        {
            var look = Look();
            var dressingType = look.GetNestedType("Dressing", BindingFlags.NonPublic);
            var dressing = Activator.CreateInstance(dressingType, true);
            var passesField = dressingType.GetField("Passes", BindingFlags.Public | BindingFlags.Instance);
            var pendingField = dressingType.GetField("Pending", BindingFlags.Public | BindingFlags.Instance);
            var watchColumns = look.GetMethod("WatchColumns", BindingFlags.NonPublic | BindingFlags.Static);
            var attachCallsField = look.GetField("attachCalls", BindingFlags.NonPublic | BindingFlags.Static);

            // Message-only window (HWND_MESSAGE): invisible, no taskbar icon, lets IsVisibleChanged fire normally.
            var parameters = new HwndSourceParameters("AchievementsPageLookTest")
            {
                Width = 400,
                Height = 300,
                ParentWindow = new IntPtr(-3)
            };
            using (var source = new HwndSource(parameters))
            {
                var list = new ContentControl { Content = new DataGrid() };
                source.RootVisual = list;
                list.UpdateLayout();
                Assert.IsTrue(list.IsVisible);

                watchColumns.Invoke(null, new object[] { list, "GameSummariesGridControl", dressing });
                DrainDispatcher(list.Dispatcher);

                var passesAfterInitial = (int)passesField.GetValue(dressing);
                var callsAfterInitial = (int)attachCallsField.GetValue(null);
                Assert.AreEqual(1, passesAfterInitial, "initial Watch schedules one tidy pass");
                Assert.AreEqual(0, (int)pendingField.GetValue(dressing));

                // Hiding the list must not schedule a tidy pass.
                list.Visibility = Visibility.Collapsed;
                DrainDispatcher(list.Dispatcher);
                Assert.AreEqual(passesAfterInitial, (int)passesField.GetValue(dressing), "hiding must not schedule");

                // Showing an already-watched list must schedule exactly one tidy pass.
                list.Visibility = Visibility.Visible;
                DrainDispatcher(list.Dispatcher);
                Assert.AreEqual(passesAfterInitial + 1, (int)passesField.GetValue(dressing),
                    "returning to an already-watched list must schedule one tidy pass");
                Assert.AreEqual(0, (int)pendingField.GetValue(dressing));

                // Subsequent LayoutUpdated passes must neither re-scan nor schedule extra tidy passes.
                var callsAfterShow = (int)attachCallsField.GetValue(null);
                Assert.AreEqual(callsAfterInitial + 1, callsAfterShow, "returning to the list attaches once");
                for (var i = 0; i < 30; i++)
                {
                    list.InvalidateMeasure();
                    list.InvalidateArrange();
                    list.UpdateLayout();
                }

                DrainDispatcher(list.Dispatcher);
                Assert.AreEqual(callsAfterShow, (int)attachCallsField.GetValue(null),
                    "LayoutUpdated must stay detached when the table is already watched");
                Assert.AreEqual(passesAfterInitial + 1, (int)passesField.GetValue(dressing),
                    "LayoutUpdated must not schedule extra tidy passes");

                // Second hide/show cycle schedules one more tidy pass.
                list.Visibility = Visibility.Collapsed;
                DrainDispatcher(list.Dispatcher);
                list.Visibility = Visibility.Visible;
                DrainDispatcher(list.Dispatcher);
                Assert.AreEqual(passesAfterInitial + 2, (int)passesField.GetValue(dressing),
                    "each visibility change back to visible schedules one tidy pass");
            }
        }
    }
}
