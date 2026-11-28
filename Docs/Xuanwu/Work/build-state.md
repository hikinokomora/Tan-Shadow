# Build state
- Phase: audit / blockout / slice / expand / QA
- Unity version / pipeline / scene path / backup path:
- Existing repo status and changes to preserve:
- Actual player radius, height, slope, step, roll length, camera:
- Anchors (world/local) / protected areas / route config:
- Selected geology and approved asset IDs / prefab GUIDs:
- Rejected IDs + reason:
- Completed zones and modified files:
- Last screenshots (camera pose / FOV / exposure):
- Baseline / after metrics:
- QA passed / failed / not run:
- Blocker / next single action:

- Route baseline and per-zone length comparison: route-baseline.md
- Old cliff objects/colliders removed or disabled in work copy; shared Terrain floor retained:
- New ready-made rock mesh sources/GUIDs and clay evidence:
- QA16–QA18 evidence:


- Meshy MCP availability / balance check status (no keys):
- Approved Meshy credit cap / confirmed spent / reserved / unknown submissions:
- Missing shape slots / two checked candidates / task IDs / next poll:
- Generated mesh source hashes / prefab GUIDs / imported QA evidence:
- Independent Unity work while Meshy pending:
- QA19–QA21 evidence:

- v4.4 optimization: actual per-role budgets / asset-optimization-report.json / approved exceptions:
- QA22–QA25 / benchmark evidence / unresolved performance blockers:
- Existing Graybox route retained; work scene / replacement progress by zone:

## 26 ноября 2026 · v4.4 и участок 1–25 м

- Архив проверен и установлен в `.agents/skills/unity-winter-xuanwu`. Предыдущая версия и исходный Git-статус сохранены в [pre-v4.4](Backups/pre-v4.4). Рабочие файлы и настройки MCP сохранены. Инструкция и материалы в `Docs/Xuanwu`, [утверждённая схема](../Source/ROUTE_APPROVED.png) определяет шесть зон и пологий переход 5→6.
- 13 исходников в `Assets/Editor/XuanwuTools`. Unity 6000.3.8f1 скомпилировала пакет, 12 меню зарегистрированы. Scene audit и Performance inventory запустились и создали отчёты. Полный изолированный smoke suite имеет статус NOT RUN. Исправлены ссылки на INSTALL_FOR_AI в двух Python-тестах, 15/15 прошли.
- Unity MCP проверен операциями чтения, сохранения и Play Mode. Meshy MCP проверен чтением баланса, 1300 на момент проверки. Генераций и расходов 0. Проверка скачивания нового FBX через Meshy не запускалась.
- [Рабочая копия v4.4](../../../Assets/_Game/Scenes/Xuanwu_Work_Assets_v44.unity) отделена от `Xuanwu_Work_Assets` и исходного Graybox. Четыре готовых Rock Face 01 заменены локально упрощённым префабом. На отрезке 1–25 м из ближнего борта вырезаны крутые боковые грани в рендере и коллайдере. Пол по центру и старый маршрут сохранены. Дальние и переходные скальные границы ещё требуют полной замены.
- 291 статическая проба, 0 отсутствующих участков пола, 0 препятствий, максимальный уклон 20,54°. Капсула прошла от тоннеля до 25 м и обратно в Play Mode, все 290 проверок на земле. Игровой ввод, кувырок и динамическая камера NOT RUN. [Кадр](../../../XuanwuReports/V44/reference-segment.png).
- [Отчёт о производительности](../../../XuanwuReports/V44/performance.md). Полная приёмка QA01–QA25 остаётся открытой. До измерения кадра и полной замены бортов на эталоне решения не распространены на остальные зоны.

## 26 ноября 2026 · Первый участок заново из Winter_new

Создана отдельная сцена Assets/_Game/Scenes/Xuanwu_Work_Fresh44.unity и проверена побайтовая копия исходника. Эталон от бетонного выхода длиной 24 м. Рендер и коллизии исходного Terrain отключены в этой рабочей копии. Новые скалы собраны из шести Rock Face 01 и четырёх Boulder 01, LOD упрощены из библиотечных FBX. Проверка пола 285/285, штатная капсула в Play Mode 276/276 шагов с опорой. Ноль генераций Meshy. Сравнение CPU/GPU baseline/after и ручные проверки камеры и переката открыты. Участок заканчивается на отметке 24 м. Отчёт и контрольные кадры в XuanwuReports/Fresh44.

## 26 ноября 2026 · Ущелье и подход к лапе в Fresh44

Отметка 24 м состыкована с участком до камеры лапы, длина продолжения по поверхности 341.78 м. Проверка трёх линий 1758/1758 без пробелов или препятствий. Штатный CharacterController в Play Mode прошёл туда и обратно 1450/1450 шагов с опорой. Модель лапы сохранена, на подходе ось локально уточнена по свободному коридору. Новое окружение 184179 треугольников по инвентарю, Meshy 0 кредитов. Время кадра, ввод, перекат и камера остаются открытыми. Отчёт XuanwuReports/Fresh44/ravine-report.md.

## 26 ноября 2026 · Высотный профиль скал по Winter_new

В Xuanwu_Work_Fresh44.unity сверены поперечные сечения исходного Terrain слева и справа. Подогнана верхняя отметка 45 существующих скальных модулей. Сохранены 18 крутых переходов по выборке перепадов, превышающих 8 м на 5 м. Срезы высот измерены медианой трёх близких сечений. На дальних гребнях использованы 22 объёмных Boulder 01 (847 / 415 треугольников, материал общий, коллизий и теней нет), заглублённые со стороны склона. Высота верхней части ограничена на выбросах и вблизи соседних зон. Максимальное отклонение верха ближайших модулей от измеренных отметок до / после: 30.17 / 5.04 м. Профили и контрольные кадры в XuanwuReports/Fresh44.

Стык, пол и лапа на месте. 285 + 1758 проверенных точек без препятствий, 170 вертикальных проб над центральной линией без перекрытия новыми скалами. Повторный проход штатным CharacterController: 1450/1450 шагов с опорой, 0 боковых столкновений. Meshy 0 кредитов. Сравнительный GPU-профиль не измерен. Резервная копия рабочей сцены перед проходом: Backups/Xuanwu_Work_Fresh44-before-cliff-heights.unity.

## 28 ноября 2026 · Перенос в main (Unity 6000.6.7f1), проверка комплекта v4 / v4.4

- Ветка `feature/xuanwu-winter` от `main` (6000.6.7f1), в неё влита `wnter-location`. Пакеты — версии main + `com.unity.terrain-tools` 5.3.3 (установлен, 70 пакетов). URP, Visual Scripting и регистрация URP в GraphicsSettings не перенесены: код и HDRP-сцены их не используют. TerrainSampleAssets пришли с веткой (2 ГБ LFS), из Asset Store не скачивались.
- Архив `Xuanwu_Complete_v4_Install.zip` — подмножество уже установленного v4.4: 13 C#-инструментов совпадают побайтно, CSV отличаются только CRLF, материалы Additional_materials уже в `Docs/Xuanwu/Source`. Инструкция v4 сохранена в [Source/v4-archive](../Source/v4-archive/INSTALL_FOR_AI_v4.md).
- Коммит `b99b152` («new winter map») переустановил поверх v4.4 файлы v4 (17 файлов навыка, точные копии архива v4: SKILL.md, README, CHANGELOG, references, шаблоны QA). Возвращены версии v4.4 из `b99b152^`; v4-копии остаются в истории git и в архиве. Активен **v4.4**, одна копия: `.agents/skills/unity-winter-xuanwu`; для Claude Code — символическая ссылка `.claude/skills/unity-winter-xuanwu` на ту же папку.
- Компиляция 6000.6: дубликаты `WinterLocalizedGlow` / `WinterSnakeRig` (main: `Assets/_Game/Scripts/Winter`, ветка: рядом с префабами, тот же GUID) — оставлены копии у префабов `Prefabs/Heart`, `Prefabs/Winter_snake`. После этого 0 ошибок, Safe Mode не нужен. Меню `Tools/Xuanwu/`: 12 команд комплекта + 6 команд real_winter.
- Smoke на временной несохранённой сцене (Terrain 33×33, плоскость, CharacterController, камера): 01 Scene audit и 10 Performance inventory — PASS, отчёты [`scene-audit_20261128_153405_517.txt`](../../../XuanwuReports/scene-audit_20261128_153405_517.txt), [`performance-inventory_20261128_153405_526.txt`](../../../XuanwuReports/performance-inventory_20261128_153405_526.txt). SceneGuard отклоняет чужую сцену, RouteCheck отклоняет пустой маршрут — PASS. Инструменты 02–04, 06–09, 11, 12 требуют выбора JSON/ассетов в диалогах — NOT RUN.
- Python (uv, изолированно, Python 3.12, Pillow 12, numpy 2): `python -m unittest discover -s scripts/validation -p "test*.py"` — 15/15 OK после возврата v4.4 (до возврата 13/15: SKILL.md и qa-results.json были v4).
- Сцены, TerrainData и грейбокс не менялись. Построение локации не начиналось.
- Дубликат шейдера `WinterLocalizedGlow.shader` (Art/Shaders и Prefabs/Heart/Art, один GUID) тоже убран, GUID копий у префабов возвращены к значениям из .meta. Проверка без сохранения: Winter_new, Winter_Xuanwu, Xuanwu_Work_Assets_v44, Xuanwu_Work_Fresh44 — 0 пропавших скриптов, 0 сломанных материалов; консоль без ошибок.
- Smoke по `scripts/README.md` (28.11, Unity 6000.6.7f1, изолированная копия проекта, ввод конфигов/подтверждений подменён только в копии): **30/30 PASS** — SceneGuard; Route (ровная плоскость без отказов, без плоскости — no ground, куб — capsule obstruction, 50° — slope); Shape terrain (неверный конфиг отклонён, копия TerrainData в XuanwuGenerated, исходник без изменений, защищённая зона нетронута, Undo возвращает ссылку); Placement (пустой/дубль ID отклонены, один экземпляр, повтор не дублирует, Undo убирает, пользовательский объект цел); Snow (веса = 1, исходник цел, >2 слоёв отклонено); Import/Material (оригиналы вне XuanwuGenerated отклонены, копии изменены); Backdrop (без коллайдера, повтор ID отклонён, меш переживает перезагрузку сцены); Lab (аддитивная сцена, исходная не грязнится); аудиты 01/05/10; Capture вне Play Mode отклонён. Результаты: [smoke-results.txt](../../../XuanwuReports/Smoke-6000.6/smoke-results.txt), харнесс и порядок запуска: [smoke/](smoke/README.md).
- 11 Capture в рабочем редакторе (Play Mode, Xuanwu_Work_Assets_v44, без сохранения сцены): PNG записан — [кадр](../../../XuanwuReports/screens/20261128_154537_279.png). Итого все 12 команд комплекта проверены; команды real_winter коллег не запускались (модифицируют рабочие сцены).
- Ссылки и пути: 114 ссылок в 45 документах навыка и Docs/Xuanwu проверены. В копии `Source/GRAYBOX_REBUILD_CONTRACT.md` две картинки указывали на `../visual-references/...` (путь внутри навыка) — исправлены на соседние файлы `Source/`. `Assets/.../Xuanwu_Work.unity` в scripts/README — шаблон пути, не ссылка.
- Резерв заменённых файлов v4 (17 шт., из `b99b152`) — [Backups/skill-v4-before-v4.4-restore-20261128](Backups/skill-v4-before-v4.4-restore-20261128/BACKUP_NOTE.md), вне Assets и активных skills.
- Текстуры: материалы AssetSlice01 (`Dark stratified rock`, `Walkable snow`, `Rime on strata`) ссылаются на TerrainSampleAssets 2048×2048 — импорт в 6000.6 исправен. TerrainData в Xuanwu_Work_Assets_v44 побайтно совпадают с веткой wnter-location и не имеют слоёв (так в исходнике). В v44 одет только эталонный участок ~25 м у тоннеля, остальное — грейбокс; полностью одетая версия из видео — `real_winter.unity` (меши, 1374 объекта, 0 пропавших скриптов/материалов).
