using BookViewer.Models;
using Microsoft.Maui.Controls;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace BookViewer.Views
{
    public partial class TocPage : ContentPage
    {
        public class UnitRow
        {
            public string IndexLabel { get; set; } = "";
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
            BookIdBadge.Text = string.IsNullOrEmpty(bookData.BookId)
                ? Path.GetFileName(bookFolder)
                : $"#{bookData.BookId}";

            var cover = FindCoverImage(bookFolder, bookData.BookId);
            BookCoverImage.Source = !string.IsNullOrEmpty(cover) && File.Exists(cover)
                ? ImageSource.FromFile(cover)
                : (ImageSource)"appicon.png";

            var rows = new List<UnitRow>();
            if (bookData.Units != null)
            {
                for (int i = 0; i < bookData.Units.Count; i++)
                {
                    rows.Add(new UnitRow
                    {
                        IndexLabel = $"{i + 1:D2}",
                        Title = bookData.Units[i].Title,
                        Unit = bookData.Units[i]
                    });
                }
            }

            UnitCountBadge.Text = rows.Count == 1 ? "1 Unit" : $"{rows.Count} Units";
            UnitsCollection.ItemsSource = rows;
        }

        private static string? FindCoverImage(string dir, string bookId)
        {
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

        private async void OnBackTapped(object sender, System.EventArgs e)
        {
            await Navigation.PopAsync();
        }

        private async void OnUnitTapped(object sender, System.EventArgs e)
        {
            if ((sender as BindableObject)?.BindingContext is UnitRow row && row.Unit != null)
            {
                var unitPage = new UnitPage(_bookFolder, _bookData, row.Unit);
                await Navigation.PushAsync(unitPage);
            }
        }
    }
}
