using Playnite.Atrio;
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Playnite.DesktopApp.Controls
{
    /// <summary>
    /// The small store icons over a cover, from the most to the least relevant store. They are drawn by hand: a list with
    /// its template for each of them was half of the work of bringing a new row of covers in.
    /// </summary>
    public class StoreBadgeStrip : FrameworkElement
    {
        private const double BadgeSize = 22;
        private const double IconSize = 15;
        private const double Gap = 3;
        private const double Radius = 5;

        public static readonly DependencyProperty BadgesProperty = DependencyProperty.Register(
            nameof(Badges),
            typeof(IReadOnlyList<GameCopyEntry>),
            typeof(StoreBadgeStrip),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
            nameof(Fill),
            typeof(Brush),
            typeof(StoreBadgeStrip),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public IReadOnlyList<GameCopyEntry> Badges
        {
            get => (IReadOnlyList<GameCopyEntry>)GetValue(BadgesProperty);
            set => SetValue(BadgesProperty, value);
        }

        public Brush Fill
        {
            get => (Brush)GetValue(FillProperty);
            set => SetValue(FillProperty, value);
        }

        public StoreBadgeStrip()
        {
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Fant);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var count = Badges?.Count ?? 0;
            return count == 0 ? new Size() : new Size(count * (BadgeSize + Gap), BadgeSize);
        }

        protected override void OnRender(DrawingContext drawing)
        {
            var count = Badges?.Count ?? 0;
            for (var i = 0; i < count; i++)
            {
                var badge = new Rect(i * (BadgeSize + Gap) + Gap, 0, BadgeSize, BadgeSize);
                drawing.DrawRoundedRectangle(Fill, null, badge, Radius, Radius);
                if (Badges[i].StoreIcon is ImageSource icon && icon.Width > 0 && icon.Height > 0)
                {
                    var scale = Math.Min(IconSize / icon.Width, IconSize / icon.Height);
                    var size = new Size(icon.Width * scale, icon.Height * scale);
                    drawing.DrawImage(icon, new Rect(
                        new Point(badge.X + (BadgeSize - size.Width) / 2, (BadgeSize - size.Height) / 2), size));
                }
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var index = (int)(e.GetPosition(this).X / (BadgeSize + Gap));
            var name = index >= 0 && index < (Badges?.Count ?? 0) ? Badges[index].StoreName : null;
            if (!Equals(ToolTip, name))
            {
                ToolTip = name;
            }
        }
    }
}
