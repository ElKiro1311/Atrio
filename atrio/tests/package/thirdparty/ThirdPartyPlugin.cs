using AngleSharp.Parser.Html;
using ImageMagick;
using Playnite.SDK;
using Playnite.SDK.Plugins;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace ThirdParty
{
    public class ThirdPartyPlugin : GenericPlugin
    {
        public override Guid Id { get; } = Guid.Parse("11111111-2222-3333-4444-555555555555");

        public ThirdPartyPlugin(IPlayniteAPI api) : base(api)
        {
            try
            {
                var json = Newtonsoft.Json.JsonConvert.SerializeObject(new { ok = 42 });
                var parser = new HtmlParser();
                var doc = parser.Parse("<html><body>hola</body></html>");
                var image = new MagickImage(MagickColor.FromRgb(1, 2, 3), 1, 1);
                var folder = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                File.WriteAllText(Path.Combine(folder, "thirdparty-result.txt"),
                    $"json={json} anglesharp={doc.Body.TextContent} magick={image.Width}x{image.Height}");
            }
            catch (Exception e)
            {
                var folder = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                File.WriteAllText(Path.Combine(folder, "thirdparty-result.txt"), "FAIL " + e);
            }
        }

    }
}
