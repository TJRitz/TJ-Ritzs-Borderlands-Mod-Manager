using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using TJModManager.Core;
using TJModManager.Core.Catalog;
using TJModManager.Core.Versioning;

namespace TJModManager.App.ViewModels;

/// <summary>Install state of a catalog mod for the selected game.</summary>
public enum CatalogModState
{
    NotInstalled,
    Installed,
    UpdateAvailable,
}

/// <summary>One catalog card.</summary>
public sealed class CatalogModViewModel : ViewModelBase
{
    private CatalogModState _state;
    private string _installedVersion = string.Empty;

    public CatalogModViewModel(ModEntry entry, CatalogViewModel parent)
    {
        Entry = entry;
        Parent = parent;
        InstallCommand = new AsyncRelayCommand(() => Parent.InstallAsync(this),
            () => State != CatalogModState.Installed);
        DetailsCommand = new RelayCommand(() => Parent.ShowDetails(this));
    }

    public ModEntry Entry { get; }
    public CatalogViewModel Parent { get; }
    public string Name => Entry.Name;
    public string Category => Entry.Category;
    public string Description => Entry.Description;
    public string MetaLine => string.Join(" · ",
        new[] { Entry.Author, $"v{Entry.VersionText}", Entry.CoopSupport }
            .Where(s => !string.IsNullOrWhiteSpace(s)));

    public CatalogModState State
    {
        get => _state;
        set
        {
            if (Set(ref _state, value))
            {
                OnPropertyChanged(nameof(StateText));
                OnPropertyChanged(nameof(ActionText));
                OnPropertyChanged(nameof(HasUpdate));
                OnPropertyChanged(nameof(IsInstalled));
                InstallCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string InstalledVersion
    {
        get => _installedVersion;
        set => Set(ref _installedVersion, value);
    }

    public bool HasUpdate => State == CatalogModState.UpdateAvailable;
    public bool IsInstalled => State != CatalogModState.NotInstalled;

    public string StateText => State switch
    {
        CatalogModState.Installed => $"Installed v{InstalledVersion}",
        CatalogModState.UpdateAvailable => $"Update: v{InstalledVersion} → v{Entry.VersionText}",
        _ => $"v{Entry.VersionText}",
    };

    public string ActionText => Entry.ManualDownload
        ? "Manual install"
        : State switch
        {
            CatalogModState.Installed => "Installed",
            CatalogModState.UpdateAvailable => "Update",
            _ => "Install",
        };

    public bool IsManual => Entry.ManualDownload;
    public bool UsesNative => Entry.UsesNativeModules;
    public bool IsReviewed => Entry.Reviewed;
    public bool IsLibrary => Entry.IsLibrary;

    public AsyncRelayCommand InstallCommand { get; }
    public RelayCommand DetailsCommand { get; }
}

/// <summary>The catalog browser: search, category filter, sort, grouped card grid.</summary>
public sealed class CatalogViewModel : ViewModelBase
{
    private readonly ModManagerService _service;
    private readonly ShellViewModel _shell;
    private string _searchText = string.Empty;
    private string _selectedCategory = "All categories";
    private string _selectedSort = "Name";
    private CatalogModViewModel? _selectedMod;

    public CatalogViewModel(ModManagerService service, ShellViewModel shell)
    {
        _service = service;
        _shell = shell;
        ModsView = CollectionViewSource.GetDefaultView(Mods);
        ModsView.Filter = FilterMod;
        ModsView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(CatalogModViewModel.Category)));
        ApplySort();

        RefreshCommand = new AsyncRelayCommand(RefreshCatalogAsync);
        ClearFiltersCommand = new RelayCommand(ClearFilters);
        UpdateAllCommand = new AsyncRelayCommand(UpdateAllAsync, () => UpdateCount > 0);
        InstallSdkCommand = new AsyncRelayCommand(InstallSdkAsync);
        OpenGamesCommand = new RelayCommand(() => _shell.ShowSection("Games & SDK"));
    }

    public ObservableCollection<CatalogModViewModel> Mods { get; } = new();
    public ICollectionView ModsView { get; }
    public ObservableCollection<string> Categories { get; } = new() { "All categories" };
    public IReadOnlyList<string> SortOptions { get; } = new[] { "Name", "Category", "Recently updated" };

    public string SearchText
    {
        get => _searchText;
        set { if (Set(ref _searchText, value)) ModsView.Refresh(); }
    }

    public string SelectedCategory
    {
        get => _selectedCategory;
        set { if (Set(ref _selectedCategory, value)) ModsView.Refresh(); }
    }

    public string SelectedSort
    {
        get => _selectedSort;
        set { if (Set(ref _selectedSort, value)) ApplySort(); }
    }

    public CatalogModViewModel? SelectedMod
    {
        get => _selectedMod;
        set => Set(ref _selectedMod, value);
    }

    public int UpdateCount => Mods.Count(m => m.HasUpdate);
    public bool HasUpdates => UpdateCount > 0;
    public string UpdateAllText => $"Update All ({UpdateCount})";

    public bool GameFound => _shell.SelectedGameDetected?.Found == true;
    public bool SdkPresent => _shell.SelectedGameDetected?.SdkPresent == true;
    public bool ShowNoGameCard => !GameFound;
    public bool ShowSdkWarning => GameFound && !SdkPresent;
    public bool ShowEmptyResults => GameFound && !ModsView.Cast<object>().Any() && _service.Catalog is not null;
    public bool ShowCatalogError => _service.Catalog is null;

    public string GameWarningText => GameFound
        ? $"The SDK isn't installed for {_shell.SelectedGame.DisplayName} yet. Mods will install, but the game won't load them until the SDK is in."
        : string.Empty;

    public AsyncRelayCommand RefreshCommand { get; }
    public RelayCommand ClearFiltersCommand { get; }
    public AsyncRelayCommand UpdateAllCommand { get; }
    public AsyncRelayCommand InstallSdkCommand { get; }
    public RelayCommand OpenGamesCommand { get; }

    public void RefreshForGame()
    {
        Mods.Clear();
        Categories.Clear();
        Categories.Add("All categories");

        var catalog = _service.Catalog;
        if (catalog is not null)
        {
            var game = _shell.SelectedGame;
            var installed = _service.State.InstalledFor(game.Id);
            foreach (var entry in catalog.ForGame(game.Id).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
            {
                var vm = new CatalogModViewModel(entry, this);
                if (installed.TryGetValue(entry.Id, out var record))
                {
                    vm.InstalledVersion = record.VersionText;
                    vm.State = !string.IsNullOrWhiteSpace(record.VersionText) &&
                               ModVersion.Parse(entry.VersionText) > ModVersion.Parse(record.VersionText)
                        ? CatalogModState.UpdateAvailable
                        : CatalogModState.Installed;
                }
                Mods.Add(vm);
                if (!Categories.Contains(entry.Category))
                    Categories.Add(entry.Category);
            }
        }

        if (!Categories.Contains(_selectedCategory))
            _selectedCategory = "All categories";
        OnPropertyChanged(nameof(SelectedCategory));
        ModsView.Refresh();
        NotifyStateChanged();
    }

    private void NotifyStateChanged()
    {
        OnPropertyChanged(nameof(UpdateCount));
        OnPropertyChanged(nameof(HasUpdates));
        OnPropertyChanged(nameof(UpdateAllText));
        OnPropertyChanged(nameof(GameFound));
        OnPropertyChanged(nameof(SdkPresent));
        OnPropertyChanged(nameof(ShowNoGameCard));
        OnPropertyChanged(nameof(ShowSdkWarning));
        OnPropertyChanged(nameof(ShowEmptyResults));
        OnPropertyChanged(nameof(ShowCatalogError));
        OnPropertyChanged(nameof(GameWarningText));
        UpdateAllCommand.RaiseCanExecuteChanged();
    }

    private bool FilterMod(object item)
    {
        if (item is not CatalogModViewModel mod) return false;
        if (_selectedCategory != "All categories" &&
            !string.Equals(mod.Category, _selectedCategory, StringComparison.OrdinalIgnoreCase))
            return false;
        if (string.IsNullOrWhiteSpace(_searchText)) return true;
        return mod.Name.Contains(_searchText, StringComparison.OrdinalIgnoreCase) ||
               mod.Description.Contains(_searchText, StringComparison.OrdinalIgnoreCase) ||
               mod.Entry.Author.Contains(_searchText, StringComparison.OrdinalIgnoreCase);
    }

    private void ApplySort()
    {
        ModsView.SortDescriptions.Clear();
        switch (_selectedSort)
        {
            case "Category":
                ModsView.SortDescriptions.Add(new SortDescription(nameof(CatalogModViewModel.Category), ListSortDirection.Ascending));
                ModsView.SortDescriptions.Add(new SortDescription(nameof(CatalogModViewModel.Name), ListSortDirection.Ascending));
                break;
            case "Recently updated":
                // Catalog order is name-sorted; version freshness isn't in the feed,
                // so fall back to name and keep grouping stable.
                ModsView.SortDescriptions.Add(new SortDescription(nameof(CatalogModViewModel.Name), ListSortDirection.Ascending));
                break;
            default:
                ModsView.SortDescriptions.Add(new SortDescription(nameof(CatalogModViewModel.Name), ListSortDirection.Ascending));
                break;
        }
    }

    private void ClearFilters()
    {
        SearchText = string.Empty;
        SelectedCategory = "All categories";
    }

    private async Task RefreshCatalogAsync()
    {
        _shell.IsBusy = true;
        try
        {
            _shell.StatusMessage = "Refreshing the mod catalog…";
            await _service.RefreshCatalogAsync(forceRefresh: true);
            foreach (var game in Core.Games.GameCatalog.All)
                _service.AdoptDiskMods(game.Id);
            RefreshForGame();
            _shell.StatusMessage = _service.Catalog is null
                ? "Catalog couldn't load. Check your connection and try again."
                : $"Catalog refreshed: {_service.Catalog.Mods.Count} mods.";
        }
        finally
        {
            _shell.IsBusy = false;
            _shell.ProgressFraction = null;
        }
    }

    public async Task InstallAsync(CatalogModViewModel mod)
    {
        _shell.IsBusy = true;
        try
        {
            var outcome = await _service.InstallModAsync(_shell.SelectedGame.Id, mod.Entry, _shell.ProgressReporter);
            _shell.StatusMessage = string.Join(" ", outcome.Messages);
            if (outcome.Warnings.Count > 0)
                _shell.StatusMessage += " " + string.Join(" ", outcome.Warnings);
            RefreshForGame();
            _shell.Installed.Refresh();
        }
        finally
        {
            _shell.IsBusy = false;
            _shell.ProgressFraction = null;
            _shell.ProgressStage = string.Empty;
        }
    }

    private async Task UpdateAllAsync()
    {
        _shell.IsBusy = true;
        try
        {
            var outcome = await _service.UpdateAllAsync(_shell.SelectedGame.Id, _shell.ProgressReporter);
            _shell.StatusMessage = string.Join(" ", outcome.Messages);
            RefreshForGame();
            _shell.Installed.Refresh();
        }
        finally
        {
            _shell.IsBusy = false;
            _shell.ProgressFraction = null;
            _shell.ProgressStage = string.Empty;
        }
    }

    private async Task InstallSdkAsync()
    {
        _shell.IsBusy = true;
        try
        {
            var (success, message) = await _service.InstallSdkAsync(_shell.SelectedGame.Id, _shell.ProgressReporter);
            _shell.StatusMessage = message;
            if (success) RefreshForGame();
        }
        finally
        {
            _shell.IsBusy = false;
            _shell.ProgressFraction = null;
        }
    }

    public void ShowDetails(CatalogModViewModel mod)
    {
        var dialog = new Views.ModDetailWindow(mod.Entry, _service, _shell);
        dialog.Owner = System.Windows.Application.Current.MainWindow;
        dialog.ShowDialog();
        RefreshForGame();
        _shell.Installed.Refresh();
    }
}
