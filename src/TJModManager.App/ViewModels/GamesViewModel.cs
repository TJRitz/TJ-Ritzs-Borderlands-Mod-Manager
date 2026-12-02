using System.Collections.ObjectModel;
using System.Diagnostics;
using Microsoft.Win32;
using TJModManager.Core;
using TJModManager.Core.Games;
using TJModManager.Core.Sdk;

namespace TJModManager.App.ViewModels;

/// <summary>One game's card on the Games &amp; SDK tab.</summary>
public sealed class GameCardViewModel : ViewModelBase
{
    private SdkStatus? _sdkStatus;
    private bool _sdkLoading;

    public GameCardViewModel(GameDefinition game, GamesViewModel parent)
    {
        Game = game;
        Parent = parent;
        InstallSdkCommand = new AsyncRelayCommand(() => Parent.InstallSdkAsync(this), () => Found && !SdkLoading);
        LaunchCommand = new RelayCommand(() => Parent.LaunchGame(this), () => Found);
        OpenModsFolderCommand = new RelayCommand(() => Parent.OpenModsFolder(this), () => Found);
        SetPathCommand = new RelayCommand(() => Parent.SetPath(this));
        ClearPathCommand = new RelayCommand(() => Parent.ClearPath(this), () => HasManualPath);
    }

    public GameDefinition Game { get; }
    public GamesViewModel Parent { get; }

    public AsyncRelayCommand InstallSdkCommand { get; }
    public RelayCommand LaunchCommand { get; }
    public RelayCommand OpenModsFolderCommand { get; }
    public RelayCommand SetPathCommand { get; }
    public RelayCommand ClearPathCommand { get; }

    public string DisplayName => Game.DisplayName;
    public string SdkName => Game.Sdk == SdkKind.Willow2 ? "Willow2 SDK" : "Oak SDK";

    public bool Found => Parent.Service.Games.TryGetValue(Game.Id, out var d) && d.Found;
    public string? InstallRoot => Parent.Service.Games.TryGetValue(Game.Id, out var d) ? d.InstallRoot : null;
    public string DetectionText => Parent.Service.Games.TryGetValue(Game.Id, out var d)
        ? d.Found ? $"Found via {d.Source}: {d.InstallRoot}" : "Not found. Install the game, or set its folder below."
        : "Not checked yet.";
    public bool HasManualPath => Parent.Service.State.Settings.ManualPathFor(Game.Id) is not null;

    public bool SdkPresent => _sdkStatus?.Present ?? (Found && Game.SdkMarkerRelativePaths.Any(rel =>
        InstallRoot is not null && File.Exists(Path.Combine(InstallRoot, rel))));
    public string SdkText => _sdkStatus?.Message
        ?? (Found ? (SdkPresent ? "SDK installed. Checking for updates…" : "SDK not installed yet. One click below installs it.")
                  : "Install the game first, then the SDK can go in.");
    public bool SdkUpdateAvailable => _sdkStatus?.UpdateAvailable ?? false;
    public string SdkButtonText => SdkPresent ? (SdkUpdateAvailable ? "Update SDK" : "Reinstall / update SDK") : "Install SDK";
    public bool SdkLoading
    {
        get => _sdkLoading;
        set { if (Set(ref _sdkLoading, value)) { InstallSdkCommand.RaiseCanExecuteChanged(); OnPropertyChanged(nameof(SdkText)); } }
    }

    public void SetSdkStatus(SdkStatus status)
    {
        _sdkStatus = status;
        OnPropertyChanged(nameof(SdkPresent));
        OnPropertyChanged(nameof(SdkText));
        OnPropertyChanged(nameof(SdkUpdateAvailable));
        OnPropertyChanged(nameof(SdkButtonText));
    }

    public void RefreshDetection()
    {
        OnPropertyChanged(nameof(Found));
        OnPropertyChanged(nameof(InstallRoot));
        OnPropertyChanged(nameof(DetectionText));
        OnPropertyChanged(nameof(HasManualPath));
        OnPropertyChanged(nameof(SdkPresent));
        OnPropertyChanged(nameof(SdkText));
        OnPropertyChanged(nameof(SdkButtonText));
        InstallSdkCommand.RaiseCanExecuteChanged();
        LaunchCommand.RaiseCanExecuteChanged();
        OpenModsFolderCommand.RaiseCanExecuteChanged();
        ClearPathCommand.RaiseCanExecuteChanged();
    }
}

/// <summary>Games &amp; SDK tab: detection status, SDK install/update, launch, paths.</summary>
public sealed class GamesViewModel : ViewModelBase
{
    private readonly ShellViewModel _shell;

    public GamesViewModel(ModManagerService service, ShellViewModel shell)
    {
        Service = service;
        _shell = shell;
        Cards = new ObservableCollection<GameCardViewModel>(
            GameCatalog.All.Select(g => new GameCardViewModel(g, this)));
        RedetectCommand = new AsyncRelayCommand(RedetectAsync);
    }

    public ModManagerService Service { get; }
    public ObservableCollection<GameCardViewModel> Cards { get; }
    public AsyncRelayCommand RedetectCommand { get; }

    public void Refresh()
    {
        foreach (var card in Cards)
            card.RefreshDetection();
        _ = LoadSdkStatusesAsync();
    }

    private async Task RedetectAsync()
    {
        Service.RefreshGames();
        foreach (var card in Cards)
            card.RefreshDetection();
        _shell.Catalog.RefreshForGame();
        _shell.Installed.Refresh();
        _shell.StatusMessage = "Game detection refreshed.";
        await LoadSdkStatusesAsync();
    }

    private async Task LoadSdkStatusesAsync()
    {
        foreach (var card in Cards.Where(c => c.Found))
        {
            card.SdkLoading = true;
            try
            {
                var status = await Service.GetSdkStatusAsync(card.Game.Id);
                card.SetSdkStatus(status);
            }
            catch (Exception ex)
            {
                Services.ErrorLog.Log($"SDK status check failed for {card.DisplayName}", ex);
            }
            finally
            {
                card.SdkLoading = false;
            }
        }
    }

    public async Task InstallSdkAsync(GameCardViewModel card)
    {
        _shell.IsBusy = true;
        try
        {
            var (success, message) = await Service.InstallSdkAsync(card.Game.Id, _shell.ProgressReporter);
            _shell.StatusMessage = message;
            card.RefreshDetection();
            if (success)
            {
                var status = await Service.GetSdkStatusAsync(card.Game.Id);
                card.SetSdkStatus(status);
                _shell.Catalog.RefreshForGame();
            }
        }
        finally
        {
            _shell.IsBusy = false;
            _shell.ProgressFraction = null;
            _shell.ProgressStage = string.Empty;
        }
    }

    public void LaunchGame(GameCardViewModel card)
    {
        var root = card.InstallRoot;
        if (root is null) return;
        try
        {
            // Prefer Steam's launch (keeps overlay/cloud saves); fall back to the exe.
            Process.Start(new ProcessStartInfo($"steam://rungameid/{card.Game.SteamAppId}") { UseShellExecute = true });
            _shell.StatusMessage = $"Launching {card.DisplayName} through Steam…";
        }
        catch
        {
            try
            {
                var exe = card.Game.ExeRelativePaths
                    .Select(rel => Path.Combine(root, rel))
                    .FirstOrDefault(File.Exists);
                if (exe is null)
                {
                    _shell.StatusMessage = $"Couldn't find {card.DisplayName}'s exe in {root}.";
                    return;
                }
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) });
                _shell.StatusMessage = $"Launching {card.DisplayName}…";
            }
            catch (Exception ex)
            {
                _shell.StatusMessage = $"Couldn't launch {card.DisplayName}: {ex.Message}";
            }
        }
    }

    public void OpenModsFolder(GameCardViewModel card)
    {
        var root = card.InstallRoot;
        if (root is null) return;
        try
        {
            var folder = card.Game.SdkModsPath(root);
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _shell.StatusMessage = $"Couldn't open the mods folder: {ex.Message}";
        }
    }

    public void SetPath(GameCardViewModel card)
    {
        var dialog = new OpenFolderDialog
        {
            Title = $"Choose the {card.DisplayName} install folder",
            InitialDirectory = card.InstallRoot ?? string.Empty,
        };
        if (dialog.ShowDialog() != true) return;

        var paths = new Dictionary<string, string>(Service.State.Settings.ManualGamePaths)
        {
            [card.Game.Id.ToString()] = dialog.FolderName,
        };
        Service.State.Settings = Service.State.Settings with { ManualGamePaths = paths };
        Service.SaveState();
        Service.RefreshGames();
        card.RefreshDetection();
        _shell.Catalog.RefreshForGame();
        _shell.Installed.Refresh();
        _shell.StatusMessage = card.Found
            ? $"{card.DisplayName} set to {dialog.FolderName}."
            : $"That folder doesn't look like a {card.DisplayName} install (no game exe found). Pick the folder that contains the game's exe.";
        _ = LoadSdkStatusesAsync();
    }

    public void ClearPath(GameCardViewModel card)
    {
        var paths = new Dictionary<string, string>(Service.State.Settings.ManualGamePaths);
        paths.Remove(card.Game.Id.ToString());
        Service.State.Settings = Service.State.Settings with { ManualGamePaths = paths };
        Service.SaveState();
        Service.RefreshGames();
        card.RefreshDetection();
        _shell.StatusMessage = $"{card.DisplayName} is back to automatic detection.";
    }
}
