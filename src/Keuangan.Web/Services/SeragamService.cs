using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Keuangan.Data;
using Keuangan.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Keuangan.Web.Services;

public sealed record SeragamPengaturan(int MasaHariKerja, bool SabtuKerja, int MaksBarang, int MaksPesananAktif, string Instruksi, int SembunyikanSetelahHari);
public sealed record SeragamDetail(string Nama, decimal Cm);
public sealed record SeragamUkuranRequest(int? Id, string Label, decimal Harga, int Stok, List<SeragamDetail>? Detail);
public sealed record SeragamProdukRequest(string Nama, string Kategori, string? Deskripsi, string? Katalog, bool Tampil, List<SeragamUkuranRequest> Ukuran);
public sealed record SeragamBaris(int UkuranId, int Jumlah);

/// <summary>
/// Aturan seragam di sisi Keuangan. Keuangan memegang katalog, harga, dan stok FISIK; pesanan dari aplikasi orang tua hanya menahan stok sampai dikonfirmasi
/// setelah fitting. Konfirmasi = stok berkurang + satu tagihan "Seragam"; pembayarannya lewat alur kasir biasa.
/// </summary>
public class SeragamService(KeuanganDbContext db, DocumentNumberService docNum)
{
    public const string FeeCode = "FEE-SERAGAM";
    private const string KunciPengaturan = "seragam_pengaturan";
    private const string Abjad = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // tanpa 0/O/1/I supaya mudah dibacakan

    public static readonly SeragamPengaturan Bawaan = new(3, false, 10, 2,
        "Datang ke ruang Keuangan untuk mengukur (fitting) dan mengambil seragam. Ajak anak dan sebutkan kode pesanan.", 0);

    public static string KodeAcak(string prefiks, int panjang = 5) =>
        prefiks + "-" + string.Concat(Enumerable.Range(0, panjang).Select(_ => Abjad[RandomNumberGenerator.GetInt32(Abjad.Length)]));

    // ---------- pengaturan ----------
    public async Task<SeragamPengaturan> BacaPengaturanAsync(CancellationToken ct = default)
    {
        var s = await db.SystemSettings.FindAsync([KunciPengaturan], ct);
        if (string.IsNullOrEmpty(s?.SettingValue)) return Bawaan;
        try { return Rapikan(JsonSerializer.Deserialize<SeragamPengaturan>(s.SettingValue) ?? Bawaan); }
        catch (JsonException) { return Bawaan; }
    }

    public static SeragamPengaturan Rapikan(SeragamPengaturan p) => new(
        Math.Clamp(p.MasaHariKerja, 1, 30), p.SabtuKerja, Math.Clamp(p.MaksBarang, 1, 50), Math.Clamp(p.MaksPesananAktif, 1, 10),
        string.IsNullOrWhiteSpace(p.Instruksi) ? Bawaan.Instruksi : p.Instruksi.Trim()[..Math.Min(p.Instruksi.Trim().Length, 500)],
        Math.Clamp(p.SembunyikanSetelahHari, 0, 365));

    public async Task<SeragamPengaturan> SimpanPengaturanAsync(SeragamPengaturan baru, CancellationToken ct = default)
    {
        var rapi = Rapikan(baru);
        var nilai = JsonSerializer.Serialize(rapi);
        var s = await db.SystemSettings.FindAsync([KunciPengaturan], ct);
        if (s is null) db.SystemSettings.Add(new SystemSetting { SettingKey = KunciPengaturan, SettingValue = nilai, UpdatedAt = DateTime.UtcNow });
        else { s.SettingValue = nilai; s.UpdatedAt = DateTime.UtcNow; }
        await db.SaveChangesAsync(ct);
        return rapi;
    }

    // ---------- produk ----------
    public static List<SeragamDetail> BacaDetail(string json)
    {
        try { return JsonSerializer.Deserialize<List<SeragamDetail>>(json) ?? []; }
        catch (JsonException) { return []; }
    }

    public static string? PeriksaProduk(SeragamProdukRequest r)
    {
        if (string.IsNullOrWhiteSpace(r.Nama) || r.Nama.Trim().Length > 100) return "Nama produk wajib diisi (maks. 100 huruf).";
        if (string.IsNullOrWhiteSpace(r.Kategori) || r.Kategori.Trim().Length > 40) return "Kategori wajib diisi (mis. Senin, Batik, Koko, Olahraga).";
        if (r.Deskripsi is { Length: > 600 }) return "Deskripsi maksimal 600 huruf.";
        if (r.Ukuran is not { Count: > 0 }) return "Tambahkan minimal satu ukuran.";
        if (r.Ukuran.Count > 30) return "Maksimal 30 ukuran per produk.";
        var label = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var u in r.Ukuran)
        {
            if (string.IsNullOrWhiteSpace(u.Label) || u.Label.Trim().Length > 20) return "Nama ukuran wajib diisi (maks. 20 huruf).";
            if (!label.Add(u.Label.Trim())) return $"Ukuran \"{u.Label.Trim()}\" tertulis dua kali.";
            if (u.Harga < 0 || u.Harga > 100_000_000m) return $"Harga ukuran {u.Label} tidak sah.";
            if (u.Stok < 0 || u.Stok > 100_000) return $"Stok ukuran {u.Label} tidak sah.";
            var detail = u.Detail ?? [];
            if (detail.Count > 8) return "Maksimal 8 baris ukuran badan (cm) per ukuran.";
            if (detail.Any(d => string.IsNullOrWhiteSpace(d.Nama) || d.Nama.Length > 30 || d.Cm <= 0 || d.Cm > 400)) return $"Ukuran cm pada {u.Label} tidak lengkap atau di luar batas.";
        }
        return null;
    }

    /// <summary>Tambah (id null) atau ubah produk beserta daftar ukurannya. Ukuran yang tidak dikirim lagi dihapus.</summary>
    public async Task<(SeragamProduk? Produk, string? Galat)> SimpanProdukAsync(int? id, SeragamProdukRequest r, CancellationToken ct = default)
    {
        if (PeriksaProduk(r) is { } galat) return (null, galat);
        SeragamProduk? p;
        if (id is null)
        {
            p = new SeragamProduk { Kode = KodeAcak("PRD", 10), Nama = "", Kategori = "" };
            db.SeragamProduk.Add(p);
        }
        else
        {
            p = await db.SeragamProduk.Include(x => x.Ukuran).FirstOrDefaultAsync(x => x.Id == id, ct);
            if (p is null) return (null, "Produk tidak ditemukan.");
            p.UpdatedAt = DateTime.UtcNow;
        }
        p.Nama = r.Nama.Trim();
        p.Kategori = r.Kategori.Trim();
        p.Deskripsi = string.IsNullOrWhiteSpace(r.Deskripsi) ? null : r.Deskripsi.Trim();
        p.Katalog = string.IsNullOrWhiteSpace(r.Katalog) ? null : r.Katalog.Trim();
        p.Tampil = r.Tampil;

        var lama = p.Ukuran.ToDictionary(u => u.Id);
        var dipakai = new HashSet<int>();
        for (var i = 0; i < r.Ukuran.Count; i++)
        {
            var u = r.Ukuran[i];
            SeragamUkuran baris;
            if (u.Id is { } uid && lama.TryGetValue(uid, out var ada)) { baris = ada; dipakai.Add(uid); }
            else { baris = new SeragamUkuran { Kode = KodeAcak("UK", 10), Label = "" }; p.Ukuran.Add(baris); }
            baris.Label = u.Label.Trim();
            baris.Harga = u.Harga;
            baris.Stok = u.Stok;
            baris.Urutan = i;
            baris.DetailJson = JsonSerializer.Serialize((u.Detail ?? []).Select(d => new SeragamDetail(d.Nama.Trim(), d.Cm)).ToList());
        }
        foreach (var hapus in lama.Values.Where(u => !dipakai.Contains(u.Id))) db.SeragamUkuran.Remove(hapus);
        await db.SaveChangesAsync(ct);
        return (p, null);
    }

    // ---------- foto ----------
    public const int MaksFoto = 300 * 1024;
    private static readonly Regex NamaFotoSah = new("^[0-9a-f]{32}\\.jpg$", RegexOptions.Compiled);

    public static string? FolderFoto(IConfiguration cfg) =>
        DatabaseFiles.ResolveDbPath(cfg) is { } db ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(db))!, "seragam-foto") : null;

    public static string? JalurFoto(IConfiguration cfg, string? nama) =>
        nama is not null && NamaFotoSah.IsMatch(nama) && FolderFoto(cfg) is { } dir ? Path.Combine(dir, nama) : null;

    /// <summary>Simpan foto JPEG; nama berkas = sidik isinya, jadi foto yang sama tidak dikirim ulang ke server.</summary>
    public static async Task<(string? Nama, string? Galat)> SimpanFotoAsync(IConfiguration cfg, byte[] isi, CancellationToken ct = default)
    {
        if (isi.Length < 4 || isi[0] != 0xFF || isi[1] != 0xD8 || isi[2] != 0xFF) return (null, "Foto harus berformat JPEG.");
        if (isi.Length > MaksFoto) return (null, "Foto terlalu besar (maks. 300 KB).");
        if (FolderFoto(cfg) is not { } dir) return (null, "Lokasi database tidak dikenali.");
        Directory.CreateDirectory(dir);
        var nama = Convert.ToHexString(SHA256.HashData(isi))[..32].ToLowerInvariant() + ".jpg";
        await File.WriteAllBytesAsync(Path.Combine(dir, nama), isi, ct);
        return (nama, null);
    }

    // ---------- pesanan ----------
    public static bool MasihMenahan(SeragamPesanan p, DateTime sekarangUtc) =>
        p.Status == "menunggu" && (p.KedaluwarsaAt is null || p.KedaluwarsaAt > sekarangUtc);

    /// <summary>Jumlah per kode ukuran yang sedang ditahan pesanan menunggu.</summary>
    public async Task<Dictionary<string, int>> DipesanAsync(CancellationToken ct = default)
    {
        var menunggu = await db.SeragamPesanan.AsNoTracking().Include(p => p.Item).Where(p => p.Status == "menunggu").ToListAsync(ct);
        var now = DateTime.UtcNow;
        return menunggu.Where(p => MasihMenahan(p, now)).SelectMany(p => p.Item).GroupBy(i => i.UkuranKode).ToDictionary(g => g.Key, g => g.Sum(i => i.Jumlah));
    }

    private async Task<int> JenisBayarAsync(CancellationToken ct)
    {
        var f = await db.FeeTypes.FirstOrDefaultAsync(x => x.FeeCode == FeeCode, ct);
        if (f is null)
        {
            f = new FeeType { FeeCode = FeeCode, Name = "Seragam", Description = "Tagihan otomatis dari pesanan seragam.", Kategori = FeeKategori.Opsional, Frekuensi = FeeFrekuensi.Sekali };
            db.FeeTypes.Add(f);
            await db.SaveChangesAsync(ct);
        }
        return f.Id;
    }

    /// <summary>
    /// Konfirmasi setelah fitting (pesanan dari aplikasi) atau catat langsung di loket (pesanan null). Isi akhir = baris yang dikirim petugas (boleh beda dari
    /// pesanan). Pesanan yang sudah hangus masih boleh dikonfirmasi (orang tua datang terlambat, petugas yang memutuskan).
    /// </summary>
    public async Task<(SeragamPesanan? Pesanan, string? Galat)> KonfirmasiAsync(int? pesananId, int? studentId, IReadOnlyList<SeragamBaris> baris, string? catatan, CancellationToken ct = default)
    {
        SeragamPesanan? pesanan = null;
        if (pesananId is not null)
        {
            pesanan = await db.SeragamPesanan.Include(p => p.Item).FirstOrDefaultAsync(p => p.Id == pesananId, ct);
            if (pesanan is null) return (null, "Pesanan tidak ditemukan.");
            if (pesanan.Status is not ("menunggu" or "hangus")) return (null, "Pesanan ini sudah diproses atau dibatalkan.");
        }

        var siswa = pesanan is not null
            ? await db.Students.FirstOrDefaultAsync(s => s.HubId == pesanan.StudentHubId, ct)
            : await db.Students.FirstOrDefaultAsync(s => s.Id == studentId, ct);
        if (siswa is null) return (null, pesanan is not null ? "Siswa pemesan belum ada di data Keuangan. Tunggu sinkronisasi siswa." : "Pilih siswa terlebih dahulu.");

        var diminta = (baris ?? []).Where(b => b.Jumlah > 0).GroupBy(b => b.UkuranId).Select(g => (Id: g.Key, Jumlah: g.Sum(x => x.Jumlah))).ToList();
        if (diminta.Count == 0) return (null, "Isi minimal satu barang.");
        var ids = diminta.Select(d => d.Id).ToList();
        var ukuran = await db.SeragamUkuran.Include(u => u.Produk).Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, ct);
        foreach (var d in diminta)
        {
            if (!ukuran.TryGetValue(d.Id, out var u)) return (null, "Ada ukuran yang sudah dihapus. Muat ulang halaman.");
            if (d.Jumlah > u.Stok) return (null, $"Stok {u.Produk.Nama} ukuran {u.Label} tinggal {u.Stok}.");
        }

        var total = diminta.Sum(d => ukuran[d.Id].Harga * d.Jumlah);
        if (pesanan is null)
        {
            pesanan = new SeragamPesanan { Kode = KodeAcak("LGS"), StudentHubId = siswa.HubId, NamaSiswa = siswa.Name, Kelas = siswa.ClassName, Status = "menunggu" };
            db.SeragamPesanan.Add(pesanan);
        }

        if (total > 0)
        {
            var feeTypeId = await JenisBayarAsync(ct);
            var hari = DateOnly.FromDateTime(DateTime.Now);
            var tagihan = new Tagihan
            {
                TagihanCode = await docNum.NextAsync(DocType.TAG, hari, ct), StudentId = siswa.Id, FeeTypeId = feeTypeId,
                PeriodLabel = $"Seragam {pesanan.Kode}", Amount = total,
            };
            db.TagihanList.Add(tagihan);
            pesanan.Tagihan = tagihan;
        }

        db.SeragamPesananItem.RemoveRange(pesanan.Item);
        pesanan.Item = diminta.Select(d =>
        {
            var u = ukuran[d.Id];
            u.Stok -= d.Jumlah;
            return new SeragamPesananItem { UkuranKode = u.Kode, NamaProduk = u.Produk.Nama, Ukuran = u.Label, Jumlah = d.Jumlah, Harga = u.Harga };
        }).ToList();
        pesanan.Status = "selesai";
        pesanan.DiprosesAt = DateTime.UtcNow;
        pesanan.Catatan = string.IsNullOrWhiteSpace(catatan) ? null : catatan.Trim()[..Math.Min(catatan.Trim().Length, 300)];
        pesanan.PerluDikirim = pesanan.DariAplikasi;
        await db.SaveChangesAsync(ct);
        return (pesanan, null);
    }

    /// <summary>
    /// Batalkan. Pesanan menunggu: tahanan stok lepas. Penjualan yang sudah selesai: hanya bila tagihannya belum dibayar sama sekali; stok dikembalikan.
    /// </summary>
    public async Task<string?> BatalkanAsync(int pesananId, CancellationToken ct = default)
    {
        var p = await db.SeragamPesanan.Include(x => x.Item).Include(x => x.Tagihan).FirstOrDefaultAsync(x => x.Id == pesananId, ct);
        if (p is null) return "Pesanan tidak ditemukan.";
        if (p.Status == "batal") return "Pesanan sudah dibatalkan.";
        if (p.Status == "selesai")
        {
            if (p.Tagihan is not null)
            {
                if (p.Tagihan.PaidAmount > 0 || await db.Payments.AnyAsync(x => x.TagihanId == p.Tagihan.Id, ct))
                    return "Tagihan seragam ini sudah ada pembayarannya. Batalkan pembayarannya dulu.";
                db.TagihanList.Remove(p.Tagihan);
                p.Tagihan = null;
                p.TagihanId = null;
            }
            var kode = p.Item.Select(i => i.UkuranKode).ToList();
            var ukuran = await db.SeragamUkuran.Where(u => kode.Contains(u.Kode)).ToDictionaryAsync(u => u.Kode, ct);
            foreach (var i in p.Item) if (ukuran.TryGetValue(i.UkuranKode, out var u)) u.Stok += i.Jumlah;
        }
        p.Status = "batal";
        p.DiprosesAt = DateTime.UtcNow;
        p.PerluDikirim = p.DariAplikasi;
        await db.SaveChangesAsync(ct);
        return null;
    }

    /// <summary>Hapus dari daftar (baris tetap disimpan supaya tidak muncul lagi saat sinkron). Pesanan menunggu harus dibatalkan dulu.</summary>
    public async Task<string?> SembunyikanAsync(int pesananId, CancellationToken ct = default)
    {
        var p = await db.SeragamPesanan.FindAsync([pesananId], ct);
        if (p is null) return "Pesanan tidak ditemukan.";
        if (MasihMenahan(p, DateTime.UtcNow)) return "Batalkan pesanan ini dulu sebelum menghapusnya dari daftar.";
        p.Disembunyikan = true;
        await db.SaveChangesAsync(ct);
        return null;
    }

    /// <summary>Pembersihan otomatis daftar pesanan hangus/batal menurut pengaturan (0 = tidak pernah).</summary>
    public async Task<int> SembunyikanLamaAsync(CancellationToken ct = default)
    {
        var hari = (await BacaPengaturanAsync(ct)).SembunyikanSetelahHari;
        if (hari <= 0) return 0;
        var batas = DateTime.UtcNow.AddDays(-hari);
        var lama = await db.SeragamPesanan.Where(p => !p.Disembunyikan && (p.Status == "batal" || p.Status == "hangus")
            && (p.DiprosesAt ?? p.KedaluwarsaAt ?? p.DibuatAt) < batas).ToListAsync(ct);
        foreach (var p in lama) p.Disembunyikan = true;
        if (lama.Count > 0) await db.SaveChangesAsync(ct);
        return lama.Count;
    }
}
