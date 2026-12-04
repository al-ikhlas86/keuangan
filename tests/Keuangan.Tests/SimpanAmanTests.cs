using System.Security.Claims;
using System.Text;
using Keuangan.Data;
using Keuangan.Web.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Keuangan.Tests;

// Penyimpanan aman di SQLite sungguhan: gagal di tengah tidak menyisakan apa pun, kiriman ulang tidak menggandakan.
public sealed class SimpanAmanTests : IDisposable
{
    private readonly string _berkas = Path.Combine(Path.GetTempPath(), $"keu-aman-{Guid.NewGuid():N}.db");

    private KeuanganDbContext Buka() => new(new DbContextOptionsBuilder<KeuanganDbContext>().UseSqlite($"Data Source={_berkas}").Options);

    public SimpanAmanTests()
    {
        using var db = Buka();
        db.Database.Migrate();
        SimpanAman.SiapkanTabelAsync(db).GetAwaiter().GetResult();
        db.Database.ExecuteSqlRaw("CREATE TABLE Uji (Nilai INTEGER NOT NULL)");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _berkas, _berkas + "-wal", _berkas + "-shm" }) { try { File.Delete(f); } catch (IOException) { } }
    }

    private int Jumlah()
    {
        using var db = Buka();
        return db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM Uji").AsEnumerable().First();
    }

    private async Task<(int Status, string Isi)> Kirim(string? kunci, Func<KeuanganDbContext, HttpContext, Task> endpoint, string isi = "{\"a\":1}")
    {
        await using var db = Buka();
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "7")], "uji")) };
        http.Request.Method = "POST";
        http.Request.Path = "/api/payments/receive";
        http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(isi));
        if (kunci is not null) http.Request.Headers[SimpanAman.Header] = kunci;
        var keluaran = new MemoryStream();
        http.Response.Body = keluaran;
        await new SimpanAman(c => endpoint(db, c)).InvokeAsync(http, db);
        return (http.Response.StatusCode, Encoding.UTF8.GetString(keluaran.ToArray()));
    }

    private static async Task Simpan(KeuanganDbContext db, HttpContext http)
    {
        await using var trx = await db.MulaiTransaksiAsync(); // endpoint yang punya transaksi sendiri harus tetap jalan
        await db.Database.ExecuteSqlRawAsync("INSERT INTO Uji VALUES (1)");
        await trx.CommitAsync();
        await http.Response.WriteAsync("{\"success\":true}");
    }

    [Fact]
    public async Task Kiriman_ulang_berkunci_sama_hanya_tercatat_sekali()
    {
        var a = await Kirim("k1", Simpan);
        var b = await Kirim("k1", Simpan);
        Assert.Equal(a, b);
        Assert.Equal(1, Jumlah());
        await Kirim("k2", Simpan);
        Assert.Equal(2, Jumlah());
    }

    [Fact]
    public async Task Dua_kiriman_serentak_berkunci_sama_tetap_sekali()
    {
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Task.Run(() => Kirim("serentak", Simpan))));
        Assert.Equal(1, Jumlah());
    }

    [Fact]
    public async Task Kunci_sama_isian_beda_ditolak()
    {
        await Kirim("k1", Simpan);
        var b = await Kirim("k1", Simpan, "{\"a\":2}");
        Assert.Equal(409, b.Status);
        Assert.Equal(1, Jumlah());
    }

    [Fact]
    public async Task Mati_di_tengah_jalan_tidak_menyisakan_apa_pun_dan_boleh_diulang()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Kirim("k1", async (db, _) =>
        {
            await db.Database.ExecuteSqlRawAsync("INSERT INTO Uji VALUES (1)");
            throw new InvalidOperationException("putus");
        }));
        Assert.Equal(0, Jumlah());
        await Kirim("k1", Simpan);
        Assert.Equal(1, Jumlah());
    }

    [Fact]
    public async Task Ditolak_validasi_dibatalkan_seluruhnya()
    {
        var r = await Kirim("k1", async (db, http) =>
        {
            await db.Database.ExecuteSqlRawAsync("INSERT INTO Uji VALUES (1)");
            http.Response.StatusCode = 400;
            await http.Response.WriteAsync("{\"success\":false}");
        });
        Assert.Equal(400, r.Status);
        Assert.Contains("false", r.Isi);
        Assert.Equal(0, Jumlah());
    }

    [Fact]
    public void Login_dan_backup_tidak_dibungkus()
    {
        Assert.False(SimpanAman.PerluDibungkus("POST", "/api/auth/login"));
        Assert.False(SimpanAman.PerluDibungkus("POST", "/api/management/backups"));
        Assert.False(SimpanAman.PerluDibungkus("GET", "/api/payments"));
        Assert.True(SimpanAman.PerluDibungkus("POST", "/api/payroll/periods/finalize"));
    }
}
