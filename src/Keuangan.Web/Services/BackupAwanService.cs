using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Keuangan.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Keuangan.Web.Services;

// Backup LUAR (2026-12-05): backup lokal berada di disk yang sama dengan database, jadi hilang bersama PC-nya. Sekali sehari salinan database
// dimampatkan, DIENKRIPSI di PC ini dengan kata sandi pilihan sekolah, lalu dititipkan ke server (yang tidak punya kata sandinya).
// Format = "ARSIPV1" + salt(16) + iv(16) + AES-256-CBC(gzip(database)), kunci PBKDF2-SHA256 100 ribu putaran.
public class BackupAwanService(KeuanganDbContext db, HttpClient http, IConfiguration config, IOptions<AppOptions> options, ILogger<BackupAwanService> logger)
{
    public const int PanjangSandiMin = 16;
    private const long BatasKirim = 19L * 1024 * 1024;
    private const int Putaran = 100_000;
    private const string NamaPengaturan = "backup-awan.json";
    private static readonly byte[] Penanda = "ARSIPV1"u8.ToArray();
    private static readonly SemaphoreSlim Satu = new(1, 1);

    public sealed class Pengaturan
    {
        public string Sandi { get; set; } = "";
        public DateTime? BerhasilUtc { get; set; }
        public DateTime? DicobaUtc { get; set; }
        public string? Galat { get; set; }
    }

    // Sengaja berkas di sebelah database, bukan tabel: kata sandi tidak pernah ikut keluar lewat API pengaturan.
    private string? JalurPengaturan()
    {
        var dbPath = DatabaseFiles.ResolveDbPath(config);
        return dbPath is null ? null : Path.Combine(Path.GetDirectoryName(dbPath)!, NamaPengaturan);
    }

    public Pengaturan Baca()
    {
        var path = JalurPengaturan();
        if (path is null || !File.Exists(path)) return new Pengaturan();
        try { return JsonSerializer.Deserialize<Pengaturan>(File.ReadAllText(path)) ?? new Pengaturan(); }
        catch (Exception ex) { logger.LogWarning(ex, "Pengaturan backup luar tidak terbaca."); return new Pengaturan(); }
    }

    private void Tulis(Pengaturan p)
    {
        var path = JalurPengaturan() ?? throw new InvalidOperationException("Lokasi database tidak dikenali.");
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(p));
        File.Move(path + ".tmp", path, overwrite: true);
    }

    public void SimpanSandi(string sandi)
    {
        var p = Baca();
        p.Sandi = sandi;
        p.BerhasilUtc = null; // sandi baru: kirim ulang segera supaya salinan terbaru bisa dibuka dengan sandi ini
        p.Galat = null;
        Tulis(p);
    }

    public bool PerluKirim(DateTime sekarangUtc)
    {
        var p = Baca();
        return options.Value.EffectiveSyncEnabled && p.Sandi.Length >= PanjangSandiMin
               && (p.BerhasilUtc is null || sekarangUtc - p.BerhasilUtc >= TimeSpan.FromHours(23));
    }

    public static bool Terenkripsi(ReadOnlySpan<byte> data) => data.Length >= Penanda.Length && data[..Penanda.Length].SequenceEqual(Penanda);

    public static byte[] Enkripsi(byte[] isi, string sandi)
    {
        using var mampat = new MemoryStream();
        using (var gz = new GZipStream(mampat, CompressionLevel.SmallestSize, leaveOpen: true)) gz.Write(isi);

        var salt = RandomNumberGenerator.GetBytes(16);
        using var aes = Aes.Create();
        aes.Key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(sandi), salt, Putaran, HashAlgorithmName.SHA256, 32);
        var iv = RandomNumberGenerator.GetBytes(16);
        var sandian = aes.EncryptCbc(mampat.ToArray(), iv, PaddingMode.PKCS7);
        return [.. Penanda, .. salt, .. iv, .. sandian];
    }

    public static byte[] Buka(byte[] data, string sandi)
    {
        const string Salah = "Gagal membuka berkas: kata sandi salah atau berkas rusak.";
        if (!Terenkripsi(data) || data.Length < Penanda.Length + 48) throw new InvalidDataException(Salah);
        var salt = data.AsSpan(Penanda.Length, 16).ToArray();
        var iv = data.AsSpan(Penanda.Length + 16, 16).ToArray();
        using var aes = Aes.Create();
        aes.Key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(sandi), salt, Putaran, HashAlgorithmName.SHA256, 32);
        try
        {
            var mampat = aes.DecryptCbc(data.AsSpan(Penanda.Length + 32), iv, PaddingMode.PKCS7);
            using var gz = new GZipStream(new MemoryStream(mampat), CompressionMode.Decompress);
            using var hasil = new MemoryStream();
            gz.CopyTo(hasil);
            return hasil.ToArray();
        }
        catch (Exception ex) when (ex is CryptographicException or InvalidDataException) { throw new InvalidDataException(Salah); }
    }

    public async Task<(bool Berhasil, string Pesan)> KirimAsync(CancellationToken ct = default)
    {
        if (!options.Value.EffectiveSyncEnabled) return (false, "Backup luar tidak aktif pada mode uji coba atau saat sinkronisasi dimatikan.");
        await Satu.WaitAsync(ct);
        try
        {
            var p = Baca();
            if (p.Sandi.Length < PanjangSandiMin) return (false, "Kata sandi backup luar belum diisi.");
            var (berhasil, pesan) = await KirimIsiAsync(p.Sandi, ct);
            p = Baca();
            p.DicobaUtc = DateTime.UtcNow;
            p.Galat = berhasil ? null : pesan;
            if (berhasil) p.BerhasilUtc = DateTime.UtcNow;
            Tulis(p);
            return (berhasil, pesan);
        }
        finally { Satu.Release(); }
    }

    private async Task<(bool, string)> KirimIsiAsync(string sandi, CancellationToken ct)
    {
        var token = (await db.SystemSettings.FindAsync([KeuanganSyncService.KeyToken], ct))?.SettingValue;
        if (string.IsNullOrEmpty(token)) return (false, "Instalasi ini belum terdaftar di server.");
        var salinan = Path.Combine(Path.GetTempPath(), $"keuangan_awan_{Guid.NewGuid():N}.db");
        try
        {
            // VACUUM INTO = salinan konsisten walau database sedang dipakai.
            await db.Database.ExecuteSqlRawAsync($"VACUUM INTO '{salinan.Replace("'", "''")}'", ct);
            var terkunci = Enkripsi(await File.ReadAllBytesAsync(salinan, ct), sandi);
            if (terkunci.Length > BatasKirim) return (false, "Database terlalu besar untuk backup luar. Hubungi Admin IT.");

            using var req = new HttpRequestMessage(HttpMethod.Post, $"{options.Value.EffectiveWebviewApiUrl}/api/keuangan/backup");
            req.Headers.Add("X-Keuangan-Token", token);
            req.Headers.TryAddWithoutValidation("X-App-Version", VersionEndpoints.ServerVersion);
            req.Content = new ByteArrayContent(terkunci);
            req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(90));
            using var resp = await http.SendAsync(req, cts.Token);
            if (resp.IsSuccessStatusCode) return (true, "Backup luar terkirim ke server.");
            return (false, (int)resp.StatusCode == 401 ? "Server menolak: instalasi ini belum disetujui Admin IT." : $"Server menolak backup (kode {(int)resp.StatusCode}).");
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            return (false, "Tidak bisa menghubungi server. Akan dicoba lagi.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Backup luar gagal.");
            return (false, "Backup luar gagal dibuat. Lihat catatan server.");
        }
        finally
        {
            try { File.Delete(salinan); } catch { /* berkas sementara */ }
        }
    }
}

public class BackupAwanHostedService(IServiceScopeFactory scopeFactory, ILogger<BackupAwanHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken);
            using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
            do
            {
                try
                {
                    using var scope = scopeFactory.CreateScope();
                    var backup = scope.ServiceProvider.GetRequiredService<BackupAwanService>();
                    if (backup.PerluKirim(DateTime.UtcNow)) await backup.KirimAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "Siklus backup luar gagal."); }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) { /* aplikasi berhenti */ }
    }
}
