using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Keuangan.Data.Migrations
{
    /// <summary>
    /// Seragam (2026-12-05): produk, ukuran/stok, dan pesanan. Ditulis tangan (model snapshot disunting selaras); kecocokannya dijaga tes HasPendingModelChanges.
    /// </summary>
    [DbContext(typeof(KeuanganDbContext))]
    [Migration("20261205120000_TambahSeragam")]
    public partial class TambahSeragam : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SeragamProduk",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false).Annotation("Sqlite:Autoincrement", true),
                    Katalog = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Deskripsi = table.Column<string>(type: "TEXT", nullable: true),
                    FotoNama = table.Column<string>(type: "TEXT", nullable: true),
                    Kategori = table.Column<string>(type: "TEXT", nullable: false),
                    Kode = table.Column<string>(type: "TEXT", nullable: false),
                    Nama = table.Column<string>(type: "TEXT", nullable: false),
                    Tampil = table.Column<bool>(type: "INTEGER", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SeragamProduk", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SeragamUkuran",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false).Annotation("Sqlite:Autoincrement", true),
                    DetailJson = table.Column<string>(type: "TEXT", nullable: false),
                    Harga = table.Column<decimal>(type: "TEXT", nullable: false),
                    Kode = table.Column<string>(type: "TEXT", nullable: false),
                    Label = table.Column<string>(type: "TEXT", nullable: false),
                    ProdukId = table.Column<int>(type: "INTEGER", nullable: false),
                    Stok = table.Column<int>(type: "INTEGER", nullable: false),
                    Urutan = table.Column<int>(type: "INTEGER", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SeragamUkuran", x => x.Id);
                    table.ForeignKey("FK_SeragamUkuran_SeragamProduk_ProdukId", x => x.ProdukId, "SeragamProduk", "Id", onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SeragamPesanan",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false).Annotation("Sqlite:Autoincrement", true),
                    Catatan = table.Column<string>(type: "TEXT", nullable: true),
                    DariAplikasi = table.Column<bool>(type: "INTEGER", nullable: false),
                    DibuatAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    DiprosesAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Disembunyikan = table.Column<bool>(type: "INTEGER", nullable: false),
                    KedaluwarsaAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Kelas = table.Column<string>(type: "TEXT", nullable: true),
                    Kode = table.Column<string>(type: "TEXT", nullable: false),
                    NamaSiswa = table.Column<string>(type: "TEXT", nullable: false),
                    PerluDikirim = table.Column<bool>(type: "INTEGER", nullable: false),
                    Status = table.Column<string>(type: "TEXT", nullable: false),
                    StudentHubId = table.Column<int>(type: "INTEGER", nullable: false),
                    TagihanId = table.Column<int>(type: "INTEGER", nullable: true),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SeragamPesanan", x => x.Id);
                    table.ForeignKey("FK_SeragamPesanan_TagihanList_TagihanId", x => x.TagihanId, "TagihanList", "Id", onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "SeragamPesananItem",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false).Annotation("Sqlite:Autoincrement", true),
                    Harga = table.Column<decimal>(type: "TEXT", nullable: false),
                    Jumlah = table.Column<int>(type: "INTEGER", nullable: false),
                    NamaProduk = table.Column<string>(type: "TEXT", nullable: false),
                    PesananId = table.Column<int>(type: "INTEGER", nullable: false),
                    Ukuran = table.Column<string>(type: "TEXT", nullable: false),
                    UkuranKode = table.Column<string>(type: "TEXT", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SeragamPesananItem", x => x.Id);
                    table.ForeignKey("FK_SeragamPesananItem_SeragamPesanan_PesananId", x => x.PesananId, "SeragamPesanan", "Id", onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(name: "IX_SeragamProduk_Kode", table: "SeragamProduk", column: "Kode", unique: true);
            migrationBuilder.CreateIndex(name: "IX_SeragamUkuran_Kode", table: "SeragamUkuran", column: "Kode", unique: true);
            migrationBuilder.CreateIndex(name: "IX_SeragamUkuran_ProdukId", table: "SeragamUkuran", column: "ProdukId");
            migrationBuilder.CreateIndex(name: "IX_SeragamPesanan_Kode", table: "SeragamPesanan", column: "Kode", unique: true);
            migrationBuilder.CreateIndex(name: "IX_SeragamPesanan_TagihanId", table: "SeragamPesanan", column: "TagihanId");
            migrationBuilder.CreateIndex(name: "IX_SeragamPesananItem_PesananId", table: "SeragamPesananItem", column: "PesananId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "SeragamPesananItem");
            migrationBuilder.DropTable(name: "SeragamPesanan");
            migrationBuilder.DropTable(name: "SeragamUkuran");
            migrationBuilder.DropTable(name: "SeragamProduk");
        }
    }
}
