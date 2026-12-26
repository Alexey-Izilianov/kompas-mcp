# atlas-kompas-bridge (Linux, KsAPI)

Мост для КОМПАС-3D v24 на Astra Linux / Альт / РЕД ОС. Выдаёт тот же пакет v2,
что и Windows-мост `KompasMcp.exe --atlas-package`, поэтому сервер ATLAS не
меняется.

**Статус:** каркас. CLI, JSON-писатель и контракт готовы; вызовы KsAPI помечены
`TODO` и должны быть проверены на целевом стенде с установленным SDK. На Windows
этот модуль не собирается и не проверялся.

## Требования

- 64-битная Astra Linux SE 1.8, Альт Рабочая станция 11 или РЕД ОС 8.
- КОМПАС-3D v24 для Linux с SDK (обычно `/opt/ascon/kompas3d-v24/SDK`).
- clang, CMake, Ninja, Qt-заголовки, которые требует KsAPI.
- Лицензия КОМПАС. SDK-библиотеки не распространяются вместе с ATLAS.

## Сборка

```bash
cmake -S . -B build -G Ninja \
  -DCMAKE_CXX_COMPILER=clang++ \
  -DKOMPAS_SDK=/opt/ascon/kompas3d-v24/SDK
cmake --build build
```

## Запуск

```bash
./build/atlas-kompas-bridge --package /work/uzel.a3d --out /work/uzel.json
```

Пакет можно сразу отдать в ATLAS: выбрать JSON в окне «Импорт из КОМПАС-3D»
или отправить в `POST /api/v1/plm/revisions/{id}/cad/kompas/preview`.

## Контракт

Совпадает с ATLAS ADR-0024 и Windows-мостом:

```json
{
  "formatVersion": 2,
  "packageId": "...",
  "source": {"system": "KOMPAS-3D"},
  "document": {"designation": "АТЛС.301245.017", "name": "Корпус",
               "file": {"name": "uzel.a3d", "size": 12345}},
  "designation": "АТЛС.301245.017",
  "components": [
    {"designation": "АТЛС.301245.018", "name": "Кронштейн", "quantity": 2,
     "unit": "796", "positionNo": 1, "specSection": "Детали", "level": 1}
  ]
}
```

- Позиции и разделы считаются как в ГОСТ 2.106: детали/сборочные единицы, затем
  стандартные изделия; документация номер не занимает.
- GUID объекта KsAPI может быть добавлен в `guid` компонента; без него ATLAS
  свяжет по обозначению.
- Позиции и разделы из существующей спецификации `.spw` пока не читаются:
  текущий мост считает их по составу. Для авторитетной спецификации нужен
  отдельный разбор `.spw`.
- Вложенные сборки выгружаются отдельными пакетами (как `--atlas-batch` в
  Windows-мосте), каждая в свою черновую ревизию.

## Точки интеграции KsAPI

В `src/main.cpp` функция `readAssembly` — единственное место, зависящее от SDK:

1. Загрузить библиотеку КОМПАСа (`LoadKompasLibrary`, см. документацию SDK
   вашего выпуска) и получить `IApplication`.
2. Открыть `.a3d` невидимо (`ksinvisible` или документ без показа окна).
3. `IKompasDocument3D::TopPart` → обозначение и наименование.
4. `IPart7::Parts` (или `PartCollection(true)` в API5-стиле) — только **прямые**
   компоненты; для каждой вставки взять `IPart7::Marking`, `Name`, файл.
5. Сгруппировать одинаковые файлы, посчитать вставки, заполнить позиции/разделы.

Справка АСКОН: `help.ascon.ru/KOMPAS_SDK/24/ru-RU/ksapi_applicate.html`.
