using BookViewer.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Maui.Controls;

namespace BookViewer.Views
{
    public partial class TocPage : ContentPage
    {
        public class UnitItemDisplay
        {
            public string IndexBadge { get; set; } = "";
            public string Title { get; set; } = "";
            public UnitData Unit { get; set; } = null!;
        }

        private readonly string _bookFolder;
        private readonly BookData _bookData;

        public TocPage(string bookFolder, BookData bookData)
        {
            InitializeComponent();
            NavigationPage.SetHasNavigationBar(this, false);
            _bookFolder = bookFolder;
            _bookData = bookData;

            TitleLabel.Text = bookData.Title ?? "";
            BookIdBadge.Text = string.IsNullOrEmpty(bookData.BookId) ? "TEXTBOOK" : $"BOOK #{bookData.BookId}";
            SectionHeaderLabel.Text = "UNITS & CHAPTERS";

            var cover = FindCoverImage(bookFolder, bookData.BookId);
            BookCoverImage.Source = !string.IsNullOrEmpty(cover) && File.Exists(cover)
                ? ImageSource.FromFile(cover)
                : (ImageSource)"appicon.png";

            var items = new List<UnitItemDisplay>();
            for (int i = 0; i < bookData.Units.Count; i++)
            {
                var u = bookData.Units[i];
                items.Add(new UnitItemDisplay
                {
                    IndexBadge = (i + 1).ToString("D2"),
                    Title = u.Title,
                    Unit = u
                });
            }

            UnitCountLabel.Text = items.Count == 1 ? "1 unit available" : $"{items.Count} units available";
            UnitsCollection.ItemsSource = items;
        }

        private string? FindCoverImage(string dir, string bookId)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return null;
            var candidates = new[]
            {
                Path.Combine(dir, $"{bookId}.png"),
                Path.Combine(dir, $"book_{bookId}.png"),
                Path.Combine(dir, "cover.png"),
                Path.Combine(dir, "cover.jpg"),
                Path.Combine(dir, "images", $"book_{bookId}.png"),
            };
            return candidates.FirstOrDefault(File.Exists);
        }

        private async void OnBackTapped(object sender, EventArgs e)
        {
            await Navigation.PopAsync();
        }

        private async void OnUnitTapped(object sender, TappedEventArgs e)
        {
            if ((sender as BindableObject)?.BindingContext is UnitItemDisplay item && item.Unit != null)
            {
                var unitPage = new UnitPage(_bookFolder, _bookData, item.Unit);
                await Navigation.PushAsync(unitPage);
            }
        }
    }
}
