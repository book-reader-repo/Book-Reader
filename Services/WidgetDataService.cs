using Microsoft.Maui.Storage;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace BookViewer.Services
{
    public sealed class WidgetBookTimeEntry
    {
        public string FolderPath { get; set; } = "";
        public string Title { get; set; } = "";
        public long TotalSeconds { get; set; }
    }

    public sealed class WidgetState
    {
        public string LastBookFolder { get; set; } = "";
        public string LastBookTitle { get; set; } = "";
        public string LastBookIdLabel { get; set; } = "";
        public string LastCoverPath { get; set; } = "";
        public string LastCoverFileName { get; set; } = "";
        public int LastPageIndex { get; set; } = -1;
        public int LastTotalPages { get; set; }
        public long GrandTotalSeconds { get; set; }
        public List<WidgetBookTimeEntry> BookTimes { get; set; } = new();
    }

    public static class WidgetDataService
    {
        public const string AppGroupId = "group.com.bookviewer.ios";

        private static readonly object _lock = new();

        private static string SharedDirectory
        {
            get
            {
#if IOS
                var url = Foundation.NSFileManager.DefaultManager.GetContainerUrl(AppGroupId);
                if (!string.IsNullOrEmpty(url?.Path))
                    return url.Path;
#endif
                return FileSystem.AppDataDirectory;
            }
        }

        private static string StatePath => Path.Combine(SharedDirectory, "widget_state.json");

        public static string? PendingLaunchBookFolder { get; set; }
        public static event EventHandler<string>? OnWidgetLaunchRequested;

        public static void RequestOpenBookFromWidget(string folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath)) return;
            PendingLaunchBookFolder = folderPath;
            OnWidgetLaunchRequested?.Invoke(null, folderPath);
        }

        public static WidgetState LoadState()
        {
            lock (_lock)
            {
                try
                {
                    if (File.Exists(StatePath))
                    {
                        var state = JsonSerializer.Deserialize<WidgetState>(File.ReadAllText(StatePath));
                        if (state != null) return state;
                    }
                }
                catch { }
                return new WidgetState();
            }
        }

        private static void SaveState(WidgetState state)
        {
            lock (_lock)
            {
                try
                {
                    Directory.CreateDirectory(SharedDirectory);
                    File.WriteAllText(StatePath, JsonSerializer.Serialize(state));
                }
                catch { }
            }
            NotifyPlatformWidgets();
        }

        public static void UpdateContinueReading(
            string folderPath,
            string title,
            string bookIdLabel,
            string? coverPath,
            int pageIndex,
            int totalPages)
        {
            var safeFolder = folderPath ?? "";
            var state = LoadState();
            state.LastBookFolder = safeFolder;
            state.LastBookTitle = string.IsNullOrWhiteSpace(title)
                ? (Path.GetFileName(safeFolder) ?? "")
                : title;
            state.LastBookIdLabel = bookIdLabel ?? "";
            state.LastCoverPath = coverPath ?? "";
            state.LastPageIndex = pageIndex;
            state.LastTotalPages = totalPages;
            state.LastCoverFileName = CopyCoverToSharedContainer(coverPath);
            SaveState(state);
        }

        private static string CopyCoverToSharedContainer(string? sourceCoverPath)
        {
#if IOS
            try
            {
                if (!string.IsNullOrEmpty(sourceCoverPath) && File.Exists(sourceCoverPath))
                {
                    Directory.CreateDirectory(SharedDirectory);
                    var ext = Path.GetExtension(sourceCoverPath);
                    if (string.IsNullOrEmpty(ext)) ext = ".png";
                    var fileName = $"continue_cover{ext}";
                    var dest = Path.Combine(SharedDirectory, fileName);
                    File.Copy(sourceCoverPath, dest, overwrite: true);
                    return fileName;
                }
            }
            catch { }
            return "";
#else
            return "";
#endif
        }

        public static void AddReadingTime(string folderPath, string title, long elapsedSeconds)
        {
            if (string.IsNullOrWhiteSpace(folderPath) || elapsedSeconds <= 0) return;

            var state = LoadState();
            var entry = state.BookTimes.FirstOrDefault(b =>
                string.Equals(b.FolderPath, folderPath, StringComparison.OrdinalIgnoreCase));

            if (entry == null)
            {
                entry = new WidgetBookTimeEntry
                {
                    FolderPath = folderPath,
                    Title = string.IsNullOrWhiteSpace(title)
                        ? (Path.GetFileName(folderPath) ?? "")
                        : title,
                    TotalSeconds = 0
                };
                state.BookTimes.Add(entry);
            }
            else if (!string.IsNullOrWhiteSpace(title))
            {
                entry.Title = title;
            }

            entry.TotalSeconds += elapsedSeconds;
            state.GrandTotalSeconds = state.BookTimes.Sum(b => b.TotalSeconds);
            SaveState(state);
        }

        public static string FormatDuration(long totalSeconds)
        {
            if (totalSeconds < 60) return $"{totalSeconds}s";
            var ts = TimeSpan.FromSeconds(totalSeconds);
            return ts.TotalHours >= 1
                ? $"{(int)ts.TotalHours}h {ts.Minutes}m"
                : $"{ts.Minutes}m";
        }

        public static void NotifyPlatformWidgets()
        {
#if ANDROID
            Platforms.Android.Widgets.WidgetUpdater.UpdateAll();
#endif
        }
    }
}
