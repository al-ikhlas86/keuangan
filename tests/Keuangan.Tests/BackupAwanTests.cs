using System.Text;
using Keuangan.Web.Services;
using Xunit;

namespace Keuangan.Tests;

public class BackupAwanTests
{
    private static readonly byte[] Isi = Encoding.UTF8.GetBytes("SQLite format 3\0" + new string('a', 50_000));
    private const string Sandi = "kalimat sandi panjang sekali";

    [Fact]
    public void Terkunci_lalu_dibuka_kembali_utuh_dan_termampat()
    {
        var terkunci = BackupAwanService.Enkripsi(Isi, Sandi);
        Assert.True(BackupAwanService.Terenkripsi(terkunci));
        Assert.True(terkunci.Length < Isi.Length / 5);
        Assert.Equal(0, (terkunci.Length - 7 - 32) % 16); // bentuk yang diperiksa server
        Assert.Equal(Isi, BackupAwanService.Buka(terkunci, Sandi));
    }

    [Fact]
    public void Sandi_salah_atau_berkas_rusak_ditolak()
    {
        var terkunci = BackupAwanService.Enkripsi(Isi, Sandi);
        Assert.Throws<InvalidDataException>(() => BackupAwanService.Buka(terkunci, "sandi yang keliru sekali"));
        Assert.Throws<InvalidDataException>(() => BackupAwanService.Buka(terkunci[..40], Sandi));
        Assert.Throws<InvalidDataException>(() => BackupAwanService.Buka(Isi, Sandi));
    }

    [Fact]
    public void Dua_kali_enkripsi_menghasilkan_berkas_berbeda() =>
        Assert.NotEqual(BackupAwanService.Enkripsi(Isi, Sandi), BackupAwanService.Enkripsi(Isi, Sandi));
}
