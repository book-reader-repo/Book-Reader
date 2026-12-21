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
        public int LastPageIndex { get; set; } = -1;
        public int LastTotalPages { get; set; }
        public long GrandTotalSeconds { get; set; }
        public List<WidgetBookTimeEntry> BookTimes { get; set; } = new();
    }

    public static class WidgetDataService
    {
        private static readonly object _lock = new();
        private static string StatePath => Path.Combine(FileSystem.AppDataDirectory, "widget_state.json");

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
                        var json = File.ReadAllText(StatePath);
                        var state = JsonSerializer.Deserialize<WidgetState>(json);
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
                    var json = JsonSerializer.Serialize(state);
                    File.WriteAllText(StatePath, json);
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
            var state = LoadState();
            state.LastBookFolder = folderPath ?? "";
            state.LastBookTitle = string.IsNullOrWhiteSpace(title) ? Path.GetFileName(folderPath) : title;
            state.LastBookIdLabel = bookIdLabel ?? "";
            state.LastCoverPath = coverPath ?? "";
            state.LastPageIndex = pageIndex;
            state.LastTotalPages = totalPages;
            SaveState(state);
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
                    Title = string.IsNullOrWhiteSpace(title) ? Path.GetFileName(folderPath) : title,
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
            if (ts.TotalHours >= 1)
                return $"{(int)ts.TotalHours}h {ts.Minutes}m";
            return $"{ts.Minutes}m";
        }

        public static void NotifyPlatformWidgets()
        {
#if ANDROID
            Platforms.Android.Widgets.WidgetUpdater.UpdateAll();
#endif
        }
    }
}
