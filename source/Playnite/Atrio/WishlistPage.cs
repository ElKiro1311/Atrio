using Playnite.SDK;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace Playnite.Atrio
{
    /// <summary>A game of the list, or found by the search, as the page shows it.</summary>
    public class WishlistRow : ObservableObject
    {
        public WishlistItem Item { get; set; }
        public string Title => Item.Title;
        public string ImageUrl => Item.ImageUrl;
        public string StoreName => Item.Store == WishlistItem.Gog ? "GOG" : "Steam";
        public bool OnSale => Item.Discount > 0;
        public string DiscountText => OnSale ? $"-{Item.Discount} %" : null;
        public string BasePriceText => OnSale ? Item.BasePriceText : null;

        public string PriceText
        {
            get
            {
                if (Item.IsFree || Item.Price == 0)
                {
                    return ResourceProvider.GetString("LOCAtrioWishFreePrice");
                }

                if (Item.Price == null)
                {
                    return ResourceProvider.GetString(Item.ComingSoon ? "LOCAtrioWishComingSoon" : "LOCAtrioWishNoPrice");
                }

                return Item.PriceText;
            }
        }

        /// <summary>The lowest price seen, until when the offer lasts, or when it comes out.</summary>
        public string DetailText { get; set; }

        private bool inList;
        public bool InList
        {
            get => inList;
            set => SetValue(ref inList, value);
        }

        /// <summary>Whether the row would look and do the same: then the one on screen stays.</summary>
        public bool SameAs(WishlistRow other)
        {
            return Item.Key == other.Item.Key && Title == other.Title && ImageUrl == other.ImageUrl && StoreName == other.StoreName &&
                DiscountText == other.DiscountText && BasePriceText == other.BasePriceText && PriceText == other.PriceText &&
                DetailText == other.DetailText && Item.StoreUrl == other.Item.StoreUrl && InList == other.InList;
        }
    }

    /// <summary>The list of wishes as the page shows it: offers and free games first.</summary>
    public static class WishlistPage
    {
        /// <summary>Puts the list on screen, keeping the rows of the games that read the same.</summary>
        public static void Apply(ObservableCollection<WishlistRow> shown, IEnumerable<WishlistItem> items, Func<WishlistItem, string> detail)
        {
            var rows = items.
                OrderByDescending(a => a.Discount > 0 || a.IsFree).
                ThenByDescending(a => a.Discount).
                ThenBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase).
                Select(a => new WishlistRow { Item = a, InList = true, DetailText = detail(a) }).
                ToList();
            PageRefreshGate.Merge(shown, rows, (a, b) => a.SameAs(b));
        }
    }
}
