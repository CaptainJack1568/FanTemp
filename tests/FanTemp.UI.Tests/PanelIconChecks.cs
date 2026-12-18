using FanTemp;
using FanTemp.src.Core;

static partial class Program
{
    static void CheckPanelIcon(string lang)
    {
        Check(LanguageManager.T("Title") == "FanTemp", $"plain panel title in {lang}");
        if (lang is not ("zh" or "en")) return;

        foreach (float scale in new[] { 1f, 1.25f, 1.5f, 2f })
        {
            var theme = new Theme();
            theme.Color.Background = lang == "zh" ? "#273039" : "#FAFAFA";
            theme.Color.TextTitle = lang == "zh" ? "#FFFFFF" : "#222222";
            theme.Scale(1f, scale);
            try
            {
                int padding = theme.Layout.Padding;
                int size = (int)(16 * scale);
                int gap = (int)(4 * scale);
                int height = theme.FontTitle.Height + gap;
                using var image = new Bitmap(theme.Layout.Width, height + padding * 2);
                using (var graphics = Graphics.FromImage(image)) UIRenderer.Render(graphics, [], theme);
                int background = image.GetPixel(0, 0).ToArgb();
                int dark = 0, light = 0, text = 0, spacing = 0;
                for (int y = padding; y < padding + height; ++y)
                for (int x = padding; x < image.Width; ++x)
                {
                    var pixel = image.GetPixel(x, y);
                    if (pixel.ToArgb() == background) continue;
                    if (x >= padding + size + gap) text++;
                    else if (x >= padding + size) spacing++;
                    else if (pixel.R < 64) dark++;
                    else if (pixel.R > 150) light++;
                }
                Check(dark > size && light > size && spacing == 0 && text > size,
                    $"contrasting fan and separate panel title at {scale} in {lang}");
                if (scale == 1f) image.Save(Path.Combine(AppContext.BaseDirectory, lang + "-panel-title.png"));
            }
            finally { theme.DisposeFonts(); }
        }
        UIRenderer.ClearCache();
    }
}
