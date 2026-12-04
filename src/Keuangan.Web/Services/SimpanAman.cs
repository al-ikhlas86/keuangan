using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Keuangan.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Keuangan.Web.Services;

// Penyimpanan aman untuk SEMUA permintaan tulis (2026-12-04): satu permintaan = satu transaksi database (utuh atau tidak sama sekali), dan
// permintaan ber-header Idempotency-Key yang dikirim ulang (koneksi putus saat server restart) dijawab dengan hasil lama, bukan dicatat lagi.
// Kunci dan datanya di-commit bersamaan. Jawaban baru dikirim SETELAH commit berhasil.
public sealed class SimpanAman(RequestDelegate next)
{
    public const string Header = "Idempotency-Key";
    private const int MaksKunci = 80;

    // SQLite hanya punya satu penulis; diantrekan di sini juga mencegah dua kiriman berkunci sama diproses bersamaan.
    private static readonly SemaphoreSlim Antrean = new(1, 1);
    private static long _simpanTerakhirTicks;

    /// <summary>Lama sejak penyimpanan terakhir selesai (dipakai pembaruan server agar menunggu sepi).</summary>
    public static TimeSpan SejakSimpanTerakhir()
    {
        var t = Interlocked.Read(ref _simpanTerakhirTicks);
        return t == 0 ? TimeSpan.MaxValue : DateTime.UtcNow - new DateTime(t, DateTimeKind.Utc);
    }

    // Dikecualikan: login/sesi, berkas backup (VACUUM tidak boleh di dalam transaksi), dan permintaan yang tidak menulis database.
    private static readonly string[] Lewati = ["/api/auth", "/api/management", "/api/export", "/api/dev", "/api/pengaturan", "/api/students/va-template", "/api/students/va-import/preview"];

    public static bool PerluDibungkus(string method, PathString path) =>
        (HttpMethods.IsPost(method) || HttpMethods.IsPut(method) || HttpMethods.IsPatch(method) || HttpMethods.IsDelete(method))
        && path.StartsWithSegments("/api")
        && !Lewati.Any(p => path.StartsWithSegments(p));

    public static Task SiapkanTabelAsync(KeuanganDbContext db) => db.Database.ExecuteSqlRawAsync(
        "CREATE TABLE IF NOT EXISTS PermintaanDiproses (Kunci TEXT PRIMARY KEY, Sidik TEXT NOT NULL, Status INTEGER NOT NULL, Isi TEXT NOT NULL, DibuatUtc TEXT NOT NULL);" +
        "DELETE FROM PermintaanDiproses WHERE DibuatUtc < datetime('now', '-7 days');");

    public async Task InvokeAsync(HttpContext http, KeuanganDbContext db)
    {
        var req = http.Request;
        // Belum login: biarkan otorisasi yang menjawab, jangan membaca atau menyimpan apa pun.
        if (!PerluDibungkus(req.Method, req.Path) || http.User.Identity?.IsAuthenticated != true) { await next(http); return; }

        var kunci = req.Headers[Header].ToString();
        if (kunci.Length > MaksKunci) kunci = "";
        var sidik = kunci == "" ? "" : await SidikAsync(http);

        await Antrean.WaitAsync(http.RequestAborted);
        try
        {
            // CancellationToken.None: klien yang terputus di tengah jalan tidak boleh memotong penyimpanan.
            await using var trx = await db.Database.BeginTransactionAsync(CancellationToken.None);
            if (kunci != "" && await CariAsync(db, trx, kunci) is { } lama)
            {
                await trx.RollbackAsync(CancellationToken.None);
                http.Response.StatusCode = lama.Sidik == sidik ? lama.Status : StatusCodes.Status409Conflict;
                http.Response.ContentType = "application/json; charset=utf-8";
                await http.Response.WriteAsync(lama.Sidik == sidik ? lama.Isi : "{\"success\":false,\"message\":\"Nomor permintaan sudah dipakai untuk isian lain. Muat ulang halaman.\"}");
                return;
            }

            var asli = http.Response.Body;
            using var penampung = new MemoryStream();
            http.Response.Body = penampung;
            try
            {
                await next(http);
                if (http.Response.StatusCode < 400)
                {
                    if (kunci != "")
                        await db.Database.ExecuteSqlRawAsync(
                            "INSERT INTO PermintaanDiproses (Kunci, Sidik, Status, Isi, DibuatUtc) VALUES ({0}, {1}, {2}, {3}, datetime('now'))",
                            kunci, sidik, http.Response.StatusCode, Encoding.UTF8.GetString(penampung.ToArray()));
                    await trx.CommitAsync(CancellationToken.None);
                    Interlocked.Exchange(ref _simpanTerakhirTicks, DateTime.UtcNow.Ticks);
                }
                else
                {
                    await trx.RollbackAsync(CancellationToken.None); // ditolak/gagal: tidak ada sisa setengah jadi
                }
            }
            finally { http.Response.Body = asli; }
            if (penampung.Length > 0) await asli.WriteAsync(penampung.ToArray(), CancellationToken.None);
        }
        finally { Antrean.Release(); }
    }

    private static async Task<string> SidikAsync(HttpContext http)
    {
        var req = http.Request;
        req.EnableBuffering();
        using var isi = new MemoryStream();
        await req.Body.CopyToAsync(isi);
        req.Body.Position = 0;
        // Unggahan multipart memakai pembatas acak tiap kirim, jadi hanya ukurannya yang dibandingkan.
        var badan = req.ContentType?.StartsWith("multipart/", StringComparison.OrdinalIgnoreCase) == true ? "multipart:" + isi.Length : Convert.ToHexString(SHA256.HashData(isi.ToArray()));
        return $"{http.User.FindFirstValue(ClaimTypes.NameIdentifier)}|{req.Method}|{req.Path}{req.QueryString}|{badan}";
    }

    private static async Task<(string Sidik, int Status, string Isi)?> CariAsync(KeuanganDbContext db, IDbContextTransaction trx, string kunci)
    {
        await using var cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.Transaction = trx.GetDbTransaction();
        cmd.CommandText = "SELECT Sidik, Status, Isi FROM PermintaanDiproses WHERE Kunci = $k";
        var p = cmd.CreateParameter(); p.ParameterName = "$k"; p.Value = kunci; cmd.Parameters.Add(p);
        await using var r = await cmd.ExecuteReaderAsync();
        return await r.ReadAsync() ? (r.GetString(0), r.GetInt32(1), r.GetString(2)) : null;
    }
}

/// <summary>Transaksi milik endpoint. Bila <see cref="SimpanAman"/> sudah membuka transaksi, commit/rollback diserahkan ke sana.</summary>
public sealed class TransaksiBersama(IDbContextTransaction? milik) : IAsyncDisposable
{
    public Task CommitAsync() => milik?.CommitAsync() ?? Task.CompletedTask;
    public Task RollbackAsync() => milik?.RollbackAsync() ?? Task.CompletedTask;
    public ValueTask DisposeAsync() => milik?.DisposeAsync() ?? ValueTask.CompletedTask;
}

public static class TransaksiBersamaExtensions
{
    public static async Task<TransaksiBersama> MulaiTransaksiAsync(this KeuanganDbContext db) =>
        new(db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync() : null);
}
