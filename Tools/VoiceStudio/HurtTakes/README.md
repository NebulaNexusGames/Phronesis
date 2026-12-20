# Hurt и death: новые резкие крики

Готовые файлы лежат в `Assets/Resources/SFX/FF_PlayerHurt*` и `FF_PlayerDeath*`.

## 1. Требование к звуку

Крик боли и крик смерти — это **один резкий гласный**, без вдоха, выдоха,
шёпота и без дополнительной обработки (питч, модуляция, шум, фильтры).
Поэтому в текст для движка идёт только гласный: `А!` / `Ааа!` / `Uh!` / `Ah!`.
Написание `Агх` или `Ugh` CosyVoice произносит как два слога с придыханием
`х` — такой хвост и был той самой «лишней breath», которую нужно убрать.

## 2. Генерация (CosyVoice 3)

```powershell
curl.exe -s -X POST http://127.0.0.1:3900/generate `
  -F "text=А!" -F "language=ru" -F "engine=cosyvoice" `
  -F "ref_audio=@Assets\Resources\Dialogue\Vimbimbrare\pl_wares_blu_ru.wav" `
  -F "ref_text=Столько оружия. Оно всё настоящее? И вы правда этим торгуете?" `
  -F "instruct=A short sharp pained grunt, abrupt." `
  -o take.wav
```

- `ref_audio` — готовый диалоговый тейк персонажа (Blu / Rose), `ref_text` — его текст.
- `instruct` — только характер: коротко, резко, оборвано. Слова `breath`,
  `sigh`, `whisper` в instruct не писать: движок начинает их изображать.
- `ref_audio` для английских строк — английский тейк (`pl_wares_*_en.wav`),
  `ref_text` — его английский текст.
- Выход: 24 кГц моно; финализация переводит в 44.1 кГц PCM16.

Тексты: hurt — `А!` (RU), `Uh!` / `Ah!` (EN); death — `Ааа!` (RU), `Aahh!` (EN).
Тот же `instruct`, но для смерти: `A short agonized death cry, voice straining and breaking, abrupt.`

## 3. Финализация

`C:\Temp\opencode\finalize_cries.py`:

- находит начало по периодичности (громчайший вокализованный участок), поэтому
  случайный щелчок или вдох перед гласным не попадает в файл;
- режет хвост по спаду уровня (никаких придыханий после крика);
- нормализует в −1 dBFS, ставит микрофейды 2 мс / 30 мс;
- ресемплит в 44.1 кГц и пишет PCM16.

Дуэт (`FF_PlayerHurtLove.wav`) собирается `make_duo_final.py`: Blu и Rose
начинаются с нуля одновременно, потому что `GameplayFx.ShortDuoHurt` берёт
первые 0.38 с файла.

## 4. Код

`Assets/Scripts/Combat/GameplayFx.cs` больше не обрабатывает смерть: и hurt, и
death идут через `BuildTtsTake(baseName, name)`, который только обрезает
тишину, нормализует и ставит микрофейды. Ветки `rasp`, понижения питча и
 low-pass удалены. Резервные синтезированные варианты (`BuildExhale`,
`BuildHalfVoice`) остались только на случай отсутствия файлов.
