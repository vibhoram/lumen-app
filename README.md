# Lumen

A Dynamic Island–style overlay for Windows 10/11 — music, focus, Clara, clipboard, weather, a pet, and more.

**Made by Vibhor Maheshwari** · Studio: [Webser](https://webser.app)

## Screenshots

Real captures of the running app (Liquid Glass over my own wallpaper), not mock-ups.

| | |
|---|---|
| ![Home](docs/screenshots/home.png) | ![Clara](docs/screenshots/assistant.png) |
| ![System](docs/screenshots/vitals.png) | ![Weather](docs/screenshots/weather.png) |
| ![Focus](docs/screenshots/focus.png) | ![Apps](docs/screenshots/apps.png) |

## Download

**[Lumen-Setup-1.3.1.exe](https://github.com/vibhoram/lumen-app/releases/latest/download/Lumen-Setup-1.3.1.exe)** · [All releases](https://github.com/vibhoram/lumen-app/releases)

Per-user install (no admin). Clara needs **your own** Gemini / OpenRouter / Groq API key — Lumen never ships with one.

> SmartScreen may warn once (unsigned). More info → Run anyway. Later updates install themselves from Settings → Updates.

> Lumen is **not** an official D-Island release. It uses a different name and icon.

## License

Modified under the [D-Island License 1.0](LICENSE.txt). Visible credit required:

> Based on D-Island by h7 (ibuildrigs) - https://github.com/H7gamer/d-island

See [PRIVACY.txt](PRIVACY.txt).

## Build

```
dotnet build
dotnet run -c Release
```

## Contributors

- **Vibhor Maheshwari** ([@vibhoram](https://github.com/vibhoram)): Lumen design, features, and maintenance
- **Claude** (Anthropic): AI pair programmer on Lumen
