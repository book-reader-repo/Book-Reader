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
        public string LastUpdatedUtc { get; set; } = "";
        public List<WidgetBookTimeEntry> BookTimes { get; set; } = new();
    }

    public static class WidgetDataService
    {
        public const string DefaultAppGroupId = "group.com.bookviewer.ios";
        public const string StateFileName = "widget_state.json";

        private static readonly object _lock = new();

        public static string LastWriteStatus { get; private set; } = "not written yet";

        // Kept for backwards compatibility with any existing references.
        public static string AppGroupId => DefaultAppGroupId;

        public static string ExportDirectory
        {
            get
            {
#if IOS
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    "BookViewer",
                    "Widget");
#else
                return FileSystem.AppDataDirectory;
#endif
            }
        }

        private static string GetStatePath(string dir) => Path.Combine(dir, StateFileName);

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
                return LoadStateUnsafe(ExportDirectory);
            }
        }

        private static WidgetState LoadStateUnsafe(string dir)
        {
            try
            {
                var statePath = GetStatePath(dir);
                if (File.Exists(statePath))
                {
                    var state = JsonSerializer.Deserialize<WidgetState>(File.ReadAllText(statePath));
                    if (state != null) return state;
                }
            }
            catch { }
            return new WidgetState();
        }

        private static void SaveStateUnsafe(string dir, WidgetState state)
        {
            try
            {
                Directory.CreateDirectory(dir);
                state.LastUpdatedUtc = DateTime.UtcNow.ToString("O");

                var statePath = GetStatePath(dir);
                var tempPath = statePath + ".tmp";
                File.WriteAllText(tempPath, JsonSerializer.Serialize(state));
                File.Move(tempPath, statePath, overwrite: true);

#if IOS
                LastWriteStatus = $"OK (Documents/BookViewer/Widget, p{state.LastPageIndex + 1}/{state.LastTotalPages}, {state.GrandTotalSeconds}s)";
#else
                LastWriteStatus = $"OK (p{state.LastPageIndex + 1}/{state.LastTotalPages}, {state.GrandTotalSeconds}s)";
#endif
            }
            catch (Exception ex)
            {
                LastWriteStatus = $"ERR: {ex.Message}";
            }
        }

        public static void UpdateProgressAndTime(
            string folderPath,
            string title,
            string bookIdLabel,
            string? coverPath,
            int pageIndex,
            int totalPages,
            long elapsedSeconds)
        {
            var safeFolder = folderPath ?? "";
            var safeTitle = string.IsNullOrWhiteSpace(title)
                ? (Path.GetFileName(safeFolder) ?? "")
                : title;

            lock (_lock)
            {
                var dir = ExportDirectory;
                var state = LoadStateUnsafe(dir);

                if (!string.IsNullOrWhiteSpace(safeFolder) && elapsedSeconds > 0)
                {
                    var entry = state.BookTimes.FirstOrDefault(b =>
                        string.Equals(b.FolderPath, safeFolder, StringComparison.OrdinalIgnoreCase));

                    if (entry == null)
                    {
                        entry = new WidgetBookTimeEntry
                        {
                            FolderPath = safeFolder,
                            Title = safeTitle,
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
                }

                state.LastBookFolder = safeFolder;
                state.LastBookTitle = safeTitle;
                state.LastBookIdLabel = bookIdLabel ?? "";
                state.LastCoverPath = coverPath ?? "";
                state.LastPageIndex = pageIndex;
                state.LastTotalPages = totalPages;
                state.LastCoverFileName = CopyCoverToExportDirectory(dir, coverPath);

                SaveStateUnsafe(dir, state);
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
            UpdateProgressAndTime(folderPath, title, bookIdLabel, coverPath, pageIndex, totalPages, 0);
        }

        public static void AddReadingTime(string folderPath, string title, long elapsedSeconds)
        {
            if (string.IsNullOrWhiteSpace(folderPath) || elapsedSeconds <= 0) return;

            lock (_lock)
            {
                var dir = ExportDirectory;
                var state = LoadStateUnsafe(dir);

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
                SaveStateUnsafe(dir, state);
            }

            NotifyPlatformWidgets();
        }

        private static string CopyCoverToExportDirectory(string targetDir, string? sourceCoverPath)
        {
#if IOS
            try
            {
                Directory.CreateDirectory(targetDir);

                if (string.IsNullOrEmpty(sourceCoverPath) || !File.Exists(sourceCoverPath))
                {
                    CleanupStaleCovers(targetDir, keepFileName: null);
                    return "";
                }

                var ext = Path.GetExtension(sourceCoverPath);
                if (string.IsNullOrEmpty(ext)) ext = ".png";
                var fileName = $"continue_cover{ext}";
                var dest = Path.Combine(targetDir, fileName);
                var temp = dest + ".tmp";

                File.Copy(sourceCoverPath, temp, overwrite: true);
                File.Move(temp, dest, overwrite: true);

                CleanupStaleCovers(targetDir, keepFileName: fileName);
                return fileName;
            }
            catch
            {
                return "";
            }
#else
            return "";
#endif
        }

#if IOS
        private static void CleanupStaleCovers(string targetDir, string? keepFileName)
        {
            foreach (var path in Directory.GetFiles(targetDir, "continue_cover.*"))
            {
                var name = Path.GetFileName(path);
                if (!string.IsNullOrEmpty(keepFileName) &&
                    string.Equals(name, keepFileName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                try { File.Delete(path); } catch { }
            }
        }
#endif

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
