using System.Windows;
using System.Windows.Media;
using DeskPal.Client.Services;
using Microsoft.Web.WebView2.Wpf;

namespace DeskPal.Client.Ui;

/// <summary>Login and registration page. Shown before the background services start.</summary>
public sealed class LoginWindow : Window
{
    private readonly AppSettings _settings;
    private readonly SettingsStore _store;
    private readonly ApiClient _api;
    private readonly WebView2 _web;
    private readonly string? _notice;

    /// <param name="notice">Why the user is back at the login page, e.g. signed in on another computer.</param>
    public LoginWindow(AppSettings settings, SettingsStore store, ApiClient api, string? notice = null)
    {
        _notice = notice;
        _settings = settings;
        _store = store;
        _api = api;
        _web = new WebView2 { DefaultBackgroundColor = WebUi.ColorFor(settings.Theme) };
        Title = Strings.Login_WindowTitle;
        Width = 380;
        Height = 640;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = WebUi.BrushFor(settings.Theme);
        WindowFrame.Apply(this);
        Content = _web;
        Loaded += async (_, _) =>
        {
            try
            {
                await WebUi.InitializeAsync(_web, WebUi.Page("index.html?page=login", _settings.Theme), OnMessage);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, UiLanguage.Format(Strings.Login_LoadFailed, ex.Message), "DeskPal", MessageBoxButton.OK, MessageBoxImage.Warning);
                DialogResult = false;
            }
        };
        Closed += (_, _) => _web.Dispose();
    }

    private async void OnMessage(string json)
    {
        if (WebCommand.Parse(json) is not { } command || WindowFrame.Handle(this, command.Type))
        {
            return;
        }

        if (command.Type == "ready")
        {
            WebUi.Post(_web, ClientStartup.LoginMessage(_settings, _notice));
            return;
        }

        var result = await ClientStartup.SubmitLoginAsync(_settings, _store, _api, command);
        if (command.Id is { } id)
        {
            WebUi.Post(_web, new { type = "result", id, ok = result.Ok, error = result.Error, data = result.Data });
        }

        if (ClientStartup.SignsIn(command, result))
        {
            DialogResult = true;
        }
    }
}
