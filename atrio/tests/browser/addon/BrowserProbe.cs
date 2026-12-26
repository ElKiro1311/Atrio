using Playnite.SDK;
using Playnite.SDK.Events;
using Playnite.SDK.Plugins;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace BrowserProbe
{
    /// <summary>
    /// Opens the browser of a store (the view a store add-on uses) on the test page and closes it, while the measure
    /// script watches how much the browser of Windows keeps once it is closed. The page and the result file come in
    /// the environment; without them it does nothing and stays quiet.
    /// </summary>
    public class BrowserProbePlugin : GenericPlugin
    {
        public override Guid Id { get; } = Guid.Parse("6f9b0a5e-2f2c-4e0a-9f77-2a6d8b6c1c11");

        private readonly IPlayniteAPI api;

        public BrowserProbePlugin(IPlayniteAPI api) : base(api)
        {
            this.api = api;
        }

        public override void OnApplicationStarted(OnApplicationStartedEventArgs args)
        {
            var page = Environment.GetEnvironmentVariable("ATRIO_BROWSER_PROBE");
            var result = Environment.GetEnvironmentVariable("ATRIO_BROWSER_PROBE_RESULT");
            if (string.IsNullOrEmpty(page) || string.IsNullOrEmpty(result))
            {
                return;
            }

            int delay = 0;
            int.TryParse(Environment.GetEnvironmentVariable("ATRIO_BROWSER_PROBE_DELAY") ?? "10", out delay);
            Task.Run(() =>
            {
                try
                {
                    Thread.Sleep(TimeSpan.FromSeconds(delay));
                    Write(result, "START");
                    IWebView view = null;
                    api.MainView.UIDispatcher.Invoke(new Action(() =>
                    {
                        view = api.WebViews.CreateView(800, 600);
                        view.Navigate(page + "/anim");
                        view.Open();
                    }));
                    try
                    {
                        for (var i = 0; i < 50; i++)
                        {
                            Thread.Sleep(200);
                            if (!string.IsNullOrWhiteSpace(view.GetPageText()))
                            {
                                break;
                            }
                        }

                        Thread.Sleep(4000);
                        Write(result, "OPEN");
                        Thread.Sleep(8000);
                    }
                    finally
                    {
                        api.MainView.UIDispatcher.Invoke(new Action(() =>
                        {
                            view.Close();
                            view.Dispose();
                        }));
                    }

                    Thread.Sleep(5000);
                    Write(result, "CLOSED");
                }
                catch (Exception e)
                {
                    Write(result, "ERROR " + e);
                }
            });
        }

        private static void Write(string path, string line)
        {
            try
            {
                File.AppendAllText(path, line + Environment.NewLine);
            }
            catch (Exception)
            {
            }
        }
    }
}
