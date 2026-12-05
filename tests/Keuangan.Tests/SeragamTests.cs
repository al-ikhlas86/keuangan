using Keuangan.Data;
using Keuangan.Data.Entities;
using Keuangan.Web.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Keuangan.Tests;

// Alur seragam di SQLite sungguhan: konfirmasi, batal, tahanan stok, dan penggabungan pesanan dari server.
public sealed class SeragamTests : IDisposable
{
    private readonly string _berkas = Path.Combine(Path.GetTempPath(), $"keu-seragam-{Guid.NewGuid():N}.db");

    private KeuanganDbContext Buka() => new(new DbContextOptionsBuilder<KeuanganDbContext>().UseSqlite($"Data Source={_berkas}").Options);
    private static SeragamService Layanan(KeuanganDbContext db) => new(db, new DocumentNumberService(db));

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _berkas, _berkas + "-wal", _berkas + "-shm" }) { try { File.Delete(f); } catch (IOException) { } }
    }

    private static SeragamProdukRequest Produk(int stok = 5, int? ukuranId = null) =>
        new("Batik SD", "Batik", null, null, true, [new SeragamUkuranRequest(ukuranId, "M", 85_000m, stok, [new SeragamDetail("Lebar dada", 42)])]);

    private async Task<(int StudentId, SeragamUkuran Ukuran)> SiapkanAsync(KeuanganDbContext db)
    {
        db.Database.Migrate();
        var s = new Student { StudentCode = "STD-1", HubId = 1, Nis = "001", Name = "Budi", ClassName = "1A" };
        db.Students.Add(s);
        await db.SaveChangesAsync();
        var (p, galat) = await Layanan(db).SimpanProdukAsync(null, Produk());
        Assert.Null(galat);
        return (s.Id, p!.Ukuran.Single());
    }

    [Fact]
    public async Task Pembelian_langsung_mengurangi_stok_membuat_tagihan_dan_bisa_dibatalkan()
    {
        using var db = Buka();
        var (studentId, ukuran) = await SiapkanAsync(db);
        var (pesanan, galat) = await Layanan(db).KonfirmasiAsync(null, studentId, [new SeragamBaris(ukuran.Id, 2)], null);
        Assert.Null(galat);
        Assert.Equal("selesai", pesanan!.Status);
        Assert.False(pesanan.PerluDikirim);
        Assert.Equal(3, (await db.SeragamUkuran.FindAsync(ukuran.Id))!.Stok);
        var tagihan = await db.TagihanList.Include(t => t.FeeType).SingleAsync();
        Assert.Equal(170_000m, tagihan.Amount);
        Assert.Equal(SeragamService.FeeCode, tagihan.FeeType.FeeCode);
        Assert.Equal($"Seragam {pesanan.Kode}", tagihan.PeriodLabel);

        Assert.Null(await Layanan(db).BatalkanAsync(pesanan.Id));
        Assert.Equal(5, (await db.SeragamUkuran.FindAsync(ukuran.Id))!.Stok);
        Assert.Empty(await db.TagihanList.ToListAsync());
    }

    [Fact]
    public async Task Melebihi_stok_ditolak_tanpa_mengubah_apa_pun()
    {
        using var db = Buka();
        var (studentId, ukuran) = await SiapkanAsync(db);
        var (pesanan, galat) = await Layanan(db).KonfirmasiAsync(null, studentId, [new SeragamBaris(ukuran.Id, 6)], null);
        Assert.Null(pesanan);
        Assert.Contains("tinggal 5", galat);
        Assert.Equal(5, (await db.SeragamUkuran.FindAsync(ukuran.Id))!.Stok);
        Assert.Empty(await db.TagihanList.ToListAsync());
    }

    [Fact]
    public async Task Pesanan_aplikasi_menahan_stok_lalu_keputusan_petugas_menang_atas_server()
    {
        using var db = Buka();
        var (_, ukuran) = await SiapkanAsync(db);
        var sync = new SeragamSyncService(db, new HttpClient(), new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(),
            Microsoft.Extensions.Options.Options.Create(new AppOptions()), Layanan(db), Microsoft.Extensions.Logging.Abstractions.NullLogger<SeragamSyncService>.Instance);
        var remote = new SeragamPesananRemote("SRG-AAAAA", "menunggu", 1, "Budi", "1A", DateTime.UtcNow, DateTime.UtcNow.AddDays(3),
            [new SeragamItemRemote(ukuran.Kode, "Batik SD", "M", 2, 85_000m)]);
        await sync.TerapkanAsync(new SeragamBalasan([remote], [], []), new Dictionary<string, string>());
        Assert.Equal(2, (await Layanan(db).DipesanAsync())[ukuran.Kode]);

        var lokal = await db.SeragamPesanan.SingleAsync();
        var (selesai, galat) = await Layanan(db).KonfirmasiAsync(lokal.Id, null, [new SeragamBaris(ukuran.Id, 1)], "ukuran pas");
        Assert.Null(galat);
        Assert.True(selesai!.PerluDikirim);
        Assert.Empty(await Layanan(db).DipesanAsync());

        // Server masih menganggapnya hangus: tidak boleh menimpa penjualan yang sudah dicatat.
        await sync.TerapkanAsync(new SeragamBalasan([remote with { Status = "hangus" }], [], []), new Dictionary<string, string>());
        Assert.Equal("selesai", (await db.SeragamPesanan.SingleAsync()).Status);
        await sync.TerapkanAsync(new SeragamBalasan([], [], ["SRG-AAAAA"]), new Dictionary<string, string> { ["SRG-AAAAA"] = "selesai" });
        Assert.False((await db.SeragamPesanan.SingleAsync()).PerluDikirim);
    }

    [Fact]
    public async Task Pesanan_kedaluwarsa_tidak_menahan_stok_dan_dibersihkan_menurut_pengaturan()
    {
        using var db = Buka();
        var (_, ukuran) = await SiapkanAsync(db);
        db.SeragamPesanan.Add(new SeragamPesanan
        {
            Kode = "SRG-BBBBB", StudentHubId = 1, NamaSiswa = "Budi", Status = "menunggu", DariAplikasi = true,
            DibuatAt = DateTime.UtcNow.AddDays(-20), KedaluwarsaAt = DateTime.UtcNow.AddDays(-15),
            Item = [new SeragamPesananItem { UkuranKode = ukuran.Kode, NamaProduk = "Batik SD", Ukuran = "M", Jumlah = 1, Harga = 1 }],
        });
        await db.SaveChangesAsync();
        Assert.Empty(await Layanan(db).DipesanAsync());
        Assert.Equal(0, await Layanan(db).SembunyikanLamaAsync()); // bawaan: tidak pernah otomatis

        var p = await db.SeragamPesanan.SingleAsync();
        p.Status = "hangus";
        await db.SaveChangesAsync();
        await Layanan(db).SimpanPengaturanAsync(SeragamService.Bawaan with { SembunyikanSetelahHari = 7 });
        Assert.Equal(1, await Layanan(db).SembunyikanLamaAsync());
    }

    [Fact]
    public void Produk_tanpa_ukuran_atau_ukuran_ganda_ditolak_dan_pengaturan_dibatasi()
    {
        Assert.NotNull(SeragamService.PeriksaProduk(Produk() with { Ukuran = [] }));
        var ganda = new SeragamUkuranRequest(null, "M", 1, 1, null);
        Assert.NotNull(SeragamService.PeriksaProduk(Produk() with { Ukuran = [ganda, ganda with { Label = "m" }] }));
        Assert.Null(SeragamService.PeriksaProduk(Produk()));
        var p = SeragamService.Rapikan(new SeragamPengaturan(0, true, 999, 0, " ", -5));
        Assert.Equal((1, 50, 1, 0), (p.MasaHariKerja, p.MaksBarang, p.MaksPesananAktif, p.SembunyikanSetelahHari));
        Assert.Equal(SeragamService.Bawaan.Instruksi, p.Instruksi);
    }
}
