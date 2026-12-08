# Qwen Launcher 1.2.4 · a Windows app built by local Qwen

On December 7, 2026, Qwen4-35B-A3B NVFP4 ran locally on RTX 5060 Ti + RTX 3060 and built a Windows launcher through DeepSeek Harness. Qwen wrote the code and ran development and verification tools. The owner gave the requirements and approved steps when needed. [Brief](requirements.md) · [Source and build instructions](https://github.com/OlegVAkulov/basalt-mixed-gpu-inference/tree/main/launcher)

The app starts and stops the model, shows progress, keeps a stable Harness address, checks engine and model updates, and provides controls for candidate verification and rollback.

| Check | Result |
| --- | --- |
| Archived local tests | 57 passed, including configured scenario wiring and the installed shortcut |
| Public source rebuild | Windows Release build with 0 errors and 30 warnings |
| Public tests | 55 passed in a fresh directory |
| Archived off-screen smoke | Window, icon, 78% progress, stop confirmation, update panel and Ready state |
| Automatic activation on the working port | Open. Isolated switching and forced-start rollback were checked separately. |

The public copy uses generic paths in two test fixtures. Its two local installation checks are opt-in. [Archived tests](local-tests.txt) · [Public test rerun](public-tests.txt) · [Smoke and build evidence](checks.json)

Локальный Qwen сам написал и проверил приложение в Harness по заданиям владельца. Здесь доступны исходники Windows-лаунчера 1.2.4, краткое задание и результаты проверок.
