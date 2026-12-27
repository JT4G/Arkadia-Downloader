using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Navigation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

[assembly: AssemblyTitle("Arkadia Downloader")]
[assembly: AssemblyDescription("Multi-platform video downloader for Windows")]
[assembly: AssemblyProduct("Arkadia Downloader")]
[assembly: AssemblyCompany("JT4G")]
[assembly: AssemblyVersion("0.4.3.0")]
[assembly: AssemblyFileVersion("0.4.3.0")]

namespace Arkadia.Downloader
{
    internal static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            try
            {
                Application app = new Application();
                Window window;
                using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Arkadia.MainWindow.xaml"))
                    window = (Window)XamlReader.Load(stream);
                BitmapFrame brand;
                using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Arkadia.Brand.png"))
                    brand = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                if (brand.PixelWidth != 256 || brand.PixelHeight != 256)
                    throw new InvalidDataException("The embedded Arkadia artwork is invalid.");
                window.Icon = brand;
                ((Image)window.FindName("BrandLogo")).Source = brand;
                NativeTitleBar titleBar = new NativeTitleBar(window);
                bool smokeTest = args.Length > 0 && args[0] == "--smoke-test";
                Controller controller = new Controller(window, smokeTest);
                if (smokeTest)
                {
                    // Create the actual HWND (without showing the window) to exercise
                    // SourceInitialized and the native caption attributes as well as XAML.
                    new WindowInteropHelper(window).EnsureHandle();
                    titleBar.Verify();
                    window.Measure(new Size(1000, 750));
                    window.Arrange(new Rect(0, 0, 1000, 750));
                    window.UpdateLayout();
                    AppUpdateNotice.Verify(window);
                    GC.KeepAlive(controller);
                    window.Close();
                    return 0;
                }
                int result = app.Run(window);
                GC.KeepAlive(controller);
                return result;
            }
            catch (Exception ex)
            {
                if (args.Length == 0 || args[0] != "--smoke-test")
                    MessageBox.Show(ex.Message, "Arkadia Downloader — startup error", MessageBoxButton.OK, MessageBoxImage.Error);
                else File.WriteAllText(Path.Combine(Path.GetTempPath(), "arkadia-smoke-error.txt"), ex.ToString());
                return 1;
            }
        }
    }

    // Keep the standard Windows caption, system menu, resize and Snap features.
    // WPF's Background only paints the client area, not the DWM title bar.
    internal sealed class NativeTitleBar
    {
        private const int ImmersiveDarkMode = 20;
        private const int LegacyImmersiveDarkMode = 19;
        private const int CaptionColor = 35;
        private const int TextColor = 36;
        // COLORREF stores RGB as 0x00BBGGRR, not the XAML #RRGGBB format.
        private const int DarkCaption = 0x001D130D; // #0D131D
        private const int LightText = 0x00F5EEE8;   // #E8EEF5
        private const int DefaultColor = unchecked((int)0xFFFFFFFF);
        private readonly Window window;
        private bool captionApplied, textApplied;

        [DllImport("dwmapi.dll", ExactSpelling = true)]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("dwmapi.dll", ExactSpelling = true)]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

        internal NativeTitleBar(Window window)
        {
            this.window = window;
            window.SourceInitialized += delegate { Apply(); };
            // Reapply after WPF has completed its initial native window setup.
            window.Loaded += delegate { Apply(); };
            // Respect Windows high-contrast accessibility preferences if changed
            // while the app is running; don't modify any machine-wide settings.
            SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
            window.Closed += delegate { SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged; };
        }

        private void OnSystemParametersChanged(object sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName == "HighContrast")
                window.Dispatcher.BeginInvoke(new Action(Apply));
        }

        private static bool Set(IntPtr hwnd, int attribute, int value)
        {
            try { return DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int)) >= 0; }
            catch (DllNotFoundException) { return false; }
            catch (EntryPointNotFoundException) { return false; }
        }

        private void Apply()
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            bool highContrast = SystemParameters.HighContrast;
            int dark = highContrast ? 0 : 1;
            if (!Set(hwnd, ImmersiveDarkMode, dark))
                Set(hwnd, LegacyImmersiveDarkMode, dark);
            // Windows 11 explicit colours work regardless of the OS light/dark
            // setting. Earlier Windows releases gracefully retain their native frame.
            captionApplied = Set(hwnd, CaptionColor, highContrast ? DefaultColor : DarkCaption);
            textApplied = Set(hwnd, TextColor, highContrast ? DefaultColor : LightText);
        }

        internal void Verify()
        {
            // Windows 11 supports the explicit COLORREF attributes. Require the
            // native calls to succeed in the Windows smoke test on those builds.
            if (SystemParameters.HighContrast || Environment.OSVersion.Version.Build < 22000) return;
            if (!captionApplied || !textApplied)
                throw new InvalidOperationException("The native dark title bar attributes could not be applied.");
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            int value;
            // Some DWM versions expose these as write-only attributes. If a
            // read is supported, validate the exact value as well.
            if (DwmGetWindowAttribute(hwnd, CaptionColor, out value, sizeof(int)) >= 0 && value != DarkCaption)
                throw new InvalidOperationException("Native caption colour does not match the dark theme.");
            if (DwmGetWindowAttribute(hwnd, TextColor, out value, sizeof(int)) >= 0 && value != LightText)
                throw new InvalidOperationException("Native caption text colour does not match the dark theme.");
        }
    }

    // The verified update is announced in a real owned dialog that uses the
    // same theme and native dark caption as the rest of the application.
    internal sealed class AppUpdateNotice
    {
        private readonly Window dialog;
        private readonly Button later, install;
        private readonly NativeTitleBar titleBar;

        internal AppUpdateNotice(Window owner, Version current, Version next)
        {
            dialog = new Window {
                Title = "Arkadia Downloader — update available",
                Owner = owner, Icon = owner.Icon, ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize, SizeToContent = SizeToContent.Height,
                Width = 470, Background = owner.Background, Foreground = owner.Foreground,
                FontFamily = owner.FontFamily, FontSize = 13, UseLayoutRounding = true,
                SnapsToDevicePixels = true
            };
            titleBar = new NativeTitleBar(dialog);
            Brush muted = (Brush)owner.FindResource("Muted");
            Brush accent = (Brush)owner.FindResource("Accent");
            var content = new StackPanel { Margin = new Thickness(24) };
            var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 18) };
            var logo = new Image { Source = owner.Icon, Width = 42, Height = 42, Margin = new Thickness(0, 0, 12, 0) };
            header.Children.Add(logo);
            var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titles.Children.Add(new TextBlock { Text = "Update available", FontSize = 22, FontWeight = FontWeights.SemiBold });
            titles.Children.Add(new TextBlock {
                Text = "Arkadia Downloader v" + next.ToString(3), Foreground = accent, Margin = new Thickness(0, 3, 0, 0)
            });
            header.Children.Add(titles);
            content.Children.Add(header);
            var versionBox = new Border {
                Background = (Brush)owner.FindResource("Panel"), BorderBrush = (Brush)owner.FindResource("Line"),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(14),
                Margin = new Thickness(0, 0, 0, 16)
            };
            var versions = new StackPanel();
            versions.Children.Add(new TextBlock { Text = "Installed v" + current.ToString(3) + "  →  v" + next.ToString(3),
                FontWeight = FontWeights.SemiBold, FontSize = 14 });
            versions.Children.Add(new TextBlock { Text = "Downloaded and SHA-256 verified", Foreground = accent,
                Margin = new Thickness(0, 6, 0, 0) });
            versionBox.Child = versions;
            content.Children.Add(versionBox);
            content.Children.Add(new TextBlock {
                Text = "Install the update now? Arkadia will close and Windows Installer will open. Your videos, tools and settings will be kept.",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10)
            });
            content.Children.Add(new TextBlock {
                Text = "Releases are unsigned. Do not override Windows or antivirus warnings.",
                TextWrapping = TextWrapping.Wrap, Foreground = muted, FontSize = 12,
                Margin = new Thickness(0, 0, 0, 20)
            });
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            later = new Button {
                Content = "Later", Style = (Style)owner.FindResource(typeof(Button)),
                MinWidth = 96, Margin = new Thickness(0, 0, 10, 0), IsDefault = true
            };
            install = new Button {
                Content = "Install now", Style = (Style)owner.FindResource("PrimaryButton"), MinWidth = 124
            };
            actions.Children.Add(later);
            actions.Children.Add(install);
            content.Children.Add(actions);
            dialog.Content = content;
            later.Click += delegate { dialog.DialogResult = false; };
            install.Click += delegate { dialog.DialogResult = true; };
            dialog.PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.Key == Key.Escape) { e.Handled = true; dialog.DialogResult = false; }
            };
            dialog.Loaded += delegate { later.Focus(); };
        }

        internal bool Show()
        {
            return dialog.ShowDialog() == true;
        }

        internal static void Verify(Window owner)
        {
            // Exercise both real WPF button handlers in a modal window without
            // touching the updater network, disk cache or installer.
            foreach (bool accept in new[] { false, true })
            {
                var notice = new AppUpdateNotice(owner, new Version(0, 4, 2, 0), new Version(0, 4, 3, 0));
                notice.dialog.Loaded += delegate {
                    notice.dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate {
                        notice.titleBar.Verify();
                        (accept ? notice.install : notice.later).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }));
                };
                if (notice.Show() != accept)
                    throw new InvalidOperationException("Update notification did not return the selected action.");
            }
        }
    }

    public sealed class DownloadJob : INotifyPropertyChanged
    {
        private string displayName, state, detail;
        private double percent;
        private string filePath;
        private Brush stateBrush = Brushes.LightSlateGray;
        public string Url { get; private set; }
        public string DisplayName { get { return displayName; } set { displayName = value; Notify("DisplayName"); } }
        public string State { get { return state; } set { state = value; Notify("State"); } }
        public string Detail { get { return detail; } set { detail = value; Notify("Detail"); } }
        public double Percent { get { return percent; } set { percent = value; Notify("Percent"); } }
        public Brush StateBrush { get { return stateBrush; } set { stateBrush = value; Notify("StateBrush"); } }
        public string FilePath { get { return filePath; } set { filePath = value; Notify("FilePath"); } }

        public DownloadJob(string url)
        {
            Url = url;
            DisplayName = VideoLinks.Platform(url) + "  |  " + url;
            Detail = "Waiting to download";
            State = "Queued";
        }

        public void SetState(string value, string description)
        {
            State = value; Detail = description;
            string color = value == "Complete" ? "#46D3BC" : value == "Failed" ? "#FF9A9A" :
                value == "Cancelled" ? "#E5B56E" : value == "Downloading" ? "#7BD7EE" : "#92A3B8";
            StateBrush = (Brush)new BrushConverter().ConvertFromString(color);
        }

        public event PropertyChangedEventHandler PropertyChanged;
        private void Notify(string name)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(name));
        }
    }

    public sealed class Controller
    {
        private readonly Window window;
        private readonly TextBox urlInput, folderInput;
        private readonly TextBlock engineStatus, queueSummary, statusText;
        private readonly Button updateEngine, paste, clearInput, browse, openFolder, openVideo, copyLog, cancel, download;
        private readonly ProgressBar overall;
        private readonly ListBox jobList;
        private readonly FrameworkElement emptyState;
        private readonly string enginePath, settingsPath;
        private readonly StringBuilder log = new StringBuilder();
        private bool busy;
        private readonly TextBlock appUpdateControl;
        private readonly Run appUpdateLabel;
        private readonly CancellationTokenSource appUpdateLifetime = new CancellationTokenSource();
        private bool checkingAppUpdate, updatePromptQueued, promptingUpdate;
        private Version promptedUpdateVersion;
        private AppUpdates.Ready readyUpdate;
        private CancellationTokenSource cancellation;
        public ObservableCollection<DownloadJob> Jobs { get; private set; }

        public Controller(Window root, bool smokeTest = false)
        {
            window = root;
            Jobs = new ObservableCollection<DownloadJob>();
            window.DataContext = this;
            urlInput = Find<TextBox>("UrlInput"); folderInput = Find<TextBox>("FolderInput");
            engineStatus = Find<TextBlock>("EngineStatus"); queueSummary = Find<TextBlock>("QueueSummary");
            statusText = Find<TextBlock>("StatusText");
            updateEngine = Find<Button>("UpdateEngineButton"); paste = Find<Button>("PasteButton");
            clearInput = Find<Button>("ClearInputButton"); browse = Find<Button>("BrowseButton");
            openFolder = Find<Button>("OpenFolderButton"); openVideo = Find<Button>("OpenVideoButton");
            copyLog = Find<Button>("CopyLogButton"); cancel = Find<Button>("CancelButton"); download = Find<Button>("DownloadButton");
            overall = Find<ProgressBar>("OverallProgress"); jobList = Find<ListBox>("JobList"); emptyState = Find<FrameworkElement>("EmptyState");
            string appDirectory = AppDomain.CurrentDomain.BaseDirectory;
            enginePath = Path.Combine(appDirectory, "tools", "yt-dlp.exe");
            settingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Arkadia Downloader", "download-folder.txt");

            appUpdateControl = Find<TextBlock>("AppUpdateControl");
            appUpdateLabel = Find<Run>("AppUpdateLabel");
            if (!smokeTest && AppUpdates.IsInstalled(appDirectory))
            {
                appUpdateControl.Visibility = Visibility.Visible;
                Find<Hyperlink>("AppUpdateLink").Click += async delegate
                {
                    if (readyUpdate != null) ShowUpdatePrompt(true);
                    else await CheckAppUpdates();
                };
                window.Loaded += async delegate { await CheckAppUpdates(); };
                window.Activated += delegate { QueueUpdatePrompt(); };
                window.Closed += delegate { appUpdateLifetime.Cancel(); };
            }

            folderInput.Text = LoadFolder();
            UpdateEngineUI();
            paste.Click += delegate { PasteLinks(); };
            clearInput.Click += delegate { urlInput.Clear(); urlInput.Focus(); };
            browse.Click += delegate { ChooseFolder(); };
            openFolder.Click += delegate { OpenDownloadFolder(); };
            openVideo.Click += delegate { OpenSelectedVideo(); };
            jobList.MouseDoubleClick += delegate { OpenSelectedVideo(); };
            jobList.SelectionChanged += delegate { UpdateSelection(); };
            copyLog.Click += delegate { CopyLog(); };
            updateEngine.Click += async delegate { await UpdateEngineClicked(); };
            download.Click += async delegate { await StartDownloads(); };
            cancel.Click += delegate { RequestCancellation(); };
            window.Closing += OnClosing;
            Find<Hyperlink>("CreatorLink").RequestNavigate += delegate(object sender, RequestNavigateEventArgs e) {
                e.Handled = true;
                try { Process.Start(new ProcessStartInfo { FileName = "https://jt4g.com", UseShellExecute = true }); }
                catch (Exception ex) { ShowError("Could not open JT4G website: " + ex.Message); }
            };
        }

        private async Task CheckAppUpdates()
        {
            if (checkingAppUpdate || readyUpdate != null || appUpdateLifetime.IsCancellationRequested) return;
            checkingAppUpdate = true;
            try
            {
                appUpdateLabel.Text = "Checking updates…";
                var progress = new Progress<string>(message => {
                    if (checkingAppUpdate && readyUpdate == null && !appUpdateLifetime.IsCancellationRequested) appUpdateLabel.Text = message;
                });
                readyUpdate = await AppUpdates.CheckAndDownloadAsync(Assembly.GetExecutingAssembly().GetName().Version,
                    progress, appUpdateLifetime.Token);
                if (appUpdateLifetime.IsCancellationRequested) return;
                if (readyUpdate == null) appUpdateLabel.Text = "Up to date";
                else
                {
                    appUpdateLabel.Text = "Install v" + readyUpdate.Release.Version.ToString(3);
                    AppendLog("Verified app update downloaded: v" + readyUpdate.Release.Version.ToString(3) + ". Waiting for user approval.");
                }
            }
            catch (OperationCanceledException)
            {
                if (!appUpdateLifetime.IsCancellationRequested) appUpdateLabel.Text = "Retry updates";
            }
            catch (Exception ex)
            {
                if (!appUpdateLifetime.IsCancellationRequested)
                {
                    appUpdateLabel.Text = "Retry updates";
                    AppendLog("App update check failed: " + ex.Message);
                }
            }
            finally { checkingAppUpdate = false; QueueUpdatePrompt(); }
        }

        private void QueueUpdatePrompt()
        {
            if (updatePromptQueued || promptingUpdate || readyUpdate == null ||
                appUpdateLifetime.IsCancellationRequested) return;
            updatePromptQueued = true;
            // Let the active UI event finish before opening an owned modal.
            window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(delegate {
                updatePromptQueued = false;
                ShowUpdatePrompt(false);
            }));
        }

        private void ShowUpdatePrompt(bool manual)
        {
            if (readyUpdate == null || promptingUpdate || appUpdateLifetime.IsCancellationRequested) return;
            if (busy)
            {
                if (manual)
                    MessageBox.Show(window, "Finish your current downloads before installing the update.", "Arkadia Downloader");
                return;
            }
            Version next = readyUpdate.Release.Version;
            if (!manual && !AppUpdates.ShouldNotify(next, promptedUpdateVersion, busy,
                window.IsVisible && window.IsActive && window.WindowState != WindowState.Minimized)) return;
            promptingUpdate = true;
            promptedUpdateVersion = next;
            try
            {
                if (!AppUpdates.VerifyFile(readyUpdate.Release, readyUpdate.Path))
                    throw new InvalidDataException("The downloaded update no longer matches its published SHA-256.");
                var notice = new AppUpdateNotice(window, Assembly.GetExecutingAssembly().GetName().Version, next);
                if (notice.Show())
                {
                    // Explicit Install now consent. Recheck the exact bytes
                    // immediately before opening the standard MSI.
                    if (!AppUpdates.VerifyFile(readyUpdate.Release, readyUpdate.Path))
                        throw new InvalidDataException("The downloaded update changed.");
                    Process.Start(new ProcessStartInfo { FileName = readyUpdate.Path, UseShellExecute = true });
                    window.Close();
                }
                else AppendLog("App update deferred: v" + next.ToString(3) + ".");
            }
            catch (Exception ex)
            {
                readyUpdate = null;
                promptedUpdateVersion = null;
                appUpdateLabel.Text = "Retry updates";
                ShowError("Could not open the Arkadia update: " + ex.Message);
            }
            finally { promptingUpdate = false; }
        }

        private T Find<T>(string name) where T : class
        {
            T item = window.FindName(name) as T;
            if (item == null) throw new InvalidOperationException("Missing UI element: " + name);
            return item;
        }

        private string LoadFolder()
        {
            try
            {
                if (File.Exists(settingsPath))
                {
                    string path = File.ReadAllText(settingsPath).Trim();
                    if (Path.IsPathRooted(path)) return Path.GetFullPath(path);
                }
            }
            catch { }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Arkadia Downloader");
        }

        private void SaveFolder(string path)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(settingsPath));
                File.WriteAllText(settingsPath, path, Encoding.UTF8);
            }
            catch (Exception ex) { AppendLog("Could not save download folder preference: " + ex.Message); }
        }

        private void ShowError(string message)
        {
            statusText.Text = message;
            AppendLog(message);
            MessageBox.Show(window, message, "Arkadia Downloader", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        private void PasteLinks()
        {
            try
            {
                if (!Clipboard.ContainsText()) { statusText.Text = "Clipboard has no text."; return; }
                string text = Clipboard.GetText().Trim();
                if (text.Length == 0) return;
                urlInput.Text = String.IsNullOrWhiteSpace(urlInput.Text) ? text : urlInput.Text.TrimEnd() + Environment.NewLine + text;
                urlInput.CaretIndex = urlInput.Text.Length;
                urlInput.Focus();
            }
            catch (Exception ex) { ShowError("Could not read clipboard: " + ex.Message); }
        }

        private void ChooseFolder()
        {
            using (Forms.FolderBrowserDialog dialog = new Forms.FolderBrowserDialog())
            {
                dialog.Description = "Choose where Arkadia Downloader saves videos";
                dialog.ShowNewFolderButton = true;
                if (Directory.Exists(folderInput.Text)) dialog.SelectedPath = folderInput.Text;
                if (dialog.ShowDialog() != Forms.DialogResult.OK) return;
                folderInput.Text = dialog.SelectedPath;
                SaveFolder(dialog.SelectedPath);
                statusText.Text = "Download folder changed.";
            }
        }

        private void OpenDownloadFolder()
        {
            try
            {
                Directory.CreateDirectory(folderInput.Text);
                Process.Start(new ProcessStartInfo { FileName = folderInput.Text, UseShellExecute = true });
            }
            catch (Exception ex) { ShowError("Could not open the folder: " + ex.Message); }
        }

        private void OpenSelectedVideo()
        {
            DownloadJob job = jobList.SelectedItem as DownloadJob;
            if (job == null || job.State != "Complete") return;
            try
            {
                if (!File.Exists(job.FilePath)) { ShowError("The downloaded file has been moved or deleted."); return; }
                // Only open known video file types, never an arbitrary executable supplied by output.
                string ext = Path.GetExtension(job.FilePath).ToLowerInvariant();
                if (ext != ".mp4" && ext != ".webm" && ext != ".mov" && ext != ".mkv" && ext != ".m4v")
                { ShowError("Open this file manually from the download folder."); return; }
                Process.Start(new ProcessStartInfo { FileName = job.FilePath, UseShellExecute = true });
            }
            catch (Exception ex) { ShowError("Could not open video: " + ex.Message); }
        }

        private void UpdateSelection()
        {
            DownloadJob job = jobList.SelectedItem as DownloadJob;
            openVideo.IsEnabled = job != null && job.State == "Complete";
        }

        private void AppendLog(string line)
        {
            // Keep a bounded in-memory log rather than storing URLs on disk.
            if (log.Length > 150000) log.Remove(0, log.Length - 100000);
            log.AppendLine(DateTime.Now.ToString("HH:mm:ss") + "  " + line);
        }

        private void CopyLog()
        {
            try
            {
                if (log.Length == 0) { statusText.Text = "No activity logged yet."; return; }
                Clipboard.SetText(log.ToString());
                statusText.Text = "Diagnostic log copied.";
            }
            catch (Exception ex) { ShowError("Could not copy log: " + ex.Message); }
        }

        private void UpdateEngineUI()
        {
            bool installed = File.Exists(enginePath);
            engineStatus.Text = installed ? "yt-dlp engine ready" : "yt-dlp engine not installed";
            updateEngine.Content = installed ? "Update yt-dlp" : "Install engine";
        }

        private void SetBusy(bool value, bool canCancel)
        {
            busy = value;
            download.IsEnabled = updateEngine.IsEnabled = paste.IsEnabled = clearInput.IsEnabled = browse.IsEnabled = !value;
            urlInput.IsReadOnly = value;
            cancel.IsEnabled = value && canCancel;
            if (!value) { cancellation = null; QueueUpdatePrompt(); }
        }

        private async Task EnsureEngine(bool force)
        {
            if (!force && File.Exists(enginePath)) return;
            statusText.Text = "Preparing download engine…";
            engineStatus.Text = "Installing yt-dlp…";
            Progress<string> reporter = new Progress<string>(message => { statusText.Text = message; });
            await Engine.InstallAsync(enginePath, reporter);
            UpdateEngineUI();
            AppendLog("yt-dlp executable downloaded and SHA-256 verified.");
        }

        private async Task UpdateEngineClicked()
        {
            if (busy) return;
            SetBusy(true, false);
            try
            {
                await EnsureEngine(true);
                statusText.Text = "Engine ready — official release verified.";
            }
            catch (Exception ex) { ShowError("Could not update yt-dlp. " + ex.Message); }
            finally { UpdateEngineUI(); SetBusy(false, false); }
        }

        private async Task StartDownloads()
        {
            if (busy) return;
            List<int> invalid;
            List<string> urls = VideoLinks.Parse(urlInput.Text, out invalid);
            if (invalid.Count > 0)
            {
                ShowError("Invalid video link on line(s) " + String.Join(", ", invalid) +
                    ". Paste an individual HTTPS video link from TikTok, YouTube, X / Twitter or Threads, one per line.");
                return;
            }
            if (urls.Count == 0) { statusText.Text = "Paste at least one TikTok, YouTube, X or Threads video link."; urlInput.Focus(); return; }

            string folder;
            try { folder = Path.GetFullPath(folderInput.Text); Directory.CreateDirectory(folder); SaveFolder(folder); }
            catch (Exception ex) { ShowError("Cannot use the download folder: " + ex.Message); return; }

            SetBusy(true, false);
            try { await EnsureEngine(false); }
            catch (Exception ex)
            {
                ShowError("Could not install yt-dlp. " + ex.Message);
                UpdateEngineUI();
                SetBusy(false, false);
                return;
            }

            Jobs.Clear();
            foreach (string url in urls) Jobs.Add(new DownloadJob(url));
            emptyState.Visibility = Visibility.Collapsed;
            jobList.SelectedIndex = 0;
            overall.Value = 0;
            UpdateQueueSummary();
            CancellationTokenSource source = new CancellationTokenSource();
            cancellation = source;
            SetBusy(true, true);
            AppendLog("Starting " + Jobs.Count + " video(s) in " + folder);

            string ffmpegSetupError = null, denoSetupError = null;
            Dictionary<string, string> completedThreads = new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                foreach (DownloadJob job in Jobs)
                {
                    if (source.IsCancellationRequested) { job.SetState("Cancelled", "Not started"); continue; }
                    job.SetState("Downloading", "Retrieving video information…");
                    statusText.Text = "Downloading " + (Jobs.IndexOf(job) + 1) + " of " + Jobs.Count;
                    jobList.SelectedItem = job; jobList.ScrollIntoView(job);
                    AppendLog(job.Url);
                    // Progress is marshalled to the UI thread. Ignore late callback messages after a terminal state.
                    string conversionStage = "Preparing compatible MP4";
                    Progress<string> reporter = new Progress<string>(line =>
                    {
                        double percent; string detail;
                        if (Engine.TryProgress(line, out percent, out detail))
                        {
                            if (job.State == "Downloading")
                            {
                                job.Percent = Math.Max(job.Percent, percent * 0.85); job.Detail = detail; UpdateQueueSummary();
                            }
                        }
                        else if (line.StartsWith(Engine.ResolvePrefix, StringComparison.Ordinal))
                        {
                            if (job.State == "Downloading")
                            {
                                job.Detail = line.Substring(Engine.ResolvePrefix.Length);
                                UpdateQueueSummary();
                            }
                            AppendLog(line);
                        }
                        else if (line.StartsWith(Engine.PostPrefix, StringComparison.Ordinal))
                        {
                            if (job.State == "Downloading")
                            {
                                job.Detail = line.Substring(Engine.PostPrefix.Length);
                                conversionStage = job.Detail.TrimEnd('…');
                                // An NVENC retry begins from the original source, so reset conversion progress.
                                job.Percent = job.Detail.StartsWith("NVIDIA NVENC failed", StringComparison.Ordinal) ?
                                    85 : Math.Max(job.Percent, 85);
                                UpdateQueueSummary();
                            }
                            AppendLog(line);
                        }
                        else if (line.StartsWith(Engine.ConvertPrefix, StringComparison.Ordinal))
                        {
                            double mp4Percent;
                            if (job.State == "Downloading" && Double.TryParse(line.Substring(Engine.ConvertPrefix.Length),
                                System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out mp4Percent))
                            {
                                job.Percent = Math.Max(job.Percent, Math.Min(99, 85 + mp4Percent * 0.14));
                                job.Detail = conversionStage + "… " + mp4Percent.ToString("0") + "%";
                                UpdateQueueSummary();
                            }
                        }
                        else AppendLog(line);
                    });

                    try
                    {
                        string tools = Path.GetDirectoryName(enginePath);
                        bool youtube = VideoLinks.Platform(job.Url) == "YouTube";
                        Progress<string> setup = new Progress<string>(message => {
                            if (job.State == "Downloading") { job.Detail = message; statusText.Text = message; }
                            if (!message.StartsWith("Downloading ", StringComparison.Ordinal)) AppendLog(message);
                        });
                        if (ffmpegSetupError != null) throw new InvalidOperationException(ffmpegSetupError);
                        if (!Engine.HasFFmpeg(tools))
                        {
                            try
                            {
                                await Engine.EnsureFFmpegAsync(tools, setup, source.Token);
                                AppendLog("FFmpeg / FFprobe installed and publisher SHA-256 verified.");
                            }
                            catch (OperationCanceledException) { throw; }
                            catch (Exception ex) { ffmpegSetupError = "FFmpeg could not be installed: " + ex.Message; throw new InvalidOperationException(ffmpegSetupError, ex); }
                        }
                        if (youtube)
                        {
                            if (denoSetupError != null) throw new InvalidOperationException(denoSetupError);
                            if (!Engine.HasDeno(tools))
                            {
                                try
                                {
                                    await Engine.EnsureDenoAsync(tools, setup, source.Token);
                                    AppendLog("Deno installed and publisher SHA-256 verified.");
                                }
                                catch (OperationCanceledException) { throw; }
                                catch (Exception ex) { denoSetupError = "Deno could not be installed: " + ex.Message; throw new InvalidOperationException(denoSetupError, ex); }
                            }
                        }
                        source.Token.ThrowIfCancellationRequested();
                        statusText.Text = "Downloading " + (Jobs.IndexOf(job) + 1) + " of " + Jobs.Count;
                        DownloadResult result = await Engine.DownloadCompatibleAsync(enginePath, job.Url, folder, reporter, source.Token, completedThreads);
                        if (result.Success)
                        {
                            job.FilePath = result.FilePath;
                            job.DisplayName = VideoLinks.Platform(job.Url) + "  |  " + Path.GetFileName(result.FilePath);
                            job.Percent = 100;
                            job.SetState("Complete", result.AlreadySaved ? "Already saved in this batch" : "Saved to " + folder);
                            AppendLog((result.AlreadySaved ? "Already saved in this batch: " : "Saved: ") + result.FilePath);
                        }
                        else { job.SetState("Failed", result.Error ?? "Unknown download error"); AppendLog("Failed: " + (result.Error ?? "Unknown download error")); }
                    }
                    catch (OperationCanceledException) { job.SetState("Cancelled", "Download cancelled"); }
                    catch (Exception ex) { job.SetState("Failed", ex.Message); AppendLog(ex.ToString()); }
                    UpdateQueueSummary(); UpdateSelection();
                }
                statusText.Text = source.IsCancellationRequested ? "Queue cancelled." : "Queue finished.";
            }
            finally
            {
                cancellation = null; source.Dispose(); SetBusy(false, false);
                UpdateQueueSummary(); UpdateSelection();
            }
        }

        private void UpdateQueueSummary()
        {
            int complete = 0, failed = 0, cancelled = 0;
            double progress = 0;
            foreach (DownloadJob job in Jobs)
            {
                if (job.State == "Complete") complete++;
                else if (job.State == "Failed") failed++;
                else if (job.State == "Cancelled") cancelled++;
                progress += job.Percent;
            }
            queueSummary.Text = Jobs.Count == 0 ? "No videos queued" :
                complete + "/" + Jobs.Count + " saved" + (failed > 0 ? "  •  " + failed + " failed" : "") +
                (cancelled > 0 ? "  •  " + cancelled + " cancelled" : "");
            overall.Value = Jobs.Count == 0 ? 0 : progress / Jobs.Count;
        }

        private void RequestCancellation()
        {
            if (cancellation == null || cancellation.IsCancellationRequested) return;
            cancel.IsEnabled = false; statusText.Text = "Cancelling queue…";
            cancellation.Cancel();
        }

        private void OnClosing(object sender, CancelEventArgs e)
        {
            if (!busy) return;
            e.Cancel = true;
            if (cancellation == null)
            {
                MessageBox.Show(window, "Please let the engine installation finish before closing.", "Arkadia Downloader");
                return;
            }
            RequestCancellation();
            statusText.Text = "Cancelling queue… close again when finished.";
        }
    }
}
