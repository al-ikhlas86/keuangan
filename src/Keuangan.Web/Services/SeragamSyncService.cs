using System.Net;
using System.Text.Json;
using Keuangan.Data;
using Keuangan.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Keuangan.Web.Services;

public sealed record SeragamItemRemote(string UkuranKode, string NamaProduk, string Ukuran, int Jumlah, decimal Harga);
public sealed record SeragamPesananRemote(string Kode, string Status, int StudentHubId, string NamaSiswa, string? Kelas, DateTime DibuatAt, DateTime? KedaluwarsaAt, List<SeragamItemRemote> Items);
public sealed record SeragamBalasan(List<SeragamPesananRemote>? Pesanan, List<string>? FotoDibutuhkan, List<string>? TindakanDiterima);

/// <summary>
/// Sinkron seragam dengan server webview, satu permintaan per siklus: kirim katalog + stok + keputusan petugas (diterapkan server dalam satu transaksi, jadi stok
/// dan status pesanan tidak pernah tidak sejalan), terima daftar pesanan orang tua. Foto dikirim hanya bila server memintanya. Offline = dicoba lagi siklus berikutnya.
/// </summary>
public class SeragamSyncService(KeuanganDbContext db, HttpClient http, IConfiguration config, IOptions<AppOptions> options, SeragamService layanan, ILogger<SeragamSyncService> logger)
{
    public const string KunciOkAt = "seragam_sync_ok_at";
    public const string KunciGalat = "seragam_sync_error";
    private const string KunciPernah = "seragam_pernah_sinkron";
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public async Task RunAsync(CancellationToken ct = default)
    {
        await layanan.SembunyikanLamaAsync(ct);
        if (!options.Value.EffectiveSyncEnabled) return;
        var token = (await db.SystemSettings.FindAsync([KeuanganSyncService.KeyToken], ct))?.SettingValue;
        if (string.IsNullOrEmpty(token)) return;

        var produk = await db.SeragamProduk.AsNoTracking().Include(p => p.Ukuran).OrderBy(p => p.Id).ToListAsync(ct);
        var pernah = await db.SystemSettings.FindAsync([KunciPernah], ct) is not null;
        if (produk.Count == 0 && !pernah) return; // instalasi yang tidak memakai seragam tidak mengirim apa pun

        var tertunda = await db.SeragamPesanan.AsNoTracking().Include(p => p.Item).Where(p => p.PerluDikirim && p.DariAplikasi).ToListAsync(ct);
        var isi = SusunKiriman(await layanan.BacaPengaturanAsync(ct), produk, tertunda);
        var baseUrl = options.Value.EffectiveWebviewApiUrl;
        try
        {
            using var req = Permintaan(HttpMethod.Post, $"{baseUrl}/api/keuangan/seragam/sinkron", token);
            req.Content = JsonContent.Create(isi, options: Json);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(45));
            using var resp = await http.SendAsync(req, cts.Token);
            if (resp.StatusCode is HttpStatusCode.NotFound) return; // server belum mendukung seragam
            var teks = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                string? pesan = null;
                try { pesan = JsonDocument.Parse(teks).RootElement.GetProperty("message").GetString(); } catch (Exception) { /* bukan JSON */ }
                await SimpanAsync(KunciGalat, pesan ?? $"Server membalas HTTP {(int)resp.StatusCode}.", ct);
                return;
            }
            using var doc = JsonDocument.Parse(teks);
            var balasan = doc.RootElement.GetProperty("data").Deserialize<SeragamBalasan>(Json) ?? new SeragamBalasan([], [], []);
            await TerapkanAsync(balasan, tertunda.ToDictionary(p => p.Kode, p => p.Status), ct);
            foreach (var nama in balasan.FotoDibutuhkan ?? []) await KirimFotoAsync(baseUrl, token, nama, ct);
            await SimpanAsync(KunciPernah, "1", ct);
            await SimpanAsync(KunciOkAt, DateTime.UtcNow.ToString("O"), ct);
            await SimpanAsync(KunciGalat, "", ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            await SimpanAsync(KunciGalat, "Tidak bisa menghubungi server (cek koneksi internet).", ct);
        }
    }

    public static object SusunKiriman(SeragamPengaturan p, IReadOnlyList<SeragamProduk> produk, IReadOnlyList<SeragamPesanan> tertunda) => new
    {
        Pengaturan = new { MasaHari = p.MasaHariKerja, p.SabtuKerja, p.MaksBarang, p.MaksPesananAktif, p.Instruksi },
        Produk = produk.Select(x => new
        {
            x.Kode, x.Nama, x.Kategori, x.Deskripsi, x.Katalog, x.Tampil, Foto = x.FotoNama,
            Ukuran = x.Ukuran.OrderBy(u => u.Urutan).Select(u => new
            {
                u.Kode, u.Label, u.Harga, u.Stok,
                Detail = SeragamService.BacaDetail(u.DetailJson).Select(d => new { d.Nama, d.Cm }),
            }),
        }),
        Tindakan = tertunda.Select(t => new
        {
            t.Kode, t.Status,
            Items = t.Item.Select(i => new { i.UkuranKode, i.NamaProduk, i.Ukuran, i.Jumlah, i.Harga }),
        }),
    };

    /// <summary>Gabungkan daftar pesanan server ke database lokal. Keputusan petugas (selesai/batal) selalu menang atas status dari server.</summary>
    public async Task TerapkanAsync(SeragamBalasan balasan, IReadOnlyDictionary<string, string> statusTerkirim, CancellationToken ct = default)
    {
        var remote = balasan.Pesanan ?? [];
        var kode = remote.Select(r => r.Kode).Concat(statusTerkirim.Keys).Distinct().ToList();
        var lokal = await db.SeragamPesanan.Where(p => kode.Contains(p.Kode)).ToDictionaryAsync(p => p.Kode, ct);

        foreach (var k in balasan.TindakanDiterima ?? [])
            if (lokal.TryGetValue(k, out var p) && statusTerkirim.TryGetValue(k, out var status) && p.Status == status) p.PerluDikirim = false;

        foreach (var r in remote)
        {
            if (!lokal.TryGetValue(r.Kode, out var p))
            {
                var baru = new SeragamPesanan
                {
                    Kode = r.Kode, Status = r.Status, StudentHubId = r.StudentHubId, NamaSiswa = r.NamaSiswa, Kelas = r.Kelas, DariAplikasi = true,
                    DibuatAt = r.DibuatAt.ToUniversalTime(), KedaluwarsaAt = r.KedaluwarsaAt?.ToUniversalTime(),
                    Item = r.Items.Select(i => new SeragamPesananItem { UkuranKode = i.UkuranKode, NamaProduk = i.NamaProduk, Ukuran = i.Ukuran, Jumlah = i.Jumlah, Harga = i.Harga }).ToList(),
                };
                db.SeragamPesanan.Add(baru);
                lokal[r.Kode] = baru;
                continue;
            }
            if (p.PerluDikirim || p.Status is "selesai" or "batal") continue;
            // Satu perintah bersyarat: konfirmasi petugas yang terjadi di sela-sela sinkron tidak boleh tertimpa.
            var batas = r.KedaluwarsaAt?.ToUniversalTime();
            await db.SeragamPesanan.Where(x => x.Id == p.Id && !x.PerluDikirim && x.Status != "selesai" && x.Status != "batal")
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, r.Status).SetProperty(x => x.KedaluwarsaAt, batas), ct);
        }
        await db.SaveChangesAsync(ct);
    }

    private static HttpRequestMessage Permintaan(HttpMethod metode, string url, string token)
    {
        var req = new HttpRequestMessage(metode, url);
        req.Headers.Add("X-Keuangan-Token", token);
        req.Headers.TryAddWithoutValidation("X-App-Version", VersionEndpoints.ServerVersion);
        return req;
    }

    private async Task KirimFotoAsync(string baseUrl, string token, string nama, CancellationToken ct)
    {
        var path = SeragamService.JalurFoto(config, nama);
        if (path is null || !File.Exists(path)) return;
        using var req = Permintaan(HttpMethod.Put, $"{baseUrl}/api/keuangan/seragam/foto/{nama}", token);
        req.Content = new ByteArrayContent(await File.ReadAllBytesAsync(path, ct));
        req.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(45));
        using var resp = await http.SendAsync(req, cts.Token);
        if (!resp.IsSuccessStatusCode) logger.LogWarning("Kirim foto seragam {Nama}: HTTP {Status}", nama, (int)resp.StatusCode);
    }

    private async Task SimpanAsync(string kunci, string nilai, CancellationToken ct)
    {
        var s = await db.SystemSettings.FindAsync([kunci], ct);
        if (s is null) db.SystemSettings.Add(new SystemSetting { SettingKey = kunci, SettingValue = nilai, UpdatedAt = DateTime.UtcNow });
        else { s.SettingValue = nilai; s.UpdatedAt = DateTime.UtcNow; }
        await db.SaveChangesAsync(ct);
    }
}
