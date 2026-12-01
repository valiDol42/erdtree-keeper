using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ErdtreeKeeper.Core;
using ErdtreeKeeper.ViewModels;

namespace ErdtreeKeeper.Views;

public partial class MainWindow : Window
{
    private readonly double _preferredMinWidth;
    private readonly double _preferredMinHeight;

    public MainWindow()
    {
        InitializeComponent();
        _preferredMinWidth = MinWidth;
        _preferredMinHeight = MinHeight;
        DataContextChanged += (_, _) => Wire();
    }

    private void InitializeComponent() => AvaloniaXamlLoader.Load(this);

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    private bool _wired;

    /// <summary>
    /// Модель не знает про окна: диалоги она вызывает через эти делегаты.
    /// Так её логику можно проверить без запуска интерфейса.
    /// </summary>
    private void Wire()
    {
        if (ViewModel is not { } vm || _wired) return;
        _wired = true;

        // Сбой в любой команде не должен закрывать окно молча.
        AsyncRelayCommand.UnhandledError += ex => Dispatcher.UIThread.Post(async () =>
        {
            vm.Log.Error(Loc.Get("err.crashLog", ex.GetType().Name, ex.Message));
            await Dialogs.ReportAsync(this, Loc.Get("err.crashTitle"),
                Loc.Get("err.crashBody") + Environment.NewLine + Environment.NewLine
                + ex.GetType().Name + ": " + ex.Message + Environment.NewLine + Environment.NewLine
                + (ex.StackTrace ?? ""));
        });

        vm.ConfirmAsync = (title, message, confirmText) =>
            Dialogs.ConfirmAsync(this, title, message, confirmText);

        vm.PromptAsync = (title, message, initial) =>
            Dialogs.PromptAsync(this, title, message, initial);

        vm.ShowReportAsync = (title, text) =>
            Dialogs.ReportAsync(this, title, text);

        vm.PickFolderAsync = PickFolderAsync;

        vm.AskForGameAsync = () => AddGameDialog.ShowAsync(this, PickFolderAsync);

        vm.ShowUpdatesAsync = () => UpdateDialog.ShowAsync(this, vm, ShutdownForUpdate);

        vm.SaveFileAsync = async (title, suggested) =>
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = title,
                SuggestedFileName = suggested,
                DefaultExtension = "txt",
            });

            return file?.Path.LocalPath;
        };
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        ScalingChanged += OnScreenGeometryChanged;
        Screens.Changed += OnScreenGeometryChanged;
        FitToScreen();
    }

    protected override void OnClosed(EventArgs e)
    {
        ScalingChanged -= OnScreenGeometryChanged;
        Screens.Changed -= OnScreenGeometryChanged;
        base.OnClosed(e);
    }

    private void OnScreenGeometryChanged(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(FitToScreen);

    private void FitToScreen()
    {
        if (!IsVisible || WindowState != WindowState.Normal) return;
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is null) return;
        var scale = screen.Scaling <= 0 ? 1 : screen.Scaling;
        var area = screen.WorkingArea;
        if (area.Width <= 0 || area.Height <= 0) return;

        var frame = FrameSize ?? ClientSize;
        var frameWidth = Math.Max(0, frame.Width - ClientSize.Width);
        var frameHeight = Math.Max(0, frame.Height - ClientSize.Height);
        const double screenPadding = 24;
        var maxWidth = Math.Max(1, area.Width / scale - frameWidth - screenPadding);
        var maxHeight = Math.Max(1, area.Height / scale - frameHeight - screenPadding);
        MinWidth = Math.Min(_preferredMinWidth, maxWidth);
        MinHeight = Math.Min(_preferredMinHeight, maxHeight);

        var width = Math.Clamp(Width, MinWidth, maxWidth);
        var height = Math.Clamp(Height, MinHeight, maxHeight);
        if (width == Width && height == Height) return;

        Width = width;
        Height = height;
        Position = new PixelPoint(
            area.X + (int)((area.Width - (width + frameWidth) * scale) / 2),
            area.Y + (int)((area.Height - (height + frameHeight) * scale) / 2));
    }

    private void OnMainViewportSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        this.FindControl<Panel>("MainContent")!.Width = Math.Max(840, e.NewSize.Width);
        this.FindControl<Button>("TrackerBanner")!.IsVisible = e.NewSize.Height >= 600;
    }

    private void OnWorkspaceSizeChanged(object? sender, SizeChangedEventArgs e) =>
        SetWorkspaceHeights(e.NewSize.Height);

    private void OnLogToggleChanged(object? sender, RoutedEventArgs e)
    {
        SetWorkspaceHeights(this.FindControl<Grid>("Workspace")!.Bounds.Height);
        if (sender is ToggleButton { IsChecked: true })
            Dispatcher.UIThread.Post(() => this.FindControl<Border>("ActivityLogPane")!.BringIntoView());
    }

    private void SetWorkspaceHeights(double height)
    {
        const double minSourceHeight = 275;
        const double minSnapshotsHeight = 335;
        const double minLogHeight = 120;
        const double maxLogHeight = 256;

        // Явная высота сохраняет внутреннюю прокрутку списков в прокручиваемых колонках.
        this.FindControl<Grid>("SourcePane")!.Height = Math.Max(height, minSourceHeight);
        var showLog = this.FindControl<ToggleButton>("LogToggle")!.IsChecked == true;
        var snapshots = this.FindControl<Grid>("SnapshotsPane")!;
        snapshots.Height = Math.Max(height, minSnapshotsHeight + (showLog ? minLogHeight : 0));
        if (showLog)
        {
            var log = this.FindControl<Border>("ActivityLogPane")!;
            var spaceForLog = Math.Min(maxLogHeight, snapshots.Height - minSnapshotsHeight);
            log.Height = spaceForLog - log.Margin.Top;
        }
    }

    protected override async void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        if (ViewModel is { } vm) await vm.LoadAsync();
    }

    private async void OnShowAutoSaveSettings(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm) return;

        var window = Dialogs.CreateAutoSaveWindow(
            vm.AutoMinutes, vm.AutoKeep, vm.AutoFolder,
            minutes => vm.AutoMinutes = minutes,
            keep => vm.AutoKeep = keep,
            async () =>
            {
                var picked = await PickFolderAsync(Loc.Get("auto.pickFolder"), vm.AutoFolder);
                if (!string.IsNullOrWhiteSpace(picked)) vm.AutoFolder = picked;
                return vm.AutoFolder;
            });

        await window.ShowDialog(this);
    }

    /// <summary>Выбор папки. Общий для модели и для окна настроек автосохранения.</summary>
    private async Task<string?> PickFolderAsync(string title, string? start)
    {
        var options = new FolderPickerOpenOptions { Title = title, AllowMultiple = false };

        if (!string.IsNullOrWhiteSpace(start) && Directory.Exists(start))
        {
            options.SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(start);
        }

        var picked = await StorageProvider.OpenFolderPickerAsync(options);
        return picked.Count > 0 ? picked[0].Path.LocalPath : null;
    }

    private async void OnShowPlayerCard(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.SaveContext is not { } context) return;
        await Dialogs.CreatePlayerCardWindow(context).ShowDialog(this);
    }

    /// <summary>
    /// Закрывает программу, чтобы установщик мог заменить её файлы.
    ///
    /// Именно закрывает всё приложение, а не окно обновлений: установщик ждёт
    /// исчезновения процесса, и оставшееся главное окно держало бы файлы.
    /// </summary>
    private void ShutdownForUpdate()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown();
            return;
        }

        Close();
    }

    private void OnOpenTracker(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { CommandParameter: string url })
            ExternalLinks.Open(url);
    }

    private void OnOpenSite(object? sender, RoutedEventArgs e) =>
        ExternalLinks.Open(ExternalLinks.Site);

    private void OnOpenHome(object? sender, RoutedEventArgs e) =>
        ExternalLinks.Open(ExternalLinks.Home);

    private void OnOpenEmail(object? sender, RoutedEventArgs e) =>
        ExternalLinks.Open(ExternalLinks.EmailLink);

    private void OnHideLog(object? sender, RoutedEventArgs e)
    {
        var toggle = this.FindControl<ToggleButton>("LogToggle");
        if (toggle is not null) toggle.IsChecked = false;
    }

    private async void OnShowTransparency(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        // Путь - той игры, что выбрана сейчас: окно отвечает на вопрос "что
        // программа трогает", и ответ про Elden Ring при открытом Dark Souls
        // был бы неправдой.
        await Dialogs.TransparencyAsync(this, vm.SettingsPath, vm.SnapshotFolder, vm.SavesRoot);
    }

    private async void OnShowAbout(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        await Dialogs.AboutAsync(this, vm.SettingsPath, vm.IsPortable, vm.SettingsFileState);
    }
}
