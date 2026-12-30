// Tray visibility follows ShowMenuBarIcon on every platform; the template icon and tooltip stay macOS-only.

using System.Net;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Filee.App.Services;
using Filee.Core.Localization;
using Filee.Core.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Filee.App.Tests;

[Collection("MainWindow")]
public sealed class TrayServiceTests
{
    [AvaloniaFact]
    public void Tray_visibility_follows_preference_on_mac_and_other_platforms()
    {
        TestServices.EnsureInitialized("en");
        var app = Application.Current!;
        var directory = Directory.CreateTempSubdirectory("morph-tray-").FullName;
        try
        {
            var store = new UserDataStore(directory);
            store.Load();
            store.Settings.ShowMenuBarIcon = false;
            store.SaveSettings();
            var platform = new IconPlatform { SupportsDockVisibility = true };
            var service = new TrayService(store, AppHost.Get<ILocalizer>(), platform, AppHost.Get<WindowService>(),
                AppHost.Get<UpdateService>());
            try
            {
                service.Create(app);
                var icon = Assert.Single(TrayIcon.GetIcons(app)!);
                Assert.False(icon.IsVisible);

                store.Settings.ShowMenuBarIcon = true;
                store.SaveSettings();
                Assert.True(icon.IsVisible);
            }
            finally
            {
                service.Dispose();
            }

            var nonMacStore = new UserDataStore(Path.Combine(directory, "non-mac"));
            nonMacStore.Load();
            nonMacStore.Settings.ShowMenuBarIcon = false;
            nonMacStore.SaveSettings();
            var nonMacService = new TrayService(nonMacStore, AppHost.Get<ILocalizer>(), new IconPlatform(),
                AppHost.Get<WindowService>(), AppHost.Get<UpdateService>());
            try
            {
                nonMacService.Create(app);
                var nonMacIcon = Assert.Single(TrayIcon.GetIcons(app)!);
                Assert.False(nonMacIcon.IsVisible);

                nonMacStore.Settings.ShowMenuBarIcon = true;
                nonMacStore.SaveSettings();
                Assert.True(nonMacIcon.IsVisible);

                nonMacStore.Settings.ShowMenuBarIcon = false;
                nonMacStore.SaveSettings();
                Assert.False(nonMacIcon.IsVisible);
            }
            finally
            {
                nonMacService.Dispose();
            }
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [AvaloniaFact]
    public void Mac_menu_bar_icon_is_a_template_unless_the_colored_one_is_chosen()
    {
        TestServices.EnsureInitialized("en");
        var app = Application.Current!;
        var directory = Directory.CreateTempSubdirectory("morph-tray-template-").FullName;
        try
        {
            var store = new UserDataStore(directory);
            store.Load();
            Assert.False(store.Settings.ColoredMenuBarIcon);
            var service = new TrayService(store, AppHost.Get<ILocalizer>(), new IconPlatform { SupportsDockVisibility = true },
                AppHost.Get<WindowService>(), AppHost.Get<UpdateService>());
            try
            {
                service.Create(app);
                var tray = Assert.Single(TrayIcon.GetIcons(app)!);
                Assert.True(MacOSProperties.GetIsTemplateIcon(tray));
                var template = tray.Icon;

                store.Settings.ColoredMenuBarIcon = true;
                store.SaveSettings();
                Assert.False(MacOSProperties.GetIsTemplateIcon(tray));
                Assert.NotSame(template, tray.Icon);
                var colored = tray.Icon;

                // Saving an unrelated setting keeps the icon instead of loading it again.
                store.Settings.Paused = true;
                store.SaveSettings();
                Assert.Same(colored, tray.Icon);

                store.Settings.ColoredMenuBarIcon = false;
                store.SaveSettings();
                Assert.True(MacOSProperties.GetIsTemplateIcon(tray));
            }
            finally
            {
                service.Dispose();
            }

            // The setting is macOS only: elsewhere the tray keeps the coloured icon.
            var nonMacService = new TrayService(store, AppHost.Get<ILocalizer>(), new IconPlatform(),
                AppHost.Get<WindowService>(), AppHost.Get<UpdateService>());
            try
            {
                nonMacService.Create(app);
                var tray = Assert.Single(TrayIcon.GetIcons(app)!);
                Assert.False(MacOSProperties.GetIsTemplateIcon(tray));
                Assert.NotNull(tray.Icon);
            }
            finally
            {
                nonMacService.Dispose();
            }
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [AvaloniaFact]
    public void Mac_menu_bar_icon_has_no_tooltip_and_other_trays_keep_theirs()
    {
        TestServices.EnsureInitialized("en");
        var app = Application.Current!;
        var directory = Directory.CreateTempSubdirectory("filee-tray-tooltip-").FullName;
        try
        {
            var store = new UserDataStore(directory);
            store.Load();
            var service = new TrayService(store, AppHost.Get<ILocalizer>(), new IconPlatform { SupportsDockVisibility = true },
                AppHost.Get<WindowService>(), AppHost.Get<UpdateService>());
            try
            {
                service.Create(app);
                var tray = Assert.Single(TrayIcon.GetIcons(app)!);
                Assert.Equal("", tray.ToolTipText);

                // Pausing used to change the text, which macOS 27.2 could leave on screen far from the icon (#1193).
                store.Settings.Paused = true;
                store.SaveSettings();
                Assert.Equal("", tray.ToolTipText);
            }
            finally
            {
                service.Dispose();
            }

            store.Settings.Paused = false;
            store.SaveSettings();
            var nonMacService = new TrayService(store, AppHost.Get<ILocalizer>(), new IconPlatform(),
                AppHost.Get<WindowService>(), AppHost.Get<UpdateService>());
            try
            {
                nonMacService.Create(app);
                var tray = Assert.Single(TrayIcon.GetIcons(app)!);
                Assert.False(string.IsNullOrEmpty(tray.ToolTipText));

                store.Settings.Paused = true;
                store.SaveSettings();
                Assert.Equal(AppHost.Get<ILocalizer>()["triggers.paused"], tray.ToolTipText);
            }
            finally
            {
                nonMacService.Dispose();
            }
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [AvaloniaTheory]
    [InlineData("v0.0.1", "general.update_none", null)]
    [InlineData(null, "update.check_failed", null)]
    [InlineData("v99.0.0", null, "99.0.0")]
    public async Task Check_for_updates_always_answers_without_the_main_window(string? tag, string? message, string? card)
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();
        var directory = Directory.CreateTempSubdirectory("halodrop-tray-check-").FullName;
        try
        {
            var store = new UserDataStore(directory);
            store.Load();
            store.Settings.SkippedUpdateVersion = "99.0.0"; // skipped before: asking for it still shows it
            var release = new Release(tag);
            var updates = new UpdateService(NullLogger<UpdateService>.Instance, release);
            var messages = new List<string>();
            var cards = new List<string>();
            var service = new TrayService(store, loc, new IconPlatform(), AppHost.Get<WindowService>(), updates)
            {
                ShowMessage = text =>
                {
                    messages.Add(text);
                    return Task.CompletedTask;
                },
                ShowNotice = (version, _, _) => cards.Add(version),
            };
            try
            {
                service.Create(Application.Current!);
                var items = Assert.Single(TrayIcon.GetIcons(Application.Current!)!).Menu!.Items;
                var check = Assert.IsType<NativeMenuItem>(items[2]);
                Assert.Equal(loc["tray.check_updates"], check.Header);

                var running = service.CheckForUpdatesAsync();
                Assert.Equal(loc["tray.checking"], check.Header);
                Assert.False(check.IsEnabled);
                await service.CheckForUpdatesAsync(); // a second click while it runs does nothing
                release.Answer.SetResult();
                await running;

                Assert.Equal(loc["tray.check_updates"], check.Header);
                Assert.True(check.IsEnabled);
                Assert.Equal(message is null ? [] : [loc.Format(message, UpdateService.CurrentVersion)], messages);
                Assert.Equal(card is null ? [] : [card], cards);
                Assert.Equal(card is not null, items.OfType<NativeMenuItem>().Any(i => i.Header == loc.Format("tray.update", "99.0.0")));
            }
            finally
            {
                service.Dispose();
            }
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    /// <summary>GitHub's latest release once <see cref="Answer"/> is set; no network without a tag.</summary>
    private sealed class Release(string? tag) : HttpMessageHandler
    {
        public TaskCompletionSource Answer { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Answer.Task;
            if (tag is null)
                throw new HttpRequestException("no network");
            var release = $$"""{"tag_name":"{{tag}}","body":"","assets":[]}""";
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent(request.RequestUri!.AbsolutePath.EndsWith("/latest", StringComparison.Ordinal) ? release : $"[{release}]"),
            };
        }
    }
}
