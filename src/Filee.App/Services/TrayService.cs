// System tray icon: open settings, pause gestures, check for and install a new version, quit.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Settings;

namespace Filee.App.Services;

public sealed class TrayService(UserDataStore store, ILocalizer loc, IPlatformServices platform, WindowService windows,
    UpdateService updates)
{
    private TrayIcon? _tray;
    private NativeMenuItem? _open, _pause, _quit, _update, _check;
    private bool? _templateIcon;
    private bool _checking;

    /// <summary>How "Check for updates" says there is nothing new, or that it couldn't check (a test listens in).</summary>
    internal Func<string, Task> ShowMessage { get; init; } = message => windows.MessageAsync(null, message);

    /// <summary>How "Check for updates" shows the version it found (a test listens in).</summary>
    internal Action<string, Action, Action> ShowNotice { get; init; } =
        (version, later, skip) => windows.ShowUpdateNotice(version, later, skip);

    public void Create(Application app)
    {
        _open = new NativeMenuItem();
        _open.Click += (_, _) => windows.ShowMain();
        _pause = new NativeMenuItem();
        _pause.Click += (_, _) =>
        {
            store.Settings.Paused = !store.Settings.Paused;
            store.SaveSettings();
        };
        _quit = new NativeMenuItem();
        _quit.Click += (_, _) => (app.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
        _update = new NativeMenuItem();
        _update.Click += async (_, _) => await windows.StartUpdateAsync(updates);
        _check = new NativeMenuItem();
        _check.Click += async (_, _) => await CheckForUpdatesAsync();

        _tray = new TrayIcon
        {
            // Set before the icon is attached: on macOS Avalonia passes the tooltip to native code, which can't take null.
            ToolTipText = platform.SupportsDockVisibility ? "" : "Halodrop",
            Menu = new NativeMenu { Items = { _open, _pause, new NativeMenuItemSeparator(), _quit } },
            IsVisible = store.Settings.ShowMenuBarIcon,
        };
        if (UpdateService.HasReleaseRepository)
            _tray.Menu.Items.Insert(2, _check);
        ApplyIcon();
        _tray.Clicked += (_, _) => windows.ShowMain();
        TrayIcon.SetIcons(app, [_tray]);

        Refresh();
        loc.LanguageChanged += (_, _) => Refresh();
        store.SettingsChanged += (_, _) => Refresh();
        updates.PropertyChanged += (_, e) =>
        {
            if (UpdateTexts.Affects(e.PropertyName))
                Refresh();
        };
    }

    private void Refresh()
    {
        if (_tray?.Menu is not { } menu)
            return;
        _tray.IsVisible = store.Settings.ShowMenuBarIcon;
        ApplyIcon();
        // "Update to x.y.z" sits at the top of the menu while a newer release is out ("Downloading… 42%" meanwhile).
        if (updates.LatestVersion is { } latest)
        {
            _update!.Header = updates.Step is UpdateStep.Downloading or UpdateStep.Installing
                ? UpdateTexts.Short(updates, loc)
                : loc.Format("tray.update", latest);
            if (!menu.Items.Contains(_update))
                menu.Items.Insert(0, _update);
        }
        else
        {
            menu.Items.Remove(_update!);
        }
        _open!.Header = loc["tray.open"];
        _pause!.Header = store.Settings.Paused ? loc["tray.resume"] : loc["tray.pause"];
        _check!.Header = _checking ? loc["tray.checking"] : loc["tray.check_updates"];
        _quit!.Header = loc["tray.quit"];
        _tray.ToolTipText = ToolTip();
    }

    /// <summary>
    /// "Check for updates": asks now and always answers, without opening the main window. A newer version shows its card
    /// even after Skip or for an optional update, since the user asked; otherwise a message says that this is the latest
    /// version, or that the check didn't get through.
    /// </summary>
    internal async Task CheckForUpdatesAsync()
    {
        if (updates.IsBusy)
        {
            windows.ShowUpdateProgress(updates);
            return;
        }
        if (!_check!.IsEnabled)
            return;
        _check.IsEnabled = false; // until the answer is closed, so clicks don't pile up messages
        try
        {
            bool answered;
            _checking = true;
            Refresh();
            try
            {
                // Not announced: UpdateFound would apply the card's rules and could show a second card.
                answered = await updates.RefreshAsync(announce: false);
            }
            finally
            {
                _checking = false;
                Refresh();
            }
            // An update that started meanwhile (from the sidebar, or while idle) has its own progress window.
            if (updates.IsBusy)
                return;
            if (!answered)
                await ShowMessage(loc["update.check_failed"]);
            else if (updates.LatestVersion is { } version)
                ShowCard(version);
            else
                await ShowMessage(loc.Format("general.update_none", UpdateService.CurrentVersion));
        }
        finally
        {
            _check.IsEnabled = true;
        }
    }

    private void ShowCard(string version)
    {
        UpdateNoticeRules.Shown(store.Settings, version);
        store.SaveSettings();
        ShowNotice(version,
            () =>
            {
                UpdateNoticeRules.Later(store.Settings, version, updates.Level, DateTimeOffset.UtcNow);
                store.SaveSettings();
            },
            () =>
            {
                UpdateNoticeRules.Skip(store.Settings, version);
                store.SaveSettings();
            });
    }

    /// <summary>
    /// The hint shown when the pointer rests on the icon. The macOS menu bar icon has none: macOS 27.2 can leave a
    /// menu bar item's tooltip on screen, far from the icon, until the item is hovered or clicked (#1193), and the
    /// menu already says whether shortcuts are paused.
    /// </summary>
    private string ToolTip()
    {
        if (platform.SupportsDockVisibility)
            return "";
        var drag = store.Settings.Triggers.FirstOrDefault(t => t.Enabled && t.Kind == TriggerKind.Drag);
        return store.Settings.Paused
            ? loc["triggers.paused"]
            : loc.Format("tray.tooltip", drag is null ? "—" : GestureText.Modifiers(drag.Modifiers));
    }

    /// <summary>
    /// The macOS menu bar gets a one-colour template icon unless the coloured one is chosen; the system paints a
    /// template white or black to match the bar. Windows and Linux keep the coloured icon.
    /// </summary>
    private void ApplyIcon()
    {
        var template = platform.SupportsDockVisibility && !store.Settings.ColoredMenuBarIcon;
        if (_tray is null || _templateIcon == template)
            return;
        _templateIcon = template;
        using var stream = AssetLoader.Open(new Uri(template
            ? "avares://Halodrop/Assets/Icons/halodrop-menubar.png"
            : "avares://Halodrop/Assets/Icons/halodrop.ico"));
        // Icon first: Avalonia marks the image already in the menu bar as a template, not the next one.
        _tray.Icon = new WindowIcon(stream);
        MacOSProperties.SetIsTemplateIcon(_tray, template);
    }

    public void Dispose() => _tray?.Dispose();
}
