using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Maui.Controls;

namespace BookViewer.Views
{
    public partial class PageGridView : ContentPage
    {
        public class PageThumbnail
        {
            public int Index { get; set; }
            public string PageNumber { get; set; } = "";
            public ImageSource ThumbnailSource { get; set; } = null!;
            public string HtmlPath { get; set; } = "";
            public bool IsCurrent { get; set; }

            public Color BorderStroke
            {
                get
                {
                    bool dark = Application.Current?.RequestedTheme == AppTheme.Dark;
                    if (IsCurrent)
                        return dark ? Color.FromArgb("#E87A54") : Color.FromArgb("#C85A32");
                    return dark ? Color.FromArgb("#2E3138") : Color.FromArgb("#E2DDD3");
                }
            }
        }

        private readonly List<PageThumbnail> _pages = new();
        private readonly List<string> _pageFiles;
        private readonly Action<int> _onPageSelected;

        public PageGridView(List<string> pageFiles, int currentIndex, Action<int> onPageSelected)
        {
            InitializeComponent();
            NavigationPage.SetHasNavigationBar(this, false);
            _pageFiles = pageFiles;
            _onPageSelected = onPageSelected;

            LoadThumbnails(currentIndex);
        }

        private async void OnPageTapped(object sender, TappedEventArgs e)
        {
            if ((sender as BindableObject)?.BindingContext is PageThumbnail page)
            {
                var targetIndex = page.Index;
                await Navigation.PopAsync();
                _onPageSelected?.Invoke(targetIndex);
            }
        }

        private void LoadThumbnails(int currentIndex)
        {
            for (int i = 0; i < _pageFiles.Count; i++)
            {
                var f = _pageFiles[i];
                var stepNum = ParseStepIndex(Path.GetFileName(f));

                var thumb = new PageThumbnail
                {
                    Index = i,
                    PageNumber = stepNum >= 0 ? stepNum.ToString() : (i + 1).ToString(),
                    HtmlPath = f,
                    IsCurrent = i == currentIndex
                };

                var dir = Path.GetDirectoryName(f) ?? "";
                var thumbsDir = Path.Combine(dir, "thumbs");

                if (Directory.Exists(thumbsDir) && stepNum >= 0)
                {
                    var jpg = Path.Combine(thumbsDir, $"steps_{stepNum}.jpg");
                    var png = Path.Combine(thumbsDir, $"steps_{stepNum}.png");
                    var jpgAlt = Path.Combine(thumbsDir, $"step_{stepNum}.jpg");
                    var pngAlt = Path.Combine(thumbsDir, $"step_{stepNum}.png");

                    if (File.Exists(jpg)) thumb.ThumbnailSource = ImageSource.FromFile(jpg);
                    else if (File.Exists(png)) thumb.ThumbnailSource = ImageSource.FromFile(png);
                    else if (File.Exists(jpgAlt)) thumb.ThumbnailSource = ImageSource.FromFile(jpgAlt);
                    else if (File.Exists(pngAlt)) thumb.ThumbnailSource = ImageSource.FromFile(pngAlt);
                    else thumb.ThumbnailSource = "appicon.png";
                }
                else
                {
                    thumb.ThumbnailSource = "appicon.png";
                }

                _pages.Add(thumb);
            }

            PagesCollection.ItemsSource = _pages;
            StatusText.Text = $"{_pages.Count} total pages";
        }

        private int ParseStepIndex(string fileName)
        {
            var m = System.Text.RegularExpressions.Regex.Match(
                fileName ?? "", @"^steps?_(\d+)\.html$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (m.Success && int.TryParse(m.Groups[1].Value, out int idx)) return idx;
            return -1;
        }

        private async void OnCloseClicked(object sender, EventArgs e)
        {
            await Navigation.PopAsync();
        }
    }
}
