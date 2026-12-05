using System.IO;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Keuangan.Launcher;

// Mode developer tanpa pindah mode (2026-12-05): salinan Keuangan.Web KEDUA (mode developer, port acak, database %LocalAppData%\Keuangan-Dev, tanpa sinkron)
// di jendela terpisah. Server asli (Windows Service) dan jendela utama tidak disentuh. Hanya satu sandbox pada satu waktu.
public sealed class SandboxWindow : Window
{
    private static SandboxWindow? _aktif;

    private readonly ServerProcessManager _server = new(new LauncherConfig { Mode = "developer", SetupSelesai = true });
    private readonly WebView2 _browser = new();
    private readonly CancellationTokenSource _cts = new();

    private SandboxWindow()
    {
        Title = "Keuangan - SANDBOX (data palsu, tidak tersambung ke server sekolah)";
        Width = 1200;
        Height = 760;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Content = _browser;
        Loaded += async (_, _) => await MulaiAsync();
        Closed += (_, _) =>
        {
            _cts.Cancel();
            _server.Dispose();
            _browser.Dispose();
            if (ReferenceEquals(_aktif, this)) _aktif = null;
        };
    }

    public static void Buka(Window induk)
    {
        if (_aktif is not null)
        {
            if (_aktif.WindowState == WindowState.Minimized) _aktif.WindowState = WindowState.Normal;
            _aktif.Activate();
            return;
        }
        _aktif = new SandboxWindow { Icon = induk.Icon };
        _aktif.Show();
    }

    public static void Tutup() => _aktif?.Close();

    /// <summary>Hapus database sandbox (hanya folder Keuangan-Dev\App_Data; folder data asli bernama "Keuangan" tidak pernah disentuh).</summary>
    public static async void Kosongkan(Window induk)
    {
        if (MessageBox.Show(induk, "Hapus SEMUA data uji di sandbox? Data asli tidak terpengaruh.", "Kosongkan sandbox", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Tutup();
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Keuangan-Dev", "App_Data");
        for (var percobaan = 0; ; percobaan++)
        {
            try
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (percobaan >= 10) { MessageBox.Show(induk, "Data sandbox masih dipakai proses lain. Coba lagi sebentar lagi.", "Kosongkan sandbox"); return; }
                await Task.Delay(500); // proses sandbox baru saja ditutup, berkasnya belum terlepas
            }
        }
        MessageBox.Show(induk, "Sandbox sudah kosong.", "Kosongkan sandbox", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async Task MulaiAsync()
    {
        try
        {
            // Folder WebView2 sendiri: cookie dan simpanan peramban tidak bercampur dengan sesi login data asli.
            var data = Path.Combine(_server.DataDirectory, "webview2-data");
            Directory.CreateDirectory(data);
            var env = await CoreWebView2Environment.CreateAsync(userDataFolder: data);
            await _browser.EnsureCoreWebView2Async(env);
            _browser.CoreWebView2.NavigateToString("<body style='font-family:sans-serif;padding:40px'>Menyiapkan sandbox...</body>");
            if (!await _server.StartAsync(_cts.Token))
            {
                MessageBox.Show(this, "Sandbox gagal dinyalakan. Rincian: %LocalAppData%\\Keuangan-Dev\\logs.", "Keuangan - Sandbox", MessageBoxButton.OK, MessageBoxImage.Error);
                Close();
                return;
            }
            _browser.CoreWebView2.Navigate(_server.BaseUrl);
        }
        catch (OperationCanceledException) { /* jendela ditutup selagi menyiapkan */ }
        catch (Exception ex) when (!_cts.IsCancellationRequested)
        {
            MessageBox.Show(this, $"Sandbox gagal dibuka: {ex.Message}", "Keuangan - Sandbox", MessageBoxButton.OK, MessageBoxImage.Error);
            Close();
        }
    }
}
