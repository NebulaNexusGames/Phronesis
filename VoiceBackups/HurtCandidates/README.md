# Боль Блу и Розы: два набора

Активные файлы — в `Assets/Resources/SFX/`:

| Файл | Кто | Длина | Тон |
|---|---|---|---|
| `FF_PlayerHurtBlu_ru.wav` | Блу, RU | 0.40 s | 125 Гц |
| `FF_PlayerHurtBlu_en.wav` | Блу, EN | 0.51 s | 144 Гц |
| `FF_PlayerHurtRose_ru.wav` | Роза, RU | 0.54 s | 168 Гц |
| `FF_PlayerHurtRose_en.wav` | Роза, EN | 0.62 s | 219 Гц |
| `FF_PlayerHurtLove.wav` | оба сразу | 0.54 s | — |

Для сравнения, в диалогах Блу ≈ 101 Гц, Роза ≈ 184 Гц: выкрики выше на 20–25 %
— это и есть «боль» на слух.

## Набор 1 — CosyVoice 3 (сейчас в проекте)

`ACTIVE_cosy_*.wav`. Настоящий эмоциональный движок: `instruct` =
«A sharp, sudden cry of pain: gasping, voice tight and breaking, short and cut
off», в текст добавлен `[breath]` перед слогом. Голос клонирован с диалоговых
тейков Supertonic (`pl_wares_blu_ru` / `pl_wares_rose_ru`), поэтому тембр тот же.

Минус: на этом CPU один тейк — 20–25 секунд, а вдох `[breath]` CosyVoice
отрисовывает не в каждой фразе.

## Набор 2 — Supertonic-3 + обработка (альтернатива)

`ALT_supertonic_*.wav`. Тот же голос M3/F3, но «боль» сделана вручную:
подъём тона по дуге с тремором, резкая атака, скрип связок, вдох и придыхание
(`Tools/VoiceStudio/HurtTakes/pain.py`). Короче и стабильнее, но это обработка,
а не эмоция модели.

## Как переключиться

```powershell
$s = 'VoiceBackups\HurtCandidates'
$d = 'Assets\Resources\SFX'
# на Supertonic
Copy-Item "$s\ALT_supertonic_blu_ru.wav"  "$d\FF_PlayerHurtBlu_ru.wav"  -Force
Copy-Item "$s\ALT_supertonic_blu_en.wav"  "$d\FF_PlayerHurtBlu_en.wav"  -Force
Copy-Item "$s\ALT_supertonic_rose_ru.wav" "$d\FF_PlayerHurtRose_ru.wav" -Force
Copy-Item "$s\ALT_supertonic_rose_en.wav" "$d\FF_PlayerHurtRose_en.wav" -Force
Copy-Item "$s\ALT_supertonic_love.wav"    "$d\FF_PlayerHurtLove.wav"    -Force
# обратно на CosyVoice — то же самое с ACTIVE_cosy_*
```

Оригиналы (Epidemic Sound): `VoiceBackups/HurtOriginals/`.
Текущий набор до переключения: `VoiceBackups/HurtSupertonic/`.
