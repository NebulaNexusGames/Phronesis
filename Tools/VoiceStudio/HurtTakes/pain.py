import wave, sys, os
import numpy as np

def read_wav(path):
    with wave.open(path, 'rb') as w:
        sr = w.getframerate(); n = w.getnframes(); ch = w.getnchannels(); sw = w.getsampwidth()
        raw = w.readframes(n)
    if sw != 2:
        raise SystemExit('need 16-bit wav: ' + path)
    a = np.frombuffer(raw, dtype='<i2').astype(np.float32) / 32768.0
    if ch == 2:
        a = a.reshape(-1, 2).mean(axis=1)
    return sr, a

def write_wav(path, sr, x):
    x = np.clip(x, -1.0, 1.0)
    with wave.open(path, 'wb') as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(sr)
        w.writeframes((x * 32767.0).astype('<i2').tobytes())

def trim(x, sr, ratio=0.03, pad=0.005):
    peak = float(np.max(np.abs(x))) if x.size else 0.0
    if peak <= 1e-5:
        return x
    idx = np.nonzero(np.abs(x) > peak * ratio)[0]
    if idx.size == 0:
        return x
    p = int(sr * pad)
    return x[max(0, int(idx[0]) - p): min(len(x), int(idx[-1]) + p + 1)]

def lp(x, cutoff, sr):
    a = 1.0 - np.exp(-2.0 * np.pi * cutoff / sr)
    y = np.empty_like(x); s = 0.0
    for i in range(len(x)):
        s += a * (x[i] - s); y[i] = s
    return y

def hp(x, cutoff, sr):
    return x - lp(x, cutoff, sr)

def biquad(x, kind, f0, q, sr, gain_db=0.0):
    """RBJ biquad: much steeper than the one-pole helpers above."""
    w0 = 2.0 * np.pi * f0 / sr
    cw = np.cos(w0)
    sw = np.sin(w0)
    alpha = sw / (2.0 * q)
    a0 = 1.0 + alpha
    if kind == 'bp':
        b0 = alpha; b1 = 0.0; b2 = -alpha
    elif kind == 'hp':
        b0 = (1.0 + cw) / 2.0; b1 = -(1.0 + cw); b2 = (1.0 + cw) / 2.0
    else:
        b0 = (1.0 - cw) / 2.0; b1 = 1.0 - cw; b2 = (1.0 - cw) / 2.0
    b0 /= a0; b1 /= a0; b2 /= a0
    a1 = (-2.0 * cw) / a0
    a2 = (1.0 - alpha) / a0
    y = np.empty_like(x)
    x1 = x2 = y1 = y2 = 0.0
    for i in range(len(x)):
        v = b0 * x[i] + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2
        x2 = x1; x1 = x[i]; y2 = y1; y1 = v
        y[i] = v
    return y

def bp(x, lo, hi, sr):
    mid = (lo * hi) ** 0.5
    q = max(0.7, mid / max(1.0, hi - lo))
    return biquad(x, 'bp', mid, q, sr) * 1.6

def noise(n, seed):
    return np.random.default_rng(seed).standard_normal(n).astype(np.float32)

def build(src, out, onset, peak, tail, gasp, tremor, drive, air_amt, seed, squeeze=1.0):
    sr, x = read_wav(src)
    x = trim(x, sr)
    if x.size < 200:
        raise SystemExit('empty ' + src)

    n_src = len(x)
    # Pitch factor v(t) is the true playback rate: >1 lifts the pitch and
    # shortens the take. No renormalisation, so the lift survives.
    n_out = int(n_src / 1.12)
    t = np.arange(n_out) / sr
    u = np.clip(t / (n_out / sr), 0.0, 1.0)
    rise = np.clip(u / 0.18, 0.0, 1.0)
    sag = np.clip((u - 0.5) / 0.5, 0.0, 1.0)
    v = onset + (peak - onset) * rise
    v = v * (1.0 - (1.0 - tail) * sag)
    # Strained, unsteady pitch.
    v = v * (1.0 + tremor * np.sin(2 * np.pi * 7.0 * t + 0.5))
    v = v * (1.0 + 0.4 * tremor * np.sin(2 * np.pi * 13.0 * t + 1.9))

    pos = np.cumsum(v)
    keep = pos < (n_src - 2)
    pos = pos[keep]
    outx = np.interp(pos, np.arange(n_src), x).astype(np.float32)
    n = len(outx)
    t = np.arange(n) / sr

    # Attack is immediate, the tail breaks up instead of ringing out.
    env = np.ones(n, dtype=np.float32)
    a = int(sr * 0.004)
    if a > 1:
        env[:a] *= np.linspace(0.0, 1.0, a)
    rel = np.clip((t - n / sr * 0.55) / (n / sr * 0.45), 0.0, 1.0)
    env *= (1.0 - rel) ** 0.9
    # Ragged air in the release.
    env *= (1.0 + 0.12 * np.sin(2 * np.pi * 21.0 * t)).astype(np.float32)
    # Glottal creak at the very end: the voice catches, which reads as strain.
    cr = np.clip((t - (n / sr) * 0.62) / ((n / sr) * 0.38), 0.0, 1.0)
    env *= (1.0 - 0.42 * cr * (0.5 + 0.5 * np.sin(2 * np.pi * 47.0 * t))).astype(np.float32)
    outx *= env

    if drive > 1.0:
        outx = np.tanh(drive * outx) / np.tanh(drive)

    if air_amt > 0:
        follow = np.clip(bp(np.abs(outx), 15.0, 90.0, sr) * 8.0, 0.0, 1.0)
        air = hp(noise(n, seed), 1600.0, sr) * follow * air_amt
        outx = outx + air.astype(np.float32)

    if gasp > 0:
        gn = int(sr * 0.14)
        g = bp(noise(gn, seed + 11), 500.0, 2500.0, sr)
        g *= np.linspace(0.0, 1.0, gn) ** 2.0 * np.linspace(1.0, 0.2, gn)
        g = g / (np.max(np.abs(g)) + 1e-6) * gasp
        gap = np.zeros(int(sr * 0.015), dtype=np.float32)
        outx = np.concatenate([g.astype(np.float32), gap, outx])

    pv = float(np.max(np.abs(outx)))
    if pv > 1e-5:
        outx = outx / pv * 0.89

    f = int(sr * 0.004)
    if f > 1:
        outx[:f] *= np.linspace(0.0, 1.0, f)
    r = int(sr * 0.035)
    outx[-r:] *= np.linspace(1.0, 0.0, r)

    write_wav(out, sr, outx)
    print('%-20s -> %-24s %.2fs' % (os.path.basename(src), os.path.basename(out), len(outx) / sr))

if __name__ == '__main__':
    build(sys.argv[1], sys.argv[2], float(sys.argv[3]), float(sys.argv[4]), float(sys.argv[5]),
          float(sys.argv[6]), float(sys.argv[7]), float(sys.argv[8]), float(sys.argv[9]),
          int(sys.argv[10]), float(sys.argv[11]) if len(sys.argv) > 11 else 1.0)
