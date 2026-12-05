// Pengiriman aman (2026-12-04), pasangan Services/SimpanAman.cs: setiap penyimpanan diberi nomor unik (Idempotency-Key). Bila koneksi putus atau
// server sedang restart, dikirim ulang sendiri dengan nomor yang SAMA (server tidak mencatat dua kali). Bila tetap gagal, nomor disimpan sehingga
// menekan Simpan lagi dengan isian yang sama juga tidak menggandakan.
import { ApiError } from './apiError.ts';

export const JEDA_ULANG_MS = [2000, 4000, 8000, 15000, 30000]; // total sekitar 1 menit: cukup untuk restart saat update
const UMUR_KUNCI_MS = 30 * 60 * 1000;
const tertunda = new Map<string, { kunci: string; dibuat: number }>();

export const PESAN_BELUM_PASTI =
  'Sambungan ke server terputus, jadi belum pasti tersimpan. Isian tidak dihapus: tekan Simpan lagi setelah tersambung (isian yang sama tidak akan tercatat dua kali). Bila isian diubah atau halaman dimuat ulang, periksa riwayat dulu.';

function sidik(url: string, o: RequestInit): string {
  const b = o.body;
  let isi = typeof b === 'string' ? b : '';
  if (typeof Blob !== 'undefined' && b instanceof Blob) isi = `berkas=${b.size}`;
  if (typeof FormData !== 'undefined' && b instanceof FormData) {
    isi = [...b.entries()].map(([k, v]) => (typeof v === 'string' ? `${k}=${v}` : `${k}=${v.name}:${v.size}:${v.lastModified}`)).join('&');
  }
  return `${o.method} ${url} ${isi}`;
}

// crypto.randomUUID tidak tersedia di http://<ip-server> (bukan konteks aman), jadi dibuat sendiri.
const kunciBaru = () => Array.from(crypto.getRandomValues(new Uint8Array(16)), (x) => x.toString(16).padStart(2, '0')).join('');

function spanduk(tampil: boolean) {
  if (typeof document === 'undefined') return;
  const ada = document.getElementById('spanduk-sambung');
  if (!tampil) { ada?.remove(); return; }
  if (ada) return;
  const el = document.createElement('div');
  el.id = 'spanduk-sambung';
  el.setAttribute('role', 'status');
  el.textContent = 'Menyambung ulang ke server, mohon tunggu (jangan tutup halaman)...';
  el.style.cssText = 'position:fixed;top:12px;left:50%;transform:translateX(-50%);z-index:9999;background:#b45309;color:#fff;padding:10px 16px;border-radius:8px;font-size:13px;font-weight:600;box-shadow:0 4px 16px rgba(0,0,0,.3)';
  document.body.appendChild(el);
}

export async function kirim<T>(url: string, options: RequestInit, baca: (r: Response) => Promise<T>, jeda: number[] = JEDA_ULANG_MS): Promise<T> {
  const o: RequestInit = { credentials: 'include', ...options };
  const method = (o.method || 'GET').toUpperCase();
  if (method === 'GET' || method === 'HEAD' || url.startsWith('/api/auth')) return baca(await fetch(url, o));

  const s = sidik(url, { ...o, method });
  let t = tertunda.get(s);
  if (!t || Date.now() - t.dibuat > UMUR_KUNCI_MS) { t = { kunci: kunciBaru(), dibuat: Date.now() }; tertunda.set(s, t); }
  const headers = { ...(o.headers as Record<string, string> | undefined), 'Idempotency-Key': t.kunci };
  // Hanya jalur yang dilindungi server yang boleh diulang otomatis (lihat daftar kecuali di SimpanAman.cs).
  const bolehUlang = !/^\/api\/(management|export|dev|pengaturan)\b|va-template|va-import\/preview/.test(url);

  try {
    for (let i = 0; ; i++) {
      try {
        const r = await fetch(url, { ...o, method, headers });
        if (r.status === 502 || r.status === 503 || r.status === 504) throw new Error(`HTTP ${r.status}`);
        const hasil = await baca(r); // putus saat membaca jawaban juga diulang
        tertunda.delete(s);
        return hasil;
      } catch {
        if (!bolehUlang || i >= jeda.length) throw new ApiError(PESAN_BELUM_PASTI, 0);
        spanduk(true);
        await new Promise((ok) => setTimeout(ok, jeda[i]));
      }
    }
  } finally {
    spanduk(false);
  }
}
