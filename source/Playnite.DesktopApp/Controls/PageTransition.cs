using Playnite.Atrio;
using System.Windows;

namespace Playnite.DesktopApp.Controls
{
    /// <summary>
    /// Pages fade in rising a few pixels when the user moves between them (see <see cref="PageFade"/>).
    /// The browser never fades: it is a window of its own inside the page.
    /// </summary>
    public static class PageTransition
    {
        /// <summary>Before the page is put on screen.</summary>
        public static void Prepare(FrameworkElement view)
        {
            if (!(view is Views.BrowserView))
            {
                PageFade.Prepare(view);
            }
        }

        /// <summary>After the page is put on screen.</summary>
        public static void Play(FrameworkElement view)
        {
            PageFade.Play(view);
        }
    }
}
