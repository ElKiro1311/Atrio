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
using System.Windows.Media;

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
    }
}
