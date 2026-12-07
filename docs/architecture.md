# Архітектура AdaptiveConf (текстовий опис C4 рівня 3)

Цей файл дублює діаграми словами, бо агенти значно гірше читають `.drawio` (XML) і PNG, ніж текст.
Якщо файл розходиться з діаграмою або ADR — зупинись і запитай власника.

Кожен вузол (користувач) запускає **Backend (ASP.NET Core)** і **Frontend (Angular)**.
Вузли спілкуються між собою через Backend (SignalR); медіа йде через WebRTC між Frontend-ами.

## Backend — компоненти

| Компонент | Відповідальність | Залежить від (стрілки) |
|---|---|---|
| `FrontendHubConnection` | Локальний SignalR-хаб для свого Angular. Приймає метрики, offers/answers, запити create/join. Надсилає команди, стан кімнати, віддалені сигнали | → `MetricsService` (метрики), → `RoomHubConnection` (сигнали, create/join), → Frontend |
| `RoomHubConnection` | Зв'язок з іншими вузлами (хаб кімнати: сигнали, стан кімнати, пінги, метрики) | → `FrontendHubConnection` (вхідні сигнали), → `RoomStateStore` (отримані стани), → `MetricsService` (метрики інших), → інший вузол |
| `RoomStateStore` | **Єдине джерело правди про кімнату і автомат переходів.** `RoomState` (Epoch, RelayId?, Successors, Participants зі статусом Active/Lost + LostSince). Єдиний писар | → `RoomHubConnection` (публікує стан), → `FrontendHubConnection` (публікує стан), → `RelayElector` (перерахунок наступників), → `AuditService` |
| `HeartbeatService` | Шле пінги, виявляє мовчання >3 с, виявляє повернення | → `RoomHubConnection` (пінги), → `RoomStateStore` (читає учасників), → `FailoverHandler` (втрачений), → `ReconnectionService` (знову відповів) |
| `FailoverHandler` | Реагує на втрату; якщо втрачений був relay — просить Store підняти наступника | → `RoomStateStore` |
| `ReconnectionService` | Вікно повернення 30 с: позначає повернення, видаляє прострочених | → `RoomStateStore` |
| `RelayElector` | Чиста функція вибору relay і списку наступників. Не робить I/O | читає `MetricsService` (на діаграмі); у коді вхід збирає викликач |
| `MetricsService` | Агрегує метрики: свого фронтенду, ОС, eligibility, інших вузлів. Публікує свої метрики іншим вузлам | ← `FrontendHubConnection`, `SystemMetricsReceiver`, `EligibilityChecker`, `RoomHubConnection`; → `RoomHubConnection` (свої метрики віддаленим учасникам) |
| `SystemMetricsReceiver` | Семплер CPU ОС (первинна метрика), згладжений | → `MetricsService` |
| `EligibilityChecker` | NAT-клас і Eligible/NotEligible/Unknown для цього вузла | → `MetricsService` |
| `AuditService` → `AuditRepository` | Журнал подій кімнати | → SQLite |

## Backend — відповідність портам (`AdaptiveConf.Application`)

Порти названі як компоненти діаграми з префіксом `I`.

- `RelayElector` ↔ `IRelayElector` (реалізація `RelayElector` в Application)
- `RoomHubConnection` ↔ `IRoomHubConnection` (реалізація в Infrastructure)
- `FrontendHubConnection` ↔ `IFrontendHubConnection` (реалізація в API; Application про SignalR не знає)
- `SystemMetricsReceiver` ↔ `ISystemMetricsReceiver`
- `EligibilityChecker` ↔ `IEligibilityChecker`
- `AuditRepository` ↔ `IAuditRepository`

Hub-client інтерфейси (`IFrontendHubClient`, `IRoomHubClient`) і назви методів хабів (`FrontendHubMethods`,
`RoomHubMethods`) — теж в Application; класи хабів (наслідують `Hub<T>`) — в API.

Пропонована прив'язка до шарів (перевір): `RoomStateStore`, `HeartbeatService`, `FailoverHandler`,
`ReconnectionService`, `RelayElector`, `MetricsService`, `AuditService` — Application;
хаб-з'єднання, SQLite-репозиторій, семплер ОС — Infrastructure/API.

## Frontend — компоненти

| Компонент | Відповідальність | Залежить від |
|---|---|---|
| `BackendHubClient` | SignalR-клієнт до локального `FrontendHubConnection`. Приймає команди, стан кімнати, віддалені сигнали; шле метрики, сигнали, create/join | ↔ Backend; → `CommandHandler`; → `PeerManager` (віддалені сигнали) |
| `CommandHandler` | Відкидає команди з нижчою епохою; розкладає решту | → `PeerManager` (connect/disconnect, set role), → `RoomStateService` |
| `PeerManager` | Володіє всіма `RTCPeerConnection`: offer/answer, ICE (з чергою до `setRemoteDescription`), обмеження до VP8 | → `BackendHubClient` (сигнали), → `RelayForwarder`, → `ConferenceComponent` (віддалені потоки) |
| `LocalMediaService` | `getUserMedia`, локальний потік | → `PeerManager` |
| `RelayForwarder` | У ролі relay додає вхідні треки у вихідні з'єднання з іншими | → `PeerManager` |
| `StatsCollector` | Раз на ~1 с `getStats()`; різниці bytesSent; RTT/jitter/loss → `MetricsReport` | → `PeerManager` (опитує), → `BackendHubClient` (шле метрики) |
| `RoomStateService` | Сигнали зі станом кімнати для UI | ← `CommandHandler`, ← `ConferenceComponent` читає |
| `ConferenceComponent` | UI: сітка відео, керування, індикатор відновлення | → `RoomStateService`, → `BackendHubClient` (create/join), ← `PeerManager` (потоки) |

## Ключові потоки

**Метрики.** `StatsCollector` → `BackendHubClient` → `FrontendHubConnection` → `MetricsService`.
Паралельно CPU ОС і eligibility. `MetricsService` публікує свої метрики іншим вузлам через `RoomHubConnection`;
метрики інших вузлів приходять звідти ж.

**Сигналізація.** `PeerManager` створює offer → `BackendHubClient` → `FrontendHubConnection` →
`RoomHubConnection` → інший вузол → його `FrontendHubConnection` → його `BackendHubClient` → його `PeerManager`.

**Команди ролей/з'єднань.** `RoomStateStore` публікує стан → `FrontendHubConnection` → `BackendHubClient`
→ `CommandHandler` (перевірка епохи) → `PeerManager`.

**Втрата relay (ADR про втрату relay).** `HeartbeatService` фіксує мовчання >3 с → `FailoverHandler` →
`RoomStateStore`: статус `Lost`; relay = перший `Active` зі `Successors`; `Epoch+1`; негайна публікація;
у фоні `RelayElector` перебудовує `Successors`. Немає наступників → `RelayId=null`, стан `NoRelay`, чекаємо
повернення колишнього relay або наступника ≤30 с, інакше кімната закривається.

**Повернення вузла.** `HeartbeatService` бачить відповідь → `ReconnectionService` → `RoomStateStore`: статус `Active`,
публікація поточного стану. Старий relay бачить вищу епоху і знижується до учасника.

## Ключові рішення (коротко; повні — в `docs/adr/`)

- Сигналізація: основний варіант — SignalR-хаб на API координатора (інвайт несе адресу); публічний rendezvous
  і ручний обмін offer/answer — лише описані як майбутні рівні.
- Failover ≤3 с: реплікований `RoomState` у кожного, тепле з'єднання з першим наступником, епохи.
- Вхід новачків і повернення вимагають досяжного вузла — задокументоване обмеження.
- Метрики: немає `UploadSpeed`; використовуємо `availableOutgoingBitrate`, дельти `bytesSent`, `qualityLimitationReason`
  (лише Chromium). Потрібний uplink релея = (N−1)² × PerStreamKbps (перевірити в ADR).
- Електор: жорсткі фільтри → нормалізований score → детермінований tie-break → гістерезис (поріг + cooldown).

## Відкриті питання

- Хто саме запускає `RelayElector` у штатному режимі (вузол-координатор чи поточний relay)?
- Версіонування оновлень `RoomState` у межах однієї епохи (напр. оновлення `Successors`).
- Чи йдуть медіа між `Active` учасниками під час `NoRelay`?
