using BookViewer.Services;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Storage;
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web;
using Color = Microsoft.Maui.Graphics.Color;

namespace BookViewer.Views;

public partial class BookViewerPage : ContentPage
{
    private const string LastOpenedBookFolderKey = "LastOpenedBookFolder";

    private readonly BookService _bookService = new();
    private bool _isFocusMode = false;
    private string _currentContentHtml = "";
    private bool _bookLoaded = false;
    private int _startFolio = 1;
    private string _targetSectionId = "";
    private int _targetStep = 0;
    private int _targetPageIndex = -1;
    private DateTime? _readingSessionStartUtc;
    private Window? _attachedWindow;

    private static readonly object _logLock = new object();
    private static string _logFilePath = "";

    private string GetLogFilePath()
    {
        if (string.IsNullOrEmpty(_logFilePath))
        {
            try
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "BookViewer");
                Directory.CreateDirectory(dir);
                _logFilePath = Path.Combine(dir, $"BookViewerPage_{DateTime.Now:yyyyMMdd_HHmmss}.log");
            }
            catch { _logFilePath = Path.Combine(Path.GetTempPath(), $"BookViewerPage_{DateTime.Now:yyyyMMdd_HHmmss}.log"); }
        }
        return _logFilePath;
    }

    private void Log(string message)
    {
        try
        {
            lock (_logLock) File.AppendAllText(GetLogFilePath(), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} - {message}\n");
            System.Diagnostics.Debug.WriteLine(message);
            Dispatcher.Dispatch(() =>
            {
                if (StatusLabel != null)
                    StatusLabel.Text = message.Length < 80 ? message : message.Substring(0, 77) + "...";
            });
        }
        catch { }
    }

    private static string GetBookPrefPrefix(string bookFolder)
    {
        var key = Path.GetFileName(bookFolder?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) ?? "");
        return string.IsNullOrEmpty(key) ? "BookProgress_default" : $"BookProgress_{key}";
    }

    private static string ExtractBookIdFromFolder(string dir)
    {
        var folderName = Path.GetFileName(dir?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) ?? "");
        if (folderName.StartsWith("book_", StringComparison.OrdinalIgnoreCase))
            return folderName.Substring(5);
        return folderName;
    }

    private static string? FindCoverImage(string dir, string bookId)
    {
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            return null;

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

    private long ConsumeElapsedReadingSeconds(bool pauseTimer)
    {
        if (_readingSessionStartUtc == null || string.IsNullOrEmpty(_bookService.CurrentBookPath))
            return 0;

        var elapsed = (long)(DateTime.UtcNow - _readingSessionStartUtc.Value).TotalSeconds;
        _readingSessionStartUtc = pauseTimer ? null : DateTime.UtcNow;
        return elapsed > 0 ? elapsed : 0;
    }

    private void SaveReadingProgress(bool pauseTimer = false)
    {
        try
        {
            if (string.IsNullOrEmpty(_bookService.CurrentBookPath) || _bookService.PageFiles.Count == 0)
                return;

            int idx = _bookService.CurrentPageIndex;
            if (idx < 0 || idx >= _bookService.PageFiles.Count)
                return;

            var pageFile = _bookService.PageFiles[idx];
            var sectionDir = Path.GetFileName(Path.GetDirectoryName(pageFile) ?? "");
            var stepName = Path.GetFileNameWithoutExtension(pageFile);
            int step = 0;
            var m = Regex.Match(stepName ?? "", @"(\d+)");
            if (m.Success) int.TryParse(m.Groups[1].Value, out step);

            var prefix = GetBookPrefPrefix(_bookService.CurrentBookPath);
            Preferences.Default.Set(LastOpenedBookFolderKey, _bookService.CurrentBookPath);
            Preferences.Default.Set($"{prefix}_PageIndex", idx);
            Preferences.Default.Set($"{prefix}_TotalPages", _bookService.PageFiles.Count);
            Preferences.Default.Set($"{prefix}_SectionId", sectionDir);
            Preferences.Default.Set($"{prefix}_Step", step);

            var elapsed = ConsumeElapsedReadingSeconds(pauseTimer);
            var dir = _bookService.CurrentBookPath;
            var bookId = ExtractBookIdFromFolder(dir);
            var bookIdLabel = string.IsNullOrEmpty(bookId) ? Path.GetFileName(dir) : $"#{bookId}";
            var cover = FindCoverImage(dir, bookId);

            WidgetDataService.UpdateProgressAndTime(
                dir,
                _bookService.BookTitle,
                bookIdLabel,
                cover,
                idx,
                _bookService.PageFiles.Count,
                elapsed);

            Log($"Widget: {WidgetDataService.LastWriteStatus}");
        }
        catch (Exception ex)
        {
            Log($"SaveReadingProgress err: {ex.Message}");
        }
    }

    private void OnWindowStopped(object? sender, EventArgs e)
    {
        SaveReadingProgress(pauseTimer: true);
    }

    private void OnWindowResumed(object? sender, EventArgs e)
    {
        _readingSessionStartUtc = DateTime.UtcNow;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        _readingSessionStartUtc = DateTime.UtcNow;

        if (_attachedWindow != null)
        {
            _attachedWindow.Stopped -= OnWindowStopped;
            _attachedWindow.Resumed -= OnWindowResumed;
        }

        _attachedWindow = Window;
        if (_attachedWindow != null)
        {
            _attachedWindow.Stopped += OnWindowStopped;
            _attachedWindow.Resumed += OnWindowResumed;
        }
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();

        if (_attachedWindow != null)
        {
            _attachedWindow.Stopped -= OnWindowStopped;
            _attachedWindow.Resumed -= OnWindowResumed;
            _attachedWindow = null;
        }

        SaveReadingProgress(pauseTimer: true);
    }

    public BookViewerPage(string bookFolder, int startFolio)
    {
        InitializeComponent();
        NavigationPage.SetHasNavigationBar(this, false);

        if (Application.Current != null)
        {
            Application.Current.RequestedThemeChanged += (s, e) => Dispatcher.Dispatch(() =>
            {
                UpdateSideBySideButton(_bookService.TwoPageSpread);
            });
        }

        _startFolio = startFolio;

        _bookService.OnPagesLoaded += (s, pages) => Dispatcher.Dispatch(UpdateUI);

        _bookService.OnPageChanged += async (s, content) =>
        {
            _currentContentHtml = content;
            SaveReadingProgress();

            if (_bookService.TwoPageSpread)
            {
                var combined = await _bookService.BuildTwoPageHtmlAsync();
                Dispatcher.Dispatch(() =>
                {
                    ContentWebView.Source = new HtmlWebViewSource { Html = combined };
                    ContentWebView.IsVisible = true;
                    UpdateUI();
                });
            }
            else
            {
                Dispatcher.Dispatch(() =>
                {
                    ContentWebView.Source = new HtmlWebViewSource { Html = content };
                    ContentWebView.IsVisible = true;
                    UpdateUI();
                });
            }
        };

        _bookService.OnNextPageChanged += async (s, html) =>
        {
            if (!_bookService.TwoPageSpread) return;
            var combined = await _bookService.BuildTwoPageHtmlAsync();
            Dispatcher.Dispatch(() =>
            {
                ContentWebView.Source = new HtmlWebViewSource { Html = combined };
                ContentWebView.IsVisible = true;
            });
        };

        _bookService.OnStatusChanged += (s, msg) =>
            Dispatcher.Dispatch(() => { if (StatusLabel != null) StatusLabel.Text = msg; });

        _bookService.OnBookLoaded += (s, title) =>
            Dispatcher.Dispatch(() => { if (BookTitleLabel != null) BookTitleLabel.Text = title; });

        _bookService.OnTwoPageSpreadToggled += (s, enabled) =>
        {
            Dispatcher.Dispatch(() =>
            {
                UpdateSideBySideButton(enabled);
                _ = UpdateTwoPageLayoutAsync();
            });
        };

        _bookService.OnSideBySideToggled += (s, enabled) => Dispatcher.Dispatch(async () => await UpdateTwoPageLayoutAsync());

        _bookService.OnZoomChanged += (s, zoom) =>
            Dispatcher.Dispatch(() => { if (ZoomLabel != null) ZoomLabel.Text = $"{zoom:F1}x"; });

        ContentWebView.Navigating += OnWebViewNavigating;

        Loaded += async (s, e) =>
        {
            if (_bookLoaded) return;
            _bookLoaded = true;

            var success = await _bookService.LoadBookAsync(bookFolder);
            if (!success)
            {
                await DisplayAlert("Error", "Failed to load book", "OK");
                return;
            }

            ExportPdfButton.IsEnabled = true;
            SideBySideButton.IsEnabled = true;
            GridButton.IsEnabled = true;

            UpdateSideBySideButton(_bookService.TwoPageSpread);

            Log($"Loaded. targetIndex={_targetPageIndex} targetSection='{_targetSectionId}' targetStep={_targetStep} startFolio={_startFolio} totalPages={_bookService.PageFiles.Count}");

            if (_targetPageIndex >= 0 && _targetPageIndex < _bookService.PageFiles.Count)
            {
                await _bookService.LoadPageAsync(_targetPageIndex);
                return;
            }

            if (!string.IsNullOrEmpty(_targetSectionId) && _targetStep > 0)
            {
                int idx = _bookService.FindPageIndex(_targetSectionId, _targetStep);
                Log($"FindPageIndex('{_targetSectionId}', {_targetStep}) -> {idx}");
                if (idx >= 0 && idx < _bookService.PageFiles.Count)
                {
                    await _bookService.LoadPageAsync(idx);
                    return;
                }
                int first = _bookService.GetFirstIndexOfSection(_targetSectionId);
                Log($"GetFirstIndexOfSection('{_targetSectionId}') -> {first}");
                if (first >= 0 && first < _bookService.PageFiles.Count)
                {
                    await _bookService.LoadPageAsync(first);
                    return;
                }
            }

            if (!string.IsNullOrEmpty(_targetSectionId))
            {
                int idx = _bookService.GetFirstIndexOfSection(_targetSectionId);
                if (idx < 0 && _startFolio > 0)
                    idx = _bookService.GetIndexForSectionFolio(_targetSectionId, _startFolio);
                Log($"section-only lookup -> {idx}");
                if (idx >= 0 && idx < _bookService.PageFiles.Count)
                {
                    await _bookService.LoadPageAsync(idx);
                    return;
                }
            }

            if (_startFolio > 0)
            {
                int idx = !string.IsNullOrEmpty(_targetSectionId)
                    ? _bookService.GetIndexForFolio(_targetSectionId, _startFolio)
                    : _bookService.GetIndexForFolio(_startFolio);
                Log($"GetIndexForFolio(section='{_targetSectionId}', folio={_startFolio}) -> {idx}");
                if (idx >= 0 && idx < _bookService.PageFiles.Count)
                {
                    await _bookService.LoadPageAsync(idx);
                    return;
                }
            }

            SaveReadingProgress();
            Log("No target matched — leaving on page 0");
        };
    }

    public BookViewerPage(string bookFolder, string sectionId, int startFolio)
        : this(bookFolder, startFolio)
    {
        _targetSectionId = sectionId;
    }

    public BookViewerPage(string bookFolder, string sectionId, int step, int startFolio)
        : this(bookFolder, startFolio)
    {
        _targetSectionId = sectionId;
        _targetStep = step;
    }

    public static BookViewerPage CreateAtPageIndex(string bookFolder, int pageIndex, string sectionId = "", int step = 0)
    {
        var page = new BookViewerPage(bookFolder, sectionId, step, 0);
        page._targetPageIndex = pageIndex;
        return page;
    }

    private void OnToggleFocusModeClicked(object sender, EventArgs e)
    {
        _isFocusMode = !_isFocusMode;
        TopChromeBar.IsVisible = !_isFocusMode;
        FloatingStudioDock.IsVisible = !_isFocusMode;
        BottomStatusBar.IsVisible = !_isFocusMode;
        RestoreDockButton.IsVisible = _isFocusMode;
    }

    private async void OnExportPdfClicked(object sender, EventArgs e)
    {
        await ExportPdfAsync();
    }

    private async void OnStudioToolsClicked(object sender, EventArgs e)
    {
        var action = await DisplayActionSheet(
            "Studio Tools",
            "Cancel",
            null,
            "Decrypt Book Files",
            "View Diagnostics Log");

        if (action == "Decrypt Book Files")
            await DecryptBookAsync();
        else if (action == "View Diagnostics Log")
            await OpenLogAsync();
    }

    private async void OnWebViewNavigating(object? sender, WebNavigatingEventArgs e)
    {
        var url = e.Url;
        if (string.IsNullOrEmpty(url)) return;

        bool isBridge = url.StartsWith("bookviewer://", StringComparison.OrdinalIgnoreCase)
                     || url.Contains("about:blank#");
        if (!isBridge) return;

        e.Cancel = true;

        string host, query;

        if (url.StartsWith("bookviewer://", StringComparison.OrdinalIgnoreCase))
        {
            var rest = url.Substring("bookviewer://".Length);
            var qIdx = rest.IndexOf('?');
            if (qIdx >= 0) { host = rest.Substring(0, qIdx); query = rest.Substring(qIdx); }
            else { host = rest; query = ""; }
        }
        else
        {
            var hash = url.IndexOf('#');
            var rest = hash >= 0 ? url.Substring(hash + 1) : url;
            var qIdx = rest.IndexOf('?');
            if (qIdx >= 0) { host = rest.Substring(0, qIdx); query = rest.Substring(qIdx); }
            else { host = rest; query = ""; }
        }

        host = host.Trim().TrimEnd('/');
        if (string.IsNullOrEmpty(host)) return;

        Log($"bridge nav: host='{host}' query='{query}'");

        try
        {
            var q = HttpUtility.ParseQueryString(query);

            if (host == "splitpane-open")
            {
                var bookUid = q["bookUID"];
                var section = q["section"] ?? "";
                var unit = q["unit"] ?? "";
                var stepStr = q["step"] ?? "";

                int step = 0;
                int.TryParse(stepStr, out step);

                if (string.IsNullOrEmpty(section) && !string.IsNullOrEmpty(unit))
                {
                    var mapped = _bookService.GetFirstSectionFolderForUnit(unit);
                    if (!string.IsNullOrEmpty(mapped))
                    {
                        section = mapped;
                        Log($"[splitpane] mapped unit '{unit}' -> section '{section}'");
                    }
                    else
                    {
                        Log($"[splitpane] no unit→section mapping for unit '{unit}'");
                        section = unit;
                    }
                }

                Log($"splitpane-open bookUID='{bookUid}' section='{section}' unit='{unit}' step='{step}'");

                if (string.IsNullOrEmpty(bookUid)) return;

                var targetFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    "BookViewer", "Books", "book_" + bookUid);

                if (!Directory.Exists(targetFolder))
                {
                    await DisplayAlert("Not found", $"Book folder not found:\nbook_{bookUid}", "OK");
                    return;
                }

                var viewer = new BookViewerPage(targetFolder, section, step, 0);
                await Navigation.PushAsync(viewer);
            }
            else if (host == "assessment-open")
            {
                var elId = q["id"] ?? "";
                var poolType = q["poolType"] ?? "ASSESSMENT";
                var groupFromUrl = q["group"] ?? "";
                await OpenAssessmentAsync(elId, poolType, groupFromUrl);
            }
            else if (host == "assessment-close" || host == "assessment-complete")
            {
                CloseAssessment();
            }
            else if (host == "splitpane-delete")
            {
                Log("splitpane delete " + q["bookUID"]);
            }
            else if (host == "open-resource")
            {
                var resourceUrl = q["url"] ?? "";
                var resourceDesc = q["desc"] ?? "";
                var openInApp = q["openInApp"] == "1";
                var audio = q["audio"] == "1";

                Log($"[resource] open url='{resourceUrl}' desc='{resourceDesc}' openInApp={openInApp} audio={audio}");

                if (string.IsNullOrEmpty(resourceUrl)) return;

                if (resourceUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        if (Uri.TryCreate(resourceUrl, UriKind.Absolute, out var remoteUri))
                            await Launcher.Default.OpenAsync(remoteUri);
                        else
                            await DisplayAlert("Cannot open", $"Not a valid URL:\n{resourceUrl}", "OK");
                    }
                    catch (Exception ex)
                    {
                        Log($"[resource] open remote err: {ex.Message}");
                        await DisplayAlert("Cannot open link", ex.Message, "OK");
                    }
                    return;
                }

                string absolutePath = resourceUrl;

                var decodedUrl = resourceUrl;
                if (decodedUrl.Contains("%25RESOURCES%25"))
                    decodedUrl = decodedUrl.Replace("%25RESOURCES%25", "%RESOURCES%");

                if (decodedUrl.Contains("%RESOURCES%"))
                {
                    var rel = decodedUrl.Replace("%RESOURCES%/", "").Replace("%RESOURCES%", "").TrimStart('/');
                    var booksRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "BookViewer", "Books");
                    var sharedResources = Path.Combine(booksRoot, "resources");

                    var candidates = new[]
                    {
                        Path.Combine(sharedResources, rel.Replace('/', Path.DirectorySeparatorChar)),
                        Path.Combine(_bookService.CurrentBookPath, "resources", rel.Replace('/', Path.DirectorySeparatorChar)),
                        Path.Combine(_bookService.CurrentBookPath, rel.Replace('/', Path.DirectorySeparatorChar)),
                    };

                    absolutePath = "";
                    foreach (var c in candidates)
                    {
                        var disk = Path.GetFullPath(c);
                        if (File.Exists(disk)) { absolutePath = disk; break; }
                    }

                    if (string.IsNullOrEmpty(absolutePath))
                    {
                        absolutePath = Path.Combine(sharedResources, rel.Replace('/', Path.DirectorySeparatorChar));
                    }
                }
                else if (!Path.IsPathRooted(resourceUrl))
                {
                    absolutePath = Path.Combine(_bookService.CurrentBookPath, resourceUrl.Replace('/', Path.DirectorySeparatorChar));
                }

                if (File.Exists(absolutePath))
                {
                    await OpenLocalResourceAsync(absolutePath, openInApp);
                }
                else
                {
                    Log($"[resource] File NOT FOUND at resolved path: {absolutePath}");
                    await DisplayAlert("File Not Found", $"Could not find the file:\n{absolutePath}\n\nCheck if the book downloaded completely.", "OK");
                }
            }
        }
        catch (Exception ex)
        {
            Log($"bridge nav error: {ex.Message}");
        }
    }

    private async Task OpenLocalResourceAsync(string path, bool forceApp)
    {
        var fileName = Path.GetFileName(path);
        try
        {
#if ANDROID
            var ok = Platforms.Android.FileOpener.OpenFile(path);
            if (!ok)
            {
                Log($"[resource] Android FileOpener returned false, falling back to share");
                await Share.Default.RequestAsync(new ShareFileRequest
                {
                    Title = fileName,
                    File = new ShareFile(path)
                });
            }
#elif IOS
            await Share.Default.RequestAsync(new ShareFileRequest
            {
                Title = fileName,
                File = new ShareFile(path)
            });
#elif MACCATALYST
            var ok = Platforms.MacCatalyst.FileOpener.OpenFile(path);
            if (!ok)
            {
                await Launcher.Default.OpenAsync(new OpenFileRequest { File = new ReadOnlyFile(path) });
            }
#elif WINDOWS
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = Path.GetFullPath(path),
                UseShellExecute = true
            });
#else
            await Launcher.Default.OpenAsync(new OpenFileRequest { File = new ReadOnlyFile(path) });
#endif
            Log($"[resource] opened local: {path}");
        }
        catch (Exception ex)
        {
            Log($"[resource] open local failed: {ex.Message}");
            await DisplayAlert("Cannot open", ex.Message, "OK");
        }
    }

    private async Task OpenAssessmentAsync(string elId, string poolType, string? groupFromUrl = null)
    {
        try
        {
            var groupId = groupFromUrl;
            if (string.IsNullOrEmpty(groupId))
            {
                var m = Regex.Match(_currentContentHtml ?? "",
                    @"id=""BY_assessmentQuestion_" + Regex.Escape(elId) + @"""[^>]*>([^<]+)<",
                    RegexOptions.IgnoreCase);
                if (m.Success) groupId = m.Groups[1].Value.Trim();
            }

            Log($"assessment open el={elId} group={groupId} pool={poolType}");

            if (string.IsNullOrEmpty(groupId))
            {
                await DisplayAlert("Missing group", "No question group id for " + elId, "OK");
                return;
            }

            var poolPath = _bookService.FindPoolFile(groupId);
            if (string.IsNullOrEmpty(poolPath) || !File.Exists(poolPath))
            {
                await DisplayAlert("Not found", $"Interactive activity not found for group {groupId}.", "OK");
                return;
            }

            var html = await _bookService.BuildPoolHtmlAsync(poolPath, groupId);

            AssessmentTitleLabel.Text = "Activity " + groupId;
            AssessmentWebView.Source = new HtmlWebViewSource { Html = html };
            AssessmentOverlay.IsVisible = true;
            ContentWebView.IsVisible = false;
        }
        catch (Exception ex)
        {
            Log($"OpenAssessmentAsync err: {ex.Message}");
            await DisplayAlert("Error", ex.Message, "OK");
        }
    }

    private void CloseAssessment()
    {
        AssessmentOverlay.IsVisible = false;
        AssessmentWebView.Source = new HtmlWebViewSource { Html = "<html><body></body></html>" };
        ContentWebView.IsVisible = true;
    }

    private void OnAssessmentCloseClicked(object sender, EventArgs e) => CloseAssessment();

    private async void OnAssessmentBackClicked(object sender, EventArgs e)
    {
        try { await AssessmentWebView.EvaluateJavaScriptAsync("history.back()"); }
        catch { CloseAssessment(); }
    }

    private async Task UpdateTwoPageLayoutAsync()
    {
        if (_bookService.TwoPageSpread)
        {
            var combined = await _bookService.BuildTwoPageHtmlAsync();
            ContentWebView.Source = new HtmlWebViewSource { Html = combined };
            ContentWebView.IsVisible = true;
        }
        else
        {
            ContentWebView.Source = new HtmlWebViewSource { Html = _currentContentHtml };
            ContentWebView.IsVisible = true;
        }

        NextPageWebView.IsVisible = false;
        RightColumn.Width = new GridLength(0);
        UpdateUI();
    }

    private void ApplyChipState(Button btn, bool active, Color activeLight, Color activeDark)
    {
        if (btn == null) return;
        bool dark = Application.Current?.RequestedTheme == AppTheme.Dark;
        btn.BackgroundColor = active
            ? (dark ? activeDark : activeLight)
            : (dark ? Color.FromArgb("#262930") : Color.FromArgb("#EDE8DF"));
        btn.TextColor = active
            ? Colors.White
            : (dark ? Color.FromArgb("#F2EFE9") : Color.FromArgb("#1C1B18"));
    }

    private void UpdateSideBySideButton(bool enabled)
    {
        if (SideBySideButton == null) return;
        SideBySideButton.Text = enabled ? "▮▮ 2 Pages" : "▯ 1 Page";
        ApplyChipState(SideBySideButton, enabled, Color.FromArgb("#C85A32"), Color.FromArgb("#E87A54"));
    }

    private async void OnBackClicked(object sender, EventArgs e) => await Navigation.PopAsync();

    private async Task ExportPdfAsync()
    {
        if (string.IsNullOrEmpty(_bookService.CurrentBookPath))
        {
            await DisplayAlert("Info", "Please load a book first.", "OK");
            return;
        }

        try
        {
            bool includeStudentAnswers = await DisplayAlert(
                "Export Options",
                "Include Student Answers in the PDF?",
                "Yes", "No");

            bool includeTeacherNotes = await DisplayAlert(
                "Export Options",
                "Include Teacher Notes in the PDF?",
                "Yes", "No");

            bool includeAnswers = includeStudentAnswers || includeTeacherNotes;

            var safe = string.Join("_", _bookService.BookTitle.Split(Path.GetInvalidFileNameChars()));
            var exportDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "BookViewer", "Exports");
            Directory.CreateDirectory(exportDir);
            var outputPath = Path.Combine(exportDir, $"{safe}_{DateTime.Now:yyyyMMdd_HHmmss}.pdf");

            ExportPdfButton.IsEnabled = false;
            StudioToolsButton.IsEnabled = false;
            StatusLabel.Text = "Exporting PDF...";

            var pdfService = new Services.PdfExportService(_bookService);

            var tcs = new TaskCompletionSource<string>();
            pdfService.OnComplete += (s, path) => tcs.TrySetResult(path);
            pdfService.OnError += (s, error) => tcs.TrySetException(new Exception(error));
            pdfService.OnProgress += (s, pct) =>
                Dispatcher.Dispatch(() => StatusLabel.Text = $"Exporting PDF... {pct}%");

            await pdfService.ExportBookAsPdfAsync(outputPath, includeAnswers, includeTeacherNotes, includeStudentAnswers);
            var resultPath = await tcs.Task;

            ExportPdfButton.IsEnabled = true;
            StudioToolsButton.IsEnabled = true;
            StatusLabel.Text = "PDF export complete!";

            var openNow = await DisplayAlert("Export Complete", $"PDF saved to:\n{resultPath}\n\nOpen it now?", "Open", "Later");
            if (openNow) await Launcher.Default.OpenAsync(new OpenFileRequest { File = new ReadOnlyFile(resultPath) });
        }
        catch (Exception ex)
        {
            ExportPdfButton.IsEnabled = true;
            StudioToolsButton.IsEnabled = true;
            StatusLabel.Text = $"Export failed: {ex.Message}";
            await DisplayAlert("Error", $"Export failed: {ex.Message}", "OK");
        }
    }

    private async void OnGridClicked(object sender, EventArgs e)
    {
        if (_bookService.PageFiles.Count == 0) return;
        var gridPage = new PageGridView(_bookService.PageFiles, _bookService.CurrentPageIndex,
            (pageIndex) => Dispatcher.Dispatch(async () => await _bookService.LoadPageAsync(pageIndex)));
        await Navigation.PushAsync(gridPage);
    }

    private async Task DecryptBookAsync()
    {
        if (string.IsNullOrEmpty(_bookService.CurrentBookPath)) { await DisplayAlert("Info", "Please open a book first.", "OK"); return; }
        var confirm = await DisplayAlert("Confirm Decrypt", $"This will decrypt all encrypted files in:\n{_bookService.CurrentBookPath}\n\nContinue?", "Yes", "No");
        if (confirm) { await _bookService.DecryptBookAsync(); await _bookService.LoadBookAsync(_bookService.CurrentBookPath); }
    }

    private async Task OpenLogAsync()
    {
        var lines = _bookService.GetRecentLogs();
        var path = _bookService.GetLogFilePathOrEmpty();

        var logPage = new LogPage(lines, path);
        await Navigation.PushModalAsync(new NavigationPage(logPage));
    }

    private void OnPrevClicked(object sender, EventArgs e)
    {
        if (_bookService.TwoPageSpread)
        {
            var newIndex = _bookService.CurrentPageIndex - 2;
            if (newIndex >= 0) _ = _bookService.LoadPageAsync(newIndex);
            else if (_bookService.CurrentPageIndex > 0) _ = _bookService.LoadPageAsync(0);
        }
        else _bookService.NavigatePrevious();
    }

    private void OnNextClicked(object sender, EventArgs e)
    {
        if (_bookService.TwoPageSpread)
        {
            var newIndex = _bookService.CurrentPageIndex + 2;
            if (newIndex < _bookService.PageFiles.Count) _ = _bookService.LoadPageAsync(newIndex);
            else if (_bookService.CurrentPageIndex < _bookService.PageFiles.Count - 1)
            {
                int last = _bookService.PageFiles.Count - 1;
                int target = (last % 2 == 0) ? Math.Max(0, last - 1) : last;
                _ = _bookService.LoadPageAsync(target);
            }
        }
        else _bookService.NavigateNext();
    }

    private void OnSideBySideClicked(object sender, EventArgs e) => _bookService.ToggleTwoPageSpread();
    private void OnZoomInClicked(object sender, EventArgs e) => _bookService.ZoomIn();
    private void OnZoomOutClicked(object sender, EventArgs e) => _bookService.ZoomOut();

    private void UpdateUI()
    {
        var total = _bookService.PageFiles.Count;
        var current = _bookService.CurrentPageIndex + 1;

        PrevButton.IsEnabled = _bookService.CurrentPageIndex > 0 && total > 0;
        NextButton.IsEnabled = _bookService.CurrentPageIndex < total - 1 && total > 0;

        if (_bookService.TwoPageSpread && _bookService.CurrentPageIndex + 1 < total)
            PageInfoLabel.Text = $"{current}\u2013{current + 1} / {total}";
        else
            PageInfoLabel.Text = total > 0 ? $"{current} / {total}" : "0 / 0";

        ZoomLabel.Text = $"{_bookService.CurrentZoom:F1}x";
    }
}
