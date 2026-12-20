# DayZ-Map.ru Companion

<p align="center">
  <img src="assets/dayz-map-companion-icon.png" alt="DayZ-Map.ru Companion" width="180">
</p>

<p align="center">
  <a href="#ru">Русский</a> · <a href="#en">English</a>
</p>

<a id="ru"></a>

## Русский

**DayZ-Map.ru Companion** — локальное Windows-приложение для обмена личными метками между DayZ-Map.ru и игрой DayZ. В приложение также входит самостоятельный модуль экранного прицела с профилями, изображениями и горячими клавишами.

Локальный API Companion слушает `127.0.0.1`, а игровые метки сохраняются в `PrivateMarkers.json`. Companion передаёт общую позицию и клады напрямую в DayZ-Map.ru по HTTPS.

### Скачать

<p>
  <a href="https://github.com/virtyzz/DayZ-Map.ru-Companion/releases/latest/download/DayZ-Map-ru-Companion-Setup-latest.exe">
    <img src="https://img.shields.io/badge/Скачать-установщик-eeb15b?style=for-the-badge&logo=windows&logoColor=111111" alt="Скачать установщик">
  </a>
</p>

Скачайте установщик из [последнего релиза](https://github.com/virtyzz/DayZ-Map.ru-Companion/releases/latest), запустите его и следуйте шагам установки. После запуска приложение находится в системном трее: двойной клик открывает окно, правый клик — меню.

Для следующих обновлений откройте вкладку «Обновление» и нажмите «Обновить и перезапустить». Companion покажет прогресс скачивания, проверит файл и откроет отдельное окно установки, которое останется до запуска новой версии. Windows запросит разрешение на установку. Кнопка «Скачать установщик» остаётся альтернативой; она также используется для релизов без контрольной суммы.

К каждому релизу прикладывается полное описание изменений на русском языке: новые возможности, исправления и важные замечания по обновлению.

### Возможности Companion

- Автоматический поиск `PrivateMarkers.json` DayZ или выбор файла вручную.
- Локальный HTTP API для сайта DayZ-Map.ru:
  - `GET /api/v1/health` — состояние Companion;
  - `GET /api/v1/markers` — чтение меток из игры;
  - `POST /api/v1/import` — импорт меток в игру.
- Автоматический выбор свободного порта в диапазоне `49950–49999` или ручная настройка порта.
- Безопасная замена либо объединение меток по `uid`.
- Резервные копии `PrivateMarkers.json` перед записью и настройка их хранения.
- Наглядное состояние поиска, API, доступности файла и последней операции в разделе «Синхронизация меток».

### Вход на встроенную карту

Войдите в разделе «Аккаунт» через Discord или по почте. Встроенная карта использует тот же аккаунт и переключается вместе с ним. В обычном браузере вход остаётся отдельным.

В меню аккаунта встроенной карты можно привязать или изменить email и настроить письма. Подключение Discord-уведомлений открывается в системном браузере. Команда выхода запрашивает подтверждение и завершает сеанс одновременно в Companion и на встроенной карте.

Для обновления сначала разверните `profiles_backend` с методами `POST /companion/auth/web-ticket` и `POST /companion/auth/web-session`, затем обновите Companion. Если вход на карту временно недоступен, нажмите «Повторить». Повторно проходить авторизацию в Discord не требуется, пока сеанс устройства действителен.

### Карта поверх игры

Включите «Карта в игре» в «Обзоре» или нажмите Ctrl+Alt+M. Сочетание можно изменить в разделе «Горячие клавиши». Оверлей по умолчанию выключен.

В настройках позиции есть две группы параметров центрирования и масштаба. Первая действует в «Обзоре» и браузере, вторая — только на карте поверх игры. По умолчанию оверлей следует за игроком при включённом GPS и сохраняет масштаб из «Обзора». Для фиксированного зума отключите «Сохранять масштаб из „Обзора“» и выберите значение от 2 до 12. Если выключить центрирование в игре, оверлей покажет выбранный в «Обзоре» участок. При возвращении из игры «Обзор» восстанавливает прежний вид и применяет собственные настройки слежения.

При активном оверлее и включённом центрировании **Num +** и **Num −** меняют зум центрирования на один уровень. Первое нажатие берёт за основу текущий зум, отключает использование масштаба из «Обзора» и сохраняет отдельное значение для игры. Клавиши можно переназначить в «Горячие клавиши» → «Карта».

Когда окно DayZ активно, карта отображается без верхней и боковой панелей и пропускает клики в игру. В «Общих» можно изменить непрозрачность (по умолчанию 50%) и настроить положение и размер блока «Карта» поверх игры или в предпросмотре. Нажмите Enter для сохранения в режиме настройки поверх игры или Esc для отмены.

### Позиция игрока

- Карта всегда определяется автоматически по A2S_INFO текущего сервера DayZ. Для автоматического определения подключения используется помощник измерений; при первом запуске Windows может запросить разрешение.
- Для точной метки остановитесь, нажмите «Копировать координаты» на карте LBmaster, закройте карту и дождитесь дробных координат в GPS. Поставьте метку через колесо в течение 10 секунд после копирования. Companion сверяет целые части X, Y и Z с миникартой и передаёт дробные координаты вместе с высотой. При расхождении или по истечении срока снова используются показания миникарты. Перемещение внутри тех же целых координат GPS не обнаружит.
- Под индикатором всегда показывается только имя; координаты доступны в карточке по клику.
- Видимость: «Только для меня» (по умолчанию), «Всем на сайте» или «Выбранные профили» с мультивыбором.
- Чтобы видеть позицию на сайте, войдите в один аккаунт в Companion и браузере. В режиме «Только для меня» позиция видна владельцу аккаунта на любом профиле текущей карты. Без входа Companion показывает позицию в приложении.
- Клик по индикатору открывает закреплённую карточку с именем игрока, названием сервера, IP и игровым портом, картой, координатами и видимостью. Выбор другого игрока переключает карточку; исчезновение выбранной позиции закрывает её.
- При неизвестной карте или отсутствии свежего ответа сервера автоматическая передача приостанавливается. Неактуальные общие позиции исчезают автоматически.

### Аккаунт и клады

- На вкладке «Аккаунт» можно войти по коду из письма прямо в Companion или подтвердить вход через Discord в системном браузере. Для аккаунта Discord вход по коду использует привязанный к этому аккаунту email.
- На вкладке «Клады» выберите карту и облачный профиль с правом записи. При необходимости создайте профиль прямо в Companion, затем нажмите «Отправить координаты».
- Профили, сохранённые только в браузере, становятся доступны после переноса в облако на сайте. Повторная отправка уже добавленных координат пропускает дубликаты.

### Модуль прицела

- Настраиваемые длина, зазор, толщина, цвет, прозрачность, точка и обводка.
- Несколько профилей для разных игр, мониторов или сценариев.
- Быстрое включение и выключение через трей или горячую клавишу.
- Выбор монитора для нескольких экранов.
- Импорт PNG/JPG как отдельного слоя прицела.

Прицел — обычное прозрачное окно поверх экрана. Он не внедряется в игры, не читает память процессов, не использует render hooks и не автоматизирует ввод.

### Горячие клавиши

- `Ctrl+Alt+Space` — вывести Companion на передний план. Повторное нажатие вернёт фокус предыдущему окну и восстановит прежнее состояние окна Companion.
- `Ctrl+Alt+X` — показать или скрыть прицел.
- `Ctrl+Alt+Left/Right` — предыдущий или следующий профиль.
- `Ctrl+Alt+Up/Down` — изменить прозрачность.
- `Ctrl+Alt+PageUp/PageDown` — изменить размер.

<a id="en"></a>

## English

**DayZ-Map.ru Companion** is a local Windows app for exchanging personal markers between DayZ-Map.ru and DayZ. It also includes an independent crosshair overlay with profiles, images, and hotkeys.

The Companion API listens on `127.0.0.1`, and game markers are stored in the local `PrivateMarkers.json` file. Private positions are visible in Companion and to the same signed-in account on the website. Sign in with an email code or Discord to sync positions and send treasure coordinates directly to a cloud profile.

### Download

<p>
  <a href="https://github.com/virtyzz/DayZ-Map.ru-Companion/releases/latest/download/DayZ-Map-ru-Companion-Setup-latest.exe">
    <img src="https://img.shields.io/badge/Download-installer-eeb15b?style=for-the-badge&logo=windows&logoColor=111111" alt="Download installer">
  </a>
</p>

Download the installer from the [latest release](https://github.com/virtyzz/DayZ-Map.ru-Companion/releases/latest), run it, and follow the setup steps. The app then lives in the system tray: double-click opens the window and right-click opens its menu.

For subsequent updates, open the Update tab and choose Update and restart. Companion downloads and verifies the installer, then keeps a separate update window open until the new version starts. Windows will ask for installation permission. Download installer remains available as an alternative, including releases without a checksum.

Each release includes detailed Russian release notes covering new features, fixes, and important update notes.

### Companion features

- Automatic discovery of DayZ's `PrivateMarkers.json`, with manual selection when needed.
- Local HTTP API for DayZ-Map.ru:
  - `GET /api/v1/health` — Companion status;
  - `GET /api/v1/markers` — read markers from the game;
  - `POST /api/v1/import` — import markers into the game.
- Automatic selection of a free port in the `49950–49999` range, or a manually configured port.
- Safe marker replacement or merge by `uid`.
- Backups of `PrivateMarkers.json` before writes, with configurable retention.

### Crosshair overlay

- Adjustable length, gap, thickness, color, opacity, dot, and outline.
- Multiple profiles for different games, monitors, or preferences.
- Quick show/hide from the tray or with a hotkey.
- Multi-monitor selection and PNG/JPG overlay import.

The overlay is a standard transparent always-on-top window. It does not inject into games, read process memory, use render hooks, or automate input.

### Hotkeys

- `Ctrl+Alt+Space` — bring Companion to the front. Press again to return to the previous window and restore Companion’s prior window state.
- `Ctrl+Alt+X` — show or hide the overlay.
- `Ctrl+Alt+Left/Right` — previous or next profile.
- `Ctrl+Alt+Up/Down` — adjust opacity.
- `Ctrl+Alt+PageUp/PageDown` — adjust size.
