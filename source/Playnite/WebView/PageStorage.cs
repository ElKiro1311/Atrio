namespace Playnite.WebView
{
    /// <summary>
    /// The sites that keep a sign in in the storage of the page (localStorage) instead of in cookies.
    /// Their storage used to be copied when the browser of the stores changed; with only the browser
    /// that Windows brings left, there is nothing to copy between. The blank page is still what the
    /// Windows view hands out for its own internal pages.
    /// </summary>
    internal static class PageStorage
    {
        public const string BlankPage = "<!doctype html><title>Atrio</title>";

        /// <summary>What reads it all, as JSON.</summary>
        public const string ReadScript = "JSON.stringify(localStorage)";
    }
}
