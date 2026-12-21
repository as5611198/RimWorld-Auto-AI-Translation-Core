# AI 智能漢化網絡（AI Translation Network / Auto Translation Core）

**繁體中文 | [简体中文](README.zh-CN.md) | [English](README.en.md) | [日本語](README.ja.md) | [한국어](README.ko.md)**

專為 RimWorld 打造的 AI 補位翻譯與本地化管理模組。從缺失的 XML 譯文、寫死在程式中的介面文字，到既有漢化包的管理，讓玩家可以在遊戲內掃描、翻譯、編輯及載入自己的譯文，而不必直接修改原始 Mod。

## 🌐 官方 Discord 國際社群

**自動將 RimWorld 模組翻譯成你的語言。** 在 AI Translation Network 的官方國際 Discord 討論 AI 翻譯與本地化、交流可分享的譯文、取得安裝及 API 設定協助，或回報錯誤與模組相容性問題。歡迎使用繁體中文和其他語言。

[加入官方 Discord](https://discord.gg/nkyshWTqcE)

## 📢 版本狀態

| 版本 | RimWorld | 狀態 |
| --- | --- | --- |
| 目前 `main` 分支 | 1.5 / 1.6 | 既有版本原始碼，尚未合併 V4.6 |
| V4.6 開發版（`4.6.2612040203`） | 1.5 / 1.6 / 1.7 工程 | [PR #3](https://github.com/as5611198/RimWorld-Auto-AI-Translation-Core/pull/3)，內測／開發中 |

> **V4.6 尚未正式合併或發布至本儲存庫的 Releases。** 以下 V4.6 功能介紹與操作流程是依據 2026-12-04 更新的 PR 原始碼及開發紀錄整理，不代表目前 `main` 或 Steam 工作坊版本已具備全部功能。請依實際安裝的版本操作。

- [GitHub Releases](https://github.com/as5611198/RimWorld-Auto-AI-Translation-Core/releases)
- [V4.6 開發進度與完整 PR](https://github.com/as5611198/RimWorld-Auto-AI-Translation-Core/pull/3)

## ✨ 核心功能

- **XML 自動補位：** 掃描 Keyed、DefInjected 及 Defs，找出缺漏譯文，包括未提供完整 Languages 目錄的 Mod。
- **既有譯文優先：** 利用 Mod 自帶譯文與第三方漢化包，減少重複呼叫 AI；支援繁簡轉換及既有翻譯記憶。
- **多種 AI 模型與自訂 API：** 可選擇雲端供應商，或透過相容的自訂 Base URL 連接 LM Studio、Ollama、vLLM 等本機服務。是否需要 API Key 取決於服務端設定。
- **介面翻譯：** 補足一般 XML 語言檔無法涵蓋的按鈕、提示與硬編碼 UI；不同版本的攔截策略與覆蓋範圍有所差異。
- **獨立翻譯包：** 產生 `Mods/!Translation_AI_Pack`，不直接改寫原始 Mod，保留玩家自己的本地化資料。
- **遊戲內管理：** 既有譯文編輯、雲端翻譯包、熱重載及任務日誌，方便檢查翻譯與持續修正。

## 🚀 V4.6 開發版重點

### 1. RimWorld 1.7 相容工程

新增使用 .NET 10 的 RimWorld 1.7 工程，與 1.5／1.6 共用核心 C# 原始碼，接入 HttpClient、程序集解析、Harmony 與版本對應的 SQLite 依賴。

目前 PR 記錄已完成 Windows RimWorld 1.7.5000 Release 編譯（0 個錯誤、3 個既有警告），並部署至本機測試目錄；**尚未完成最終遊戲功能及畫面驗收**。

### 2. 翻譯工作台：五個獨立階段

新版不再只是從頭跑到尾的單一翻譯產線，而是使用共用工作台管理任務、分類與譯文。

| 階段 | 功能 |
| --- | --- |
| XML 分析 | 本機解析語言檔、Def 繼承與候選文字，判斷是否需要翻譯 |
| DLL 分析 | 選用功能：分析程序集內可能面向玩家的硬編碼文字 |
| 試跑 | 不實際呼叫 AI，估算複核與翻譯 Token 用量 |
| AI 複核 | 按選定範圍協助判斷候選條目是否需要翻譯 |
| AI 翻譯 | 僅處理需要翻譯且尚無有效譯文的條目 |

XML 與 DLL 分析共用分析入口，其他步驟可獨立執行；亦可選擇一鍵翻譯，按設定執行分析、選用 DLL 分析及 AI 複核，最後產生譯文。一鍵翻譯不包含獨立試跑步驟。已保存的有效結果可續用，不需要每次從頭重跑。

XML 解析支援命名父 Def 繼承、生效內容目錄、條件節點與巢狀列表；分析器亦改進目標中文文字辨識。無法確定的自然語言候選可交由後續複核，不盲目翻譯技術字串。

### 3. SQLite 譯文與任務管理

新版以本機 SQLite 保存穩定條目 ID、原文雜湊、分類、譯文來源、分析結果及狀態，並透過獨立翻譯包將有效譯文提供給遊戲。

有效譯文的覆蓋優先順序：

**手動譯文 → 第三方人工譯文 → Mod 原生譯文 → 雲端譯文 → 本地 AI 譯文**

- 原文仍相符的有效譯文可依條目沿用，避免重複翻譯。
- 工作台支援跨已載入 Mod 搜尋、篩選、逐條人工修訂，以及管理複核結果。
- 歷史 XML 譯文可透過「管理 → 遷移歷史資料」補缺匯入，不呼叫 AI、不刪除舊譯文；舊 XML 沒有原文時，遷移不能驗證原文是否變更。
- 支援參考字典與內建官方用語種子，為 AI 提供術語及語境參考；不會自動學習詞庫或強制全域替換。
- 保護占位符（例如 `{0}`）、格式參數與受保護標記，對不符合格式的結果記錄失敗並有限補試。

資料庫位於 `Mods/!Translation_AI_Pack/Database/AutoTranslationCore.sqlite3`，同一遊戲安裝目錄升級版本時沿用資料。

### 4. 兩種介面翻譯模式

| 模式 | 用途 |
| --- | --- |
| UI 攔截 | 以執行時介面文字為補位對象；使用獨立 JSON 快取，工作台僅處理 XML |
| DLL 分析 | 靜態分析程序集中的候選文字，可搭配暫時 UI 採集證據及定向 DLL 譯文 |

新設定預設選擇 UI 攔截模式，但「啟用 UI 攔截」和「自動翻譯新文字」預設均關閉，須按需要手動開啟。DLL 分析模式預設允許應用已保存的 DLL 譯文；切換模式會先停止當前處理與暫時採集，保留既有譯文與設定，切回 DLL 模式後暫時採集仍維持關閉。

複雜動態拼接、特殊介面函式與部分硬編碼文字仍有覆蓋限制，不保證所有 Mod 的 DLL 文字都能完整翻譯。

### 5. AI 供應商、用量與提示詞

V4.6 程式碼包含 Google Gemini、OpenAI、DeepSeek、Grok、GLM、阿里巴巴（百煉）、OpenRouter、DeepL、自訂 OpenAI 相容 API、MiMo 與 Player2 等供應商選項。可用模型及功能仍以各供應商的實際介面及設定為準。

- 按任務用途配置不同模型／API，分別處理批次翻譯、分類複核與單條補試。
- 接入思考模式與額外翻譯要求，依供應商支援能力處理。
- 試跑提供 Token 預估及預算餘量；實際用量可能受模型、回覆與重試影響。
- 可選目標語言包括繁體中文、簡體中文、日文、韓文、俄文、烏克蘭文、英文、法文、德文、西班牙文、義大利文、波蘭文、葡萄牙文、土耳其文與泰文。目標語言選項不等於所有設定介面已完整本地化或所有供應商均已驗收。

### 6. 雲端翻譯、備份與熱重載

- 支援雲端譯文下載、上傳前選擇 Mod、預覽與來源標記。
- 雲端協議目前仍只上傳 **XML 譯文**，不包含 DLL 或 UI 攔截 JSON 譯文。
- 工作台可手動備份及還原譯文；熱重載按有效結果重建並載入受管理的譯文，不重新呼叫 AI。
- 修正舊譯文目標欄位已不存在時造成整體載入失敗的問題：明確失效的項目跳過並顯示警告，保留原檔，其餘可用譯文繼續載入。
- 分析錯誤按 Mod 及 XML／DLL 隔離，部分程序集讀取失敗時會記錄可能不完整的範圍。
- 改善兩種介面模式的設定布局、語言保存順序、工作台日誌及初始化流程。

## 🛠️ 快速開始

### 既有版本（目前 main）

1. 安裝並啟用本模組；按遊戲版本配置所需相依模組。
2. 進入遊戲「選項 → 模組設定」，找到 AI 智能漢化網絡。
3. 選擇目標語言及 AI 供應商，填寫所需 API Key、模型或自訂 Base URL，測試連線。
4. 選擇需要翻譯的 Mod，依當前介面開始補位翻譯。
5. 生成 `!Translation_AI_Pack` 後，將它啟用並安排在載入順序後方，讓生成譯文按遊戲載入規則生效；可用熱重載時亦可使用該功能。

### V4.6 內測／開發版

1. 完全退出遊戲，先備份整個 `Mods/!Translation_AI_Pack`（包括資料庫、譯文與任務狀態）。
2. 安裝與遊戲版本相符的完整測試包，僅啟用一份 ATC；不要同時啟用 Steam 工作坊版與測試版。Package ID 為 `Auto.AITranslation.Core`。
3. 開啟模組設定，確認目標語言、介面翻譯模式及 API 配置。
4. 進入翻譯工作台，選擇 Mod 並分析。需要掌握額度時，先執行試跑，再決定是否 AI 複核及翻譯；也可直接使用一鍵翻譯。
5. 在工作台檢查翻譯結果、手動修正並熱重載。若在外部修改生成 XML，請先刷新狀態。

## ⚠️ 注意事項

- 翻譯、分析、記憶體注入和自動 UI 翻譯均可能消耗資源；實際效能取決於 Mod 數量、文字量、設定及 AI 服務速度，並非保證零 FPS／TPS 影響。
- AI 翻譯可能有誤，專有名詞與複雜情境仍建議人工檢查。
- 雲端 AI 翻譯需要網路，文字會傳送至所設定的 AI 服務；本機模型可以在不依賴外部 API 的情況下翻譯，但雲端功能仍需要網路。
- 請勿公開 API Key 或個人憑據。分享錯誤日誌前請先檢查；分享翻譯包時請遵守原 Mod 的權利與授權。
- V4.6 本輪未重新編譯或實機驗收 1.5／1.6；1.7 目前有 Windows 編譯及部署紀錄，但未完成全面功能、畫面與跨平台驗收。

## 👨‍💻 原始碼與開發

- 共用 C# 原始碼：[`src/RimWorld-Auto-AI-Translation_Core/`](src/RimWorld-Auto-AI-Translation_Core/)
- 專案檔：[`RimWorld-Auto-AI-Translation_Core/`](RimWorld-Auto-AI-Translation_Core/)
- Mod 資源：[`rimworld-mods/AI_TranslationCore/`](rimworld-mods/AI_TranslationCore/)
- 目前 main 的[專案結構與編譯方式](PROJECT_STRUCTURE.md)、[設計說明](DESIGN_NOTES.md)。

V4.6 的最新開發文件（PR #3 來源提交）：

- [工作流與資料架構](https://github.com/wsyzsfxq/RimWorld-Auto-AI-Translation-Core/blob/0fc6f623d4c0d4679e6a69a3f6b9aa93d3de1101/docs/designs/v4-five-stage-independent-translation-workflow.md)
- [設計文件索引](https://github.com/wsyzsfxq/RimWorld-Auto-AI-Translation-Core/blob/0fc6f623d4c0d4679e6a69a3f6b9aa93d3de1101/docs/designs/README.md)
- [V4.5 內測更新紀錄](https://github.com/wsyzsfxq/RimWorld-Auto-AI-Translation-Core/blob/0fc6f623d4c0d4679e6a69a3f6b9aa93d3de1101/docs/releases/v4.5-internal-beta-release-notes.md)
- [V4.6 內測更新紀錄（10 月基線）](https://github.com/wsyzsfxq/RimWorld-Auto-AI-Translation-Core/blob/0fc6f623d4c0d4679e6a69a3f6b9aa93d3de1101/docs/releases/v4.6-internal-beta-release-notes.md)
- [編譯及執行依賴準備](https://github.com/wsyzsfxq/RimWorld-Auto-AI-Translation-Core/blob/0fc6f623d4c0d4679e6a69a3f6b9aa93d3de1101/docs/standards/build-runtime-dependencies.md)

V4.6 增加 1.7 專案及 SQLite 執行依賴準備腳本。開發 PR 僅同步原始碼、語言資源與文件，不代表已提供新版可直接安裝的編譯產物。

## 🤝 回報與貢獻

有任何問題，歡迎提交 [Issue](https://github.com/as5611198/RimWorld-Auto-AI-Translation-Core/issues) 或 PR。回報 Bug 時，建議提供 RimWorld 版本、ATC 版本、受影響 Mod、操作步驟與已移除憑據的日誌。

感謝所有參與開發、測試與漢化的玩家，也感謝 [@wsyzsfxq](https://github.com/wsyzsfxq) 對 V4.6 工作流及相容性等功能的貢獻。

本模組以 AI 輔助開發，作者負責功能設計與無情測試員的工作！有問題歡迎反饋。

## 📜 授權

本專案維持 GNU General Public License v3.0（[GPL-3.0](LICENSE)）。
