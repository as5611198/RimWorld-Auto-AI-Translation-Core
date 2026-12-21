# AI 智能汉化网络（AI Translation Network / Auto Translation Core）

**[繁體中文](README.md) | 简体中文 | [English](README.en.md) | [日本語](README.ja.md) | [한국어](README.ko.md)**

专为 RimWorld（环世界）打造的 AI 补位翻译与本地化管理模组。从缺失的 XML 译文、写死在代码中的界面文字，到已有汉化包的管理，玩家可以在游戏内扫描、翻译、编辑并加载自己的译文，无需直接修改原始 Mod。

## 🌐 官方 Discord 国际社区

**自动将 RimWorld 模组翻译成你的语言。** 在 AI Translation Network 的官方国际 Discord 讨论 AI 翻译和本地化、交流可分享的译文、获取安装与 API 设置帮助，或报告错误和模组兼容性问题。欢迎使用简体中文和其他语言。

[加入官方 Discord](https://discord.gg/nkyshWTqcE)

## 📢 版本状态

| 版本 | RimWorld | 状态 |
| --- | --- | --- |
| 当前 `main` 分支 | 1.5 / 1.6 | 现有版本源码，尚未合并 V4.6 |
| V4.6 开发版（`4.6.2612040203`） | 1.5 / 1.6 / 1.7 工程 | [PR #3](https://github.com/as5611198/RimWorld-Auto-AI-Translation-Core/pull/3)，内测／开发中 |

> **V4.6 尚未正式合并或发布到本仓库的 Releases。** 以下功能与操作流程依据 2026-12-04 更新的 PR 源码及开发记录整理，不代表当前 `main` 或 Steam 创意工坊版本已具备全部功能。请以实际安装的版本为准。

- [GitHub Releases](https://github.com/as5611198/RimWorld-Auto-AI-Translation-Core/releases)
- [V4.6 开发进度与完整 PR](https://github.com/as5611198/RimWorld-Auto-AI-Translation-Core/pull/3)

## ✨ 核心功能

- **XML 自动补位：** 扫描 Keyed、DefInjected 和 Defs，发现缺失译文，包括没有提供完整 Languages 目录的 Mod。
- **优先使用已有译文：** 利用 Mod 自带的译文和第三方汉化包，减少重复调用 AI；支持繁简转换及已有翻译记忆。
- **多种 AI 模型与自定义 API：** 支持云端服务，也可通过兼容的自定义 Base URL 连接 LM Studio、Ollama、vLLM 等本地服务。是否需要 API Key 取决于服务端配置。
- **界面翻译：** 补足普通 XML 语言文件无法覆盖的按钮、提示和硬编码 UI；不同版本的拦截策略与覆盖范围有所不同。
- **独立翻译包：** 生成 `Mods/!Translation_AI_Pack`，不直接改写原始 Mod，保留玩家自己的本地化数据。
- **游戏内管理：** 提供已有译文编辑、云端翻译包、热重载及任务日志，方便检查和持续修订。

## 🚀 V4.6 开发版重点

### 1. RimWorld 1.7 兼容工程

新增基于 .NET 10 的 RimWorld 1.7 工程，与 1.5／1.6 共用核心 C# 源码，接入 HttpClient、程序集解析、Harmony 和对应版本的 SQLite 依赖。

PR 记录已完成 Windows RimWorld 1.7.5000 Release 编译（0 个错误、3 个已有警告），并部署到本地测试目录；**尚未完成最终游戏功能和画面验收**。

### 2. 翻译工作台：五个独立阶段

新版不再只是一条从头跑到尾的翻译流水线，而是通过统一工作台管理任务、分类和译文。

| 阶段 | 功能 |
| --- | --- |
| XML 分析 | 本地解析语言文件、Def 继承及候选文本，判断是否需要翻译 |
| DLL 分析 | 可选功能：分析程序集内可能面向玩家的硬编码文本 |
| 试跑 | 不实际调用 AI，估算复核与翻译 Token 用量 |
| AI 复核 | 按选择的范围判断候选条目是否需要翻译 |
| AI 翻译 | 仅处理需要翻译且尚无有效译文的条目 |

XML 与 DLL 分析共用分析入口，其他步骤可独立执行。也可选择一键翻译，按设置执行分析、可选 DLL 分析与 AI 复核，最后生成译文；一键翻译不包含独立试跑。已保存的有效结果可以继续使用，不必每次从头执行。

XML 解析支持命名父 Def 继承、生效内容目录、条件节点及嵌套列表；分析器也改进了目标中文的识别。无法确定的自然语言候选可交由后续复核，而不是盲目翻译技术字符串。

### 3. SQLite 译文与任务管理

新版使用本地 SQLite 保存稳定条目 ID、原文哈希、分类、译文来源、分析结果与状态，通过独立翻译包向游戏提供有效译文。

有效译文的覆盖优先级：

**手动译文 → 第三方人工译文 → Mod 原生译文 → 云端译文 → 本地 AI 译文**

- 原文仍匹配的有效译文可按条目沿用，避免重复翻译。
- 工作台支持跨已加载 Mod 搜索、筛选、逐条人工修订及管理复核结果。
- 通过「管理 → 迁移历史数据」补缺导入历史 XML 译文，不调用 AI、不删除旧译文；旧 XML 未保存原文时，迁移无法核对原文是否发生变化。
- 支持手工参考词典和内置官方术语种子，为 AI 提供用词和语境参考；不会自动学习词库或强制全局替换。
- 保护占位符（例如 `{0}`）、格式参数与受保护标记，对格式不符合要求的结果记录失败并有限补试。

数据库位于 `Mods/!Translation_AI_Pack/Database/AutoTranslationCore.sqlite3`。同一游戏安装目录升级版本时继续沿用数据。

### 4. 两种界面翻译模式

| 模式 | 用途 |
| --- | --- |
| UI 拦截 | 补位翻译运行时的界面文字，使用独立 JSON 缓存，工作台仅处理 XML |
| DLL 分析 | 静态分析程序集内的候选文本，可结合临时 UI 采集证据及定向 DLL 译文 |

新配置默认选择 UI 拦截模式，但「启用 UI 拦截」和「自动翻译新文字」默认均为关闭，需按需手动开启。DLL 分析模式默认允许应用已保存的 DLL 译文。切换模式会先停止当前处理和临时采集，保留既有译文及设置，切回 DLL 模式后临时采集仍保持关闭。

复杂动态拼接、特殊界面函数和部分硬编码文字仍存在覆盖边界，不保证所有 Mod 的 DLL 文字均能完整翻译。

### 5. AI 服务商、用量与提示词

V4.6 代码包含 Google Gemini、OpenAI、DeepSeek、Grok、GLM、阿里巴巴（百炼）、OpenRouter、DeepL、自定义 OpenAI 兼容 API、MiMo 与 Player2 等服务商选项。可用模型和功能以各服务商的实际接口与配置为准。

- 按任务用途配置不同模型／API，分别用于批量翻译、分类复核和单条补试。
- 支持思考模式及额外翻译要求，按服务商能力处理。
- 试跑提供 Token 预估和预算余量；实际用量受模型、回复及重试影响。
- 可选目标语言包括繁体中文、简体中文、日语、韩语、俄语、乌克兰语、英语、法语、德语、西班牙语、意大利语、波兰语、葡萄牙语、土耳其语和泰语。目标语言选项不代表设置界面已全部完成本地化，也不代表所有服务商均已验收。

### 6. 云端翻译、备份与热重载

- 支持云端译文下载、上传前选择 Mod、预览与来源标记。
- 云端协议目前只上传 **XML 译文**，不包含 DLL 或 UI 拦截 JSON 译文。
- 工作台支持手动备份与恢复译文；热重载按有效结果重建并加载受管理译文，不重新调用 AI。
- 旧译文目标字段已明确不存在时跳过该条并警告，保留原文件，其余可用译文继续加载。
- 分析错误按 Mod 及 XML／DLL 隔离；部分程序集读取失败时会记录可能不完整的范围。
- 改善两种界面模式的设置布局、语言保存顺序、工作台日志与初始化流程。

## 🛠️ 快速开始

### 现有版本（当前 main）

1. 安装并启用本模组，按游戏版本配置所需依赖。
2. 进入游戏「选项 → 模组设置」，找到 AI 智能汉化网络。
3. 选择目标语言和 AI 服务商，填写所需 API Key、模型或自定义 Base URL，测试连接。
4. 选中需要翻译的 Mod，依当前界面开始补位翻译。
5. 生成 `!Translation_AI_Pack` 后，启用该模组并排在加载顺序后方，使译文按游戏规则生效；若版本支持热重载，也可使用该功能。

### V4.6 内测／开发版

1. 完全退出游戏，先备份整个 `Mods/!Translation_AI_Pack`（含数据库、译文和任务状态）。
2. 安装与游戏版本匹配的完整测试包，只启用一份 ATC；不要同时启用创意工坊版和测试版。Package ID 为 `Auto.AITranslation.Core`。
3. 打开模组设置，确认目标语言、界面翻译模式及 API 配置。
4. 进入翻译工作台，选择 Mod 并分析。需要控制额度时先试跑，再决定是否 AI 复核及翻译，也可直接一键翻译。
5. 检查译文、人工修订并热重载。若在外部修改生成的 XML，请先刷新状态。

## ⚠️ 注意事项

- 翻译、分析、内存注入与自动 UI 翻译均可能占用资源；实际性能取决于 Mod 数量、文本量、设置和 AI 服务速度，不能保证零 FPS／TPS 影响。
- AI 翻译可能有误，专有名词及复杂语境建议人工检查。
- 云端 AI 翻译需要联网，文本将发送至配置的 AI 服务；本地模型可不依赖外部 API 进行翻译，但云端功能仍需网络。
- 请勿公开 API Key 或个人凭据。分享日志前请检查，分享翻译包时请遵守原 Mod 的权利和授权。
- 本轮 V4.6 未重新编译或实机验收 1.5／1.6；1.7 有 Windows 编译及部署记录，但尚未完成全面功能、画面和跨平台验收。

## 👨‍💻 源码与开发

- 共用 C# 源码：[src/RimWorld-Auto-AI-Translation_Core/](src/RimWorld-Auto-AI-Translation_Core/)
- 工程文件：[RimWorld-Auto-AI-Translation_Core/](RimWorld-Auto-AI-Translation_Core/)
- 模组资源：[rimworld-mods/AI_TranslationCore/](rimworld-mods/AI_TranslationCore/)
- 当前 main 的[项目结构与编译方式](PROJECT_STRUCTURE.md)、[设计说明](DESIGN_NOTES.md)。

V4.6 开发文档（PR #3 原始提交）：

- [工作流与数据架构](https://github.com/wsyzsfxq/RimWorld-Auto-AI-Translation-Core/blob/0fc6f623d4c0d4679e6a69a3f6b9aa93d3de1101/docs/designs/v4-five-stage-independent-translation-workflow.md)
- [设计文档索引](https://github.com/wsyzsfxq/RimWorld-Auto-AI-Translation-Core/blob/0fc6f623d4c0d4679e6a69a3f6b9aa93d3de1101/docs/designs/README.md)
- [V4.5 内测更新记录](https://github.com/wsyzsfxq/RimWorld-Auto-AI-Translation-Core/blob/0fc6f623d4c0d4679e6a69a3f6b9aa93d3de1101/docs/releases/v4.5-internal-beta-release-notes.md)
- [V4.6 内测更新记录（10 月基线）](https://github.com/wsyzsfxq/RimWorld-Auto-AI-Translation-Core/blob/0fc6f623d4c0d4679e6a69a3f6b9aa93d3de1101/docs/releases/v4.6-internal-beta-release-notes.md)
- [编译及运行依赖准备](https://github.com/wsyzsfxq/RimWorld-Auto-AI-Translation-Core/blob/0fc6f623d4c0d4679e6a69a3f6b9aa93d3de1101/docs/standards/build-runtime-dependencies.md)

V4.6 新增 1.7 工程和 SQLite 运行依赖准备脚本。开发 PR 仅同步源码、语言资源与文档，不代表已提供新版可直接安装的编译产物。

## 🤝 问题反馈与贡献

欢迎提交 [Issue](https://github.com/as5611198/RimWorld-Auto-AI-Translation-Core/issues) 或 PR。反馈 Bug 时建议提供 RimWorld 版本、ATC 版本、受影响 Mod、操作步骤和已去除凭据的日志。

感谢所有参与开发、内测和汉化的玩家，也感谢 [@wsyzsfxq](https://github.com/wsyzsfxq) 对 V4.6 工作流和兼容性等功能的贡献。

本模组采用 AI 辅助开发，作者负责功能设计和无情测试员的工作！欢迎反馈问题。

## 📜 许可证

本项目维持 GNU General Public License v3.0（[GPL-3.0](LICENSE)）。
