import { useCallback, useEffect, useMemo, useState, type ReactNode } from 'react';
import { Plus, Trash2, X, Shirt } from 'lucide-react';
import { useToast } from '../contexts/ToastContext';
import { useAuth } from '../contexts/AuthContext';
import { apiFetch, ApiError, fetchStudents, type StudentDto } from '../api';
import { StudentSearchSelect } from '../components/StudentSearchSelect';
import { fmt } from '../lib/format';

// Kelola Seragam (2026-12-05): pesanan orang tua (dari aplikasi), produk + stok, dan aturan pemesanan. Lihat SeragamService.cs.
interface Detail { nama: string; cm: number }
interface Ukuran { id: number; label: string; harga: number; stok: number; dipesan: number; detail: Detail[] }
interface Produk { id: number; kode: string; nama: string; kategori: string; deskripsi: string | null; katalog: string | null; tampil: boolean; fotoNama: string | null; ukuran: Ukuran[] }
interface ItemPesanan { ukuranId: number | null; namaProduk: string; ukuran: string; jumlah: number; harga: number }
type Status = 'menunggu' | 'selesai' | 'batal' | 'hangus';
interface Pesanan {
  id: number; kode: string; namaSiswa: string; kelas: string | null; dariAplikasi: boolean; perluDikirim: boolean; catatan: string | null;
  status: Status; dibuatAt: string; kedaluwarsaAt: string | null; tagihanKode: string | null; tagihanStatus: string | null; item: ItemPesanan[];
}
interface Pengaturan { masaHariKerja: number; sabtuKerja: boolean; maksBarang: number; maksPesananAktif: number; instruksi: string; sembunyikanSetelahHari: number }
interface DataPesanan { sinkron: { aktif: boolean; okAt: string | null; galat: string | null }; pesanan: Pesanan[] }
interface DataProduk { katalog: string[]; produk: Produk[] }

const LABEL_STATUS: Record<Status, { teks: string; kelas: string }> = {
  menunggu: { teks: 'Menunggu datang', kelas: 'bg-amber-500/20 text-amber-400' },
  selesai: { teks: 'Selesai', kelas: 'bg-emerald-500/20 text-emerald-400' },
  hangus: { teks: 'Hangus', kelas: 'bg-gray-500/20 text-gray-400' },
  batal: { teks: 'Dibatalkan', kelas: 'bg-red-500/20 text-red-400' },
};
const SARAN_KATEGORI = ['Senin', 'Putih Merah', 'Batik', 'Koko', 'Pramuka', 'Olahraga'];
const KARTU = 'bg-dark-800 rounded-xl border border-gray-700/50 p-5';
const ISIAN = 'w-full bg-dark-900 border border-gray-700 rounded-lg px-3 py-2 text-xs text-gray-200 focus:outline-none focus:border-brand-500';
const TOMBOL = 'px-3 py-2 rounded-lg text-xs font-medium disabled:opacity-50';
const UTAMA = `${TOMBOL} bg-emerald-600 text-white hover:bg-emerald-700`;
const KEDUA = `${TOMBOL} border border-gray-700 text-gray-300`;

const waktu = (s: string | null) => (s ? new Date(s).toLocaleString('id-ID', { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' }) : '-');
const pesanGalat = (e: unknown, cadangan: string) => (e instanceof ApiError ? e.message : cadangan);

// Foto diperkecil di peramban (sisi terpanjang 800 px, JPEG) supaya ringan dikirim dan ditampilkan.
async function kecilkanFoto(file: File): Promise<Blob> {
  const url = URL.createObjectURL(file);
  try {
    const img = await new Promise<HTMLImageElement>((ok, gagal) => {
      const el = new Image();
      el.onload = () => ok(el);
      el.onerror = () => gagal(new Error('Berkas bukan gambar.'));
      el.src = url;
    });
    const skala = Math.min(1, 800 / Math.max(img.width, img.height));
    const kanvas = document.createElement('canvas');
    kanvas.width = Math.max(1, Math.round(img.width * skala));
    kanvas.height = Math.max(1, Math.round(img.height * skala));
    const g = kanvas.getContext('2d')!;
    g.fillStyle = '#fff';
    g.fillRect(0, 0, kanvas.width, kanvas.height);
    g.drawImage(img, 0, 0, kanvas.width, kanvas.height);
    for (const mutu of [0.82, 0.7, 0.55, 0.4]) {
      const blob = await new Promise<Blob | null>((ok) => kanvas.toBlob(ok, 'image/jpeg', mutu));
      if (blob && blob.size <= 290 * 1024) return blob;
    }
    throw new Error('Foto tidak bisa diperkecil, pakai gambar lain.');
  } finally {
    URL.revokeObjectURL(url);
  }
}

function Jendela({ judul, onTutup, children }: { judul: string; onTutup: () => void; children: ReactNode }) {
  return (
    <div className="fixed inset-0 z-40 bg-black/60 flex items-start justify-center overflow-y-auto p-6">
      <div className={`${KARTU} w-full max-w-3xl`}>
        <div className="flex items-center justify-between mb-4">
          <h3 className="text-sm font-bold text-white">{judul}</h3>
          <button type="button" onClick={onTutup} aria-label="Tutup" className="text-gray-400"><X className="w-4 h-4" /></button>
        </div>
        {children}
      </div>
    </div>
  );
}

export function Seragam() {
  const { showToast } = useToast();
  const { mode } = useAuth();
  const [tab, setTab] = useState<'pesanan' | 'produk' | 'pengaturan'>('pesanan');
  const [produk, setProduk] = useState<DataProduk | null>(null);
  const [pesanan, setPesanan] = useState<DataPesanan | null>(null);
  const [formProduk, setFormProduk] = useState<Produk | 'baru' | null>(null);
  const [proses, setProses] = useState<Pesanan | 'langsung' | null>(null);
  const [restok, setRestok] = useState<Produk | null>(null);
  const [arsip, setArsip] = useState(false);

  const muat = useCallback(async () => {
    try {
      const [p, q] = await Promise.all([apiFetch<DataProduk>('/api/seragam/produk'), apiFetch<DataPesanan>('/api/seragam/pesanan')]);
      setProduk(p);
      setPesanan(q);
    } catch (e) {
      showToast(pesanGalat(e, 'Gagal memuat data seragam.'), 'error');
    }
  }, [showToast]);

  useEffect(() => {
    muat();
    const t = setInterval(muat, 30000); // pesanan baru dari aplikasi muncul sendiri
    return () => clearInterval(t);
  }, [muat]);

  const jalankan = async (aksi: () => Promise<unknown>, berhasil: string) => {
    try { await aksi(); showToast(berhasil); }
    catch (e) { showToast(pesanGalat(e, 'Gagal menyimpan.'), 'error'); }
    await muat();
  };

  // Arsip = tidak dijual lagi (tampil=false): hilang dari aplikasi orang tua, riwayat pesanan dan tagihan tetap ada, bisa diaktifkan lagi.
  const diarsip = produk?.produk.filter((p) => !p.tampil).length ?? 0;
  const daftar = produk?.produk.filter((p) => p.tampil !== arsip) ?? [];
  const aturArsip = (p: Produk, tampil: boolean) =>
    jalankan(() => apiFetch(`/api/seragam/produk/${p.id}`, { method: 'PUT', body: JSON.stringify(isiProduk(p, { tampil })) }),
      tampil ? 'Produk aktif lagi dan tampil di aplikasi orang tua.' : 'Produk diarsipkan.');

  const menunggu = pesanan?.pesanan.filter((p) => p.status === 'menunggu').length ?? 0;

  return (
    <div className="space-y-4">
      <div className="flex flex-wrap gap-2">
        {([['pesanan', `Pesanan${menunggu ? ` (${menunggu} menunggu)` : ''}`], ['produk', 'Produk & Stok'], ['pengaturan', 'Aturan Pemesanan']] as const).map(([id, teks]) => (
          <button key={id} type="button" onClick={() => setTab(id)} className={tab === id ? UTAMA : KEDUA}>{teks}</button>
        ))}
      </div>

      {pesanan && (
        <p className="text-[11px] text-gray-500">
          {!pesanan.sinkron.aktif ? 'Mode uji / sinkronisasi mati: katalog tidak dikirim ke aplikasi orang tua.'
            : pesanan.sinkron.galat ? <span className="text-amber-400">Sinkron seragam bermasalah: {pesanan.sinkron.galat}</span>
              : pesanan.sinkron.okAt ? `Tersinkron dengan aplikasi orang tua · ${waktu(pesanan.sinkron.okAt)}` : 'Katalog dikirim ke aplikasi orang tua dalam 1 menit setelah ada produk.'}
        </p>
      )}

      {(!produk || !pesanan) && <p className="text-xs text-gray-500">Memuat...</p>}

      {tab === 'pesanan' && pesanan && (
        <DaftarPesanan
          data={pesanan.pesanan}
          sandbox={mode === 'developer'}
          onProses={setProses}
          onLangsung={() => setProses('langsung')}
          onBatal={(p) => {
            const peringatan = p.status === 'selesai' ? 'Batalkan penjualan ini? Tagihan dihapus dan stok dikembalikan.' : 'Batalkan pesanan ini?';
            if (window.confirm(peringatan)) jalankan(() => apiFetch(`/api/seragam/pesanan/${p.id}/batal`, { method: 'POST' }), 'Dibatalkan.');
          }}
          onHapus={(p) => jalankan(() => apiFetch(`/api/seragam/pesanan/${p.id}`, { method: 'DELETE' }), 'Dihapus dari daftar.')}
          onContoh={() => jalankan(() => apiFetch('/api/dev/pesanan-seragam', { method: 'POST' }), 'Pesanan contoh dibuat.')}
        />
      )}

      {tab === 'produk' && produk && (
        <div className="space-y-3">
          <div className="flex flex-wrap gap-2">
            <button type="button" onClick={() => setFormProduk('baru')} className={`${UTAMA} flex items-center gap-1.5`}><Plus className="w-3.5 h-3.5" />Tambah produk</button>
            <div className="flex-1" />
            <button type="button" onClick={() => setArsip(false)} className={arsip ? KEDUA : UTAMA}>Dijual</button>
            <button type="button" onClick={() => setArsip(true)} className={arsip ? UTAMA : KEDUA}>Arsip{diarsip ? ` (${diarsip})` : ''}</button>
          </div>
          {daftar.length === 0 && <p className={`${KARTU} text-xs text-gray-400`}>{arsip ? 'Arsip kosong.' : 'Belum ada produk seragam.'}</p>}
          <div className="grid gap-3 md:grid-cols-2">
            {daftar.map((p) => (
              <div key={p.id} className={KARTU}>
                <div className="flex gap-3">
                  <div className="w-20 h-20 shrink-0 rounded-lg bg-dark-900 flex items-center justify-center overflow-hidden">
                    {p.fotoNama ? <img src={`/api/seragam/foto/${p.fotoNama}`} alt="" className="w-full h-full object-cover" /> : <Shirt className="w-8 h-8 text-gray-600" />}
                  </div>
                  <div className="min-w-0 flex-1">
                    <p className="text-sm font-bold text-white">{p.nama}</p>
                    <p className="text-[11px] text-gray-500">{p.kategori} · {p.katalog ?? 'Semua katalog'}</p>
                    {!p.tampil && <span className="text-[10px] px-2 py-0.5 rounded bg-gray-500/20 text-gray-400">Diarsipkan · tidak tampil di orang tua</span>}
                    <div className="mt-2 flex flex-wrap gap-2">
                      {p.tampil && <button type="button" onClick={() => setRestok(p)} className={UTAMA}>Restok</button>}
                      <button type="button" onClick={() => setFormProduk(p)} className={KEDUA}>Ubah</button>
                      <button type="button" onClick={() => aturArsip(p, !p.tampil)} className={KEDUA}>{p.tampil ? 'Arsipkan' : 'Aktifkan lagi'}</button>
                      <button type="button" className={`${TOMBOL} text-red-400`}
                        onClick={() => { if (window.confirm(`Hapus ${p.nama}? Riwayat penjualan tetap tersimpan.`)) jalankan(() => apiFetch(`/api/seragam/produk/${p.id}`, { method: 'DELETE' }), 'Produk dihapus.'); }}>
                        Hapus
                      </button>
                    </div>
                  </div>
                </div>
                <table className="w-full text-xs mt-3">
                  <thead><tr className="text-gray-500 text-left"><th>Ukuran</th><th className="text-right">Harga</th><th className="text-right">Stok</th><th className="text-right">Dipesan</th><th className="text-right">Tersedia</th></tr></thead>
                  <tbody>
                    {p.ukuran.map((u) => (
                      <tr key={u.id} className="border-t border-gray-700/30 text-gray-300">
                        <td className="py-1">{u.label}<span className="block text-[10px] text-gray-500">{u.detail.map((d) => `${d.nama} ${d.cm} cm`).join(' · ')}</span></td>
                        <td className="text-right">{fmt(u.harga)}</td>
                        <td className="text-right">{u.stok}</td>
                        <td className="text-right">{u.dipesan}</td>
                        <td className={`text-right font-semibold ${u.stok - u.dipesan > 0 ? 'text-emerald-400' : 'text-red-400'}`}>{Math.max(0, u.stok - u.dipesan)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            ))}
          </div>
        </div>
      )}

      {tab === 'pengaturan' && <AturanPemesanan />}

      {formProduk && produk && (
        <FormProduk
          awal={formProduk === 'baru' ? null : formProduk}
          katalog={produk.katalog}
          onTutup={() => setFormProduk(null)}
          onSelesai={() => { setFormProduk(null); muat(); }}
        />
      )}
      {restok && <FormRestok produk={restok} onTutup={() => setRestok(null)} onSelesai={() => { setRestok(null); muat(); }} />}
      {proses && produk && (
        <FormProses
          pesanan={proses === 'langsung' ? null : proses}
          produk={produk.produk}
          onTutup={() => setProses(null)}
          onSelesai={() => { setProses(null); muat(); }}
        />
      )}
    </div>
  );
}

const isiProduk = (p: Produk, ubah: { tampil?: boolean; tambah?: Record<number, number> }) => ({
  nama: p.nama, kategori: p.kategori, deskripsi: p.deskripsi ?? '', katalog: p.katalog, tampil: ubah.tampil ?? p.tampil,
  ukuran: p.ukuran.map((u) => ({ id: u.id, label: u.label, harga: u.harga, stok: u.stok + (ubah.tambah?.[u.id] ?? 0), detail: u.detail })),
});

function FormRestok({ produk, onTutup, onSelesai }: { produk: Produk; onTutup: () => void; onSelesai: () => void }) {
  const { showToast } = useToast();
  const [tambah, setTambah] = useState<Record<number, string>>({});
  const [sibuk, setSibuk] = useState(false);
  const angka = (id: number) => Math.max(0, Math.floor(Number(tambah[id]) || 0));

  const simpan = async () => {
    if (!produk.ukuran.some((u) => angka(u.id) > 0)) { showToast('Isi jumlah barang yang masuk.', 'error'); return; }
    setSibuk(true);
    try {
      // Stok dibaca ulang tepat sebelum disimpan: penjualan selagi jendela ini terbuka tidak tertimpa.
      const baru = (await apiFetch<DataProduk>('/api/seragam/produk')).produk.find((p) => p.id === produk.id);
      if (!baru) throw new Error('Produk sudah tidak ada.');
      const peta = Object.fromEntries(baru.ukuran.map((u) => [u.id, angka(u.id)]));
      await apiFetch(`/api/seragam/produk/${baru.id}`, { method: 'PUT', body: JSON.stringify(isiProduk(baru, { tambah: peta })) });
      showToast('Stok ditambahkan.');
      onSelesai();
    } catch (e) {
      showToast(e instanceof Error ? e.message : 'Gagal menyimpan.', 'error');
      setSibuk(false);
    }
  };

  return (
    <Jendela judul={`Restok ${produk.nama}`} onTutup={onTutup}>
      <table className="w-full text-xs">
        <thead><tr className="text-gray-500 text-left"><th>Ukuran</th><th>Stok sekarang</th><th>Barang masuk</th><th className="text-right">Stok jadi</th></tr></thead>
        <tbody>
          {produk.ukuran.map((u) => (
            <tr key={u.id} className="border-t border-gray-700/30 text-gray-300">
              <td className="py-1.5">{u.label}</td>
              <td>{u.stok}</td>
              <td><input type="number" min={0} value={tambah[u.id] ?? ''} placeholder="0" onChange={(e) => setTambah((l) => ({ ...l, [u.id]: e.target.value }))} className={`${ISIAN} w-24`} aria-label={`Barang masuk ukuran ${u.label}`} /></td>
              <td className="text-right font-semibold text-white">{u.stok + angka(u.id)}</td>
            </tr>
          ))}
        </tbody>
      </table>
      <div className="flex justify-end gap-2 mt-3">
        <button type="button" onClick={onTutup} className={KEDUA}>Batal</button>
        <button type="button" onClick={simpan} disabled={sibuk} className={UTAMA}>Tambahkan stok</button>
      </div>
    </Jendela>
  );
}

function DaftarPesanan({ data, sandbox, onProses, onLangsung, onBatal, onHapus, onContoh }: {
  data: Pesanan[]; sandbox: boolean; onProses: (p: Pesanan) => void; onLangsung: () => void;
  onBatal: (p: Pesanan) => void; onHapus: (p: Pesanan) => void; onContoh: () => void;
}) {
  const [saring, setSaring] = useState<Status | 'semua'>('menunggu');
  const [cari, setCari] = useState('');
  const q = cari.trim().toLowerCase();
  const tampil = data.filter((p) => (saring === 'semua' || p.status === saring) && (!q || p.kode.toLowerCase().includes(q) || p.namaSiswa.toLowerCase().includes(q)));
  return (
    <div className={KARTU}>
      <div className="flex flex-wrap items-center gap-2 mb-3">
        <select value={saring} onChange={(e) => setSaring(e.target.value as Status | 'semua')} className={`${ISIAN} w-44`}>
          <option value="menunggu">Menunggu datang</option>
          <option value="selesai">Selesai</option>
          <option value="hangus">Hangus</option>
          <option value="batal">Dibatalkan</option>
          <option value="semua">Semua</option>
        </select>
        <input value={cari} onChange={(e) => setCari(e.target.value)} placeholder="Cari kode pesanan / nama siswa" className={`${ISIAN} w-64`} />
        <div className="flex-1" />
        {sandbox && <button type="button" onClick={onContoh} className={KEDUA}>Buat pesanan contoh</button>}
        <button type="button" onClick={onLangsung} className={UTAMA}>Catat pembelian langsung</button>
      </div>
      <div className="overflow-x-auto">
        <table className="w-full text-xs">
          <thead>
            <tr className="border-b border-gray-700/50 text-gray-400 text-left">
              <th className="pb-2">Kode</th><th className="pb-2">Siswa</th><th className="pb-2">Barang</th><th className="pb-2">Dipesan</th><th className="pb-2">Batas datang</th><th className="pb-2">Status</th><th className="pb-2" />
            </tr>
          </thead>
          <tbody>
            {tampil.map((p) => (
              <tr key={p.id} className="border-b border-gray-700/30 text-gray-300 align-top">
                <td className="py-2 font-mono font-semibold text-white">{p.kode}</td>
                <td className="py-2">{p.namaSiswa}<span className="block text-[10px] text-gray-500">{p.kelas ?? ''}</span></td>
                <td className="py-2">
                  {p.item.map((i, n) => <span key={n} className="block">{i.jumlah}× {i.namaProduk} ({i.ukuran})</span>)}
                  <span className="text-[10px] text-gray-500">{fmt(p.item.reduce((t, i) => t + i.harga * i.jumlah, 0))}{p.catatan ? ` · ${p.catatan}` : ''}</span>
                </td>
                <td className="py-2">{waktu(p.dibuatAt)}</td>
                <td className="py-2">{p.status === 'menunggu' ? waktu(p.kedaluwarsaAt) : '-'}</td>
                <td className="py-2">
                  <span className={`px-2 py-0.5 rounded text-[10px] font-semibold ${LABEL_STATUS[p.status].kelas}`}>{LABEL_STATUS[p.status].teks}</span>
                  {p.tagihanKode && <span className="block text-[10px] text-gray-500 mt-0.5">{p.tagihanKode}{p.tagihanStatus === 'Lunas' ? ' · lunas' : ''}</span>}
                  {p.perluDikirim && <span className="block text-[10px] text-amber-400">menunggu terkirim</span>}
                </td>
                <td className="py-2 text-right whitespace-nowrap space-x-2">
                  {(p.status === 'menunggu' || p.status === 'hangus') && <button type="button" onClick={() => onProses(p)} className={UTAMA}>Proses</button>}
                  {(p.status === 'menunggu' || p.status === 'selesai') && <button type="button" onClick={() => onBatal(p)} className={KEDUA}>Batalkan</button>}
                  {p.status !== 'menunggu' && <button type="button" onClick={() => onHapus(p)} title="Hapus dari daftar" aria-label="Hapus dari daftar" className="text-gray-500 hover:text-red-400 align-middle"><Trash2 className="w-4 h-4" /></button>}
                </td>
              </tr>
            ))}
            {tampil.length === 0 && <tr><td colSpan={7} className="py-8 text-center text-gray-400">Tidak ada pesanan.</td></tr>}
          </tbody>
        </table>
      </div>
    </div>
  );
}

function FormProses({ pesanan, produk, onTutup, onSelesai }: { pesanan: Pesanan | null; produk: Produk[]; onTutup: () => void; onSelesai: () => void }) {
  const { showToast } = useToast();
  const [siswa, setSiswa] = useState<StudentDto[]>([]);
  const [studentId, setStudentId] = useState<number | null>(null);
  const [baris, setBaris] = useState<{ ukuranId: number; jumlah: number }[]>(
    () => pesanan?.item.map((i) => ({ ukuranId: i.ukuranId ?? 0, jumlah: i.jumlah })) ?? [{ ukuranId: 0, jumlah: 1 }],
  );
  const [catatan, setCatatan] = useState('');
  const [sibuk, setSibuk] = useState(false);

  useEffect(() => {
    if (!pesanan) fetchStudents().then((d) => setSiswa(d.filter((s) => s.status === 'Aktif'))).catch(() => showToast('Gagal memuat siswa.', 'error'));
  }, [pesanan, showToast]);

  const peta = useMemo(() => new Map(produk.flatMap((p) => p.ukuran.map((u) => [u.id, { ...u, nama: p.nama }] as const))), [produk]);
  const total = baris.reduce((t, b) => t + (peta.get(b.ukuranId)?.harga ?? 0) * b.jumlah, 0);
  const ubah = (n: number, isi: Partial<{ ukuranId: number; jumlah: number }>) => setBaris((lama) => lama.map((b, i) => (i === n ? { ...b, ...isi } : b)));

  const simpan = async () => {
    const sah = baris.filter((b) => b.ukuranId && b.jumlah > 0);
    if (!pesanan && !studentId) { showToast('Pilih siswa dulu.', 'error'); return; }
    if (!sah.length) { showToast('Isi minimal satu barang.', 'error'); return; }
    setSibuk(true);
    try {
      const url = pesanan ? `/api/seragam/pesanan/${pesanan.id}/konfirmasi` : '/api/seragam/pesanan/langsung';
      await apiFetch(url, { method: 'POST', body: JSON.stringify({ studentId, baris: sah, catatan }) });
      showToast('Tersimpan. Tagihan dibuat; pembayarannya dicatat di menu Terima Pembayaran.');
      onSelesai();
    } catch (e) {
      showToast(pesanGalat(e, 'Gagal menyimpan.'), 'error');
      setSibuk(false);
    }
  };

  return (
    <Jendela judul={pesanan ? `Proses ${pesanan.kode} - ${pesanan.namaSiswa}` : 'Catat pembelian langsung'} onTutup={onTutup}>
      <div className="space-y-3">
        {!pesanan && <StudentSearchSelect students={siswa} value={studentId} onChange={setStudentId} placeholder="Cari nama / NIS siswa" />}
        <p className="text-[11px] text-gray-500">Sesuaikan dengan hasil fitting: ukuran dan jumlah boleh diubah sebelum disimpan.</p>
        {baris.map((b, n) => (
          <div key={n} className="flex gap-2 items-center">
            <select value={b.ukuranId} onChange={(e) => ubah(n, { ukuranId: Number(e.target.value) })} className={ISIAN}>
              <option value={0}>Pilih barang dan ukuran...</option>
              {produk.map((p) => (
                <optgroup key={p.id} label={p.nama}>
                  {p.ukuran.map((u) => <option key={u.id} value={u.id}>{p.nama} - {u.label} (stok {u.stok}) · {fmt(u.harga)}</option>)}
                </optgroup>
              ))}
            </select>
            <input type="number" min={1} value={b.jumlah} onChange={(e) => ubah(n, { jumlah: Math.max(1, Number(e.target.value) || 1) })} className={`${ISIAN} w-20`} aria-label="Jumlah" />
            <button type="button" onClick={() => setBaris((l) => l.filter((_, i) => i !== n))} aria-label="Hapus baris" className="text-gray-500 hover:text-red-400"><Trash2 className="w-4 h-4" /></button>
          </div>
        ))}
        <button type="button" onClick={() => setBaris((l) => [...l, { ukuranId: 0, jumlah: 1 }])} className={KEDUA}>+ Barang</button>
        <input value={catatan} onChange={(e) => setCatatan(e.target.value)} placeholder="Catatan (opsional, mis. hasil ukur)" maxLength={300} className={ISIAN} />
        <div className="flex items-center justify-between">
          <p className="text-sm font-bold text-white">Total {fmt(total)}</p>
          <div className="flex gap-2">
            <button type="button" onClick={onTutup} className={KEDUA}>Batal</button>
            <button type="button" onClick={simpan} disabled={sibuk} className={UTAMA}>Simpan &amp; buat tagihan</button>
          </div>
        </div>
      </div>
    </Jendela>
  );
}

interface BarisUkuran { id: number | null; label: string; harga: string; stok: string; cm: string[] }

function FormProduk({ awal, katalog, onTutup, onSelesai }: { awal: Produk | null; katalog: string[]; onTutup: () => void; onSelesai: () => void }) {
  const { showToast } = useToast();
  const kolomAwal = useMemo(() => {
    const nama = awal ? [...new Set(awal.ukuran.flatMap((u) => u.detail.map((d) => d.nama)))] : [];
    return nama.length ? nama : ['Lebar dada', 'Panjang baju'];
  }, [awal]);
  const [nama, setNama] = useState(awal?.nama ?? '');
  const [kategori, setKategori] = useState(awal?.kategori ?? '');
  const [kat, setKat] = useState(awal?.katalog ?? '');
  const [deskripsi, setDeskripsi] = useState(awal?.deskripsi ?? '');
  const [tampil, setTampil] = useState(awal?.tampil ?? true);
  const [foto, setFoto] = useState<File | null>(null);
  const [kolom, setKolom] = useState<string[]>(kolomAwal);
  const [baris, setBaris] = useState<BarisUkuran[]>(() =>
    awal?.ukuran.map((u) => ({ id: u.id, label: u.label, harga: String(u.harga), stok: String(u.stok), cm: kolomAwal.map((k) => String(u.detail.find((d) => d.nama === k)?.cm ?? '')) }))
    ?? ['S', 'M', 'L', 'XL'].map((label) => ({ id: null, label, harga: '', stok: '0', cm: kolomAwal.map(() => '') })));
  const [sibuk, setSibuk] = useState(false);

  const ubah = (n: number, isi: Partial<BarisUkuran>) => setBaris((lama) => lama.map((b, i) => (i === n ? { ...b, ...isi } : b)));
  const ubahCm = (n: number, k: number, nilai: string) => ubah(n, { cm: kolom.map((_, i) => (i === k ? nilai : baris[n].cm[i] ?? '')) });

  const simpan = async () => {
    setSibuk(true);
    try {
      const blob = foto ? await kecilkanFoto(foto) : null;
      const isi = {
        nama, kategori, deskripsi, katalog: kat || null, tampil,
        ukuran: baris.filter((b) => b.label.trim()).map((b) => ({
          id: b.id, label: b.label, harga: Number(b.harga) || 0, stok: Number(b.stok) || 0,
          detail: kolom.map((k, i) => ({ nama: k.trim(), cm: Number(String(b.cm[i] ?? '').replace(',', '.')) })).filter((d) => d.nama && d.cm > 0),
        })),
      };
      const hasil = await apiFetch<{ id: number }>(awal ? `/api/seragam/produk/${awal.id}` : '/api/seragam/produk', { method: awal ? 'PUT' : 'POST', body: JSON.stringify(isi) });
      if (blob) {
        await apiFetch(`/api/seragam/produk/${hasil.id}/foto`, { method: 'PUT', body: blob, headers: { 'Content-Type': 'image/jpeg' } });
      }
      showToast('Produk disimpan.');
      onSelesai();
    } catch (e) {
      showToast(e instanceof Error ? e.message : 'Gagal menyimpan produk.', 'error');
      setSibuk(false);
    }
  };

  return (
    <Jendela judul={awal ? 'Ubah produk' : 'Tambah produk'} onTutup={onTutup}>
      <div className="space-y-3">
        <div className="grid grid-cols-2 gap-2">
          <input value={nama} onChange={(e) => setNama(e.target.value)} placeholder="Nama produk (mis. Batik SD)" maxLength={100} className={ISIAN} />
          <input value={kategori} onChange={(e) => setKategori(e.target.value)} placeholder="Kategori (mis. Senin, Batik)" maxLength={40} list="saran-kategori" className={ISIAN} />
          <datalist id="saran-kategori">{SARAN_KATEGORI.map((k) => <option key={k} value={k} />)}</datalist>
          <select value={kat} onChange={(e) => setKat(e.target.value)} className={ISIAN}>
            <option value="">Semua katalog</option>
            {[...new Set([...katalog, ...(kat ? [kat] : [])])].map((k) => <option key={k} value={k}>Hanya {k}</option>)}
          </select>
          <label className="block text-xs text-gray-300">Foto produk (gambar, opsional){awal?.fotoNama ? ' · pilih file untuk mengganti' : ''}
            <input type="file" accept="image/*" onChange={(e) => setFoto(e.target.files?.[0] ?? null)} className="block mt-1 text-xs text-gray-400" />
          </label>
        </div>
        <textarea value={deskripsi} onChange={(e) => setDeskripsi(e.target.value)} placeholder="Deskripsi (opsional)" maxLength={600} rows={2} className={ISIAN} />
        <label className="flex items-center gap-2 text-xs text-gray-300"><input type="checkbox" checked={tampil} onChange={(e) => setTampil(e.target.checked)} />Tampilkan ke orang tua (hilangkan centang = diarsipkan)</label>

        <div className="overflow-x-auto">
          <table className="text-xs w-full">
            <thead>
              <tr className="text-gray-400 text-left">
                <th className="pr-2">Ukuran</th><th className="pr-2">Harga (Rp)</th><th className="pr-2">Stok</th>
                {kolom.map((k, i) => (
                  <th key={i} className="pr-2">
                    <input value={k} onChange={(e) => setKolom((l) => l.map((x, n) => (n === i ? e.target.value : x)))} maxLength={30} className={`${ISIAN} w-28`} aria-label="Nama ukuran badan" />
                    <span className="text-[10px] text-gray-500">cm</span>
                    <button type="button" aria-label={`Hapus kolom ${k || i + 1}`} title="Hapus kolom ini" className="ml-2 align-middle text-gray-500 hover:text-red-400"
                      onClick={() => { setKolom((l) => l.filter((_, n) => n !== i)); setBaris((l) => l.map((b) => ({ ...b, cm: b.cm.filter((_, n) => n !== i) }))); }}>
                      <Trash2 className="w-3.5 h-3.5 inline" />
                    </button>
                  </th>
                ))}
                <th />
              </tr>
            </thead>
            <tbody>
              {baris.map((b, n) => (
                <tr key={n}>
                  <td className="pr-2 py-1"><input value={b.label} onChange={(e) => ubah(n, { label: e.target.value })} maxLength={20} className={`${ISIAN} w-16`} aria-label="Ukuran" /></td>
                  <td className="pr-2"><input type="number" min={0} value={b.harga} onChange={(e) => ubah(n, { harga: e.target.value })} className={`${ISIAN} w-28`} aria-label="Harga" /></td>
                  <td className="pr-2"><input type="number" min={0} value={b.stok} onChange={(e) => ubah(n, { stok: e.target.value })} className={`${ISIAN} w-20`} aria-label="Stok" /></td>
                  {kolom.map((_, i) => (
                    <td key={i} className="pr-2"><input inputMode="decimal" value={b.cm[i] ?? ''} onChange={(e) => ubahCm(n, i, e.target.value)} className={`${ISIAN} w-28`} aria-label={`${kolom[i]} cm`} /></td>
                  ))}
                  <td><button type="button" onClick={() => setBaris((l) => l.filter((_, i) => i !== n))} aria-label="Hapus ukuran" className="text-gray-500 hover:text-red-400"><Trash2 className="w-4 h-4" /></button></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
        <div className="flex gap-2">
          <button type="button" onClick={() => setBaris((l) => [...l, { id: null, label: '', harga: l.at(-1)?.harga ?? '', stok: '0', cm: kolom.map(() => '') }])} className={KEDUA}>+ Ukuran</button>
          {kolom.length < 8 && <button type="button" onClick={() => setKolom((l) => [...l, ''])} className={KEDUA}>+ Kolom cm</button>}
          <div className="flex-1" />
          <button type="button" onClick={onTutup} className={KEDUA}>Batal</button>
          <button type="button" onClick={simpan} disabled={sibuk} className={UTAMA}>Simpan</button>
        </div>
      </div>
    </Jendela>
  );
}

function AturanPemesanan() {
  const { showToast } = useToast();
  const [p, setP] = useState<Pengaturan | null>(null);
  useEffect(() => {
    apiFetch<Pengaturan>('/api/seragam/pengaturan').then(setP).catch((e) => showToast(pesanGalat(e, 'Gagal memuat aturan.'), 'error'));
  }, [showToast]);
  if (!p) return <p className="text-xs text-gray-500">Memuat...</p>;

  const angka = (kunci: 'masaHariKerja' | 'maksBarang' | 'maksPesananAktif' | 'sembunyikanSetelahHari', label: string, bantuan: string, min: number) => (
    <label className="block">
      <span className="text-xs text-gray-300">{label}</span>
      <input type="number" min={min} value={p[kunci]} onChange={(e) => setP({ ...p, [kunci]: Number(e.target.value) })} className={`${ISIAN} w-28 block mt-1`} />
      <span className="text-[10px] text-gray-500">{bantuan}</span>
    </label>
  );
  const simpan = async () => {
    try { setP(await apiFetch<Pengaturan>('/api/seragam/pengaturan', { method: 'PUT', body: JSON.stringify(p) })); showToast('Aturan disimpan.'); }
    catch (e) { showToast(pesanGalat(e, 'Gagal menyimpan.'), 'error'); }
  };

  return (
    <div className={`${KARTU} max-w-2xl space-y-3`}>
      {angka('masaHariKerja', 'Batas datang (hari kerja)', 'Pesanan yang tidak dikonfirmasi sampai akhir hari kerja ke-n hangus dan stoknya kembali. Libur di kalender akademik tidak dihitung.', 1)}
      <label className="flex items-center gap-2 text-xs text-gray-300"><input type="checkbox" checked={p.sabtuKerja} onChange={(e) => setP({ ...p, sabtuKerja: e.target.checked })} />Sabtu dihitung hari kerja</label>
      {angka('maksBarang', 'Maksimal barang per pesanan', 'Jumlah seluruh barang dalam satu pesanan.', 1)}
      {angka('maksPesananAktif', 'Maksimal pesanan menunggu per anak', 'Mencegah satu anak menahan stok lewat banyak pesanan.', 1)}
      {angka('sembunyikanSetelahHari', 'Bersihkan daftar pesanan hangus/batal setelah (hari)', '0 = tidak pernah otomatis; hapus manual lewat ikon tempat sampah.', 0)}
      <label className="block">
        <span className="text-xs text-gray-300">Petunjuk untuk orang tua setelah memesan</span>
        <textarea value={p.instruksi} onChange={(e) => setP({ ...p, instruksi: e.target.value })} rows={3} maxLength={500} className={`${ISIAN} mt-1`} />
      </label>
      <p className="text-[11px] text-amber-400">Pembayaran lewat QR belum tersedia: orang tua melihat tagihannya di aplikasi dan membayar di loket Keuangan.</p>
      <button type="button" onClick={simpan} className={UTAMA}>Simpan aturan</button>
    </div>
  );
}
