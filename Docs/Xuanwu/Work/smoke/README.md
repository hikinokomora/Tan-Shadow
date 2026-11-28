# Smoke-тесты инструментов Xuanwu (изолированная копия проекта)

Проверка по `scripts/README.md` навыка без участия рабочего проекта.

1. Создать пустой проект той же версии Unity:
   `Unity -batchmode -nographics -createProject <путь> -quit`
2. Скопировать 13 файлов `Assets/Editor/XuanwuTools/*.cs` в `<путь>/Assets/Editor/XuanwuTools/`.
3. **Только в копии** в `XuanwuCommon.cs` заменить ввод, чтобы тесты шли без диалогов:
   - `Read<T>()`: сначала брать путь из переменной окружения `XUANWU_SMOKE_CONFIG`, иначе `OpenFilePanel`;
   - `Confirm(...)`: возвращать `true`, если `XUANWU_SMOKE_CONFIRM == "1"`, иначе `DisplayDialog`.
4. Положить `XuanwuSmoke.cs.txt` как `<путь>/Assets/Editor/XuanwuSmoke.cs` и запустить:
   `Unity -batchmode -nographics -projectPath <путь> -executeMethod XuanwuSmoke.Main -logFile smoke.log`
5. Итог — `<путь>/smoke-results.txt`, код выхода 0 при всех PASS.

Команда 11 (Capture) требует Play Mode с Game View — проверяется в обычном редакторе.
