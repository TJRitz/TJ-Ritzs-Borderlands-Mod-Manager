using System.Collections.ObjectModel;
using Microsoft.Win32;
using TJModManager.App.Services;
using TJModManager.Core;
using TJModManager.Core.Games;
using TJModManager.Core.State;

namespace TJModManager.App.ViewModels;

/// <summary>One editable color row of the Custom theme.</summary>
public sealed class CustomColorViewModel : ViewModelBase
{
    private string _hex;
    private bool _isValid = true;

    public CustomColorViewModel(string brushKey, string hex, Action onChanged)
    {
        BrushKey = brushKey;
        _hex = hex;
        _onChanged = onChanged;
    }

    private readonly Action _onChanged;

    public string BrushKey { get; }
    public string DisplayName => BrushKey.Replace("Tj", string.Empty);

    public string Hex
    {
        get => _hex;
        set
        {
            if (!Set(ref _hex, value)) return;
            _isValid = ThemeManager.TryParseColor(value, out _);
            OnPropertyChanged(nameof(IsValid));
            OnPropertyChanged(nameof(Swatch));
            if (_isValid) _onChanged();
        }
    }

    public bool IsValid => _isValid;

    public System.Windows.Media.Brush Swatch
        => ThemeManager.TryParseColor(_hex, out var color)
            ? new System.Windows.Media.SolidColorBrush(color)
            : System.Windows.Media.Brushes.Transparent;
}

/// <summary>One game's manual-path row on the Settings tab.</summary>
public sealed class GamePathRowViewModel : ViewModelBase
{
    private readonly SettingsViewModel _parent;

    public GamePathRowViewModel(GameDefinition game, SettingsViewModel parent)
    {
        Game = game;
        _parent = parent;
        BrowseCommand = new RelayCommand(() => _parent.BrowsePath(Game));
        ClearCommand = new RelayCommand(() => _parent.ClearPath(Game), () => HasManualPath);
    }

    public GameDefinition Game { get; }
    public RelayCommand BrowseCommand { get; }
    public RelayCommand ClearCommand { get; }
    public string DisplayName => Game.DisplayName;
    public string PathText => _parent.PathText(Game);
    public bool HasManualPath => _parent.HasManualPath(Game);

    public void Refresh()
    {
        OnPropertyChanged(nameof(PathText));
        OnPropertyChanged(nameof(HasManualPath));
        ClearCommand.RaiseCanExecuteChanged();
    }
}

/// <summary>Settings tab: appearance, custom theme colors, game paths, update behavior.</summary>
public sealed class SettingsViewModel : ViewModelBase
{
    private readonly ModManagerService _service;
    private readonly ShellViewModel _shell;

    public SettingsViewModel(ModManagerService service, ShellViewModel shell)
    {
        _service = service;
        _shell = shell;
        CustomColors = new ObservableCollection<CustomColorViewModel>(
            ThemeManager.CustomBrushKeys.Select(key => new CustomColorViewModel(
                key,
                service.State.Settings.CustomColors.TryGetValue(key, out var hex) ? hex : DefaultHex(key),
                ApplyCustomColors)));
        PathRows = new ObservableCollection<GamePathRowViewModel>(
            GameCatalog.All.Select(g => new GamePathRowViewModel(g, this)));
    }

    public ObservableCollection<GamePathRowViewModel> PathRows { get; }

    public IReadOnlyList<ThemeOption> Themes => ThemeManager.Themes;
    public IReadOnlyList<string> TextSizes { get; } = new[] { "Small", "Medium", "Large" };
    public IReadOnlyList<string> NavigationStyles { get; } = new[] { "Tabs", "Dropdown" };
    public IReadOnlyList<GameDefinition> Games => GameCatalog.All;

    public ThemeOption SelectedTheme
    {
        get => ThemeManager.OptionFor(_service.State.Settings.ThemeId);
        set
        {
            if (value is null || value.Id == _service.State.Settings.ThemeId) return;
            Update(s => s with { ThemeId = value.Id });
            ThemeManager.ApplyTheme(value.Id, _service.State.Settings);
            _shell.NotifyThemeChanged();
            OnPropertyChanged(nameof(IsCustomTheme));
        }
    }

    public bool IsCustomTheme => _service.State.Settings.ThemeId == "Custom";

    public ObservableCollection<CustomColorViewModel> CustomColors { get; }

    public string CustomTitleFont
    {
        get => _service.State.Settings.CustomTitleFont;
        set
        {
            if (string.IsNullOrWhiteSpace(value) || value == _service.State.Settings.CustomTitleFont) return;
            Update(s => s with { CustomTitleFont = value.Trim() });
            if (IsCustomTheme)
            {
                ThemeManager.ApplyTheme("Custom", _service.State.Settings);
                _shell.NotifyThemeChanged();
            }
        }
    }

    public string TextSize
    {
        get => _service.State.Settings.TextSize;
        set
        {
            if (value is null || value == _service.State.Settings.TextSize) return;
            Update(s => s with { TextSize = value });
            _shell.NotifyThemeChanged();
        }
    }

    public string NavigationStyle
    {
        get => _service.State.Settings.NavigationStyle;
        set
        {
            if (value is null || value == _service.State.Settings.NavigationStyle) return;
            Update(s => s with { NavigationStyle = value });
            _shell.NotifyThemeChanged();
        }
    }

    public bool AutoMaximize
    {
        get => _service.State.Settings.AutoMaximize;
        set
        {
            if (value == _service.State.Settings.AutoMaximize) return;
            Update(s => s with { AutoMaximize = value });
        }
    }

    public bool CheckForUpdatesOnLaunch
    {
        get => _service.State.Settings.CheckForUpdatesOnLaunch;
        set
        {
            if (value == _service.State.Settings.CheckForUpdatesOnLaunch) return;
            Update(s => s with { CheckForUpdatesOnLaunch = value });
        }
    }

    public bool CheckForAppUpdates
    {
        get => _service.State.Settings.CheckForAppUpdates;
        set
        {
            if (value == _service.State.Settings.CheckForAppUpdates) return;
            Update(s => s with { CheckForAppUpdates = value });
        }
    }

    public string PathText(GameDefinition game)
        => _service.State.Settings.ManualPathFor(game.Id)
           ?? (_service.Games.TryGetValue(game.Id, out var d) && d.Found
               ? $"Auto-detected: {d.InstallRoot}"
               : "Not found — set a folder to override detection.");

    public bool HasManualPath(GameDefinition game)
        => _service.State.Settings.ManualPathFor(game.Id) is not null;

    internal void BrowsePath(GameDefinition game)
    {
        var dialog = new OpenFolderDialog { Title = $"Choose the {game.DisplayName} install folder" };
        if (dialog.ShowDialog() != true) return;
        var paths = new Dictionary<string, string>(_service.State.Settings.ManualGamePaths)
        {
            [game.Id.ToString()] = dialog.FolderName,
        };
        Update(s => s with { ManualGamePaths = paths });
        _service.RefreshGames();
        _shell.Games.Refresh();
        _shell.Catalog.RefreshForGame();
        _shell.Installed.Refresh();
        foreach (var row in PathRows) row.Refresh();
        _shell.StatusMessage = $"{game.DisplayName} path set to {dialog.FolderName}.";
    }

    internal void ClearPath(GameDefinition game)
    {
        var paths = new Dictionary<string, string>(_service.State.Settings.ManualGamePaths);
        paths.Remove(game.Id.ToString());
        Update(s => s with { ManualGamePaths = paths });
        _service.RefreshGames();
        _shell.Games.Refresh();
        foreach (var row in PathRows) row.Refresh();
        _shell.StatusMessage = $"{game.DisplayName} is back to automatic detection.";
    }

    private void ApplyCustomColors()
    {
        var colors = CustomColors
            .Where(c => c.IsValid)
            .ToDictionary(c => c.BrushKey, c => c.Hex.Trim());
        Update(s => s with { CustomColors = colors });
        if (IsCustomTheme)
        {
            ThemeManager.ApplyTheme("Custom", _service.State.Settings);
            _shell.NotifyThemeChanged();
        }
    }

    private void Update(Func<AppSettings, AppSettings> change)
    {
        _service.State.Settings = change(_service.State.Settings);
        _service.SaveState();
    }

    private static string DefaultHex(string brushKey)
    {
        // Seed the Custom editor from the default palette's current values.
        if (System.Windows.Application.Current?.TryFindResource(brushKey) is System.Windows.Media.SolidColorBrush brush)
            return ThemeManager.ColorToHex(brush.Color);
        return "#121212";
    }
}
