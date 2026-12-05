using Keuangan.Data;
using Keuangan.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Keuangan.Web.Services;

public sealed record SeragamKonfirmasiRequest(int? StudentId, List<SeragamBaris> Baris, string? Catatan);

// Menu Kelola Seragam: AdminManager dan Akuntansi.
public static class SeragamEndpoints
{
    public static void MapSeragamEndpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/seragam").RequireAuthorization(p => p.RequireRole(UserRole.AdminManager.ToString(), UserRole.Akuntansi.ToString()));

        g.MapGet("/produk", async (KeuanganDbContext db, SeragamService layanan) =>
        {
            var produk = await db.SeragamProduk.AsNoTracking().Include(p => p.Ukuran).OrderBy(p => p.Kategori).ThenBy(p => p.Nama).ToListAsync();
            var dipesan = await layanan.DipesanAsync();
            var katalog = await db.Students.Where(s => s.Katalog != null).Select(s => s.Katalog!).Distinct().OrderBy(k => k).ToListAsync();
            return Results.Ok(new
            {
                success = true,
                data = new
                {
                    katalog,
                    produk = produk.Select(p => new
                    {
                        p.Id, p.Kode, p.Nama, p.Kategori, p.Deskripsi, p.Katalog, p.Tampil, p.FotoNama,
                        ukuran = p.Ukuran.OrderBy(u => u.Urutan).Select(u => new
                        {
                            u.Id, u.Label, u.Harga, u.Stok, dipesan = dipesan.GetValueOrDefault(u.Kode), detail = SeragamService.BacaDetail(u.DetailJson),
                        }),
                    }),
                },
            });
        });

        g.MapPost("/produk", async (SeragamProdukRequest req, SeragamService layanan) =>
        {
            var (p, galat) = await layanan.SimpanProdukAsync(null, req);
            return galat is null ? Results.Ok(new { success = true, data = new { p!.Id } }) : Gagal(galat);
        });

        g.MapPut("/produk/{id:int}", async (int id, SeragamProdukRequest req, SeragamService layanan) =>
        {
            var (p, galat) = await layanan.SimpanProdukAsync(id, req);
            return galat is null ? Results.Ok(new { success = true, data = new { p!.Id } }) : Gagal(galat);
        });

        g.MapDelete("/produk/{id:int}", async (int id, KeuanganDbContext db) =>
        {
            var p = await db.SeragamProduk.FindAsync(id);
            if (p is null) return Gagal("Produk tidak ditemukan.");
            db.SeragamProduk.Remove(p); // riwayat penjualan menyimpan nama dan harga sendiri
            await db.SaveChangesAsync();
            return Results.Ok(new { success = true });
        });

        g.MapPut("/produk/{id:int}/foto", async (int id, HttpRequest http, KeuanganDbContext db, IConfiguration cfg) =>
        {
            var p = await db.SeragamProduk.FindAsync(id);
            if (p is null) return Gagal("Produk tidak ditemukan.");
            using var ms = new MemoryStream();
            var buffer = new byte[16 * 1024];
            int n;
            while ((n = await http.Body.ReadAsync(buffer)) > 0)
            {
                if (ms.Length + n > SeragamService.MaksFoto) return Gagal("Foto terlalu besar (maks. 300 KB).");
                ms.Write(buffer, 0, n);
            }
            var (nama, galat) = await SeragamService.SimpanFotoAsync(cfg, ms.ToArray());
            if (galat is not null) return Gagal(galat);
            p.FotoNama = nama;
            p.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
            return Results.Ok(new { success = true, data = new { fotoNama = nama } });
        });

        g.MapGet("/foto/{nama}", (string nama, IConfiguration cfg) =>
        {
            var path = SeragamService.JalurFoto(cfg, nama);
            return path is not null && File.Exists(path) ? Results.File(path, "image/jpeg") : Results.NotFound();
        });

        g.MapGet("/pesanan", async (KeuanganDbContext db, SeragamService layanan, IOptions<AppOptions> opsi) =>
        {
            var semua = await db.SeragamPesanan.AsNoTracking().Include(p => p.Item).Include(p => p.Tagihan)
                .Where(p => !p.Disembunyikan).OrderByDescending(p => p.Id).Take(500).ToListAsync();
            var now = DateTime.UtcNow;
            var ukuranId = await db.SeragamUkuran.AsNoTracking().ToDictionaryAsync(u => u.Kode, u => u.Id);
            var galat = (await db.SystemSettings.FindAsync(SeragamSyncService.KunciGalat))?.SettingValue;
            var okAt = (await db.SystemSettings.FindAsync(SeragamSyncService.KunciOkAt))?.SettingValue;
            return Results.Ok(new
            {
                success = true,
                data = new
                {
                    sinkron = new { aktif = opsi.Value.EffectiveSyncEnabled, okAt, galat = string.IsNullOrEmpty(galat) ? null : galat },
                    pesanan = semua.Select(p => new
                    {
                        p.Id, p.Kode, p.NamaSiswa, p.Kelas, p.DariAplikasi, p.PerluDikirim, p.Catatan,
                        status = p.Status == "menunggu" && !SeragamService.MasihMenahan(p, now) ? "hangus" : p.Status,
                        dibuatAt = DateTime.SpecifyKind(p.DibuatAt, DateTimeKind.Utc),
                        kedaluwarsaAt = p.KedaluwarsaAt is { } k ? DateTime.SpecifyKind(k, DateTimeKind.Utc) : (DateTime?)null,
                        tagihanKode = p.Tagihan?.TagihanCode,
                        tagihanStatus = p.Tagihan?.Status.ToString(),
                        item = p.Item.Select(i => new { ukuranId = ukuranId.TryGetValue(i.UkuranKode, out var uid) ? uid : (int?)null, i.NamaProduk, i.Ukuran, i.Jumlah, i.Harga }),
                    }),
                },
            });
        });

        g.MapPost("/pesanan/{id:int}/konfirmasi", async (int id, SeragamKonfirmasiRequest req, SeragamService layanan) =>
        {
            var (p, galat) = await layanan.KonfirmasiAsync(id, null, req.Baris, req.Catatan);
            return galat is null ? Results.Ok(new { success = true, data = new { p!.Kode } }) : Gagal(galat);
        });

        g.MapPost("/pesanan/langsung", async (SeragamKonfirmasiRequest req, SeragamService layanan) =>
        {
            var (p, galat) = await layanan.KonfirmasiAsync(null, req.StudentId, req.Baris, req.Catatan);
            return galat is null ? Results.Ok(new { success = true, data = new { p!.Kode } }) : Gagal(galat);
        });

        g.MapPost("/pesanan/{id:int}/batal", async (int id, SeragamService layanan) =>
            await layanan.BatalkanAsync(id) is { } galat ? Gagal(galat) : Results.Ok(new { success = true }));

        g.MapDelete("/pesanan/{id:int}", async (int id, SeragamService layanan) =>
            await layanan.SembunyikanAsync(id) is { } galat ? Gagal(galat) : Results.Ok(new { success = true }));

        g.MapGet("/pengaturan", async (SeragamService layanan) => Results.Ok(new { success = true, data = await layanan.BacaPengaturanAsync() }));

        g.MapPut("/pengaturan", async (SeragamPengaturan req, SeragamService layanan) =>
            Results.Ok(new { success = true, data = await layanan.SimpanPengaturanAsync(req) }));
    }

    private static IResult Gagal(string pesan) => Results.BadRequest(new { success = false, message = pesan });
}
