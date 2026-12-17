using Playnite.Commands;
using Playnite.Common;
using Playnite.Controls;
using Playnite.Converters;
using Playnite.DesktopApp.ViewModels;
using Playnite.Extensions;
using Playnite.SDK;
using Playnite.ViewModels;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using BooleanToVisibilityConverter = Playnite.Converters.BooleanToVisibilityConverter;

namespace Playnite.DesktopApp.Controls
{
    [TemplatePart(Name = "PART_PanelHost", Type = typeof(FrameworkElement))]
    [TemplatePart(Name = "PART_ImageIcon", Type = typeof(Image))]
    [TemplatePart(Name = "PART_ImageCover", Type = typeof(Image))]
    [TemplatePart(Name = "PART_ButtonPlay", Type = typeof(Button))]
    [TemplatePart(Name = "PART_ButtonInfo", Type = typeof(Button))]
    public class GameListItem : Control
    {
        private static GameMenu sharedMenu;
        private static DesktopAppViewModel sharedMenuModel;
        private readonly DesktopAppViewModel mainModel;
        private FrameworkElement PanelHost;
        private Image ImageIcon;
        private Image ImageCover;
        private Button ButtonPlay;
        private Button ButtonInfo;

        static GameListItem()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(GameListItem), new FrameworkPropertyMetadata(typeof(GameListItem)));
        }

        public GameListItem() : this(DesktopApplication.Current?.MainModel)
        {
        }

        public GameListItem(DesktopAppViewModel mainModel)
        {
            if (DesignerProperties.GetIsInDesignMode(this))
            {
                this.mainModel = DesignMainViewModel.DesignIntance;
            }
            else if (mainModel != null)
            {
                this.mainModel = mainModel;
            }
        }

        /// <summary>
        /// The menu is filled in when it opens, with the selected games, so the same one is good for every cover:
        /// making one for each is much of what it costs to bring a new row in while scrolling.
        /// </summary>
        private static GameMenu GetSharedMenu(DesktopAppViewModel model)
        {
            if (sharedMenu == null || sharedMenuModel != model)
            {
                sharedMenuModel = model;
                sharedMenu = new GameMenu(model) { ShowStartSection = true };
                BindingTools.SetBinding(sharedMenu,
                    Button.DataContextProperty,
                    model,
                    nameof(DesktopAppViewModel.SelectedGames));
            }

            return sharedMenu;
        }

        protected override void OnMouseEnter(MouseEventArgs e)
        {
            base.OnMouseEnter(e);
            Playnite.Atrio.FramePacer.Current.KeepFor(TimeSpan.FromMilliseconds(200));
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            Playnite.Atrio.FramePacer.Current.KeepFor(TimeSpan.FromMilliseconds(200));
        }

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();

            PanelHost = Template.FindName("PART_PanelHost", this) as FrameworkElement;
            if (PanelHost != null)
            {
                if (!DesignerProperties.GetIsInDesignMode(this))
                {
                    var mBinding = new MouseBinding(mainModel.StartGameCommand, new MouseGesture(MouseAction.LeftDoubleClick));
                    BindingTools.SetBinding(mBinding,
                        MouseBinding.CommandParameterProperty,
                        nameof(GamesCollectionViewEntry.Game));
                    PanelHost.InputBindings.Add(mBinding);

                    PanelHost.ContextMenu = GetSharedMenu(mainModel);
                }
            }

            ImageIcon = Template.FindName("PART_ImageIcon", this) as Image;
            if (ImageIcon != null)
            {
                BindingTools.SetBinding(ImageIcon,
                    Image.VisibilityProperty,
                    mainModel.AppSettings,
                    nameof(PlayniteSettings.ShowIconsOnList),
                    converter: new BooleanToVisibilityConverter());

                var sourceBinding = new PriorityBinding();
                sourceBinding.Bindings.Add(new Binding()
                {
                    Path = new PropertyPath(nameof(GamesCollectionViewEntry.DetailsListIconObjectCached)),
                    IsAsync = mainModel.AppSettings.AsyncImageLoading,
                    Converter = new NullToDependencyPropertyUnsetConverter(),
                    Mode = BindingMode.OneWay
                });
                sourceBinding.Bindings.Add(new Binding()
                {
                    Path = new PropertyPath(nameof(GamesCollectionViewEntry.DefaultDetailsListIconObjectCached)),
                    Converter = new NullToDependencyPropertyUnsetConverter(),
                    Mode = BindingMode.OneWay
                });

                BindingOperations.SetBinding(ImageIcon, Image.SourceProperty, sourceBinding);
            }

            ImageCover = Template.FindName("PART_ImageCover", this) as Image;
            if (ImageCover != null)
            {
                var sourceBinding = new PriorityBinding();
                sourceBinding.Bindings.Add(new Binding()
                {
                    Path = new PropertyPath(nameof(GamesCollectionViewEntry.GridViewCoverObjectCached)),
                    IsAsync = mainModel.AppSettings.AsyncImageLoading,
                    Converter = new NullToDependencyPropertyUnsetConverter(),
                    Mode = BindingMode.OneWay
                });
                sourceBinding.Bindings.Add(new Binding()
                {
                    Path = new PropertyPath(nameof(GamesCollectionViewEntry.DefaultGridViewCoverObjectCached)),
                    Converter = new NullToDependencyPropertyUnsetConverter(),
                    Mode = BindingMode.OneWay
                });

                BindingOperations.SetBinding(ImageCover, Image.SourceProperty, sourceBinding);
            }

            ButtonPlay = Template.FindName("PART_ButtonPlay", this) as Button;
            if (ButtonPlay != null)
            {
                ButtonPlay.Command = mainModel.StartGameCommand;
                BindingTools.SetBinding(ButtonPlay,
                    Button.CommandParameterProperty,
                    nameof(GamesCollectionViewEntry.Game));
            }

            ButtonInfo = Template.FindName("PART_ButtonInfo", this) as Button;
            if (ButtonInfo != null)
            {
                ButtonInfo.Command = mainModel.ShowGameSideBarCommand;
                BindingTools.SetBinding(ButtonInfo,
                    Button.CommandParameterProperty,
                    string.Empty);
            }

            ControlTemplateTools.InitializePluginControls(
                mainModel.Extensions,
                Template,
                this,
                ApplicationMode.Desktop,
                this,
                $"DataContext.{nameof(GamesCollectionViewEntry.Game)}");
        }
    }
}