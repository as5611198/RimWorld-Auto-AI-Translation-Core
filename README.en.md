# AI Translation Network (Auto Translation Core)

**[繁體中文](README.md) | [简体中文](README.zh-CN.md) | English | [日本語](README.ja.md) | [한국어](README.ko.md)**

An AI-assisted translation and localization manager for RimWorld. Find missing XML translations, handle hardcoded interface text, and manage existing language packs. Scan, translate, edit, and load your own translations in-game without directly modifying the original mods.

## 🌐 Official Discord Community

**Translate RimWorld Mods into Your Language — Automatically.** Join the official AI Translation Network Discord to discuss AI translation and localization, share translations you have permission to distribute, get setup help, and report bugs or mod compatibility issues.

[Join the official Discord](https://discord.gg/nkyshWTqcE)

## 📢 Version status

| Version | RimWorld | Status |
| --- | --- | --- |
| Current `main` branch | 1.5 / 1.6 | Existing source; V4.6 has not been merged |
| V4.6 development build (`4.6.2612040203`) | 1.5 / 1.6 / 1.7 projects | [PR #3](https://github.com/as5611198/RimWorld-Auto-AI-Translation-Core/pull/3), internal testing / in development |

> **V4.6 has not been officially merged or published to this repository's Releases.** The V4.6 features and instructions below are based on the PR source and development records updated on December 4, 2026. They are not a claim that the current main branch or Steam Workshop version supports every feature. Follow the instructions appropriate to your installed version.

- [GitHub Releases](https://github.com/as5611198/RimWorld-Auto-AI-Translation-Core/releases)
- [V4.6 development progress and full PR](https://github.com/as5611198/RimWorld-Auto-AI-Translation-Core/pull/3)

## ✨ Core features

- **Automatic XML translation:** Scan Keyed, DefInjected and Defs for missing translations, including mods without a complete Languages directory.
- **Existing translations first:** Reuse bundled translations and third-party language packs, including Chinese script conversion and existing translation memory, to reduce unnecessary AI calls.
- **Multiple AI models and custom API endpoints:** Use cloud providers or compatible custom Base URLs for local services such as LM Studio, Ollama and vLLM. API key requirements depend on the server configuration.
- **UI translation:** Help translate buttons, tooltips and hardcoded UI missed by regular XML localization. Interception and coverage vary by version.
- **Separate translation pack:** Generate `Mods/!Translation_AI_Pack` instead of directly modifying original mods.
- **In-game management:** Edit translations, access cloud packs, hot-reload translations and inspect task logs.

## 🚀 V4.6 development highlights

### 1. RimWorld 1.7 compatibility

A new .NET 10 project for RimWorld 1.7 shares core C# source with the 1.5/1.6 projects and adds HttpClient, assembly resolution, Harmony and version-specific SQLite dependencies.

The PR records a successfully compiled Windows RimWorld 1.7.5000 Release build (0 errors, 3 existing warnings) deployed to a local test directory. **Final in-game functional and visual acceptance testing has not been completed.**

### 2. Translation workbench: five independent stages

The new workbench replaces the single sequential pipeline with independent tasks, classification and translation management.

| Stage | Purpose |
| --- | --- |
| XML analysis | Parse language files, Def inheritance and candidate text locally to determine translation needs |
| DLL analysis | Optional static analysis for potentially player-facing hardcoded text |
| Dry run | Estimate review and translation token usage without sending AI requests |
| AI review | Classify candidate entries in the selected scope |
| AI translation | Translate entries that require translation and lack a valid result |

XML and optional DLL analysis share an entry point; the other steps can run independently. One-click translation orchestrates analysis, optional DLL analysis and AI review, followed by translation, according to settings. It does not include a dry run. Saved valid results can be reused.

XML analysis handles named parent Def inheritance, active content directories, conditional nodes and nested lists. Improved Chinese-language detection and reviewable uncertain candidates help avoid blindly translating technical strings.

### 3. SQLite translation and task management

A local SQLite database records stable entry IDs, source-text hashes, classifications, translation sources, analysis results and task states. A separate translation pack supplies valid results to the game.

Translation precedence (highest to lowest):

**Manual → third-party human translation → mod-native translation → cloud translation → local AI translation**

- Reuse valid entry translations whose source text still matches.
- Search, filter and manually edit entries across loaded mods; manage review results.
- Import missing historical XML translations via Manage → Migrate historical data, without AI calls or deleting old files. Legacy files without original text cannot be checked for source-text changes during migration.
- Use a manually maintained reference dictionary and built-in official terminology seeds to provide context, without automatic dictionary learning or forced global replacements.
- Protect placeholders (such as `{0}`), formatting parameters and protected tokens. Invalid results are recorded and retried within limits.

The database is located at `Mods/!Translation_AI_Pack/Database/AutoTranslationCore.sqlite3` and is retained across upgrades within the same game installation directory.

### 4. Two UI translation modes

| Mode | Purpose |
| --- | --- |
| UI interception | Translate runtime interface text using a separate JSON cache; the workbench handles XML only |
| DLL analysis | Statically analyze assembly text candidates, optionally using temporary runtime observations and targeted DLL translations |

New configurations select UI interception mode, but both UI interception and automatic translation of new text are disabled by default and require opt-in. In DLL mode, applying saved DLL translations is enabled by default. Mode switching stops active processing and temporary collection while retaining existing translations and preferences; temporary collection remains disabled when switching back to DLL mode.

Complex dynamic strings, special UI calls and some hardcoded text remain outside reliable coverage.

### 5. AI providers, usage and prompts

V4.6 includes provider options for Google Gemini, OpenAI, DeepSeek, Grok, GLM, Alibaba Cloud (Model Studio / Bailian), OpenRouter, DeepL, custom OpenAI-compatible APIs, MiMo and Player2. Available models and features depend on each provider's actual API and configuration.

- Configure models and APIs by task, including batch translation, review and single-entry retries.
- Use thinking modes and additional translation instructions where supported.
- Estimate tokens and budget allowance with a dry run; actual usage depends on the model, responses and retries.
- Target language options: Traditional Chinese, Simplified Chinese, Japanese, Korean, Russian, Ukrainian, English, French, German, Spanish, Italian, Polish, Portuguese, Turkish and Thai. These options do not imply complete UI localization or completed provider acceptance testing.

### 6. Cloud translations, backups and hot reload

- Download cloud packs, select mods before uploading, preview translations and label their sources.
- The current cloud upload protocol supports **XML translations only**, not DLL translations or UI-interception JSON.
- Manually back up and restore translations; hot reload rebuilds and applies valid managed translations without new AI calls.
- Safely skip clearly missing legacy target fields, warn the player, retain translation files and continue loading other available translations.
- Isolate analysis failures by mod and by XML/DLL domain; report partial assembly-reading limitations.
- Improve settings layouts, language persistence, workbench logs and initialization.

## 🛠️ Quick start

### Existing version (current main)

1. Install and enable the mod with dependencies appropriate to your game version.
2. Open Options → Mod settings and locate AI Translation Network.
3. Select a target language and AI provider. Configure the required API key, model or custom Base URL, then test the connection.
4. Select the mods to translate and start translation using the interface in your installed version.
5. Enable the generated `!Translation_AI_Pack` and place it late in the load order. Use hot reload where available.

### V4.6 internal testing / development build

1. Exit the game completely and back up the entire `Mods/!Translation_AI_Pack` (database, translations and task states).
2. Install the complete test package appropriate to the game version. Enable only one ATC instance, not both Workshop and test versions. Package ID: `Auto.AITranslation.Core`.
3. Check target language, UI translation mode and API configuration in mod settings.
4. Open the workbench, select mods and analyze them. Optionally run a dry run before AI review and translation, or use one-click translation.
5. Inspect and edit results, then hot-reload them. Refresh translation status after externally editing generated XML files.

## ⚠️ Important notes

- Translation, analysis, memory injection and automatic UI translation can consume resources. Performance depends on mod count, text volume, settings and API speed; zero FPS/TPS impact is not guaranteed.
- AI translations may be inaccurate; manually review terminology and complex context.
- Cloud AI sends text to the configured provider and requires network access. Local models can translate without an external AI API, but cloud features still require a network connection.
- Do not disclose API keys or credentials. Check logs before sharing, and respect original mods' rights and licenses when distributing translation packs.
- This V4.6 round did not rebuild or runtime-test 1.5/1.6. Windows 1.7 compilation and deployment are documented, but comprehensive functional, visual and cross-platform verification remains incomplete.

## 👨‍💻 Source and development

- Shared C# source: [src/RimWorld-Auto-AI-Translation_Core/](src/RimWorld-Auto-AI-Translation_Core/)
- Project files: [RimWorld-Auto-AI-Translation_Core/](RimWorld-Auto-AI-Translation_Core/)
- Mod resources: [rimworld-mods/AI_TranslationCore/](rimworld-mods/AI_TranslationCore/)
- Current main: [project structure and build instructions](PROJECT_STRUCTURE.md), [design notes](DESIGN_NOTES.md).

V4.6 development documentation (PR #3 source revision, primarily in Chinese):

- [Workflow and data architecture](https://github.com/wsyzsfxq/RimWorld-Auto-AI-Translation-Core/blob/0fc6f623d4c0d4679e6a69a3f6b9aa93d3de1101/docs/designs/v4-five-stage-independent-translation-workflow.md)
- [Design document index](https://github.com/wsyzsfxq/RimWorld-Auto-AI-Translation-Core/blob/0fc6f623d4c0d4679e6a69a3f6b9aa93d3de1101/docs/designs/README.md)
- [V4.5 internal beta release notes](https://github.com/wsyzsfxq/RimWorld-Auto-AI-Translation-Core/blob/0fc6f623d4c0d4679e6a69a3f6b9aa93d3de1101/docs/releases/v4.5-internal-beta-release-notes.md)
- [V4.6 internal beta release notes (October baseline)](https://github.com/wsyzsfxq/RimWorld-Auto-AI-Translation-Core/blob/0fc6f623d4c0d4679e6a69a3f6b9aa93d3de1101/docs/releases/v4.6-internal-beta-release-notes.md)
- [Build and runtime dependencies](https://github.com/wsyzsfxq/RimWorld-Auto-AI-Translation-Core/blob/0fc6f623d4c0d4679e6a69a3f6b9aa93d3de1101/docs/standards/build-runtime-dependencies.md)

V4.6 adds a 1.7 project and a SQLite runtime preparation script. The development PR syncs source, localization resources and documentation only; it is not a new ready-to-install binary release.

## 🤝 Feedback and contributions

[Issues](https://github.com/as5611198/RimWorld-Auto-AI-Translation-Core/issues) and pull requests are welcome. Bug reports should include your RimWorld and ATC versions, affected mods, reproduction steps and logs with credentials removed.

Thanks to everyone who develops, tests and localizes the mod, and to [@wsyzsfxq](https://github.com/wsyzsfxq) for contributions to the V4.6 workflow, compatibility and other features.

This mod is developed with AI assistance; the author designs features and serves as the merciless tester!

## 📜 License

The project remains licensed under the GNU General Public License v3.0 ([GPL-3.0](LICENSE)).
