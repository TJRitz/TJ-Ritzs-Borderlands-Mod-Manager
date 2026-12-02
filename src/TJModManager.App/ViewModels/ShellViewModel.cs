using System.Collections.ObjectModel;
using TJModManager.App.Services;
using TJModManager.Core;
using TJModManager.Core.Games;

namespace TJModManager.App.ViewModels;

/// <summary>One navigable section of the shell.</summary>
public sealed record SectionInfo(string Name, ViewModelBase ViewModel);

/// <summary>
/// The shell: game switcher, guarded section navigation, theme/title state,
/// and the shared status/progress line.
/// </summary>
public sealed class ShellViewModel : ViewModelBase
{
    private readonly ModManagerService _service;
    private int _selectedSectionIndex;
    private GameDefinition _selectedGame;
    private string _statusMessage = "Ready.";
    private bool _isBusy;
    private double? _progressFraction;
    private string _progressStage = string.Empty;

    public ShellViewModel(ModManagerService service)
    {
        _service = service;

        Catalog = new CatalogViewModel(service, this);
        Installed = new InstalledViewModel(service, this);
        Games = new GamesViewModel(service, this);
        Settings = new SettingsViewModel(service, this);
        Updates = new UpdatesViewModel(service, this);

        Sections = new ObservableCollection<SectionInfo>
        {
            new("Catalog", Catalog),
            new("Installed", Installed),
            new("Games & SDK", Games),
            new("Settings", Settings),
            new("Updates", Updates),
        };

        _selectedGame = GameCatalog.All.FirstOrDefault(
            g => g.Id.ToString() == service.State.Settings.LastGame) ?? GameCatalog.Borderlands2;
    }

    public ModManagerService Service => _service;
    public CatalogViewModel Catalog { get; }
    public InstalledViewModel Installed { get; }
    public GamesViewModel Games { get; }
    public SettingsViewModel Settings { get; }
    public UpdatesViewModel Updates { get; }

    public ObservableCollection<SectionInfo> Sections { get; }
    public IReadOnlyList<GameDefinition> AllGames => GameCatalog.All;

    /// <summary>Guarded section index: refuses -1 (editor rule — a stray -1 must never empty the content area).</summary>
    public int SelectedSectionIndex
    {
        get => _selectedSectionIndex;
        set
        {
            if (value < 0 || value >= Sections.Count) return;
            if (Set(ref _selectedSectionIndex, value))
            {
                OnPropertyChanged(nameof(CurrentSection));
                OnSectionShown(Sections[value].ViewModel);
            }
        }
    }

    public SectionInfo CurrentSection => Sections[_selectedSectionIndex];

    public GameDefinition SelectedGame
    {
        get => _selectedGame;
        set
        {
            if (Set(ref _selectedGame, value))
            {
                _service.State.Settings = _service.State.Settings with { LastGame = value.Id.ToString() };
                _service.SaveState();
                Catalog.RefreshForGame();
                Installed.Refresh();
                Games.Refresh();
                OnPropertyChanged(nameof(SelectedGameDetected));
            }
        }
    }

    public Core.Detection.DetectedGame? SelectedGameDetected
        => _service.Games.TryGetValue(_selectedGame.Id, out var d) ? d : null;

    public string ThemeDisplayName => ThemeManager.OptionFor(_service.State.Settings.ThemeId).DisplayName;

    public double UiFontSize => _service.State.Settings.UiFontSize;

    public bool UseTabsNavigation => _service.State.Settings.NavigationStyle == "Tabs";

    public string StatusMessage
    {
        get => _statusMessage;
        set => Set(ref _statusMessage, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        set => Set(ref _isBusy, value);
    }

    public double? ProgressFraction
    {
        get => _progressFraction;
        set => Set(ref _progressFraction, value);
    }

    public string ProgressStage
    {
        get => _progressStage;
        set => Set(ref _progressStage, value);
    }

    public IProgress<OperationProgress> ProgressReporter => new Progress<OperationProgress>(p =>
    {
        ProgressStage = p.Stage;
        ProgressFraction = p.Fraction;
        if (!string.IsNullOrEmpty(p.Stage))
            StatusMessage = p.Stage;
    });

    public void NotifyThemeChanged()
    {
        OnPropertyChanged(nameof(ThemeDisplayName));
        OnPropertyChanged(nameof(UiFontSize));
        OnPropertyChanged(nameof(UseTabsNavigation));
    }

    public void ShowSection(string name)
    {
        for (var i = 0; i < Sections.Count; i++)
        {
            if (Sections[i].Name == name)
            {
                SelectedSectionIndex = i;
                return;
            }
        }
    }

    private void OnSectionShown(ViewModelBase vm)
    {
        switch (vm)
        {
            case InstalledViewModel installed: installed.Refresh(); break;
            case GamesViewModel games: games.Refresh(); break;
            case CatalogViewModel catalog: catalog.RefreshForGame(); break;
        }
    }

    /// <summary>Startup sequence: detect games, load catalog, adopt disk mods, optional update checks.</summary>
    public async Task InitializeAsync()
    {
        IsBusy = true;
        try
        {
            StatusMessage = "Looking for your Borderlands installs…";
            _service.RefreshGames();
            OnPropertyChanged(nameof(SelectedGameDetected));

            // Prefer a found game for the first-run experience.
            if (SelectedGameDetected?.Found != true)
            {
                var firstFound = GameCatalog.All.FirstOrDefault(g => _service.Games[g.Id].Found);
                if (firstFound is not null)
                    SelectedGame = firstFound;
            }

            StatusMessage = "Loading the mod catalog…";
            await _service.RefreshCatalogAsync();
            foreach (var game in GameCatalog.All)
                _service.AdoptDiskMods(game.Id);

            Catalog.RefreshForGame();
            Installed.Refresh();
            Games.Refresh();

            var catalog = _service.Catalog;
            StatusMessage = catalog is null
                ? "Catalog couldn't load. Check your connection and hit Refresh."
                : $"Catalog ready: {catalog.Mods.Count} mods. Pick a game and start installing.";

            if (_service.State.Settings.CheckForUpdatesOnLaunch)
            {
                var updates = _service.FindUpdates(SelectedGame.Id);
                if (updates.Count > 0)
                    StatusMessage = $"{updates.Count} mod update(s) available for {SelectedGame.DisplayName}. See the Installed tab.";
            }

            if (_service.State.Settings.CheckForAppUpdates)
                _ = Updates.CheckForAppUpdateAsync(silent: true);
        }
        catch (Exception ex)
        {
            ErrorLog.Log("Startup failed", ex);
            StatusMessage = $"Something went wrong while starting up: {ErrorLog.Innermost(ex).Message} Details are in the error log (Updates tab).";
        }
        finally
        {
            IsBusy = false;
            ProgressFraction = null;
            ProgressStage = string.Empty;
        }
    }
}
