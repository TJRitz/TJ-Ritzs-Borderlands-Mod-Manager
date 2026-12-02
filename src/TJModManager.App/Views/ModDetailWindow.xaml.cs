using System.Diagnostics;
using System.Windows;
using TJModManager.App.ViewModels;
using TJModManager.Core;
using TJModManager.Core.Catalog;
using TJModManager.Core.Games;
using TJModManager.Core.Versioning;

namespace TJModManager.App.Views;

/// <summary>Mod detail dialog: metadata, dependencies, install/update, links.</summary>
public partial class ModDetailWindow : Window
{
    public sealed record DependencyLine(string Name, string Status);

    private sealed class DetailViewModel : ViewModelBase
    {
        private readonly ModEntry _entry;
        private readonly ModManagerService _service;
        private readonly ShellViewModel _shell;
        private readonly ModDetailWindow _window;

        public DetailViewModel(ModEntry entry, ModManagerService service, ShellViewModel shell, ModDetailWindow window)
        {
            _entry = entry;
            _service = service;
            _shell = shell;
            _window = window;
            InstallCommand = new AsyncRelayCommand(InstallAsync, () => CanInstall);
            OpenPageCommand = new RelayCommand(() => OpenUrl(_entry.PageUrl));
            OpenChangelogCommand = new RelayCommand(() => OpenUrl(_entry.ChangelogUrl));
        }

        public AsyncRelayCommand InstallCommand { get; }
        public RelayCommand OpenPageCommand { get; }
        public RelayCommand OpenChangelogCommand { get; }

        public string Name => _entry.Name;
        public string Description => string.IsNullOrWhiteSpace(_entry.Description)
            ? "The author didn't write a description for this mod."
            : _entry.Description;
        public string MetaLine => string.Join(" · ",
            new[] { _entry.Author, $"v{_entry.VersionText}", _entry.IsLibrary ? "Library" : null, _entry.Reviewed ? "Reviewed" : null }
                .Where(s => !string.IsNullOrWhiteSpace(s)));
        public string VersionText => _entry.VersionText;
        public string GamesText => string.Join(", ", _entry.SupportedGames.Select(g =>
            GameCatalog.All.First(x => x.Id == g).DisplayName));
        public string CoopSupport => _entry.CoopSupport;
        public string License => _entry.License;
        public string Category => _entry.Category;
        public bool UsesNative => _entry.UsesNativeModules;
        public bool HasChangelog => !string.IsNullOrWhiteSpace(_entry.ChangelogUrl);

        private Core.State.InstalledMod? Installed
            => _service.State.InstalledFor(_shell.SelectedGame.Id).TryGetValue(_entry.Id, out var m) ? m : null;

        public string StatusText
        {
            get
            {
                var installed = Installed;
                if (installed is null)
                    return _entry.ManualDownload
                        ? "Not installed. This one needs a manual download (see below)."
                        : "Not installed.";
                var update = ModVersion.Parse(_entry.VersionText) > ModVersion.Parse(installed.VersionText);
                return update
                    ? $"Installed v{installed.VersionText} — update to v{_entry.VersionText} available."
                    : $"Installed v{installed.VersionText} (current).";
            }
        }

        public bool CanInstall
        {
            get
            {
                if (_shell.SelectedGameDetected?.Found != true) return false;
                var installed = Installed;
                if (installed is null) return true;
                return ModVersion.Parse(_entry.VersionText) > ModVersion.Parse(installed.VersionText);
            }
        }

        public string ActionText => _entry.ManualDownload
            ? "Open download page"
            : Installed is null ? "Install" : CanInstall ? "Update" : "Installed";

        public string ActionNote => _entry.ManualDownload
            ? "This mod's download isn't a direct file, so it installs by hand: download it, drop it into the game's sdk_mods folder, then hit Refresh on the Installed tab."
            : _shell.SelectedGameDetected?.Found != true
                ? $"{_shell.SelectedGame.DisplayName} wasn't found, so there's nowhere to install yet. See Games & SDK."
                : _shell.SelectedGameDetected?.SdkPresent != true
                    ? "The SDK isn't installed for this game yet — mods need it to load. Install it from Games & SDK."
                    : string.Empty;

        public bool HasDependencies => _entry.DependencyIds.Count > 0;

        public IReadOnlyList<DependencyLine> Dependencies
        {
            get
            {
                var installed = _service.State.InstalledFor(_shell.SelectedGame.Id);
                var lines = new List<DependencyLine>();
                foreach (var depId in _entry.DependencyIds)
                {
                    var dep = _service.Catalog?.ById(depId);
                    if (dep is null)
                    {
                        lines.Add(new DependencyLine(depId, "not in catalog"));
                        continue;
                    }
                    lines.Add(new DependencyLine(dep.Name,
                        installed.TryGetValue(depId, out var m)
                            ? $"installed v{m.VersionText}"
                            : $"will install v{dep.VersionText}"));
                }
                return lines;
            }
        }

        private async Task InstallAsync()
        {
            if (_entry.ManualDownload)
            {
                OpenUrl(string.IsNullOrWhiteSpace(_entry.DownloadUrl) ? _entry.PageUrl : _entry.DownloadUrl);
                return;
            }
            _shell.IsBusy = true;
            try
            {
                var outcome = await _service.InstallModAsync(_shell.SelectedGame.Id, _entry, _shell.ProgressReporter);
                _shell.StatusMessage = string.Join(" ", outcome.Messages.Concat(outcome.Warnings));
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(ActionText));
                OnPropertyChanged(nameof(Dependencies));
                InstallCommand.RaiseCanExecuteChanged();
                if (outcome.Success)
                    _window.Close();
            }
            finally
            {
                _shell.IsBusy = false;
                _shell.ProgressFraction = null;
                _shell.ProgressStage = string.Empty;
            }
        }

        private static void OpenUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return;
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch { /* browser launch failure: nothing sensible to do */ }
        }
    }

    public ModDetailWindow(ModEntry entry, ModManagerService service, ShellViewModel shell)
    {
        InitializeComponent();
        DataContext = new DetailViewModel(entry, service, shell, this);
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
