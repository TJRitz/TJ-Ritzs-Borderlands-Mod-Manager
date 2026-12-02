using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Data;
using TJModManager.Core;
using TJModManager.Core.State;
using TJModManager.Core.Versioning;

namespace TJModManager.App.ViewModels;

/// <summary>One installed-mod row.</summary>
public sealed class InstalledModViewModel : ViewModelBase
{
    private bool _enabled;
    private bool _hasUpdate;
    private string _latestVersion = string.Empty;

    public InstalledModViewModel(InstalledMod record, InstalledViewModel parent)
    {
        Record = record;
        Parent = parent;
        _enabled = record.Enabled;
        ToggleCommand = new RelayCommand(() => Parent.ToggleEnabled(this));
        UpdateCommand = new AsyncRelayCommand(() => Parent.UpdateAsync(this), () => HasUpdate);
        UninstallCommand = new RelayCommand(() => Parent.Uninstall(this));
        OpenFolderCommand = new RelayCommand(() => Parent.OpenFolder(this));
    }

    public InstalledMod Record { get; private set; }
    public InstalledViewModel Parent { get; }
    public string Name => Record.Name;
    public string VersionText => string.IsNullOrWhiteSpace(Record.VersionText) ? "version unknown" : $"v{Record.VersionText}";
    public string Category => Parent.CategoryFor(Record.ModId);

    public bool Enabled
    {
        get => _enabled;
        set { if (Set(ref _enabled, value)) OnPropertyChanged(nameof(StateText)); }
    }

    public bool HasUpdate
    {
        get => _hasUpdate;
        set
        {
            if (Set(ref _hasUpdate, value))
            {
                OnPropertyChanged(nameof(StateText));
                UpdateCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string LatestVersion
    {
        get => _latestVersion;
        set => Set(ref _latestVersion, value);
    }

    public string StateText => HasUpdate
        ? $"Update available: v{Record.VersionText} → v{LatestVersion}"
        : Enabled ? "Enabled" : "Disabled";

    public RelayCommand ToggleCommand { get; }
    public AsyncRelayCommand UpdateCommand { get; }
    public RelayCommand UninstallCommand { get; }
    public RelayCommand OpenFolderCommand { get; }

    public void RefreshFrom(InstalledMod record)
    {
        Record = record;
        Enabled = record.Enabled;
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(VersionText));
        OnPropertyChanged(nameof(StateText));
    }
}

/// <summary>The Installed list: enable/disable, update, uninstall, grouped by category.</summary>
public sealed class InstalledViewModel : ViewModelBase
{
    private readonly ModManagerService _service;
    private readonly ShellViewModel _shell;
    private string _searchText = string.Empty;

    public InstalledViewModel(ModManagerService service, ShellViewModel shell)
    {
        _service = service;
        _shell = shell;
        ModsView = CollectionViewSource.GetDefaultView(Mods);
        ModsView.Filter = item => item is InstalledModViewModel m &&
            (string.IsNullOrWhiteSpace(_searchText) ||
             m.Name.Contains(_searchText, StringComparison.OrdinalIgnoreCase));
        ModsView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(InstalledModViewModel.Category)));
        ModsView.SortDescriptions.Add(new SortDescription(nameof(InstalledModViewModel.Name), ListSortDirection.Ascending));

        CheckUpdatesCommand = new AsyncRelayCommand(CheckForUpdatesAsync);
        UpdateAllCommand = new AsyncRelayCommand(UpdateAllAsync, () => UpdateCount > 0);
        BrowseCatalogCommand = new RelayCommand(() => _shell.ShowSection("Catalog"));
    }

    public ObservableCollection<InstalledModViewModel> Mods { get; } = new();
    public ICollectionView ModsView { get; }

    public string SearchText
    {
        get => _searchText;
        set { if (Set(ref _searchText, value)) ModsView.Refresh(); }
    }

    public int UpdateCount => Mods.Count(m => m.HasUpdate);
    public string UpdateAllText => $"Update All ({UpdateCount})";
    public bool IsEmpty => Mods.Count == 0;

    public AsyncRelayCommand CheckUpdatesCommand { get; }
    public AsyncRelayCommand UpdateAllCommand { get; }
    public RelayCommand BrowseCatalogCommand { get; }

    public string CategoryFor(string modId)
        => _service.Catalog?.ById(modId)?.Category ?? "Other";

    public void Refresh()
    {
        Mods.Clear();
        var game = _shell.SelectedGame;
        var updates = _service.FindUpdates(game.Id).ToDictionary(u => u.Installed.ModId, StringComparer.OrdinalIgnoreCase);
        foreach (var record in _service.State.InstalledFor(game.Id).Values.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
        {
            var vm = new InstalledModViewModel(record, this);
            if (updates.TryGetValue(record.ModId, out var update))
            {
                vm.HasUpdate = true;
                vm.LatestVersion = update.LatestVersion;
            }
            Mods.Add(vm);
        }
        ModsView.Refresh();
        OnPropertyChanged(nameof(UpdateCount));
        OnPropertyChanged(nameof(UpdateAllText));
        OnPropertyChanged(nameof(IsEmpty));
        UpdateAllCommand.RaiseCanExecuteChanged();
    }

    public void ToggleEnabled(InstalledModViewModel mod)
    {
        var (success, message) = _service.SetModEnabled(_shell.SelectedGame.Id, mod.Record.ModId, !mod.Enabled);
        _shell.StatusMessage = message;
        if (success)
        {
            var updated = _service.State.InstalledFor(_shell.SelectedGame.Id)[mod.Record.ModId];
            mod.RefreshFrom(updated);
        }
    }

    public async Task UpdateAsync(InstalledModViewModel mod)
    {
        var entry = _service.Catalog?.ById(mod.Record.ModId);
        if (entry is null)
        {
            _shell.StatusMessage = $"{mod.Name} isn't in the catalog anymore, so there's nothing to update from.";
            return;
        }
        _shell.IsBusy = true;
        try
        {
            var outcome = await _service.InstallModAsync(_shell.SelectedGame.Id, entry, _shell.ProgressReporter);
            _shell.StatusMessage = string.Join(" ", outcome.Messages);
            Refresh();
            _shell.Catalog.RefreshForGame();
        }
        finally
        {
            _shell.IsBusy = false;
            _shell.ProgressFraction = null;
        }
    }

    public void Uninstall(InstalledModViewModel mod)
    {
        var dependents = _service.DependentsOf(_shell.SelectedGame.Id, mod.Record.ModId);
        var body = $"{mod.Name} will be removed from {_shell.SelectedGame.DisplayName}. " +
                  "Its files move to your backups folder instead of being deleted, so you can restore them by hand if you change your mind.";
        if (dependents.Count > 0)
            body += $" Heads up: {string.Join(", ", dependents)} depend(s) on this mod and may stop working without it.";
        var confirm = Views.ConfirmDialog.Show(
            title: $"Uninstall {mod.Name}?",
            body: body,
            confirmText: "Uninstall");
        if (!confirm) return;

        var (success, message) = _service.UninstallMod(_shell.SelectedGame.Id, mod.Record.ModId);
        _shell.StatusMessage = message;
        if (success)
        {
            Refresh();
            _shell.Catalog.RefreshForGame();
        }
    }

    public void OpenFolder(InstalledModViewModel mod)
    {
        var detected = _shell.SelectedGameDetected;
        if (detected?.Found != true) return;
        var folder = _shell.SelectedGame.SdkModsPath(detected.InstallRoot!);
        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _shell.StatusMessage = $"Couldn't open the mods folder: {ex.Message}";
        }
    }

    private async Task CheckForUpdatesAsync()
    {
        _shell.IsBusy = true;
        try
        {
            _shell.StatusMessage = "Checking for mod updates…";
            await _service.RefreshCatalogAsync(forceRefresh: true);
            Refresh();
            _shell.Catalog.RefreshForGame();
            _shell.StatusMessage = UpdateCount == 0
                ? $"Everything for {_shell.SelectedGame.DisplayName} is up to date."
                : $"{UpdateCount} update(s) available for {_shell.SelectedGame.DisplayName}.";
        }
        finally
        {
            _shell.IsBusy = false;
            _shell.ProgressFraction = null;
        }
    }

    private async Task UpdateAllAsync()
    {
        _shell.IsBusy = true;
        try
        {
            var outcome = await _service.UpdateAllAsync(_shell.SelectedGame.Id, _shell.ProgressReporter);
            _shell.StatusMessage = string.Join(" ", outcome.Messages);
            Refresh();
            _shell.Catalog.RefreshForGame();
        }
        finally
        {
            _shell.IsBusy = false;
            _shell.ProgressFraction = null;
            _shell.ProgressStage = string.Empty;
        }
    }
}
