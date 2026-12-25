using Playnite.SDK;
using Playnite.SDK.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;

namespace Playnite.Atrio
{
    /// <summary>A game that is being installed or uninstalled right now.</summary>
    public class ActiveDownload
    {
        public Game Game { get; set; }
        public GamesCollectionViewEntry Entry { get; set; }
        public string StoreName { get; set; }
        public string StateText { get; set; }
        public bool HasPercent { get; set; }
        public double Percent { get; set; }

        public bool SameAs(ActiveDownload other)
        {
            return Game?.Id == other.Game?.Id && Game?.Name == other.Game?.Name && ReferenceEquals(Entry, other.Entry) && StoreName == other.StoreName &&
                StateText == other.StateText && HasPercent == other.HasPercent && Percent == other.Percent;
        }
    }

    /// <summary>One installed game in the list of a disk.</summary>
    public class StorageRow : ObservableObject
    {
        public Game Game { get; set; }
        public GamesCollectionViewEntry Entry { get; set; }
        public string Name { get; set; }
        public string StoreName { get; set; }
        public string LastPlayedText { get; set; }
        public string Folder { get; set; }

        /// <summary>Atrio removes it itself; without it, the store opens its own window to finish.</summary>
        public bool IsDirect { get; set; }

        private long size;
        public long Size
        {
            get => size;
            set
            {
                SetValue(ref size, value);
                OnPropertyChanged(nameof(SizeText));
            }
        }

        private bool measured;

        /// <summary>Atrio already tried to measure it: without a size now, it can't be known.</summary>
        public bool Measured
        {
            get => measured;
            set
            {
                SetValue(ref measured, value);
                OnPropertyChanged(nameof(SizeText));
            }
        }

        public string SizeText => size > 0 ?
            DirectUninstall.FormatSize(size) :
            ResourceProvider.GetString(measured ? "LOCAtrioStorageUnknownSize" : "LOCAtrioStorageMeasuring");

        private bool isSelected;
        public bool IsSelected
        {
            get => isSelected;
            set
            {
                SetValue(ref isSelected, value);
                SelectionChanged?.Invoke();
            }
        }

        public Action SelectionChanged { get; set; }

        // What LastPlayedText was made from: it's written again only when one of them changes.
        internal DateTime? PlayedDay;
        internal DateTime WrittenOn;
        internal string Language;
    }

    /// <summary>One disk: how full it is and its games, the biggest first.</summary>
    public class StorageDiskCard : ObservableObject
    {
        public string Root { get; set; }
        public string Title { get; private set; }
        public string FreeText { get; private set; }
        public GridLength GamesLength { get; private set; }
        public GridLength OtherLength { get; private set; }
        public GridLength FreeLength { get; private set; }
        public string GamesLegend { get; private set; }
        public string OtherLegend { get; private set; }
        public string FreeLegend { get; private set; }
        public string ToolTip { get; private set; }

        /// <summary>The list on screen: it changes row by row, never as a whole.</summary>
        public ObservableCollection<StorageRow> Shown { get; } = new ObservableCollection<StorageRow>();

        public List<StorageRow> Rows => Shown.ToList();
        public bool HasRows => Shown.Count > 0;

        private string figures;

        internal void SetFigures(StorageDisk disk, string language)
        {
            var made = $"{disk.Label}|{disk.Total}|{disk.Free}|{disk.GamesSize}|{language}";
            if (made == figures)
            {
                return;
            }

            figures = made;
            var used = Math.Max(1, disk.Total);
            var label = disk.Label.IsNullOrWhiteSpace() ? disk.Root.TrimEnd('\\') : $"{disk.Root.TrimEnd('\\')}  {disk.Label}";
            Title = label;
            FreeText = string.Format(
                ResourceProvider.GetString("LOCAtrioStorageFreeOf"),
                DirectUninstall.FormatSize(disk.Free),
                DirectUninstall.FormatSize(disk.Total));
            GamesLength = new GridLength(disk.GamesSize / (double)used, GridUnitType.Star);
            OtherLength = new GridLength(disk.OtherSize / (double)used, GridUnitType.Star);
            FreeLength = new GridLength(disk.Free / (double)used, GridUnitType.Star);
            GamesLegend = string.Format(ResourceProvider.GetString("LOCAtrioStorageGamesLegend"), DirectUninstall.FormatSize(disk.GamesSize));
            OtherLegend = string.Format(ResourceProvider.GetString("LOCAtrioStorageOtherLegend"), DirectUninstall.FormatSize(disk.OtherSize));
            FreeLegend = string.Format(ResourceProvider.GetString("LOCAtrioStorageFreeLegend"), DirectUninstall.FormatSize(disk.Free));
            ToolTip = string.Format(
                ResourceProvider.GetString("LOCAtrioStorageDiskTip"),
                label,
                DirectUninstall.FormatSize(disk.GamesSize),
                DirectUninstall.FormatSize(disk.OtherSize),
                DirectUninstall.FormatSize(disk.Free));
            foreach (var name in new[] { nameof(Title), nameof(FreeText), nameof(GamesLength), nameof(OtherLength), nameof(FreeLength),
                nameof(GamesLegend), nameof(OtherLegend), nameof(FreeLegend), nameof(ToolTip) })
            {
                OnPropertyChanged(name);
            }
        }

        internal void RaiseHasRows()
        {
            OnPropertyChanged(nameof(HasRows));
        }
    }

    /// <summary>A game waiting in the install queue.</summary>
    public class QueueRow
    {
        public Game Game { get; set; }
        public GamesCollectionViewEntry Entry { get; set; }
        public string Name { get; set; }
        public string StoreName { get; set; }
        public string StateText { get; set; }
        public bool IsCurrent { get; set; }

        public bool SameAs(QueueRow other)
        {
            return Game?.Id == other.Game?.Id && ReferenceEquals(Entry, other.Entry) && Name == other.Name && StoreName == other.StoreName &&
                StateText == other.StateText && IsCurrent == other.IsCurrent;
        }
    }

    /// <summary>A game of Steam with an update waiting.</summary>
    public class UpdateRow
    {
        public string AppId { get; set; }
        public string Name { get; set; }
        public Game Game { get; set; }
        public GamesCollectionViewEntry Entry { get; set; }
        public string StateText { get; set; }

        public bool SameAs(UpdateRow other)
        {
            return AppId == other.AppId && Name == other.Name && Game?.Id == other.Game?.Id && ReferenceEquals(Entry, other.Entry) && StateText == other.StateText;
        }
    }

    /// <summary>A folder that stayed behind after a game went away.</summary>
    public class LeftoverRow : ObservableObject
    {
        public LeftoverFolder Folder { get; set; }
        public string Name { get; set; }
        public string KindText { get; set; }
        public string Path => Folder.Path;

        private long size;
        public long Size
        {
            get => size;
            set
            {
                SetValue(ref size, value);
                OnPropertyChanged(nameof(SizeText));
            }
        }

        private bool measured;
        public bool Measured
        {
            get => measured;
            set
            {
                SetValue(ref measured, value);
                OnPropertyChanged(nameof(SizeText));
            }
        }

        public string SizeText => measured ? DirectUninstall.FormatSize(size) : ResourceProvider.GetString("LOCAtrioStorageMeasuring");

        private string lastUsedText;
        public string LastUsedText
        {
            get => lastUsedText;
            set => SetValue(ref lastUsedText, value);
        }

        private bool isSelected;
        public bool IsSelected
        {
            get => isSelected;
            set
            {
                SetValue(ref isSelected, value);
                SelectionChanged?.Invoke();
            }
        }

        public Action SelectionChanged { get; set; }

        public bool SameAs(LeftoverRow other)
        {
            return string.Equals(Path, other.Path, StringComparison.OrdinalIgnoreCase) && Name == other.Name && KindText == other.KindText;
        }
    }

    /// <summary>What was read of one installed game.</summary>
    public class StorageRowData
    {
        public Game Game { get; set; }
        public string Name { get; set; }
        public string StoreName { get; set; }
        public string Folder { get; set; }
        public long Size { get; set; }
        public bool HasSize { get; set; }
        public DateTime? LastActivity { get; set; }
        public bool IsDirect { get; set; }
    }

    /// <summary>The disks as they are now, with their installed games.</summary>
    public class StorageReading
    {
        public List<StorageDisk> Disks { get; set; }
        public Dictionary<Guid, StorageRowData> Games { get; set; }
    }

    /// <summary>What the interface thread adds to a reading to put it on screen.</summary>
    public class StorageLook
    {
        public Func<Guid, GamesCollectionViewEntry> Entry { get; set; }
        public Func<Guid, bool> WasMeasured { get; set; }
        public Func<StorageRowData, bool> Include { get; set; }
        public Func<DateTime?, DateTime, string> LastPlayedText { get; set; }
        public DateTime Now { get; set; }
        public string Language { get; set; }
        public Action SelectionChanged { get; set; }
    }

    /// <summary>The lists of the storage page: read apart from the window, and put on screen keeping what didn't change.</summary>
    public static class StoragePage
    {
        private static readonly ILogger logger = LogManager.GetLogger();

        /// <summary>
        /// Reads the folder of every installed game, the disks and the uninstallers of Windows. Meant for a thread
        /// apart from the window: the disks and the registry can take long.
        /// </summary>
        public static StorageReading Read(IEnumerable<Game> games, Func<List<StorageDiskInfo>> readDisks,
            Func<Game, string> storeName, Func<List<WindowsUninstallEntry>> readUninstallers = null)
        {
            var data = new Dictionary<Guid, StorageRowData>();
            var storageGames = new List<StorageGame>();

            // The uninstallers that Windows knows, read once for the whole page and only if a game needs them.
            List<WindowsUninstallEntry> registered = null;
            List<WindowsUninstallEntry> Registered() => registered ?? (registered = (readUninstallers ?? WindowsUninstallEntries.Read)());

            foreach (var game in games.Where(a => a.IsInstalled && !a.IsUninstalling && !a.InstallDirectory.IsNullOrWhiteSpace() && !a.Roms.HasItems()))
            {
                string folder;
                try
                {
                    folder = game.ExpandVariables(game.InstallDirectory, true);
                }
                catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
                {
                    logger.Debug(e, $"Failed to read the folder of {game.Name}.");
                    continue;
                }

                var size = (long)Math.Min(game.InstallSize ?? 0, long.MaxValue);
                data[game.Id] = new StorageRowData
                {
                    Game = game,
                    Name = game.Name,
                    Folder = folder,
                    Size = size,
                    HasSize = game.InstallSize != null,
                    LastActivity = game.LastActivity,
                    StoreName = storeName(game),
                    IsDirect = DirectUninstall.IsDirect(game, Registered)
                };
                storageGames.Add(new StorageGame { GameId = game.Id, Name = game.Name, Folder = folder, Size = size });
            }

            return new StorageReading { Disks = Storage.Build(storageGames, readDisks()), Games = data };
        }

        /// <summary>
        /// Puts a reading on screen. A disk or a game that shows the same keeps its object, and with it its controls
        /// and its mark; a size that changed is written in the row it has.
        /// </summary>
        public static void Apply(ObservableCollection<StorageDiskCard> shown, StorageReading reading, StorageLook look)
        {
            var rows = new Dictionary<Guid, StorageRow>();
            foreach (var row in shown.SelectMany(a => a.Shown))
            {
                rows[row.Game.Id] = row;
            }

            var cards = new List<StorageDiskCard>();
            foreach (var disk in reading.Disks)
            {
                var card = shown.FirstOrDefault(a => a.Root == disk.Root) ?? new StorageDiskCard { Root = disk.Root };
                // The whole disk counts in its bar; with the filter, the list only has what isn't played anymore.
                var built = disk.Games.
                    Select(a => reading.Games[a.GameId]).
                    Where(a => look.Include?.Invoke(a) != false).
                    Select(a => GetRow(a, rows, look)).
                    ToList();
                var had = card.HasRows;
                PageRefreshGate.Merge(card.Shown, built, ReferenceEquals);
                card.SetFigures(disk, look.Language);
                if (had != card.HasRows)
                {
                    card.RaiseHasRows();
                }

                cards.Add(card);
            }

            PageRefreshGate.Merge(shown, cards, ReferenceEquals);
        }

        private static StorageRow GetRow(StorageRowData data, Dictionary<Guid, StorageRow> rows, StorageLook look)
        {
            var day = data.LastActivity?.Date;
            var entry = look.Entry?.Invoke(data.Game.Id);
            var measured = data.HasSize || look.WasMeasured?.Invoke(data.Game.Id) == true;
            rows.TryGetValue(data.Game.Id, out var old);
            if (old != null && ReferenceEquals(old.Game, data.Game) && ReferenceEquals(old.Entry, entry) && old.Name == data.Name &&
                old.StoreName == data.StoreName && old.Folder == data.Folder && old.IsDirect == data.IsDirect &&
                old.PlayedDay == day && old.WrittenOn == look.Now.Date && old.Language == look.Language)
            {
                if (old.Size != data.Size)
                {
                    old.Size = data.Size;
                }

                if (measured && !old.Measured)
                {
                    old.Measured = true;
                }

                return old;
            }

            var row = new StorageRow
            {
                Game = data.Game,
                Entry = entry,
                Name = data.Name,
                StoreName = data.StoreName,
                LastPlayedText = look.LastPlayedText?.Invoke(data.LastActivity, look.Now),
                Folder = data.Folder,
                IsDirect = data.IsDirect,
                Size = data.Size,
                Measured = measured || old?.Measured == true,
                PlayedDay = day,
                WrittenOn = look.Now.Date,
                Language = look.Language
            };
            row.IsSelected = old?.IsSelected == true;
            row.SelectionChanged = look.SelectionChanged;
            return row;
        }
    }
}
