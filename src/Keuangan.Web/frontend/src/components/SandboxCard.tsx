// Mode developer tanpa pindah mode (2026-12-05): Launcher membuka SALINAN Keuangan kedua di jendela terpisah dengan database sandbox (Keuangan-Dev),
// tanpa sambungan ke server sekolah. Server asli tetap berjalan seperti biasa. Hanya ada di aplikasi desktop (jembatan pesan WebView2).
const jembatan = () => (window as unknown as { chrome?: { webview?: { postMessage(pesan: unknown): void } } }).chrome?.webview;

export function SandboxCard() {
  const ada = jembatan() !== undefined;
  return (
    <div className="bg-dark-800 rounded-xl border border-gray-700/50 p-5">
      <h3 className="text-sm font-bold text-white mb-2">Mode Developer (Sandbox)</h3>
      <p className="text-xs text-gray-400 mb-3">
        Membuka jendela uji dengan database terpisah dan kosong: semua menu bisa dicoba, data palsu boleh sebanyak apa pun. Data asli tidak tersentuh,
        tidak ada yang dikirim ke server sekolah, dan server Keuangan yang sedang jalan tidak terganggu.
      </p>
      {ada ? (
        <div className="flex flex-wrap gap-2">
          <button type="button" onClick={() => jembatan()?.postMessage({ type: 'sandbox-buka' })} className="px-3 py-2 rounded-lg bg-amber-600 text-white hover:bg-amber-700 text-xs font-medium">
            Buka jendela sandbox
          </button>
          <button type="button" onClick={() => jembatan()?.postMessage({ type: 'sandbox-kosongkan' })} className="px-3 py-2 rounded-lg border border-gray-700 text-gray-300 text-xs">
            Kosongkan sandbox
          </button>
        </div>
      ) : (
        <p className="text-xs text-gray-500">Tersedia di aplikasi Keuangan desktop.</p>
      )}
    </div>
  );
}
