using System.Diagnostics;
using System.Reflection;
using TJModManager.App.Services;
using TJModManager.Core;
using TJModManager.Core.GitHub;
using TJModManager.Core.Net;
using TJModManager.Core.Versioning;

namespace TJModManager.App.ViewModels;

/// <summary>
/// Updates tab: app self-update (in-place single-file replace with a link
/// fallback), release notes, donations, and the error log viewer.
/// </summary>
public sealed class UpdatesViewModel : ViewModelBase
{
    private const string Owner = "TJRitz";
    private const string Repo = "TJ-Ritzs-Borderlands-Mod-Manager";
    private const string ReleasesUrl = "https://github.com/TJRitz/TJ-Ritzs-Borderlands-Mod-Manager/releases";
    private const string DonateUrl = "https://www.paypal.me/TerryRitzXO";

    private readonly ModManagerService _service;
    private readonly ShellViewModel _shell;
    private readonly Downloader _downloader = new();

    private string _updateStatus = "Not checked yet.";
    private string _releaseNotes = string.Empty;
    private bool _updateAvailable;
    private GitHubRelease? _latestRelease;

    public UpdatesViewModel(ModManagerService service, ShellViewModel shell)
    {
        _service = service;
        _shell = shell;
        CheckNowCommand = new AsyncRelayCommand(() => CheckForAppUpdateAsync(silent: false));
        InstallUpdateCommand = new AsyncRelayCommand(InstallUpdateAsync, () => UpdateAvailable);
        OpenReleasesCommand = new RelayCommand(() => OpenUrl(ReleasesUrl));
        DonateCommand = new RelayCommand(() => OpenUrl(DonateUrl));
        CopyLogCommand = new RelayCommand(CopyLog);
        OpenLogFolderCommand = new RelayCommand(OpenLogFolder);
        RefreshLogCommand = new RelayCommand(RefreshLog);
    }

    public AsyncRelayCommand CheckNowCommand { get; }
    public AsyncRelayCommand InstallUpdateCommand { get; }
    public RelayCommand OpenReleasesCommand { get; }
    public RelayCommand DonateCommand { get; }
    public RelayCommand CopyLogCommand { get; }
    public RelayCommand OpenLogFolderCommand { get; }
    public RelayCommand RefreshLogCommand { get; }

    public string CurrentVersion
    {
        get
        {
            var version = Assembly.GetExecutingAssembly().GetName().Version;
            return version is null ? "0.1.0" : $"{version.Major}.{version.Minor}.{version.Build}";
        }
    }

    public string UpdateStatus
    {
        get => _updateStatus;
        private set => Set(ref _updateStatus, value);
    }

    public string ReleaseNotes
    {
        get => _releaseNotes;
        private set => Set(ref _releaseNotes, value);
    }

    public bool UpdateAvailable
    {
        get => _updateAvailable;
        private set { if (Set(ref _updateAvailable, value)) InstallUpdateCommand.RaiseCanExecuteChanged(); }
    }

    public string LogText => string.Join("\n", ErrorLog.Entries);
    public string LogFilePath => ErrorLog.LogFilePath;

    public async Task CheckForAppUpdateAsync(bool silent)
    {
        try
        {
            var github = new GitHubReleasesClient(_downloader);
            var release = await github.GetLatestReleaseAsync(Owner, Repo);
            if (release is null)
            {
                UpdateStatus = "No releases published yet — you're on the newest build there is.";
                return;
            }
            _latestRelease = release;
            var latest = release.TagName.TrimStart('v', 'V');
            ReleaseNotes = release.Body ?? string.Empty;
            UpdateAvailable = ModVersion.Parse(latest) > ModVersion.Parse(CurrentVersion);
            UpdateStatus = UpdateAvailable
                ? $"Version {latest} is available (you have {CurrentVersion})."
                : $"You're up to date ({CurrentVersion}).";
            if (UpdateAvailable && silent)
                _shell.StatusMessage = $"TJ's Borderlands Mod Manager {latest} is available — see the Updates tab.";
        }
        catch (Exception ex)
        {
            ErrorLog.Log("App update check failed", ex);
            UpdateStatus = $"Couldn't check for updates: {ex.Message} You can always check the releases page by hand.";
        }
    }

    private async Task InstallUpdateAsync()
    {
        var release = _latestRelease;
        if (release is null) return;
        var asset = release.Assets.FirstOrDefault(a =>
            a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
        if (asset is null)
        {
            UpdateStatus = "The latest release has no downloadable exe. Grab it from the releases page instead.";
            return;
        }

        _shell.IsBusy = true;
        try
        {
            var currentExe = Environment.ProcessPath
                ?? throw new InvalidOperationException("Couldn't locate the running exe.");
            var newExe = currentExe + ".new";
            UpdateStatus = $"Downloading {asset.Name}…";
            await _downloader.DownloadAsync(asset.DownloadUrl, newExe,
                new Progress<double>(f => _shell.ProgressReporter.Report(
                    new OperationProgress($"Downloading update… {f:P0}", f))));

            // Single-file replace: rename the running exe aside (allowed on
            // Windows), move the new one in, relaunch, exit. The .old file
            // is cleaned up on next start.
            var oldExe = currentExe + ".old";
            if (File.Exists(oldExe)) File.Delete(oldExe);
            File.Move(currentExe, oldExe);
            File.Move(newExe, currentExe);
            UpdateStatus = "Update installed. Restarting…";
            Process.Start(new ProcessStartInfo(currentExe) { UseShellExecute = true });
            System.Windows.Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            ErrorLog.Log("App self-update failed", ex);
            UpdateStatus = $"The update didn't go through: {ex.Message} Download it from the releases page instead — nothing was changed.";
        }
        finally
        {
            _shell.IsBusy = false;
            _shell.ProgressFraction = null;
            _shell.ProgressStage = string.Empty;
        }
    }

    private void CopyLog()
    {
        try
        {
            System.Windows.Clipboard.SetText(LogText.Length > 0 ? LogText : "(error log is empty)");
            _shell.StatusMessage = "Error log copied to the clipboard.";
        }
        catch (Exception ex)
        {
            _shell.StatusMessage = $"Couldn't copy the log: {ex.Message}";
        }
    }

    private void OpenLogFolder()
    {
        try
        {
            var folder = Path.GetDirectoryName(ErrorLog.LogFilePath);
            if (folder is not null)
            {
                Directory.CreateDirectory(folder);
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            _shell.StatusMessage = $"Couldn't open the log folder: {ex.Message}";
        }
    }

    private void RefreshLog()
    {
        OnPropertyChanged(nameof(LogText));
        OnPropertyChanged(nameof(LogFilePath));
    }

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { /* browser launch failure: nothing sensible to do */ }
    }
}
