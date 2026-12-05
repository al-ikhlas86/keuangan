using Keuangan.Data;
using Keuangan.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Keuangan.Web.Services;

// Data CONTOH untuk SANDBOX mode developer (2026-10-01). Sandbox = database
// kosong terpisah dari data asli, dan mode developer tidak menarik siswa/
// pegawai dari VPS - jadi tanpa data contoh, menu tagihan/pembayaran/penggajian
// tidak bisa dicoba sama sekali. Endpoint ini HANYA aktif di mode developer
// (selain itu 404), isinya data PALSU (HubId dicadangkan di rentang 9.000.000+
// supaya tidak pernah bentrok dgn id sungguhan) dan aman dipanggil berulang.
public static class DevSampleDataEndpoints
{
    private const int HubIdSiswaAwal = 9_000_001;
    private const int HubIdPegawaiAwal = 9_100_001;

    private static readonly (string Kelas, string Tingkat)[] KelasContoh =
        [("1A", "1"), ("1B", "1"), ("2A", "2"), ("3A", "3"), ("4A", "4"), ("5A", "5"), ("6A", "6")];

    public static void MapDevSampleDataEndpoints(this WebApplication app)
    {
        // Pesanan palsu seolah datang dari aplikasi orang tua, supaya alur fitting -> tagihan bisa dicoba tanpa server.
        app.MapPost("/api/dev/pesanan-seragam", async (KeuanganDbContext db, IOptions<AppOptions> options) =>
        {
            if (!options.Value.IsDeveloperMode) return Results.NotFound();
            var siswa = await db.Students.Where(s => s.HubId >= HubIdSiswaAwal).ToListAsync();
            var ukuran = await db.SeragamUkuran.Include(u => u.Produk).ToListAsync();
            if (siswa.Count == 0 || ukuran.Count == 0) return Results.BadRequest(new { success = false, message = "Isi data contoh dulu." });
            var s = siswa[Random.Shared.Next(siswa.Count)];
            var u = ukuran[Random.Shared.Next(ukuran.Count)];
            db.SeragamPesanan.Add(new SeragamPesanan
            {
                Kode = SeragamService.KodeAcak("SRG"), StudentHubId = s.HubId, NamaSiswa = s.Name, Kelas = s.ClassName, Status = "menunggu", DariAplikasi = true,
                KedaluwarsaAt = DateTime.UtcNow.AddDays(3),
                Item = [new SeragamPesananItem { UkuranKode = u.Kode, NamaProduk = u.Produk.Nama, Ukuran = u.Label, Jumlah = 1, Harga = u.Harga }],
            });
            await db.SaveChangesAsync();
            return Results.Ok(new { success = true });
        }).RequireAuthorization();

        app.MapPost("/api/dev/sample-data", async (int? jumlah, KeuanganDbContext db, IOptions<AppOptions> options, SeragamService seragam) =>
        {
            if (!options.Value.IsDeveloperMode) return Results.NotFound();
            var banyak = Math.Clamp(jumlah ?? 14, 1, 5000);

            var hubSiswaAda = (await db.Students.Where(s => s.HubId >= HubIdSiswaAwal).Select(s => s.HubId).ToListAsync()).ToHashSet();
            var siswaBaru = 0;
            for (var i = 0; i < banyak; i++)
            {
                var hubId = HubIdSiswaAwal + i;
                if (hubSiswaAda.Contains(hubId)) continue;
                var (kelas, tingkat) = KelasContoh[i % KelasContoh.Length];
                db.Students.Add(new Student
                {
                    StudentCode = $"STD-{hubId}", HubId = hubId, Nis = $"UJI{i + 1:000}", Name = $"Siswa Uji {i + 1:00}",
                    ClassName = kelas, Tingkat = tingkat, Katalog = "SD", Status = StudentStatus.Aktif, SyncedAt = DateTime.UtcNow,
                });
                siswaBaru++;
            }

            var hubPegawaiAda = (await db.Employees.Where(e => e.HubId >= HubIdPegawaiAwal).Select(e => e.HubId).ToListAsync()).ToHashSet();
            var pegawaiBaru = 0;
            for (var i = 0; i < 5; i++)
            {
                var hubId = HubIdPegawaiAwal + i;
                if (hubPegawaiAda.Contains(hubId)) continue;
                db.Employees.Add(new Employee
                {
                    HubId = hubId, Name = $"Guru Uji {i + 1}", Nip = $"9999{i + 1:00}", Jabatan = i == 0 ? "Kepala Sekolah" : "Guru",
                    IsKepalaSekolah = i == 0, Katalog = "SD", Status = EmployeeStatus.Aktif, SyncedAt = DateTime.UtcNow,
                    Tipe = i % 2 == 0 ? "Tetap" : "Honorer", Pendidikan = i % 2 == 0 ? "S1" : "S2",
                });
                pegawaiBaru++;
            }

            await db.SaveChangesAsync();

            if (!await db.SeragamProduk.AnyAsync())
            {
                foreach (var (nama, kategori, harga) in new[] { ("Seragam Putih Merah", "Senin", 95_000m), ("Batik Sekolah", "Batik", 85_000m), ("Baju Koko", "Koko", 90_000m), ("Kaos Olahraga", "Olahraga", 70_000m) })
                {
                    var daftar = new[] { "S", "M", "L", "XL" }.Select((label, i) => new SeragamUkuranRequest(null, label, harga + i * 5_000m, i == 3 ? 0 : 10 - i * 2,
                        [new SeragamDetail("Lebar dada", 36 + i * 3), new SeragamDetail("Panjang baju", 48 + i * 4)])).ToList();
                    await seragam.SimpanProdukAsync(null, new SeragamProdukRequest($"{nama} (contoh)", kategori, "Data contoh untuk uji coba.", null, true, daftar));
                }
            }
            return Results.Ok(new { success = true, data = new { siswaBaru, pegawaiBaru }, message = siswaBaru + pegawaiBaru == 0 ? "Data contoh sudah ada." : "Data contoh ditambahkan." });
        }).RequireAuthorization();
    }
}
