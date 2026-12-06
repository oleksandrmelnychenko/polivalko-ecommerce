# Poli-Valko Terminal Bridge

Легкий локальний міст (0 зовнішніх залежностей, чистий Node.js), який запускається на касовому ПК (`127.0.0.1:17440`) і дозволяє хмарній HTTPS-консолі `https://console.poli-valko.com/sales/pos` напряму передавати суми оплат на фізичні банківські POS-термінали в локальній мережі магазину (`192.168.31.x`).

## Підтримувані протоколи
- **PayLink (`paylink`)** — Checkbox PayLink на Android-терміналах (Castles Saturn1000 / PAX / Ingenico, порт `9020`) або Checkbox Desktop PayLink (`127.0.0.1:9020`).
- **ПриватБанк JSON (`privatbank_json`)** — прямий TCP JSON-протокол на порт `2000`.
- **HTTP-міст (`custom_http`)** — універсальний локальний HTTP/JSON шлюз.

## Запуск на касовому ПК
- **Windows:** двічі клікніть `start-bridge.bat` (або додайте ярлик у `shell:startup`).
- **macOS / Linux:** запустіть `node tools/terminal-bridge/server.mjs` (або `start-bridge.command`).

## Безпека
- Слухає **тільки** `127.0.0.1:17440`.
- Приймає CORS-запити лише з `https://console.poli-valko.com` та `http://localhost:*`.
- Дозволяє вихідні з’єднання лише на приватні LAN-адреси (`192.168.x.x`, `10.x.x.x`, `172.16–31.x.x`, `127.0.0.1`).
- Вбудований per-terminal mutex і 10-хвилинний кеш ідемпотентності по `operationId` захищають від подвійного списання картки.
