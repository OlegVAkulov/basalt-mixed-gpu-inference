# Basalt Mixed-GPU Inference Lab

*Blackwell + Ampere. One model. Two different GPUs.*

[English](README.md)

## Qwen4-35B-A3B NVFP4 на двух видеокартах

На той же Windows-сборке проверил **Qwen4 Unbound v1.1** на штатном порту. Два хода Harness завершились, все восемь запросов получили HTTP 200. [Замеры Unbound](benchmarks/experiments/20261209t172457z-qwen4-unbound-peer-500k-live/report.md)

В релизе от 9 декабря работает Basalt **0.7.2 Peer** на RTX 5060 Ti и RTX 3060 с окном 500 000 токенов и обновлённым MTP. Harness обработал изображение. После полной свёртки Qwen восстановил **3 из 3 контрольных значений посимвольно**. [Скачать сборку для Windows](https://github.com/OlegVAkulov/basalt-mixed-gpu-inference/releases/tag/v0.7.2-peer.1) · [Замеры и воспроизведение](benchmarks/experiments/20261209t132717z-qwen4-basalt-072-peer-500k/report.md)

Запустили Qwen4 на Windows с Basalt 0.7.1, RTX 5060 Ti и RTX 3060. Профиль Peer использует окно 500 000 токенов, int8 KV и строгий MTP. Прямой API-прогон обработал 490 015 входных токенов. Отдельные запросы проверили Vision и вызов инструмента. В живой сессии Harness после свёртки завершил тот же ход. [Сводка по Qwen4](docs/qwen4-peer-500k.md) · [Отчёт по 490K и Vision](benchmarks/experiments/20261207t075524z-qwen4-peer-exclusive-500000/report.md) · [Отчёт о свёртке](benchmarks/experiments/20261207t100602z-qwen4-peer-500000-live-harness-compaction/report.md) · [Повторная приёмка кандидата Basalt 0.7.1](benchmarks/experiments/20261208t043451z-qwen4-peer-071-candidate-490k-vision/report.md) · [Исправление Vision и итоговая приёмка](benchmarks/experiments/20261208t045244z-qwen4-peer-071-candidate-490k-vision/report.md)

Первоначальный эксперимент с Inkling 2 Mini NVFP4 документирует воспроизводимую сборку для Windows в Basalt Peer на GeForce RTX 5060 Ti 16 ГБ (SM120) и RTX 3060 12 ГБ (SM86). Измеренный профиль использует один слот на 131 072 токена, FP8 KV, DSpark и динамический GPU Vision. Это самостоятельный проект на базе [Basalt Хесуса Гульфо и контрибьюторов](https://github.com/jesdga95/basalt). Поддержка Ampere основана на [PR #442 от cooperdk](https://github.com/jesdga95/basalt/pull/442). [Пакет NVFP4](https://huggingface.co/nathaninline/Inkling-2-Mini-NVFP4-Basalt/tree/362d4b0db92b8f934cf0d0e317f4cb2180c035f2) подготовил nathaninline на базе [Inkling 2 Mini от Thinking Machines Lab](https://huggingface.co/thinkingmachines/Inkling-2-Mini).

В статье я разбираю, откуда взялась численная ошибка при совместной работе двух карт, что изменили патчи и как я сверял результат с эталоном BF16. Там же можно запустить «Аквариум» в браузере. [Инженерный разбор](https://akumail.ru/ai/basalt-mixed-gpu-inference/) · [Публикация в LinkedIn](https://www.linkedin.com/feed/update/urn:li:activity:7534878253870796800/)

Basalt я исследую на собственном оборудовании. Для пилота ИИ в компании с 1С я предлагаю выбрать одну повторяющуюся задачу и договориться с командой, как замерять время и проверять результат. На сайте я показываю это на примере табеля и двух документов Word. [С чего начать пилот ИИ в компании с 1С](https://akumail.ru/vnedrenie-ii-v-kompanii-s-1c/) · [Опыт Олега Акулова](https://akumail.ru/experience/)

## Qwen Launcher

Локальный Qwen сам разработал и проверил Windows-приложение для запуска и остановки модели, отображения прогресса и проверки обновлений. [Launcher](launcher) · [Report](benchmarks/experiments/20261207t120850z-qwen-launcher-124-agent-work/report.md)

## Что измерили

| Проверка | Результат |
| --- | --- |
| KLD по WikiText-2, 100 окон, 25 500 сопоставимых строк, одна карта и Peer | 0,00593 и 0,00589. Парный 95% интервал для разности [−0,000286, +0,000226] |
| PPL и совпадение Top‑1 с BF16 | 7,0770 / 96,71% на одной карте и 7,0799 / 96,66% на Peer |
| Декодирование на коротких API-запросах | Медиана 88,99 ток/с с DSpark и 65,82 ток/с без него, по шесть вызовов |
| Поиск кода в длинном вводе | 129 447 токенов на входе, 67,60 с prefill, 68,86 с полный запрос |
| «Аквариум» | Пользователь возобновил ход после лимита в 32 768 выходных токенов. Агент выдал автономный HTML, Edge подтвердил движение в 1440 × 900. |

KLD измерена с teacher forcing на одном эталоне. Парный 95% доверительный интервал разности включает ноль. [Материалы «Аквариума»](benchmarks/aquarium/README.md) содержат неизменённый промпт, итоговый HTML, отчёт, кадры и сокращённый журнал. Сцена осталась стилизованной. [Описание оборудования](docs/hardware.md) содержит данные о размещении и границы измерений памяти.

## Воспроизведение

Текущий рабочий профиль лаборатории — [Windows Peer на 370 688 токенов](configs/inkling-peer-370688.json) с исправлением коротких окон prefill на SM86. В [прогоне 6 декабря](benchmarks/experiments/20261206t110314z-aquarium5d-fenced-peer-compaction) зафиксированы три принятые сводки Harness и HTML на момент ручной остановки задачи.

1. [Инструкция для Windows](docs/build-windows.md) фиксирует исходную ревизию, порядок патчей, параметры сборки, SHA‑256 весов и эталона.
2. [run-peer.ps1](scripts/run-peer.ps1) запускает сервер на loopback. [quality.ps1](scripts/quality.ps1) повторяет замер Single и Peer после освобождения GPU.
3. `python scripts/verify-release.py` проверяет опубликованные артефакты без GPU. [Результаты измерений](benchmarks/README.md) содержат данные и методику.

[Архитектура](docs/architecture.md), [оборудование](docs/hardware.md), [диагностика](docs/troubleshooting.md) и [история экспериментов](docs/experiment-history.md) описывают исправления, неудачные попытки и ограничения.

[Архив экспериментов](benchmarks/experiments/README.md) содержит успешные, прерванные и неудачные прогоны с измерениями, проверками и артефактами. [Порядок записи и публикации](docs/experiments.md).

В повторном испытании 8 декабря Inkling NVFP4 запустили на свежем коммите da5506e6, с одной картой и в Peer. [Сравнение A/B/C, отказ загрузки KV-пула и патчи для воспроизведения](docs/inkling-sm86-da5506e6.md).

[GitHub Release v0.1.0](https://github.com/OlegVAkulov/basalt-mixed-gpu-inference/releases/tag/v0.1.0) · [Hugging Face Dataset](https://huggingface.co/datasets/OlegAkulov/basalt-mixed-gpu-benchmarks) · [Hugging Face Space](https://huggingface.co/spaces/OlegAkulov/basalt-mixed-gpu-lab)

[Состав v0.1.0](CHANGELOG.md) · [Проверки релиза](docs/release-verification.md) · [Подготовка Dataset и Space для Hugging Face](huggingface/README.md) · [Лицензии и авторство](NOTICE.md).
