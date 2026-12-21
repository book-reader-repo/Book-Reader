using Microsoft.Maui.Storage;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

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
        public const string DefaultAppGroupId = "group.com.bookviewer.ios";

        private static readonly object _lock = new();
        private static string? _resolvedAppGroupId;

        public static string LastWriteStatus { get; private set; } = "not written yet";

        public static string AppGroupId
        {
            get
            {
#if IOS
                return _resolvedAppGroupId ??= ResolveAppGroupId();
#else
                return DefaultAppGroupId;
#endif
            }
        }

#if IOS
        private static string ResolveAppGroupId()
        {
            var candidates = new List<string>();

            try
            {
                var profilePath = Path.Combine(Foundation.NSBundle.MainBundle.BundlePath, "embedded.mobileprovision");
                if (File.Exists(profilePath))
                {
                    var bytes = File.ReadAllBytes(profilePath);
                    var startMarker = Encoding.ASCII.GetBytes("<?xml");
                    var endMarker = Encoding.ASCII.GetBytes("</plist>");
                    int start = bytes.AsSpan().IndexOf(startMarker);
                    if (start >= 0)
                    {
                        int endRel = bytes.AsSpan(start).IndexOf(endMarker);
                        if (endRel >= 0)
                        {
                            var xml = Encoding.UTF8.GetString(bytes, start, endRel + endMarker.Length);
                            var arrMatch = Regex.Match(
                                xml,
                                @"<key>\s*com\.apple\.security\.application-groups\s*</key>\s*<array>(.*?)</array>",
                                RegexOptions.Singleline);
                            if (arrMatch.Success)
                            {
                                foreach (Match m in Regex.Matches(arrMatch.Groups[1].Value, @"<string>\s*([^<\s]+)\s*</string>"))
                                    candidates.Add(m.Groups[1].Value);
                            }
                        }
                    }
                }
            }
            catch { }

            try
            {
                if (Foundation.NSBundle.MainBundle.ObjectForInfoDictionary("ALTAppGroups") is Foundation.NSArray altGroups)
                {
                    for (nuint i = 0; i < altGroups.Count; i++)
                    {
                        var g = altGroups.GetItem<Foundation.NSString>(i)?.ToString();
                        if (!string.IsNullOrWhiteSpace(g) && !candidates.Contains(g, StringComparer.Ordinal))
                            candidates.Add(g);
                    }
                }
            }
            catch { }

            // 1. Exact default match
            if (TryGetContainerPath(DefaultAppGroupId) != null)
                return DefaultAppGroupId;

            // 2. Team-suffixed default prefix (e.g., group.com.bookviewer.ios.TEAMID)
            var prefix = DefaultAppGroupId + ".";
            foreach (var group in candidates)
            {
                if (group.StartsWith(prefix, StringComparison.Ordinal) && TryGetContainerPath(group) != null)
                    return group;
            }

            // 3. Any remaining granted App Group returned by the provisioning profile or ALTAppGroups
            foreach (var group in candidates)
            {
                if (!string.IsNullOrWhiteSpace(group) && TryGetContainerPath(group) != null)
                    return group;
            }

            return DefaultAppGroupId;
        }

        private static string? TryGetContainerPath(string groupId)
        {
            try
            {
                var url = Foundation.NSFileManager.DefaultManager.GetContainerUrl(groupId);
                return string.IsNullOrEmpty(url?.Path) ? null : url.Path;
            }
            catch
            {
                return null;
            }
        }
#endif

        private static (string DirectoryPath, bool IsSharedGroup) ResolveSharedDirectory()
        {
#if IOS
            var path = TryGetContainerPath(AppGroupId);
            if (!string.IsNullOrEmpty(path))
                return (path, true);
#endif
            return (FileSystem.AppDataDirectory, false);
        }

        private static string GetStatePath(string dir) => Path.Combine(dir, "widget_state.json");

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
                var (dir, _) = ResolveSharedDirectory();
                return LoadStateUnsafe(dir);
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

        private static void SaveStateUnsafe(string dir, bool isSharedGroup, WidgetState state)
        {
            try
            {
                Directory.CreateDirectory(dir);
                var statePath = GetStatePath(dir);
                var tempPath = statePath + ".tmp";
                File.WriteAllText(tempPath, JsonSerializer.Serialize(state));
                File.Move(tempPath, statePath, overwrite: true);
                LastWriteStatus = isSharedGroup
                    ? $"OK ({AppGroupId}, p{state.LastPageIndex + 1}/{state.LastTotalPages}, {state.GrandTotalSeconds}s)"
                    : $"FALLBACK AppData (no group: {AppGroupId})";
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
                var (dir, isSharedGroup) = ResolveSharedDirectory();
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
                state.LastCoverFileName = CopyCoverToSharedContainer(dir, coverPath);

                SaveStateUnsafe(dir, isSharedGroup, state);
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
                var (dir, isSharedGroup) = ResolveSharedDirectory();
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
                SaveStateUnsafe(dir, isSharedGroup, state);
            }

            NotifyPlatformWidgets();
        }

        private static string CopyCoverToSharedContainer(string sharedDir, string? sourceCoverPath)
        {
#if IOS
            try
            {
                if (!string.IsNullOrEmpty(sourceCoverPath) && File.Exists(sourceCoverPath))
                {
                    Directory.CreateDirectory(sharedDir);
                    var ext = Path.GetExtension(sourceCoverPath);
                    if (string.IsNullOrEmpty(ext)) ext = ".png";
                    var fileName = $"continue_cover{ext}";
                    var dest = Path.Combine(sharedDir, fileName);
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
