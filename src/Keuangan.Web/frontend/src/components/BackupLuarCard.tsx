import { useEffect, useState } from 'react';
import { CloudUpload, ShieldAlert } from 'lucide-react';
import { useToast } from '../contexts/ToastContext';
import { fetchBackupAwan, simpanSandiBackup, kirimBackupAwan, ApiError, type BackupAwanStatus } from '../api';

const PANJANG_MIN = 16;

// Backup di luar PC: salinan database terkunci kata sandi dititipkan ke server sekali sehari (lihat BackupAwanService.cs).
export function BackupLuarCard() {
  const { showToast } = useToast();
  const [status, setStatus] = useState<BackupAwanStatus | null>(null);
  const [sandi, setSandi] = useState('');
  const [ulang, setUlang] = useState('');
  const [ubah, setUbah] = useState(false);
  const [sibuk, setSibuk] = useState(false);

  async function muat() {
    try { setStatus(await fetchBackupAwan()); } catch { /* kartu disembunyikan bila server lama */ }
  }
  useEffect(() => { muat(); }, []);

  const pesanGalat = (err: unknown, cadangan: string) => (err instanceof ApiError ? err.message : cadangan);

  async function kirim() {
    setSibuk(true);
    try { await kirimBackupAwan(); showToast('Backup luar terkirim.'); }
    catch (err) { showToast(pesanGalat(err, 'Backup luar gagal dikirim.'), 'error'); }
    finally { setSibuk(false); await muat(); }
  }

  async function simpan() {
    if (sandi.trim().length < PANJANG_MIN) { showToast(`Kata sandi minimal ${PANJANG_MIN} karakter.`, 'error'); return; }
    if (sandi !== ulang) { showToast('Kedua kata sandi tidak sama.', 'error'); return; }
    setSibuk(true);
    try {
      await simpanSandiBackup(sandi);
      setSandi(''); setUlang(''); setUbah(false);
      showToast('Kata sandi disimpan.');
    } catch (err) {
      showToast(pesanGalat(err, 'Gagal menyimpan kata sandi.'), 'error');
      setSibuk(false);
      return;
    }
    await kirim();
  }

  if (!status) return null;
  const isian = !status.adaSandi || ubah;
  const kelasIsian = 'bg-dark-900 border border-gray-700 rounded-lg px-3 py-2 text-xs text-gray-200 w-64';

  return (
    <div className="bg-dark-800 rounded-xl border border-gray-700/50 p-5 mt-4">
      <h3 className="text-sm font-bold text-white mb-1">Backup Luar (di luar PC ini)</h3>
      <p className="text-[10px] text-gray-500 mb-3">
        Sekali sehari salinan database dikunci dengan kata sandi lalu dikirim ke server. Server tidak mengetahui kata sandinya:
        <b> bila kata sandi hilang, salinan tidak bisa dibuka</b>. Catat dan simpan di tempat terpisah dari PC ini.
      </p>
      {!status.aktif && <p className="text-xs text-amber-300 mb-2">Tidak aktif pada mode uji coba atau saat sinkronisasi dimatikan.</p>}
      {status.aktif && !status.adaSandi && (
        <p className="text-xs text-amber-300 mb-2 flex items-center gap-1.5"><ShieldAlert className="w-4 h-4" />Belum aktif: data Keuangan saat ini hanya ada di PC ini.</p>
      )}
      {status.adaSandi && (
        <p className="text-xs text-gray-300 mb-2">
          Terakhir berhasil: <b>{status.berhasilUtc ? new Date(status.berhasilUtc).toLocaleString('id-ID') : 'belum pernah'}</b>
          {status.galat && <span className="text-red-400"> - {status.galat}</span>}
        </p>
      )}
      {isian ? (
        <div className="flex flex-wrap items-center gap-2">
          <input type="password" autoComplete="new-password" value={sandi} onChange={(e) => setSandi(e.target.value)} placeholder={`Kata sandi (min. ${PANJANG_MIN} karakter)`} className={kelasIsian} />
          <input type="password" autoComplete="new-password" value={ulang} onChange={(e) => setUlang(e.target.value)} placeholder="Ulangi kata sandi" className={kelasIsian} />
          <button onClick={simpan} disabled={sibuk} className="px-3 py-2 rounded-lg bg-emerald-600 text-white hover:bg-emerald-700 text-xs font-medium disabled:opacity-50">Simpan &amp; kirim</button>
          {ubah && <button onClick={() => setUbah(false)} className="px-3 py-2 rounded-lg border border-gray-700 text-gray-300 text-xs">Batal</button>}
        </div>
      ) : (
        <div className="flex flex-wrap gap-2">
          <button onClick={kirim} disabled={sibuk || !status.aktif} className="flex items-center gap-1.5 px-3 py-2 rounded-lg bg-emerald-600 text-white hover:bg-emerald-700 text-xs font-medium disabled:opacity-50"><CloudUpload className="w-3.5 h-3.5" />Kirim sekarang</button>
          <button onClick={() => setUbah(true)} className="px-3 py-2 rounded-lg border border-gray-700 text-gray-300 text-xs">Ganti kata sandi</button>
        </div>
      )}
    </div>
  );
}
