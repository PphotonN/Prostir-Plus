# Prostir+ — notes for coding agents

- Product requirements: docs/PROJECT_SPECIFICATION.md. Status per requirement, with what was tested and how: docs/FEATURE_STATUS.md — record exact requirement IDs, commands, observed results and what was NOT run.
- Code: src/ (C# .NET 8 WinForms + WebView2; UI as plain ES modules in src/ui). Design: Windows 11 Fluent.
- Scenes: src/scenes/README.md is the full guide for making or porting a scene; start from src/scenes/_template.
- Never install or start the real (non-test) Prostir+ from inside a packaged app such as the Claude desktop app: it lands in that app's job (the app's restart ends it and every program opened from its desktop) and sees the app's private copy of `%LOCALAPPDATA%` and HKCU, so its settings and the uninstall entry never reach the real ones. Start it through Explorer (`explorer.exe <path to Prostir.exe>`) and run the installer from a process outside the app (for example `Win32_Process.Create`). 1.0.1 restarts itself through Explorer when it finds itself in a job.
- Test UI in an isolated instance (`--windowed --data <scratch folder>`), never against a real profile. Drive pages through the WebView2 DevTools Protocol (`WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS=--remote-debugging-port=9333`, `PROSTIR_DEVTOOLS=1`); no mouse/keyboard automation of the PC.
- Before any data schema migration keep an exact backup of the configuration. Never delete the files on a space's desktop.
- 1.0.0 was released at the owner's decision (2026-12-16). Later versions follow semver; record what is not yet
  verified in docs/FEATURE_STATUS.md instead of holding the number back.
