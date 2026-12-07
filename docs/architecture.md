# Архітектура AdaptiveConf (текстовий опис C4 рівня 3)

Цей файл дублює діаграми словами, бо агенти значно гірше читають `.drawio` (XML) і PNG, ніж текст.
Якщо файл розходиться з діаграмою або ADR — зупинись і запитай власника.
Виняток: розділ «Відомі розбіжності з діаграмами» (в кінці). Там діаграми ще не оновлено, і **авторитетний цей файл**.

## Загальна модель: три площини зв'язку

Кожен вузол (користувач) запускає **Backend (ASP.NET Core)** і **Frontend (Angular, Chromium/Electron)**.

1. **Локальна площина.** Backend ↔ Frontend свого вузла через SignalR (`FrontendHub`). Слухає **лише loopback** (`127.0.0.1`).
2. **Площина керування.** Frontend ↔ Frontend усіх вузлів кімнати: повна сітка data-only `RTCPeerConnection`
   з одним `RTCDataChannel` (`control`, ordered, reliable). Переносить `PeerMessage` (heartbeat, метрики, стан кімнати,
   запити входу, медіа-сигнали). Backend про мережу нічого не знає: він віддає повідомлення своєму Frontend
   і отримує повідомлення від нього.
3. **Медіа-площина.** Окремі `RTCPeerConnection` з аудіо/відео за призначеними ролями (Full Mesh: з усіма;
   гібрид: учасник ↔ relay). Їхня сигналізація (offer/answer/ICE) іде площиною керування.

Чого **немає**: сервера сигналізації, міжвузлового SignalR/HTTP, вхідних портів на мережевих інтерфейсах.
Вузли знаходять один одного через ICE (STUN) і не потребують пробросу портів.
Єдине ручне: **перше рукостискання нового учасника** — обмін двома рядками (offer і answer) через месенджер.

## Backend — компоненти

| Компонент | Відповідальність | Залежить від (стрілки) |
|---|---|---|
| `FrontendHubConnection` | Локальний SignalR-хаб (FrontendHub) для свого Angular. Приймає метрики, медіа-сигнали, create/join, `PeerMessage` з мережі (від `ControlChannel`), стан зв'язків. Надсилає команди, стан кімнати, віддалені сигнали, `PeerMessage` для відправки в мережу | ↔ `RoomHubConnection` (`PeerMessage`), → `MetricsService` (метрики), → Frontend |
| `RoomHubConnection` | **Адаптер `IRoomHubConnection`.** Серіалізує логічні повідомлення (стан кімнати, heartbeat, метрики, join, сигнали) у `PeerMessage` і віддає їх `FrontendHubConnection`; розбирає вхідні. Назва історична (міжвузлового хаба більше немає) | ↔ `FrontendHubConnection`, → `RoomStateStore` (отримані стани, join-запити), → `HeartbeatService` (отримані пінги), → `MetricsService` (метрики інших) |
| `RoomStateStore` | **Єдине джерело правди про кімнату і автомат переходів.** `RoomState` (Epoch, RelayId?, Successors, Participants зі статусом Active/Lost + LostSince). Єдиний писар. Обробляє допуск нових учасників (на relay) | → `RoomHubConnection` (публікує стан), → `RelayElector` (перерахунок наступників), → `AuditService` |
| `HeartbeatService` | Шле пінги всім вузлам, виявляє мовчання >3 с, виявляє повернення. Новому учаснику дає пільговий період (див. правила) | → `RoomHubConnection` (пінги), → `RoomStateStore` (читає учасників), → `FailoverHandler` (втрачений), → `ReconnectionService` (знову відповів) |
| `FailoverHandler` | Реагує на втрату; якщо втрачений був relay — просить Store підняти наступника | → `RoomStateStore` |
| `ReconnectionService` | Вікно повернення 30 с: позначає повернення, видаляє прострочених | → `RoomStateStore` |
| `RelayElector` | Чиста функція вибору relay і списку наступників. Не робить I/O | читає `MetricsService` (на діаграмі); у коді вхід збирає викликач |
| `MetricsService` | Складає `NodeMetrics` цього вузла (фронтенд + ОС + eligibility), **щосекунди публікує його всім вузлам кімнати** і тримає знімок метрик усіх вузлів. Значення старші за TTL (~5 с) ігноруються (для електора вважаються невідомими) | ← `FrontendHubConnection`, `SystemMetricsReceiver`, `EligibilityChecker`, `RoomHubConnection` (чужі метрики); → `RoomHubConnection` (публікація власних) |
| `SystemMetricsReceiver` | Семплер CPU ОС (первинна метрика), згладжений | → `MetricsService` |
| `EligibilityChecker` | NAT-клас і Eligible/NotEligible/Unknown для цього вузла. Зараз заглушка `Unknown` | → `MetricsService` |
| `AuditService` → `AuditRepository` | Журнал подій кімнати. **Не пише вміст рядків обміну** | → SQLite |

## Backend — відповідність портам (`AdaptiveConf.Application`)

- `RelayElector` ↔ `IRelayElector`
- `RoomHubConnection` ↔ `IRoomHubConnection` (**реалізація в API**, поруч із `FrontendHubConnection`, бо потребує `IHubContext<FrontendHub>`;
  Infrastructure не залежить від API)
- `FrontendHubConnection` ↔ `IFrontendHubConnection` (реалізація в API; Application про SignalR не знає)
- `SystemMetricsReceiver` ↔ `ISystemMetricsReceiver`
- `EligibilityChecker` ↔ `IEligibilityChecker`

Пропонована прив'язка до шарів (перевір): `RoomStateStore`, `HeartbeatService`, `FailoverHandler`,
`ReconnectionService`, `RelayElector`, `MetricsService`, `AuditService` — Application;
адаптери хаба (`FrontendHubConnection`, `RoomHubConnection`) — API; SQLite-репозиторій, семплер ОС — Infrastructure.

## Frontend — компоненти

| Компонент | Відповідальність | Залежить від |
|---|---|---|
| `BackendHubClient` | SignalR-клієнт до локального FrontendHub. Приймає команди, стан кімнати, віддалені медіа-сигнали, `PeerMessage` для відправки; шле метрики, медіа-сигнали, create/join, `PeerMessage` з мережі, стан зв'язків | ↔ Backend; → `CommandHandler`; ↔ `ControlChannel` (`PeerMessage`); віддалені медіа-сигнали → `PeerManager` |
| `CommandHandler` | Відкидає команди з нижчою епохою; розкладає решту | → `PeerManager` (connect/disconnect, set role), → `RoomStateService` |
| `ControlChannel` | **Площина керування.** Тримає data-only `RTCPeerConnection` з кожним учасником (сітка). Передає `PeerMessage` між `BackendHubClient` і DataChannel-ами; пересилає повідомлення адресату без прямого зв'язку; будує зв'язки за `RoomState`; повідомляє про відкриття/закриття зв'язків. **Без бізнес-логіки** | ↔ `BackendHubClient`, ← `BootstrapService` (готовий перший зв'язок), → STUN |
| `BootstrapService` | **Ручне рукостискання.** Створює offer-запрошення, відповідає на нього answer-ом, приймає answer. Рядок: `CompressionStream` + base64url | → `ControlChannel` (передає відкритий зв'язок), ← `ConferenceComponent` (рядки з UI), → STUN |
| `PeerManager` | Володіє **медіа-**`RTCPeerConnection`: offer/answer, ICE (з чергою до `setRemoteDescription`), обмеження до VP8. `iceServers` з конфігу бекенда | → `BackendHubClient` (медіа-сигнали), → `RelayForwarder`, → `ConferenceComponent` (віддалені потоки), → STUN |
| `LocalMediaService` | `getUserMedia`, локальний потік | → `PeerManager` |
| `RelayForwarder` | У ролі relay додає вхідні треки у вихідні з'єднання з іншими | → `PeerManager` |
| `StatsCollector` | Раз на ~1 с `getStats()` медіа-з'єднань; різниці bytesSent; RTT/jitter/loss, **типи вибраної пари кандидатів** → `MetricsReport` | → `PeerManager` (опитує), → `BackendHubClient` (шле метрики) |
| `RoomStateService` | Сигнали зі станом кімнати для UI, статус зв'язків | ← `CommandHandler`, ← `ConferenceComponent` читає |
| `ConferenceComponent` | UI: сітка відео, керування, індикатор відновлення, діалоги «Запросити» / «Приєднатися» (копіювати/вставити рядок) | → `RoomStateService`, → `BackendHubClient` (create/join), → `BootstrapService`, ← `PeerManager` (потоки) |

Лише **два** компоненти створюють `RTCPeerConnection`: `ControlChannel` (data-only) і `PeerManager` (медіа).
Спільна логіка (черга ICE-кандидатів, `iceServers`) — маленький спільний хелпер, не третій власник з'єднань.

## Площина керування: правила

### Повідомлення `PeerMessage`

Єдиний конверт між вузлами: `Id`, `From` (ParticipantId), `To` (ParticipantId? — `null` = усім прямим зв'язкам),
`Type`, `Epoch?`, `Ttl`, `Payload` (JSON). Типи:

| Type | Звідки → куди | Примітка |
|---|---|---|
| `Heartbeat` | Backend → всім | Контракт `Heartbeat` |
| `Metrics` | Backend → всім | `NodeMetrics`, щосекунди |
| `RoomState` | relay (Backend) → всім | Публікація стану; нижча епоха ігнорується |
| `JoinRequest` / `JoinResult` | новачок → relay → новачок | Допуск; маршрутизується, якщо запросив не relay |
| `ParticipantJoined` / `ParticipantLeft` | relay → всім | Можна не використовувати, якщо вистачає `RoomState` |
| `MediaSignal` | `PeerManager` → адресат | `SignalEnvelope` (offer/answer/ICE медіа-з'єднань), для Backend непрозорий |
| `ControlSignal` | `ControlChannel` → `ControlChannel` | offer/answer/ICE **для control-зв'язків**. Backend їх не бачить |

Маршрутизація (у `ControlChannel`, без розбору `Payload`, таблиці зв'язків немає):

- `To == null` → надіслати всім прямим зв'язкам і **не пересилати далі**.
- `To == X` з прямим зв'язком → надіслати йому.
- `To == X` без прямого зв'язку → **flood**: надіслати всім прямим зв'язкам, крім того, від кого прийшло, зменшивши `Ttl` (початково 2). `Ttl == 0` → відкинути.
- Вузол, що отримав повідомлення з `To`, яке не він, пересилає за тим самим правилом і **не віддає його Backend**.
  Дублікати відкидаються за `Id` (кеш недавніх `Id`, ~60 с).
- Пересилаються лише `ControlSignal`, `MediaSignal`, `JoinRequest`, `JoinResult`. `Heartbeat` не пересилається ніколи:
  відсутність прямого зв'язку має бути видимою.
- Повідомлення < 16 КБ.

### Топологія і хто створює offer

- Control-зв'язки утворюють **повну сітку** (N ≤ 5: до 10 зв'язків, трафік мізерний), незалежно від режиму медіа.
  Тому після втрати relay усі решта вже з'єднані між собою, а нові медіа-з'єднання сигналізуються без ручних кроків.
- **Offer створює той, хто стоїть пізніше в `RoomState.Participants`** (приєднався пізніше). Порядок списку лише додається, Store його не переставляє.
  Виняток — перший ручний зв'язок: offer створює учасник кімнати, що запрошує (у цей момент гостя ще немає в списку).
  Зустрічних offer немає.
- Медіа-зв'язки створюються командами Backend (`ConnectToPeer`, поле `IsInitiator`) окремо від control-зв'язків.

### Вхід нового учасника

1. Хост: `CreateRoom` → Backend створює `RoomState` (Epoch=1, RelayId=хост) і повертає його UI.
2. Будь-який учасник кімнати натискає «Запросити»: `BootstrapService` створює control-`RTCPeerConnection` + DataChannel, offer,
   чекає завершення збору ICE (до ~4 с, non-trickle) → рядок **offer** (несе код кімнати, `participantId` і ім'я того, хто запрошує,
   та `inviteId`). Учасник надсилає його гостеві. Одночасно можна мати кілька запрошень.
3. Гість вставляє offer, вводить ім'я → `setRemoteDescription`, answer, збір ICE → рядок **answer** (з тим самим `inviteId`);
   надсилає його назад тому, хто запросив.
4. Учасник вставляє answer — це і є його рішення допустити гостя (UI показує ім'я гостя) → `setRemoteDescription` → ICE →
   DataChannel відкривається. `BootstrapService` обох сторін передає зв'язок у `ControlChannel`. Якщо з'єднання не відкрилось
   за ~20 с — UI показує помилку (ймовірно NAT, див. нижче).
5. Backend гостя: `JoinAsync` → `PeerMessage(JoinRequest)` з `To` = `participantId` того, хто запросив (з offer; поле в `JoinRequest`
   не додається). Якщо цей вузол не relay, він пересилає запит relay; `JoinResult` повертається гостеві за правилом flood.
   Store relay додає учасника, відповідає `JoinResult(RoomState)` і публікує оновлений стан усім.
   У стані `NoRelay` або при `RoomFull` допуск відхиляється.
6. `ControlChannel` гостя, отримавши `RoomState`, для кожного `Active` учасника без зв'язку створює control-зв'язок (гість пізніше
   в списку, тож він offerer); `ControlSignal` ідуть через того, хто запросив. Ручних кроків більше немає. Довіра до відбитків
   транзитивна: за гостя «ручається» учасник, що вставив його answer.

### Рядок обміну: формат

Це контракт між `BootstrapService` двох вузлів. Без нових npm-залежностей.

- **Вміст:** UTF-8 JSON `{ v:1, type:"offer"|"answer", inviteId, roomCode, participantId, displayName, sdp }`.
  `sdp` — повний SDP після завершення збору ICE (без trickle, без ручної мінімізації). `answer` несе `inviteId` свого `offer`.
- **Кодування:** `ACONF1.` + `base64url(deflate-raw(JSON))` (`CompressionStream`). Виміряно: offer ~960, answer ~780 символів.
- **Перевірка при прийомі:** розбір, `v == 1`, очікуваний `type` (answer не пройде як offer), повторне використання (`type + inviteId`)
  відхиляється; answer приймається лише на власне незавершене запрошення. Рядок **одноразовий**; терміну дії немає
  (незавершене запрошення живе, доки працює застосунок).
- **Модель загроз (чесно):** рядки не шифруються, каналу передачі (месенджеру) довіряємо. Хто перехопить і підмінить рядок у дорозі,
  може стати посередником (підмінити відбиток DTLS); хто отримає чужий offer, може відповісти на нього, але допуск однаково
  вирішує учасник, вставляючи answer. Шифрування спільним секретом кімнати і звіряння коду відбитків (SAS) — напрями розвитку.

### Повернення вузла

- Коротка мережева пауза: control-зв'язок відновлюється ICE сам. Якщо `failed`, offerer робить ICE restart через живі зв'язки з іншими вузлами.
- Живих зв'язків немає, але застосунок не перезапускали: **новий ручний обмін** із тим самим `ParticipantId`.
  Прийнятий за ≤30 с вважається поверненням (`ReconnectionService`), пізніше — новий учасник.
- **Рестарт застосунку = новий учасник.** `ParticipantId` генерується при кожному запуску бекенда і на диск не зберігається
  (відоме обмеження). Повернення в межах 30 с означає втрату мережі, а не перезапуск.
- Колишній relay, що повернувся, діє за ADR про втрату relay (`NoRelay`, епохи), але зв'язки з ним теж відновлюються лише так.

## Ключові потоки

**Метрики.** `StatsCollector` → `BackendHubClient` → `FrontendHubConnection` → `MetricsService`. Паралельно CPU ОС і eligibility.
`MetricsService` публікує зведений `NodeMetrics` усім через `RoomHubConnection` (`IRoomHubConnection.SendMetrics`)
→ `FrontendHubConnection` → `BackendHubClient` → `ControlChannel` → DataChannel-и → `ControlChannel` інших вузлів → їхній Backend.
Чужі метрики повертаються подією `MetricsReceived`. Метрики реплікуються на всі вузли (пропозиція; повний обсяг N² малий для N ≤ 5),
тому після втрати relay новий relay одразу перебудовує `Successors`.

**Медіа-сигналізація.** `PeerManager` створює offer → `BackendHubClient` → `FrontendHubConnection` → `RoomHubConnection`
(`PeerMessage(MediaSignal)`) → `FrontendHubConnection` → `BackendHubClient` → `ControlChannel` → DataChannel → `ControlChannel` адресата
→ його `BackendHubClient` → його `PeerManager`. (Backend вузла-відправника і вузла-отримувача лише транзитом передають непрозорий вміст.)

**Команди ролей/з'єднань.** `RoomStateStore` публікує стан → `FrontendHubConnection` → `BackendHubClient` → `CommandHandler`
(перевірка епохи) → `PeerManager`.

**Втрата relay (ADR про втрату relay).** `HeartbeatService` фіксує мовчання >3 с → `FailoverHandler` → `RoomStateStore`: статус `Lost`;
relay = перший `Active` зі `Successors`; `Epoch+1`; негайна публікація; у фоні `RelayElector` перебудовує `Successors`.
Немає наступників → `RelayId=null`, `NoRelay`, чекаємо повернення колишнього relay або наступника ≤30 с, інакше кімната закривається.
Новий вхід у `NoRelay` неможливий. Підказка `LinkStateChanged` (зв'язок закрито/`failed`) може скоротити виявлення, але остаточне слово за `HeartbeatService`.

**Повернення вузла.** `HeartbeatService` бачить відповідь → `ReconnectionService` → `RoomStateStore`: `Active`, публікація поточного стану.
Старий relay бачить вищу епоху і знижується до учасника.

## Мережеві обмеження і напрями розвитку

- **Потрібне:** вихідний UDP до STUN і до пірів; жодних вхідних портів і пробросів. `iceServers` приходять з конфігу бекенда
  (за замовчуванням лише публічний STUN; TURN лише через конфіг, власний не розгортаємо).
- **Працює** між мережами з cone NAT (типові домашні). **Не працює** для пар, де хоча б одна сторона за symmetric NAT, CGNAT або
  суворою корпоративною мережею (немає TURN): DataChannel не відкривається, UI показує помилку. Це відоме обмеження і межа експерименту.
  IPv6-кандидати ICE використає сам, якщо вони є.
- **Доказ traversal:** тип вибраної пари кандидатів у `getStats` (`LinkStats.LocalCandidateType/RemoteCandidateType`):
  `srflx` = hole punching через STUN, `host` = без NAT, `relay` = TURN (не очікується). `StatsCollector` логує це для звіту.
- **Eligibility (зараз `Unknown`).** Два способи оцінки, обидва поза Must: порівняти srflx-порти від двох STUN-серверів
  (однаковий порт = cone, різний = symmetric); або вивести з реальних результатів: вузол `Eligible`, якщо має відкритий control-зв'язок
  з усіма іншими `Active` учасниками.
- **Напрями розвитку:** власний протокол `adaptiveconf://` або QR замість копіювання рядків; шифрування рядків секретом кімнати; звіряння SAS-коду; публічний rendezvous
  (ADR-0001, рівень 2, відкладено); TURN; ICE restart через живі зв'язки як автоматичне повернення.

## Ключові рішення (коротко; повні — в `docs/adr/`)

- Транспорт між вузлами: **RTCDataChannel через Frontend** + ручний обмін offer/answer для першого з'єднання.
  Замінює SignalR-хаб на координаторі (ADR-0001, рівень 1). Потрібен ADR-0004.
- Failover ≤3 с: реплікований `RoomState` у кожного, повна сітка control-зв'язків, тепле медіа-з'єднання з першим наступником, епохи.
- Допуск нових учасників і повернення після рестарту вимагають живого учасника кімнати, що створить offer і прийме answer.
- Метрики: немає `UploadSpeed`; використовуємо `availableOutgoingBitrate`, дельти `bytesSent`, `qualityLimitationReason`
  (лише Chromium). Потрібний uplink релея = (N−1)² × PerStreamKbps (перевірити в ADR).
- Електор: жорсткі фільтри → нормалізований score → детермінований tie-break → гістерезис (поріг + cooldown).

## Відомі розбіжності з діаграмами (діаграми буде оновлено)

Backend: зникає стрілка `RoomHubConnection` → «інший вузол»; `RoomHubConnection` ↔ `FrontendHubConnection` двоспрямована («Передає `PeerMessage`»);
ConferenceHub не існує. Frontend: нові компоненти `ControlChannel` і `BootstrapService`; стрілки `BackendHubClient` ↔ `ControlChannel`,
`BootstrapService` → `ControlChannel`, `ConferenceComponent` → `BootstrapService`, `ControlChannel`/`BootstrapService`/`PeerManager` → зовнішня
система «STUN-сервер», `ControlChannel` ↔ «Frontend-и інших вузлів (DataChannel)»; `PeerManager` більше не володіє control-зв'язками.

## Відкриті питання

- Хто саме запускає `RelayElector` у штатному режимі? Пропозиція: поточний relay (а якщо relay немає, то вузол, що став relay
  за правилом наступника), оскільки метрики вже є в усіх. Підтвердити.
- Версіонування оновлень `RoomState` у межах однієї епохи (напр. додавання учасника, оновлення `Successors`).
- Чи йдуть медіа між `Active` учасниками під час `NoRelay`?
- Пільговий період нового учасника для `HeartbeatService` (пропозиція: 10 с або до першого heartbeat) — зафіксувати в ADR про втрату relay.
- Чи зберігати `ParticipantId` на диску для повернення після рестарту (зараз: ні).
