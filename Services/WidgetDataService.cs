using Microsoft.Maui.Storage;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
#if IOS
using System.Reflection;
#endif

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

        public static string AppGroupId
        {
            get
            {
#if IOS
                var (targets, _, _) = ResolveTargetContainers();
                return targets.Count > 0 ? targets[0].GroupId : DefaultAppGroupId;
#else
                return DefaultAppGroupId;
#endif
            }
        }

#if IOS
        private static (List<(string GroupId, string Path)> Targets, int ProvCount, int AltCount) ResolveTargetContainers()
        {
            var provGroups = new List<string>();
            var altGroups = new List<string>();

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
                                {
                                    var g = m.Groups[1].Value;
                                    if (!string.IsNullOrWhiteSpace(g) && !provGroups.Contains(g, StringComparer.Ordinal))
                                        provGroups.Add(g);
                                }
                            }
                        }
                    }
                }
            }
            catch { }

            try
            {
                if (Foundation.NSBundle.MainBundle.ObjectForInfoDictionary("ALTAppGroups") is Foundation.NSArray altArray)
                {
                    for (nuint i = 0; i < altArray.Count; i++)
                    {
                        var g = altArray.GetItem<Foundation.NSString>(i)?.ToString();
                        if (!string.IsNullOrWhiteSpace(g) && !altGroups.Contains(g, StringComparer.Ordinal))
                            altGroups.Add(g);
                    }
                }
            }
            catch { }

            var allCandidates = new List<string> { DefaultAppGroupId };
            foreach (var g in provGroups.Concat(altGroups))
            {
                if (!allCandidates.Contains(g, StringComparer.Ordinal))
                    allCandidates.Add(g);
            }

            var ownTargets = new List<(string GroupId, string Path)>();
            var otherTargets = new List<(string GroupId, string Path)>();
            var prefix = DefaultAppGroupId + ".";

            foreach (var group in allCandidates)
            {
                var path = TryGetContainerPath(group);
                if (string.IsNullOrEmpty(path))
                    continue;

                if (string.Equals(group, DefaultAppGroupId, StringComparison.Ordinal) ||
                    group.StartsWith(prefix, StringComparison.Ordinal))
                {
                    ownTargets.Add((group, path));
                }
                else
                {
                    otherTargets.Add((group, path));
                }
            }

            // Keep writes scoped to our own group (exact or team-suffixed) whenever available.
            var selected = ownTargets.Count > 0 ? ownTargets : otherTargets;
            return (selected, provGroups.Count, altGroups.Count);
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

        private static (List<(string GroupId, string Path)> Targets, bool IsSharedGroup, int ProvCount, int AltCount) ResolveWriteDestinations()
        {
#if IOS
            var (targets, provCount, altCount) = ResolveTargetContainers();
            if (targets.Count > 0)
                return (targets, true, provCount, altCount);

            return (new List<(string, string)> { ("AppData", FileSystem.AppDataDirectory) }, false, provCount, altCount);
#else
            return (new List<(string, string)> { ("AppData", FileSystem.AppDataDirectory) }, false, 0, 0);
#endif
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
                var (targets, _, _, _) = ResolveWriteDestinations();
                return LoadNewestStateUnsafe(targets);
            }
        }

        private static WidgetState LoadNewestStateUnsafe(List<(string GroupId, string Path)> targets)
        {
            WidgetState? bestState = null;
            DateTime bestTime = DateTime.MinValue;

            foreach (var (_, dir) in targets)
            {
                try
                {
                    var statePath = GetStatePath(dir);
                    if (!File.Exists(statePath))
                        continue;

                    var state = JsonSerializer.Deserialize<WidgetState>(File.ReadAllText(statePath));
                    if (state == null)
                        continue;

                    var modified = File.GetLastWriteTimeUtc(statePath);
                    if (bestState == null || modified >= bestTime)
                    {
                        bestState = state;
                        bestTime = modified;
                    }
                }
                catch { }
            }

            return bestState ?? new WidgetState();
        }

        private static void SaveStateToAllUnsafe(
            List<(string GroupId, string Path)> targets,
            bool isSharedGroup,
            int provCount,
            int altCount,
            WidgetState state,
            string? sourceCoverPath)
        {
            state.LastUpdatedUtc = DateTime.UtcNow.ToString("O");
            var writtenIds = new List<string>();
            string? lastError = null;

            foreach (var (groupId, dir) in targets)
            {
                try
                {
                    Directory.CreateDirectory(dir);
                    state.LastCoverFileName = CopyCoverToDirectory(dir, sourceCoverPath);

                    var json = JsonSerializer.Serialize(state);
                    var statePath = GetStatePath(dir);
                    var tempPath = statePath + ".tmp";
                    File.WriteAllText(tempPath, json);
                    File.Move(tempPath, statePath, overwrite: true);
                    writtenIds.Add(groupId);
                }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                }
            }

            if (writtenIds.Count > 0)
            {
                var ids = string.Join(", ", writtenIds);
                LastWriteStatus = isSharedGroup
                    ? $"OK ({ids}, prov={provCount}, alt={altCount}, p{state.LastPageIndex + 1}/{state.LastTotalPages}, {state.GrandTotalSeconds}s)"
                    : $"FALLBACK AppData (no accessible group; prov={provCount}, alt={altCount})";
            }
            else
            {
                LastWriteStatus = $"ERR: {lastError ?? "no writable targets"}";
            }
        }

        public static void RefreshFromApp()
        {
            lock (_lock)
            {
                var (targets, isSharedGroup, provCount, altCount) = ResolveWriteDestinations();
                var state = LoadNewestStateUnsafe(targets);
                SaveStateToAllUnsafe(targets, isSharedGroup, provCount, altCount, state, state.LastCoverPath);
            }

            NotifyPlatformWidgets();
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
                var (targets, isSharedGroup, provCount, altCount) = ResolveWriteDestinations();
                var state = LoadNewestStateUnsafe(targets);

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

                SaveStateToAllUnsafe(targets, isSharedGroup, provCount, altCount, state, coverPath);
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
                var (targets, isSharedGroup, provCount, altCount) = ResolveWriteDestinations();
                var state = LoadNewestStateUnsafe(targets);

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
                SaveStateToAllUnsafe(targets, isSharedGroup, provCount, altCount, state, state.LastCoverPath);
            }

            NotifyPlatformWidgets();
        }

        private static string CopyCoverToDirectory(string targetDir, string? sourceCoverPath)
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

#if IOS
        private static bool _proxyResolved;
        private static object? _proxyTarget;
        private static MethodInfo? _proxyReloadMethod;
        private static string _proxyResolveNote = "not resolved";

        private static bool TryResolveMethodOnType(
            Type proxyType,
            out object? target,
            out MethodInfo? method,
            out string diagnostic)
        {
            target = null;
            method = null;

            const BindingFlags StaticFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            const BindingFlags InstanceFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

            var staticMethod = proxyType.GetMethods(StaticFlags)
                .FirstOrDefault(m =>
                    m.Name.Contains("ReloadAllTime", StringComparison.OrdinalIgnoreCase) &&
                    m.GetParameters().Length == 0);

            if (staticMethod != null)
            {
                method = staticMethod;
                diagnostic = $"{proxyType.FullName}.{staticMethod.Name}";
                return true;
            }

            object? instance = null;

            var sharedProp = proxyType.GetProperties(StaticFlags)
                .FirstOrDefault(p =>
                    string.Equals(p.Name, "Shared", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(p.Name, "SharedInstance", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(p.Name, "Instance", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(p.Name, "Default", StringComparison.OrdinalIgnoreCase));
            if (sharedProp != null)
            {
                try { instance = sharedProp.GetValue(null); } catch { }
            }

            if (instance == null)
            {
                var sharedField = proxyType.GetFields(StaticFlags)
                    .FirstOrDefault(f =>
                        string.Equals(f.Name, "Shared", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(f.Name, "SharedInstance", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(f.Name, "Instance", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(f.Name, "Default", StringComparison.OrdinalIgnoreCase));
                if (sharedField != null)
                {
                    try { instance = sharedField.GetValue(null); } catch { }
                }
            }

            if (instance == null)
            {
                var sharedMethod = proxyType.GetMethods(StaticFlags)
                    .FirstOrDefault(m =>
                        (string.Equals(m.Name, "Shared", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(m.Name, "GetShared", StringComparison.OrdinalIgnoreCase)) &&
                        m.GetParameters().Length == 0);
                if (sharedMethod != null)
                {
                    try { instance = sharedMethod.Invoke(null, null); } catch { }
                }
            }

            if (instance == null)
            {
                var ctor = proxyType.GetConstructor(Type.EmptyTypes);
                if (ctor != null)
                {
                    try { instance = ctor.Invoke(null); } catch { }
                }
            }

            var instanceMethod = proxyType.GetMethods(InstanceFlags)
                .FirstOrDefault(m =>
                    m.Name.Contains("ReloadAllTime", StringComparison.OrdinalIgnoreCase) &&
                    m.GetParameters().Length == 0);

            if (instance != null && instanceMethod != null)
            {
                target = instance;
                method = instanceMethod;
                diagnostic = $"{proxyType.FullName}.{instanceMethod.Name}";
                return true;
            }

            var names = string.Join(
                ",",
                proxyType.GetMethods(StaticFlags | InstanceFlags)
                    .Select(m => m.Name)
                    .Distinct()
                    .Take(12));
            diagnostic = $"member missing on {proxyType.FullName} (inst={instance != null}, methods={names})";
            return false;
        }

        private static bool ResolveWidgetCenterProxy()
        {
            if (_proxyResolved)
                return _proxyReloadMethod != null;

            _proxyResolved = true;

            try
            {
                var assemblies = new List<Assembly>(AppDomain.CurrentDomain.GetAssemblies());
                foreach (var name in new[] { "WidgetCenterProxyBinding", "WidgetCenterProxy" })
                {
                    try
                    {
                        var loaded = Assembly.Load(name);
                        if (!assemblies.Contains(loaded))
                            assemblies.Insert(0, loaded);
                    }
                    catch { }
                }

                var candidateTypes = new List<Type>();
                foreach (var asm in assemblies)
                {
                    var asmName = asm.GetName().Name ?? "";
                    if (asmName.StartsWith("System", StringComparison.OrdinalIgnoreCase) ||
                        asmName.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(asmName, "mscorlib", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(asmName, "netstandard", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    Type[] types;
                    try
                    {
                        types = asm.GetTypes();
                    }
                    catch (ReflectionTypeLoadException rtle)
                    {
                        types = rtle.Types.OfType<Type>().ToArray();
                    }
                    catch
                    {
                        continue;
                    }

                    candidateTypes.AddRange(types.Where(t => !t.IsInterface));
                }

                var ordered = candidateTypes
                    .Where(t =>
                        t.Name.Contains("WidgetCenterProxy", StringComparison.OrdinalIgnoreCase) ||
                        t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance)
                            .Any(m => m.Name.Contains("ReloadAllTime", StringComparison.OrdinalIgnoreCase) &&
                                      m.GetParameters().Length == 0))
                    .OrderBy(t =>
                        string.Equals(t.Name, "WidgetCenterProxy", StringComparison.OrdinalIgnoreCase) ? 0 :
                        t.Name.Contains("WidgetCenterProxy", StringComparison.OrdinalIgnoreCase) ? 1 : 2)
                    .ToList();

                string? lastDiag = null;
                foreach (var type in ordered)
                {
                    if (TryResolveMethodOnType(type, out var target, out var method, out var diag))
                    {
                        _proxyTarget = target;
                        _proxyReloadMethod = method;
                        _proxyResolveNote = diag;
                        return true;
                    }
                    lastDiag = diag;
                }

                _proxyResolveNote = lastDiag ?? "proxy type not found";
                return false;
            }
            catch (Exception ex)
            {
                _proxyResolveNote = $"proxy resolve err: {ex.GetType().Name}: {ex.Message}";
                return false;
            }
        }

        private static void ReloadWidgetsViaBinding()
        {
            try
            {
                if (!ResolveWidgetCenterProxy() || _proxyReloadMethod == null)
                {
                    lock (_lock)
                    {
                        LastWriteStatus = $"{LastWriteStatus} | {_proxyResolveNote}";
                    }
                    return;
                }

                _proxyReloadMethod.Invoke(_proxyTarget, null);
                lock (_lock)
                {
                    LastWriteStatus = $"{LastWriteStatus} | proxy reloaded {DateTime.Now:HH:mm:ss} ({_proxyResolveNote})";
                }
            }
            catch (Exception ex)
            {
                var inner = ex.InnerException ?? ex;
                lock (_lock)
                {
                    LastWriteStatus = $"{LastWriteStatus} | proxy err: {inner.GetType().Name}: {inner.Message}";
                }
            }
        }
#endif

        public static void NotifyPlatformWidgets()
        {
#if ANDROID
            Platforms.Android.Widgets.WidgetUpdater.UpdateAll();
#elif IOS
            ReloadWidgetsViaBinding();
#endif
        }
    }
}
