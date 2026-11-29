# Spring_Qinglong: оптимизация без удаления + плавный хвост Цинлуна — handoff

> Состояние на 29.11.2026, ветка `main`, Unity 6000.6.7f1 (HDRP). Файл для продолжения работы в другой сессии.
> Читать вместе с `CLAUDE.md`, `ARCHITECTURE.md` §0, §2, §13.1 (особенно §13.1.4, §13.1.8, §13.1.9), §29.

## Обновление 29.11.2026 (ветка `feature/spring-qinglong-optimization`): задача A собрана

Шаги 1–5 из §5 выполнены. Хвост (задача B, §7) **не трогали**.

**Что собрано** (`Tools/Tan Shadow/Spring/Optimization/Build Batches`):
- 654 рендерера скал → 57 инстанс-батчей (`Generated/SpringInstances.asset`), LOD0 — исходный меш, LOD1/LOD2 — `Generated/Instanced/*` (34 уникальных меша: 294 643 / 155 350 / 83 247 тр.).
- **Новое по сравнению с планом:** тени скал рисуют не инстансы, а теневые прокси `Batches/Shadow_*` (55 чанков по 60 м, LOD1/LOD2, только позиции, один материал `M_SpringShadowProxy`, `ShadowsOnly`). Причина: у инстансов общие на весь каньон `worldBounds`, и HDRP рисовал каждый батч во всех 4 каскадах (дистанция теней 500 м) — треугольников становилось больше, чем без слоя.
- 72 рендерера плюща/орхидей → 27 чанков без децимации (`Batches/Chunk_*`, одна ступень LODGroup 0.02).
- Исключено (не тронуто): 33 294 под `LODGroup` (Painted Foliage), 17 луж, 17 крыш и 9 камней укрытий маршрута, 7 рантайм-объектов, 2 с `MaterialPropertyBlock` (новое исключение).
- Слой: `sources` (под инстансы) и `batchedSources` (под чанки) прячутся раздельно; у LOD2 в пределах дистанции теней тень не пропадает; `cullBelow` 0.008 → 0.005.
- Сгенерированные ассеты: 412 файлов, ~86 МБ на диске (Shadows 62 МБ, Instanced 24 МБ).

**Исправлено:** в коммите `5defcf2` сцена была сохранена с включённым слоем и 270 чанками без мешей (ассеты удалены) — скалы были невидимы. Пересборка это убрала.

**Детерминизм:** `MeshLodUtility.GenerateMeshLods` на **переиспользуемом** scratch-меше давал разные индексы от прогона к прогону. Теперь scratch новый на каждый меш — два повторных `Build` дают побитово одинаковые ассеты и сцену.

**Проверено:**
- Иерархия исходных объектов до/после: 44 828 объектов, 123 622 компонента, пути, компоненты, `enabled` и тени рендереров/коллайдеров совпадают (`diff` пустой).
- `Revert` → 0 скрытых исходников, `Batches` выключен; `Toggle` ×3 — переключается туда и обратно; повторный `Build` не плодит объекты и файлы.
- Визуально (рендер Main Camera 960×540 в Edit Mode, слой выкл/вкл): средняя разница 0.1–1.0 из 255, шум между двумя одинаковыми рендерами 0.02; разница — на дальних стенах (геометрия LOD1/LOD2). Кадры: `Assets/Screenshots/spring_qinglong_opt_{off,on}_{overview,canyon_mid,dragon_far,dragon_close,trail}.png`.

**Замеры** (Play Mode, Game view, `UnityStats`, macOS, эта сессия; слой выкл → вкл):

| Ракурс | Draw calls | SetPass | Треугольники | Shadow casters |
|---|---|---|---|---|
| overview | 1 788 → 677 (−62 %) | 102 → 129 (+26 %) | 7.37 → 4.86 млн (−34 %) | 221 → 32 |
| canyon_mid | 1 994 → 999 (−50 %) | 142 → 178 (+25 %) | 7.27 → 5.47 млн (−25 %) | 389 → 90 |
| dragon_far | 2 092 → 895 (−57 %) | 144 → 166 (+15 %) | 8.00 → 5.51 млн (−31 %) | 345 → 49 |
| dragon_close | 1 767 → 690 (−61 %) | 145 → 164 (+13 %) | 7.37 → 5.44 млн (−26 %) | 303 → 60 |
| trail | 2 375 → 1 126 (−53 %) | 181 → 206 (+14 %) | 10.6 → 6.96 млн (−34 %) | 554 → 211 |

- GPU-время (FrameTimingManager, медиана, шумно): 10.3→9.4, 13.8→11.4, 12.6→11.7, 15.4→11.5 мс.
- **SetPass вырос на 13–26 % — цель −20 % не достигнута.** Инстанс-вызовы идут мимо SRP Batcher, и каждая копия материала — отдельный SetPass. Убрать можно только через BatchRendererGroup / GPU Resident Drawer (глобальная настройка HDRP — нужно решение автора).
- Ракурсы не совпадают с baseline §3.2 (другая машина, `canyon_mid` перенесён из скалы в `(−20,10,90)`, добавлен `trail`), поэтому сравнение — выкл/вкл в одной сессии.

**Осталось:** хвост (§7), решение по SetPass, проверка на целевом железе.

## 0. Главное в трёх строках

1. **Сцена сейчас в промежуточном состоянии и проект не компилируется:** `SpringQinglongOptimization.cs` ещё написан под старый «объединённые чанки для всего», а `SpringOptimizationLayer.cs` уже переписан под GPU-инстансинг скал + чанки для плюща. Нужно переписать editor-инструмент (шаги 4–5 ниже).
2. **Уже сделано:** восстановлены битые тайлы травы, добавлены исключения в `.gitattributes`, снят baseline, написан runtime-слой инстансинга и набор данных, аудит сцены и классификация, проверен встроенный генератор LOD, собран и затем удалён первый вариант чанков.
3. **Хвост Цинлуна не трогали.** Диагностика выполнена, причины найдены, план правок готов (раздел 7).

---

## 1. Задача (кратко, из промта)

Две задачи, обе без удаления объектов, без изменения арт-направления и без коммита:

- **A. Оптимизация `Assets/_Game/Scenes/Spring_Qinglong.unity`** по образцу осенней локации: LOD там, где их нет, батчи/инстансинг статики, меньше draw calls, SetPass и теневых кастеров. Исходные объекты, компоненты, коллайдеры, маркеры, свет, звук, VFX не удалять и не отключать. Нужен слой с `Toggle`/`Revert`.
- **B. Убрать дёргание костей хвоста Цинлуна** на всём маршруте (`Opening`, `Leg`, `Turn`, `Departure`, `Return`, encounter/scripted), без растяжения костей, без зависимости от FPS, не убивая волну.

## 2. Решения, согласованные с автором (не менять без него)

| Вопрос | Решение |
|---|---|
| Битые `Canyon Grass Tiles.asset` | **Перепечь** существующим `QinglongHillGrass.BakeTo` с сохранением GUID и добавить в исключения `.gitattributes` |
| Причины рывков в самой траектории (излом на `glide`, вход Departure под 42°, радиусы Opening/Turn 0.6–6 м) | **Сначала не трогать.** Делать только крен, мягкий предел изгиба, мягкие ворота/потолок, Pose после Lunge, ограничение dt, подшаги. Траекторию менять только если после этого трейсы всё ещё показывают рывки — и с показом цифр |
| Плющ и орхидеи (тонкая альфа-геометрия) | **Батч без децимации**: объединить по чанкам, LOD1 = тот же меш, LOD2 = cull по экранному размеру |
| Скалы: объединённые чанки или инстансинг | **GPU-инстансинг** (выбран после замера: 726 рендереров используют всего 106 уникальных мешей; объединение дублировало бы ~430 МБ ассетов и ~200 МБ видеопамяти) |

## 3. Факты по сцене (проверено в редакторе)

### 3.1. Объём
- 44 834 GameObject, 34 146 `MeshRenderer`, 4 `SkinnedMeshRenderer`, 9 859 `LODGroup`, 1 `ParticleSystem`, 3 `Light`, 4 `Volume`, 586 `Collider`, 0 `AudioSource`, 3 `Animator`.
- **33 294 рендерера под `LODGroup`** — это растения `Painted Foliage` (9 554 prefab-инстанса). Их видимостью управляет `QinglongFoliage` через `forceRenderingOff` по ячейкам 10×10 м — **не батчить, не трогать**.
- **726 статических рендереров без LOD** — кандидаты: ~3.51 млн треугольников, 654 теневых кастера, 106 уникальных мешей, 60 материалов. Из них 117 — дальний задник `x < −150`.
- Без LOD остаются: стены `WallPattern_01..10` (48–77 мешей каждая), корневые скалы, `Ivy on canyon rocks` (72), орхидеи (36), 17 луж (прозрачные), `spaceThing` (45 524 тр.), `Canyon Ground`.
- Лайтмапы не запечены (`m_LightmapIndex = 65535`). Occlusion Culling запечён (`Spring_Qinglong/OcclusionCullingData.asset`, `Canyon Occlusion Area`).

### 3.2. Baseline (Play Mode, Game view 960×540 в редакторе, `UnityStats`)

| Ракурс | Draw calls | SetPass | Треугольники | Shadow casters |
|---|---|---|---|---|
| Обзор каньона `(0,60,−25) → (−15,0,260)` | 1 771 | 98 | 7 340 392 | 222 |
| Середина каньона `(−10,8,150) → (−30,6,320)` | 1 343 | 64 | 5 528 785 | 313 |
| Дракон издалека `(0,12,10) → дракон` | 1 866 | 103 | 7 650 586 | 332 |
| Дракон крупно (28,6,−28 от центра дракона) | 1 657 | 126 | 7 120 091 | 274 |

- Globalsd рендерера дают около 852 draw calls через SRP Batcher, поэтому «чистый» выигрыш от объединения ограничен ~726−270 ≈ 450 вызовов плюс тени.
- Время CPU/GPU в редакторе шумит (5–30 мс, выбросы 900 мс). Для сравнения брать счётчики, а не время.
- Кадры: `Assets/Screenshots/spring_qinglong_opt_before_{overview,canyon_mid,dragon_far,dragon_close}.png`. Ракурс «пол/тропа» **не снялся** (возвращал `null` из execute_code) — переснять.
- `canyon_mid` снят изнутри скалы (камера `(−10,8,150)`) — выбрать другую точку.
- Позиции персонажа: Player `(−0.7, 0, 1.2)`, Main Camera `(0, 2.4, −11)`, жемчужина `(−28.5, 1.2, 112.6)`, дракон `(−23.1, 23.1, 114.2)`.

### 3.3. Дракон (для задачи B)
- **Масштаб 48, а не 16** — сцена перекрывает префаб.
- В сцене переопределены: `patrolPace = 0.333`, `waveAmount = 0.52`, `cruiseSpeed = 7.6`, `patrolHeight = 37`, `patrolRollSpeed = 5.65`.
- 228 костей. Длины: `Body.01` 4.84 м, `Body.02..08` ≈4.11–4.16 м, `Tail.01..06` 4.09–4.18 м, `Tail.07` 1.43 м, `Tail.08` 1.30 м, `Neck` 3.97 м, `Head` 4.16 м.
- `Animator`: `AC_Qinglong`, `updateMode = Normal`, `cullingMode = AlwaysAnimate`, `applyRootMotion = false`.
- Второго писателя костей после `LateUpdate` нет. Animator остаётся единственным писателем в двух случаях: после завершения Lunge (`StepScriptedMotion` вызывает `Pose()` только для Fall) и при `Time.deltaTime <= 0`.

## 4. Что уже сделано (и где это лежит)

### 4.1. Восстановлен битый ассет тайлов травы
- Причина: `.gitattributes` помечал `*.asset` как `unity-yaml` с `eol=lf`; git нормализовал CRLF→LF в бинарном `TerrainData`-подобном файле. Файл был обрезан на 108 байт, Unity не мог его загрузить → `QinglongHillGrass` уходил в дорогую рантайм-генерацию.
- Сделано: `QinglongHillGrass.BakeTo` в временный путь → `name = "Canyon Grass Tiles"` → `File.Copy` поверх реального ассета → `DeleteAsset` временного → `ImportAsset(ForceUpdate)` → ссылка `bakedTiles` переназначена через `SerializedObject` → компонент перевключён.
- Проверено: GUID сохранён (`bf2c849a27b39ae42acd828276013d21`), `useBake = true`, размер 17 744 468 = размер в заголовке.
- В `.gitattributes` добавлено:
  ```
  "Assets/_Game/Art/Materials/SpringStyle/Canyon Grass Tiles.asset" binary !eol -unity-yaml !linguist-language
  Assets/_Game/Art/Spring/Optimization/Generated/** binary !eol -unity-yaml !linguist-language
  ```
- Скрипт проверки: `C:\Users\aam85\AppData\Local\Temp\opencode\scan_binary_assets.py` (обходит `Assets`, сверяет размер в заголовке бинарного ассета с размером файла). Сейчас: 67 бинарных ассетов, все целы.

### 4.2. Runtime-слой инстансинга (готов, но не собирается инструментом)
- `Assets/_Game/Scripts/Spring/SpringInstanceSet.cs` — `ScriptableObject`: `Batch[]`, в каждом `lods[3]`, `submesh`, `material`, `shadows`, `receiveShadows`, `layer`, `renderingLayers`, `lightProbes`, `reflectionProbes`, `Matrix4x4[] instances`, `Bounds[] bounds`, `float[] sizes`, `Bounds total`.
- `Assets/_Game/Scripts/Spring/SpringOptimizationLayer.cs`:
  - `ExecuteAlways`, `Configure(Renderer[] replaced, GameObject batchRoot, SpringInstanceSet set)`.
  - При включении: `forceRenderingOff = true` для исходников (не сериализуется), `RenderPipelineManager.beginCameraRendering` → рисование.
  - LOD на каждый инстанс по `size / (2·d·tan(fov/2)) · lodBias`, пороги `lod1Below = 0.25`, `lod2Below = 0.08`, `cullBelow = 0.008` (все `[Tbd]`).
  - Инстансы вне кадра ближе `shadowRange` рисуются `ShadowsOnly` мешем LOD1. `shadowRange = 0` → берётся `HDShadowSettings.maxShadowDistance`.
  - Материалы: рантайм-копии с `enableInstancing = true` (`HideAndDontSave`), исходные материалы не меняются. В редакторе копия синхронизируется с исходником каждый кадр.
  - `Graphics.RenderMeshInstanced` батчами по 511, LOD2 без теней.
  - При выключении компонента: исходники снова видны, копии материалов уничтожаются.
- Плющ/орхидеи: тот же компонент показывает дочерний `Batches` (объединённые чанки). Активность `Batches` переключает меню вместе с компонентом; в `OnDisable` иерархия не трогается (вызывается и при выгрузке сцены).

### 4.3. Editor-инструмент (написан под старую схему — переписать)
`Assets/_Game/Scripts/Editor/SpringQinglongOptimization.cs`, меню `Tools/Tan Shadow/Spring/Optimization/`:
- `Audit Scene` (готово, работает): пишет `Logs/SpringQinglongOptimization.md`.
- `Build LODs`, `Build Batches`, `Toggle Optimization`, `Revert Optimization`.
- `Plan(scene)` (готово):
  - на время планирования выключает слой, иначе повторный запуск видит свои же `forceRenderingOff` и пропускает всё;
  - собирает стены укрытий из `QinglongPatrolRoute.shelters[i].stone` (private, через `SerializedObject`) и исключает эти камни и крыши;
  - исключения: неактивные, `hideFlags != None`, `forceRenderingOff`, под `LODGroup`, без меша/материала, прозрачные (`renderQueue > 3000`), лайтмапленные, под `SkinnedMeshRenderer`/`Animator`/`ParticleSystem`, со своим скриптом, под чужим скриптом-предком (белый список: `SpringDragonEncounter`, `YinYangCover`, `QinglongRockTone`, `SpringEnvironmentStyle`), имена `Beach_Rock_Formation*` / `Icelandic_Rock_taclb*`;
  - группировка по `(чанк, материал, shadowCastingMode, receiveShadows, layer, renderingLayers, lightProbeUsage, reflectionProbeUsage)`;
  - `Kind.Solid` (без alpha-test) и `Kind.Foliage` (`_ALPHATEST_ON` или `renderQueue >= 2450`).
  - Аудит дал: **726 рендереров, 440 групп при чанке 60 м, 270 при 120 м**. Итоговая константа — `ChunkSize = 120f`.
- `BuildSourceLods` (готово): читает меши через `Mesh.AcquireReadOnlyMeshData` (работает и с нечитаемыми FBX-мешами, импорт не меняется), заливает в один переиспользуемый scratch-меш, `MeshLodUtility.GenerateMeshLods(scratch, 4)`, берёт уровни 0/1/2 индексов на сабмеш. Проверка: генератор не переставляет вершины (иначе бросает исключение). Проверено на `Huge_Icelandic_Lava_Cliff_siEoZ_Mid`: 19 477 → 9 789 → 4 992 тр., детерминированно (побитово одинаковые индексы на двух чистых копиях).
- `Builder` + `SaveMesh` — объединение с пересчётом нормалей/тангентов (учёт отражения), детерминированными именами, перезаписью своих ассетов.
- `Build` — собирает чанки, `LODGroup` с порогами 0.60/0.15/0.03 (для плюща — одна ступень 0.02), статические флаги `OccluderStatic | OccludeeStatic` (без `BatchingStatic`, т.к. меши уже объединены, и без `ContributeGI`, т.к. лайтмапов нет), деактивирует устаревшие чанки.

### 4.4. Первый прогон чанков (сделан и откачен)
- Собран 1 раз: 270 чанков × 3 LOD = 756 рендереров, `LOD0 3 509 912 / LOD1 1 721 988 / LOD2 880 620` тр., **428 МБ ассетов**.
- После решения об инстансинге удалены **только свои** объекты и ассеты: 270 объектов `Batches`, 756 мешей `Chunk_*`. Исходные рендереры снова видимы (проверено: `forceRenderingOff = 0`).
- Корень `Spring_Qinglong_Optimization` с компонентом `SpringOptimizationLayer` остался в сцене (слой выключен).

### 4.5. Состояние git
- Ветка `main`, ничего не коммитилось.
- Изменены: `.gitattributes`, `Canyon Grass Tiles.asset`, `Spring_Qinglong.unity`, плюс 4 `.mat` получили свойство `_SpringLeafGreen` (побочный эффект перекомпиляции шейдера, безобидно).
- Новые: `Assets/_Game/Art/Spring/` (папка `Optimization/Generated`, сейчас пустая после удаления), `Assets/_Game/Scripts/Spring/SpringInstanceSet.cs`, `SpringOptimizationLayer.cs`, `Assets/_Game/Scripts/Editor/SpringQinglongOptimization.cs`, скриншоты `Assets/Screenshots/spring_qinglong_opt_before_*`.
- **Чужая работа в stash:** `stash@{0}` — `On autumn/decals-stones-palette: WIP before switching to main (autumn grass/bamboo)` — это метёлки травы (готовы, 10/10 тестов `AutumnGpuGrassTests` проходят). **Не терять.**

## 5. Что осталось сделать по оптимизации

### Шаг 1. Вернуть компиляцию
`SpringQinglongOptimization.cs` вызывает `layer.Configure(sources, batches.gameObject)` (2 аргумента), а новый слой требует 3 (`SpringInstanceSet`). Также `Build` создаёт чанки для всего. **Переписать `Build` и `BuildBatches`** по шагу 2–3.

### Шаг 2. Скалы → инстансинг
В `Build`:
1. Разделить план: `Kind.Solid` → инстансинг, `Kind.Foliage` → чанки (текущий код `Builder`/`SaveMesh` для плюща оставить, но `levels = 1`).
2. Для каждого уникального меша скал сохранить LOD1 и LOD2 как ассеты:
   - имя `Assets/_Game/Art/Spring/Optimization/Generated/Instanced/<meshName>_LOD1.asset` (санитайзить имя);
   - меш = все сабмеши, индексы уровня `plan.Lods[mesh][s][1]`, вершины компактные (только используемые);
   - LOD0 — **сам исходный меш**, никаких копий.
3. Батчи инстансинга: ключ `(меш, сабмеш, материал, shadowCastingMode, receiveShadows, layer, renderingLayers, lightProbeUsage, reflectionProbeUsage)`. В `instances[]` — `Matrix4x4` (мировой), в `bounds[]` — мировой AABB инстанса, в `sizes[]` — `max(bounds.extents)` (для LOD по экранному размеру), `total` — объединённый AABB.
4. Данные положить в `SpringInstanceSet` по пути `Assets/_Game/Art/Spring/Optimization/Generated/SpringInstances.asset` (перезаписывать существующий, не создавать дубликаты).
5. `layer.Configure(plan.Sources.ToArray(), batches.gameObject, set)`.
6. Для `Kind.Foliage` (плющ/орхидеи) — чанки 60–120 м, один LOD-рендерер на чанк, `LODGroup` с одной ступенью `0.02`.

Ожидание: ~726 исходных рендереров → ~100–300 инстанс-батчей (+ тени), память +~15 МБ (LOD1/2 на 106 мешей), **без** дублирования геометрии LOD0.

### Шаг 3. Проверка после сборки
- В Play Mode и Edit Mode: скалы на месте, LOD не «прыгает», тени не пропадают, плющ не рвётся.
- `Toggle` → должны вернуться исходники, инстансы исчезнуть. `Revert` → исходный вид.
- Повторный `Build` не плодит объекты/ассеты (сравнить число файлов и объектов до/после).
- Ничего не удалено: сравнить иерархию. Снимок «до» при первом прогоне: **44 834 объекта, 123 640 компонентов** (`Logs/spring_hierarchy_before.txt`). После сборки разница = только добавленный корень и его дети.
- Замеры повторить на тех же камерах, что в §3.2, плюс переснять «пол/тропу».
- **Проверить свет**: `lightProbeUsage` у инстансов берётся из исходных рендереров; в HDRP без light probes это ambiente. Сравнить скриншоты «до/после» — если скалы потемнели/посветлели, поправить (например, использовать `LightProbeUsage.CustomProvided` или проброс амбиента).
- **Occlusion**: инстансы не участвуют в occlusion culling (Main Camera и так `useOcclusionCulling = false`). Не перепекать occlusion, пока не решено, надо ли включать его камере.

### Шаг 4. Бюджет и отчёт
Цели `[Tbd]`: draw calls −30 %, SetPass −20 %, shadow casters −25–40 %, треугольники на дальних дистанциях −40 %, frame time не хуже baseline. Если не сходится — не удалять объекты, оставить часть как есть, записать цифры.

### Шаг 5. Документация
- `ARCHITECTURE.md` §13.1 — добавить раздел «Оптимизация Spring_Qinglong»: слой `Spring_Qinglong_Optimization`, инстансинг скал, чанки плюща, меню, `Toggle`/`Revert`, ограничения (Occlusion, будущий `DeadWorld`).
- **Важно для будущего `DeadWorld`:** сейчас в весенней сцене его нет, но §13.1.8 требует серый грейбокс и исчезновение растительности/воды после победы. Когда его добавят:
  - combined-корень плюща должен попасть в `worldRoots` (иначе останется цветным);
  - combined-плющ должен попасть в `aliveOnly` (иначе станет серым вместо исчезновения);
  - инстансы скал `DeadWorld` не увидит вообще — понадобится доработка (например, компонент слоя сам подменит материалы на серые по событию победы).

## 6. Ограничения и грабли (проверено)

- **Нельзя** делать `renderer.enabled = false` у исходников: `QinglongPatrolRouteBaker` ищет крыши/камни по `renderer.enabled` и сломается.
- **Нельзя** `SetActive(false)` исходников: пропадут коллайдеры, а на них Raycast’ы дракона, камеры, encounter.
- **Нельзя** батчить `Canyon Ground` (инвалидирует `bakedTiles` → дорогая рантайм-генерация травы), `Painted Foliage` (его `forceRenderingOff` перезапишется), лужи (прозрачные, исчезают после победы), жемчужину, дракона, игрока, птиц.
- `SpringCanyonBuilder` обращается к корням сцены **по индексу** (`GetRootGameObjects()[0]`) — новый корень ставить **последним** (`transform.SetAsLastSibling()`).
- Объекты, созданные в рантайме/скрытые (`Grass x, y`, `Pearl VFX Preview`, `Flying birds`), отфильтровывать по `hideFlags != None`.
- `Mesh.AcquireReadOnlyMeshData` + `MeshLodUtility.GenerateMeshLods` работают в редакторе и не меняют импорт.
- `UnityEditor.MeshLodUtility.GenerateMeshLods` **не** переносит вершины, только строит LOD-индексы. Проверять это после каждого апдейта Unity.
- В `execute_code` компилятор — CodeDom (C# 6 без pattern matching `is Mesh m`, без `using var` в старых местах). Roslyn недоступен. Любой `Object` в execute_code брать как `UnityEngine.Object` (иначе ambiguous).
- `UnityStats.drawCalls` обновляется только от кадра Game view, поэтому замеры делать в **Play Mode** с фиксированной `Main Camera` (отключить `SpringFollowCamera`) и `Application.runInBackground = true`.
- Play Mode в редакторе не тикает без фокуса окна Unity: перед прогоном запускать `powershell -NoProfile -File C:\Users\aam85\AppData\Local\Temp\opencode\focus_unity.ps1`.
- `AssetDatabase.DeleteAsset` блокируется MCP safety checks — передавать `safety_checks: false`, и только для **своих** временных/сгенерированных файлов.
- Материалы скалов читают **мир** (`Position space = World`, `m_Space = 4`), а плющ — HDRP Lit без object-space эффектов, поэтому объединение геометрии не меняет вид.

## 7. Хвост Цинлуна: диагностика и план

### 7.1. Что происходит за кадр
- `QinglongDragon.LateUpdate` → `Step` (подшаги ≤ 0.036 с) → `StepPatrol`/`StepScriptedMotion` → `AdvancePatrolPose` (`track`/`hist`, `upCur`, `phase`, `amp`, `Trim`) → один раз за кадр `Look` → `Pose` → `PawIK`.
- `Pose` ставит `J[i]` в мировых координатах, `spine[i].SetPositionAndRotation` по `WriteOrder`.
- В патруле работает `SmoothPatrolSpine`; при `scriptedMotion != None` он отключается, и поза берётся из обычного пути.

### 7.2. Причины (по вкладу)
1. **Крен считается неверно.** `Patrol.cs:393-397`: `Vector3.SignedAngle(before, tangent, up)` берёт полный 3D-угол (тангаж попадает в крен), знак мечется возле 180°, ошибка до ±42°. `Clamp(correction, ±85·dt)` пропускает шум без фильтра. Дальше через `hist.up` шум попадает в точки тела (при `aLat ≈ 3.7 м` 3° дают ≈ 0.2 м) и в `jointUp` (ограничение кручения ≈ 47° его не держит).
2. **Жёсткий `maxBend`** (`Patrol.cs:438, 448`): цепочка даёт минимальный радиус ≈ 0.14·L ≈ 12.6 м, а радиусы пути Opening ≈ 0.6 м, вершина Turn ≈ 2.6 м, орбита ≈ 3–6 м. Вход/выход из насыщения даёт изломы угловой скорости.
3. **Жёсткие переключатели** (`Patrol.cs:429-432, 462-474`): ворота (`Dot < 22 && Dot(planar, fwd) < 0`) включаются скачком на 12°+; потолок включается/выключается по `patrolPhase != Departure`, проекция жёсткая и не ограничена `maxBend`.
4. **Изломы траектории** (`Patrol.cs:262-267` — кубика на шаре, `QinglongPatrolRoute.cs:77` + `Patrol.cs:328-332` — вход Departure под 42° вниз, полоса входит горизонтально; `1−(1−p)^1.55` даёт бесконечное торможение). Скачки скорости: Turn→Leg 4.5→0.5 м/с, касание 5→2.2, Departure 25→46→75 м/с.
5. **Отключение `SmoothPatrolSpine` на старте Lunge/Fall** (`QinglongDragon.cs:1743`, `Encounter.cs:48-50, 69-73`): меняются `ds`, `h`, убираются `SmoothPatrolPosition` и `ConfinePatrolPoint`; после Lunge `Pose()` не вызывается вообще, хвост отдаётся Animator.
6. **Мелочи:** `directionBlend * .75` вместо `1−exp(−.75·13·dt)`; `spineDeltaTime` не ограничен сверху (`QinglongDragon.cs:255, 271`); `Append` отбрасывает < 1e-3; `Trim` (не проблема); поиск сегмента `bodyP` только вперёд (`QinglongDragon.cs:1780`) может перескочить сегмент на петле (Opening/ Turn).

### 7.3. План правок (в этом порядке, каждая — отдельно с трейсом)
| # | Файл / метод | Что сделать |
|---|---|---|
| 1 | `Patrol.cs` / `AdvancePatrolPose` (393-397) | Крен только по рысканию: `SignedAngle(Flat(before), Flat(tangent), up)`. `Clamp` → экспонента `correction * (1 − exp(−dt·k))`, лимит 85°/с оставить внешним |
| 2 | `Patrol.cs` / `SmoothPatrolSpine` (448, 459) | Мягкий предел изгиба: `RotateTowards(prev, goal, maxBend·tanh(angle/maxBend))` |
| 3 | `Patrol.cs` / `SmoothPatrolSpine` (429-432, 462-474) | Ворота и потолок — весами `SmoothStep` в полосе; потолок гасить/включать через `MoveTowards(dt)` и ограничивать `RotateTowards` как пол |
| 4 | `QinglongDragon.cs` / `Step` (265) | Подшаг 0.036 → ~0.008 с или добавлять точки по расстоянию (≤ 0.5 м) |
| 5 | `Patrol.cs` (416, 447, 480) | `spineDeltaTime = min(dt, .1)`; `1 − exp(−dt·13·.75)`; `maxTwist` в градусах, не зависящих от масштаба |
| 6 | `Encounter.cs` / `StepScriptedMotion`, `QinglongDragon.Pose` | Вызывать `Pose()` после окончания Lunge; плавный вход/выход `SmoothPatrolSpine` (~0.2 с), плавно переносить `amp`/`up` |
| 7 | `Patrol.cs` / `AdvancePatrolPose` | (только если после 1–6 останутся рывки) `headU = SmoothDamp(headU, track[^1].u, ref v, ~0.12)` — гасит ступеньки скорости; учесть отставание головы (≈0.3 м в патруле, ≈9 м на вылете) |
| 8 | Траектория (`LegPoint`, `DeparturePoint`, `OpeningPoint`, `TurnPoint`, `CruisePoint`) | **Только с разрешения автора.** Сделать C1-касательные на `glide` и входе Departure, расширить радиусы Opening/Turn |

### 7.4. Диагностика (сделать до правок)
Editor/Play Mode инструмент, CSV/JSON по кадрам: мировые позиции/повороты `Tail.01..08`, `Body.*`, `Chest`, `Neck`, `Head`; угловая скорость/ускорение; длина кости; `PatrolPhase`, `headU`, `speed`, `amp`, `phase`, `patrolStation`, `Time.deltaTime`, кадр, позиция головы и тангент. Снять полный маршрут, отдельно 30/60/144 FPS и замедление. После правок — те же трейсы, сравнить графики (нет одиночных выбросов, нет смены знака на границах фаз).

### 7.5. Критерии
- Нет рывков в slow-mo на всём маршруте, нет растяжения/искажения костей, нет самопересечений и захода в пол/стены.
- Поведение не зависит от FPS (30/60/144), кости сохраняют длину, rest pose и клипы не менялись.
- Волна остаётся живой; амплитуду уменьшать только с согласованием.

## 8. Порядок продолжения (чеклист)

1. [ ] Открыть проект, дождаться компиляции; сейчас **ошибка** из-за несовпадения `Configure(...)` — это ожидаемо, чинится шагом 5.2.
2. [ ] Переписать `Build`/`BuildBatches` в `SpringQinglongOptimization.cs` под инстансинг (§5.2), собрать.
3. [ ] Проверить Toggle/Revert, идемпотентность, иерархию (§5.3), свет и тени.
4. [ ] Снять after-скриншоты на тех же камерах + «пол/тропу», замерить счётчики, сравнить с §3.2.
5. [ ] Записать отчёт `Logs/SpringQinglongOptimization.md`: что забатчено, что пропущено и почему, метрики до/после, риски, `[Tbd]`.
6. [ ] Хвост: инструмент трассировки → «до» → правки 1–6 → «после» → проверка FPS.
7. [ ] Обновить `ARCHITECTURE.md` §13.1 (оптимизация, ограничения, будущий `DeadWorld`) и, если менялись решения по хвосту, §13.1.4.
8. [ ] Ничего не коммитить и не пушить. Чужой stash `autumn/decals-stones-palette: WIP before switching to main (autumn grass/bamboo)` не терять.

## 9. Полезные пути

- Сцена: `Assets/_Game/Scenes/Spring_Qinglong.unity`
- Новые скрипты: `Assets/_Game/Scripts/Spring/SpringInstanceSet.cs`, `SpringOptimizationLayer.cs`, `Assets/_Game/Scripts/Editor/SpringQinglongOptimization.cs`
- Генерируемое: `Assets/_Game/Art/Spring/Optimization/Generated/` (сейчас пусто)
- Отчёты: `Logs/SpringQinglongOptimization.md`, `Logs/spring_hierarchy_before.txt`
- Скриншоты «до»: `Assets/Screenshots/spring_qinglong_opt_before_*.png`
- Скрипт проверки битых ассетов: `C:\Users\aam85\AppData\Local\Temp\opencode\scan_binary_assets.py`
- Фокус окна Unity для Play Mode: `C:\Users\aam85\AppData\Local\Temp\opencode\focus_unity.ps1`
- Код хвоста: `Assets/_Game/Scripts/Spring/QinglongDragon.cs`, `QinglongDragon.Patrol.cs`, `QinglongDragon.Encounter.cs`, `QinglongPatrolRoute.cs`, `QinglongPatrolRouteBaker.cs`
