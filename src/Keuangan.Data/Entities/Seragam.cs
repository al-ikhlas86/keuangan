namespace Keuangan.Data.Entities;

// Seragam (2026-12-05): Keuangan memegang katalog, harga, dan stok fisik. Pesanan orang tua dibuat di aplikasi (server webview), ditarik ke sini,
// lalu dikonfirmasi setelah fitting: stok berkurang dan tagihan dibuat. Lihat SeragamService dan SeragamSyncService.
public class SeragamProduk
{
    public int Id { get; set; }
    public required string Kode { get; set; } // pengenal tetap yang dikirim ke server
    public required string Nama { get; set; }
    public required string Kategori { get; set; } // mis. Senin, Batik, Koko, Olahraga
    public string? Deskripsi { get; set; }
    public string? Katalog { get; set; } // kode katalog (SD/TK); null = semua katalog instalasi ini
    public string? FotoNama { get; set; } // berkas di App_Data/seragam-foto
    public bool Tampil { get; set; } = true; // false = draf, tidak terlihat orang tua
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }

    public ICollection<SeragamUkuran> Ukuran { get; set; } = new List<SeragamUkuran>();
}

public class SeragamUkuran
{
    public int Id { get; set; }
    public int ProdukId { get; set; }
    public SeragamProduk Produk { get; set; } = null!;

    public required string Kode { get; set; }
    public required string Label { get; set; } // S, M, L, 28, ...
    public string DetailJson { get; set; } = "[]"; // [{"nama":"Lebar dada","cm":40}]
    public decimal Harga { get; set; }
    public int Stok { get; set; } // stok fisik di sekolah
    public int Urutan { get; set; }
}

public class SeragamPesanan
{
    public int Id { get; set; }
    public required string Kode { get; set; } // SRG-xxxxx (dari aplikasi) atau LGS-xxxxx (dicatat langsung di loket)
    public int StudentHubId { get; set; }
    public required string NamaSiswa { get; set; }
    public string? Kelas { get; set; }
    public required string Status { get; set; } // menunggu | selesai | batal | hangus
    public bool DariAplikasi { get; set; }
    public DateTime DibuatAt { get; set; } = DateTime.UtcNow;
    public DateTime? KedaluwarsaAt { get; set; } // UTC
    public DateTime? DiprosesAt { get; set; }
    public int? TagihanId { get; set; }
    public Tagihan? Tagihan { get; set; }
    public bool PerluDikirim { get; set; } // keputusan petugas belum sampai ke server
    public bool Disembunyikan { get; set; } // dihapus dari daftar (baris tetap ada supaya tidak muncul lagi saat sinkron)
    public string? Catatan { get; set; }

    public ICollection<SeragamPesananItem> Item { get; set; } = new List<SeragamPesananItem>();
}

public class SeragamPesananItem
{
    public int Id { get; set; }
    public int PesananId { get; set; }
    public SeragamPesanan Pesanan { get; set; } = null!;

    public required string UkuranKode { get; set; }
    public required string NamaProduk { get; set; }
    public required string Ukuran { get; set; }
    public int Jumlah { get; set; }
    public decimal Harga { get; set; }
}
