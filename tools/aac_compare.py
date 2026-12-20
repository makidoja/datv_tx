"""Compare FFmpeg builds' native AAC encoder on a bass-heavy stereo test track, using DATV-TX's settings."""
import subprocess, sys, numpy as np, os

def make_track(path, sr=48000, secs=12):
    t = np.arange(int(sr * secs)) / sr
    rng = np.random.default_rng(1)
    notes = [55.0, 55.0, 73.42, 82.41, 65.41, 55.0, 98.0, 82.41]
    bass = np.zeros_like(t)
    beat = 60 / 120 / 2
    for i, f in enumerate(notes * 6):
        a, b = int(i * beat * sr), int((i + 1) * beat * sr)
        if a >= len(t): break
        tt = t[a:b] - t[a]
        x = 2 * ((tt * f) % 1) - 1                    # sawtooth bass
        x = np.convolve(x, np.ones(24) / 24, 'same')  # soften
        bass[a:b] = x * np.exp(-tt * 3)
    kick = np.zeros_like(t)
    for k in np.arange(0, secs, 0.5):
        a = int(k * sr); n = int(0.15 * sr); tt = np.arange(n) / sr
        seg = np.sin(2 * np.pi * (50 + 80 * np.exp(-tt * 30)) * tt) * np.exp(-tt * 18)
        kick[a:a + n][:len(seg[:len(kick) - a])] += seg[:len(kick) - a]
    vib = 220 * (1 + 0.01 * np.sin(2 * np.pi * 5 * t))
    ph = 2 * np.pi * np.cumsum(vib) / sr
    vox = sum(np.sin(h * ph) / h for h in range(1, 8)) * (0.5 + 0.5 * np.sin(2 * np.pi * 0.25 * t) ** 2)
    hat = rng.standard_normal(len(t)) * (np.mod(t, 0.25) < 0.03)
    hat = np.diff(hat, prepend=0) * 0.15
    L = 0.55 * bass + 0.5 * kick + 0.25 * vox + 0.6 * hat
    R = 0.55 * np.roll(bass, 30) + 0.5 * kick + 0.15 * vox + 0.3 * hat
    st = np.stack([L, R], 1)
    st = st / np.max(np.abs(st)) * 0.89
    (st * 32767).astype('<i2').tofile(path)

def read(ff, path, sr):
    raw = subprocess.run([ff, '-v', 'error', '-i', path, '-f', 's16le', '-ac', '2', '-ar', str(sr), '-'], capture_output=True).stdout
    return np.frombuffer(raw, '<i2').reshape(-1, 2).astype(float) / 32768

def band(x, sr, lo, hi):
    X = np.fft.rfft(x, axis=0); f = np.fft.rfftfreq(len(x), 1 / sr)
    X[(f < lo) | (f > hi)] = 0
    return np.fft.irfft(X, len(x), axis=0)

def snr(ref, out, sr, lo=0, hi=1e9):
    n = min(len(ref), len(out))
    # align (encoder delay)
    best, lag = None, 0
    for d in range(-3000, 3001, 1):
        a = ref[max(0, -d):n - max(0, d), 0][:20000]; b = out[max(0, d):n - max(0, -d), 0][:20000]
        if len(a) < 1000: continue
        c = np.dot(a, b)
        if best is None or c > best: best, lag = c, d
    r = ref[max(0, -lag):n - max(0, lag)]; o = out[max(0, lag):n - max(0, -lag)]
    m = min(len(r), len(o)); r, o = r[sr:m - sr], o[sr:m - sr]
    rb, eb = band(r, sr, lo, hi), band(o - r, sr, lo, hi)
    return 10 * np.log10(np.sum(rb ** 2) / max(np.sum(eb ** 2), 1e-12))

builds = [b for b in sys.argv[1:] if os.path.exists(b)]
ref48 = '/tmp/ref.raw'
make_track(ref48)
print(f"{'build':<34}{'bitrate':>8}{'rate':>7}{'SNR all':>9}{'SNR 20-250Hz':>14}")
for kb, rate in [(16, 24000), (24, 32000), (32, 32000), (64, 48000)]:
    for ff in builds:
        name = os.path.basename(os.path.dirname(os.path.dirname(ff))) or ff
        ver = subprocess.run([ff, '-version'], capture_output=True, text=True).stdout.split('\n')[0].split(' ')[2][:30]
        out = f'/tmp/o_{kb}.m4a'
        subprocess.run([ff, '-v', 'error', '-y', '-f', 's16le', '-ar', '48000', '-ac', '2', '-i', ref48,
                        '-af', 'aresample=async=1,volume=0dB', '-ar', str(rate), '-acodec', 'aac', '-ac', '2',
                        '-b:a', f'{kb}k', '-aac_is', '0', out], check=True)
        ref = read(ff, ref48.replace('.raw', '.raw'), rate) if False else None
        r = subprocess.run([ff, '-v', 'error', '-f', 's16le', '-ar', '48000', '-ac', '2', '-i', ref48, '-ar', str(rate), '-f', 's16le', '-'], capture_output=True).stdout
        ref = np.frombuffer(r, '<i2').reshape(-1, 2).astype(float) / 32768
        o = read(ff, out, rate)
        print(f"{ver:<34}{kb:>7}k{rate:>7}{snr(ref, o, rate):>9.1f}{snr(ref, o, rate, 20, 250):>14.1f}", flush=True)
