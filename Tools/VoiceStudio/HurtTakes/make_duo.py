import wave, numpy as np, os

def read(p):
    with wave.open(p, 'rb') as w:
        sr = w.getframerate(); a = np.frombuffer(w.readframes(w.getnframes()), dtype='<i2').astype(np.float32) / 32768.0
        if w.getnchannels() == 2:
            a = a.reshape(-1, 2).mean(axis=1)
    return sr, a

def write(p, sr, x):
    with wave.open(p, 'wb') as w:
        w.setnchannels(1); w.setsampwidth(2); w.setframerate(sr)
        w.writeframes((np.clip(x, -1, 1) * 32767).astype('<i2').tobytes())

a_sr, blu = read('hurt/f_blu_ru.wav')
b_sr, rose = read('hurt/f_rose_ru.wav')
assert a_sr == b_sr
n = max(len(blu), len(rose)) + int(a_sr * 0.02)
mix = np.zeros(n, dtype=np.float32)
mix[:len(blu)] += blu
mix[len(blu) * 0:]  # no-op for clarity
mix[:len(rose)] += rose * 0.95
mix = mix / (np.max(np.abs(mix)) + 1e-6) * 0.89
f = int(a_sr * 0.006)
mix[:f] *= np.linspace(0, 1, f)
r = int(a_sr * 0.05)
mix[-r:] *= np.linspace(1, 0, r)
write('hurt/f_love.wav', a_sr, mix)
print('f_love.wav %.2fs' % (len(mix) / a_sr))
