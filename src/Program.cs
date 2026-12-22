using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using Forms = System.Windows.Forms;

[assembly: AssemblyTitle("Arkadia Downloader")]
[assembly: AssemblyDescription("TikTok video downloader for Windows")]
[assembly: AssemblyProduct("Arkadia Downloader")]
[assembly: AssemblyCompany("Arkadia")]
[assembly: AssemblyVersion("0.1.0.0")]
[assembly: AssemblyFileVersion("0.1.0.0")]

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
                Controller controller = new Controller(window);
                if (args.Length > 0 && args[0] == "--smoke-test")
                {
                    // Materialize and lay out the WPF visual tree without networking.
                    window.Measure(new Size(1000, 750));
                    window.Arrange(new Rect(0, 0, 1000, 750));
                    window.UpdateLayout();
                    GC.KeepAlive(controller);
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
            DisplayName = url;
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
        private CancellationTokenSource cancellation;
        public ObservableCollection<DownloadJob> Jobs { get; private set; }

        public Controller(Window root)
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
            updateEngine.Content = installed ? "Update engine" : "Install engine";
        }

        private void SetBusy(bool value, bool canCancel)
        {
            busy = value;
            download.IsEnabled = updateEngine.IsEnabled = paste.IsEnabled = clearInput.IsEnabled = browse.IsEnabled = !value;
            urlInput.IsReadOnly = value;
            cancel.IsEnabled = value && canCancel;
            if (!value) cancellation = null;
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
                ShowError("Invalid TikTok video link on line(s) " + String.Join(", ", invalid) +
                    ". Paste a full HTTPS video link or a vm.tiktok.com / vt.tiktok.com share link, one per line.");
                return;
            }
            if (urls.Count == 0) { statusText.Text = "Paste at least one TikTok video link."; urlInput.Focus(); return; }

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
                    Progress<string> reporter = new Progress<string>(line =>
                    {
                        double percent; string detail;
                        if (Engine.TryProgress(line, out percent, out detail))
                        {
                            if (job.State == "Downloading")
                            {
                                job.Percent = percent; job.Detail = detail; UpdateQueueSummary();
                            }
                        }
                        else AppendLog(line);
                    });

                    try
                    {
                        DownloadResult result = await Engine.DownloadAsync(enginePath, job.Url, folder, reporter, source.Token);
                        if (result.Success)
                        {
                            job.FilePath = result.FilePath;
                            job.DisplayName = Path.GetFileName(result.FilePath);
                            job.Percent = 100;
                            job.SetState("Complete", "Saved to " + folder);
                            AppendLog("Saved: " + result.FilePath);
                        }
                        else job.SetState("Failed", result.Error ?? "Unknown download error");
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
