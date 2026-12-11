using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace Gp200.Replica;

/// <summary>User-facing TONE3000 Select-flow helpers: partnership splash (first use),
/// tone details with model selector, and the browser sign-in/pick/download orchestration.</summary>
internal static class Tone3000Dialogs
{
    static string L(string en, string es) => UiText.Language == "es" ? es : en;

    internal static bool ShowPartnershipSplash(Window owner)
    {
        var window = new Window
        {
            Title = "Tone3000 - NAM Captures and IRs",
            Width = 520,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner,
        };
        EditorWindow.StyleDialog(window);
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = "Tone3000 - NAM Captures and IRs", FontSize = 18, FontWeight = FontWeights.Bold, Foreground = DarkUiTheme.AuraTextMainBrush, Margin = new Thickness(0, 0, 0, 10) });
        panel.Children.Add(new TextBlock
        {
            Text = L(
                "GP-200 Custom Editor has partnered with TONE3000 to give you access to a massive library of Neural Amp Modeler (NAM) captures and IRs of real analog gear, created by a global community of musicians.",
                "GP-200 Custom Editor se ha asociado con TONE3000 para darte acceso a una enorme biblioteca de capturas Neural Amp Modeler (NAM) e IR de equipo analógico real, creadas por una comunidad global de músicos."),
            TextWrapping = TextWrapping.Wrap,
            Foreground = DarkUiTheme.AuraTextMutedBrush,
        });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var cancel = new Button { Content = L("Cancel", "Cancelar"), Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0) };
        var cont = new Button { Content = L("Continue", "Continuar"), Padding = new Thickness(14, 6, 14, 6) };
        cancel.Click += (_, _) => window.Close();
        cont.Click += (_, _) => { window.Tag = true; window.Close(); };
        buttons.Children.Add(cancel);
        buttons.Children.Add(cont);
        panel.Children.Add(buttons);
        window.Content = panel;
        window.ShowDialog();
        return window.Tag is true;
    }

    internal static Tone3000Model? ShowToneDetails(Window owner, Tone3000Tone tone, IReadOnlyList<Tone3000Model> models)
    {
        var window = new Window
        {
            Title = tone.Title,
            Width = 560,
            Height = 640,
            MinWidth = 440,
            MinHeight = 420,
            ResizeMode = ResizeMode.CanResizeWithGrip,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner,
        };
        EditorWindow.StyleDialog(window);
        var panel = new StackPanel { Margin = new Thickness(16) };
        if (tone.Images.Count > 0)
        {
            try
            {
                var image = new Image { Stretch = System.Windows.Media.Stretch.Uniform, MaxHeight = 180, Margin = new Thickness(0, 0, 0, 10) };
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.UriSource = new Uri(tone.Images[0]);
                bitmap.EndInit();
                image.Source = bitmap;
                panel.Children.Add(image);
            }
            catch { /* Image is decorative; metadata below remains available offline. */ }
        }
        panel.Children.Add(new TextBlock { Text = tone.Title, FontSize = 18, FontWeight = FontWeights.Bold, Foreground = DarkUiTheme.AuraTextMainBrush, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock
        {
            Text = $"{tone.Gear} · {tone.Format.ToUpperInvariant()} · {tone.License} · @{tone.Creator}",
            Foreground = DarkUiTheme.AuraTextMutedBrush,
            Margin = new Thickness(0, 4, 0, 8),
        });
        if (!string.IsNullOrWhiteSpace(tone.Description))
        {
            var descScroll = new ScrollViewer { MaxHeight = 130, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 0, 0, 10) };
            descScroll.Content = new TextBlock { Text = tone.Description, TextWrapping = TextWrapping.Wrap, Foreground = DarkUiTheme.AuraTextMutedBrush };
            panel.Children.Add(descScroll);
        }
        panel.Children.Add(new TextBlock { Text = L("Model", "Modelo"), Foreground = DarkUiTheme.AuraTextMutedBrush, Margin = new Thickness(0, 0, 0, 4) });
        var modelBox = new ComboBox { ItemsSource = models.ToList(), DisplayMemberPath = "Name", SelectedIndex = models.Count > 0 ? 0 : -1 };
        panel.Children.Add(modelBox);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var cancel = new Button { Content = L("Cancel", "Cancelar"), Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0) };
        var download = new Button { Content = L("Download & Import", "Descargar e importar"), Padding = new Thickness(14, 6, 14, 6), IsEnabled = models.Count > 0 };
        cancel.Click += (_, _) => window.Close();
        download.Click += (_, _) => { window.Tag = modelBox.SelectedItem; window.Close(); };
        buttons.Children.Add(cancel);
        buttons.Children.Add(download);
        panel.Children.Add(buttons);
        window.Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        window.ShowDialog();
        return window.Tag as Tone3000Model;
    }

    /// <summary>Runs the Select flow: splash (first time), browser sign-in/pick, token exchange,
    /// tone details, then downloads the chosen model into the local Tone3000 library folder.
    /// Returns null when the user cancels at any step.</summary>
    internal static async Task<(Tone3000Tone Tone, Tone3000Model Model, string Path)?> PickToneAsync(Window owner, string gears, string format, Action<string>? onStatus)
    {
        var prefs = AppPreferences.Load();
        if (!prefs.Tone3000SplashSeen)
        {
            if (!ShowPartnershipSplash(owner)) return null;
            (AppPreferences.Load() with { Tone3000SplashSeen = true }).Save();
        }
        var (verifier, challenge) = Tone3000Service.GeneratePkce();
        string state = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        string url = Tone3000Service.BuildAuthorizeUrl(challenge, state, gears, format);
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        onStatus?.Invoke(L("Waiting for Tone3000 selection in your browser…", "Esperando la selección en TONE3000 en tu navegador…"));
        var callback = await Tone3000Service.WaitForCallbackAsync(state, TimeSpan.FromMinutes(5));
        if (callback.Canceled)
        {
            onStatus?.Invoke(L("Tone3000 selection canceled.", "Selección en TONE3000 cancelada."));
            return null;
        }
        if (!string.IsNullOrEmpty(callback.Error) || string.IsNullOrEmpty(callback.Code) || callback.ToneId == null)
            throw new IOException($"Tone3000: {(string.IsNullOrEmpty(callback.Error) ? "no tone was selected" : callback.Error)}");
        await Tone3000Service.ExchangeCodeAsync(callback.Code, verifier);
        string token = await Tone3000Service.GetAccessTokenAsync();
        var tone = await Tone3000Service.GetToneAsync(token, callback.ToneId.Value);
        var models = await Tone3000Service.ListModelsAsync(token, callback.ToneId.Value);
        if (models.Count == 0)
            throw new IOException(L("This tone has no downloadable models for the selected architecture.", "Este tono no tiene modelos descargables para la arquitectura seleccionada."));
        var chosen = ShowToneDetails(owner, tone, models);
        if (chosen == null) return null;
        string ext = Path.GetExtension(new Uri(chosen.ModelUrl).AbsolutePath);
        if (string.IsNullOrEmpty(ext)) ext = format == "ir" ? ".wav" : ".nam";
        string dest = Path.Combine(Tone3000Service.LibraryFolder, Tone3000Service.SanitizeFileName(chosen.Name) + ext);
        onStatus?.Invoke(L($"Downloading {chosen.Name}…", $"Descargando {chosen.Name}…"));
        await Tone3000Service.DownloadModelAsync(token, chosen, dest);
        return (tone, chosen, dest);
    }
}
