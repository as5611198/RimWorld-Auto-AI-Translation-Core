# 工坊更新 4.6.2612210433

2026-12-21 更新原工坊条目 [AI Translation Network 4.6](https://steamcommunity.com/sharedfiles/filedetails/?id=3721659501)，包 ID 保持 `Auto.AITranslation.Core`。本次只提交模组目录与[中英文改动说明](../releases/atc-4.6.2612210433-changelog.txt)，未改工坊标题、介绍、预览图或可见性。

## 本次变化

- 参考字典新增搜索、筛选、排序、拖动多选、全选、反选、清空和批量删除。删除前会列出所有待删词条，包括筛选外仍勾选的词条。内置词条可编辑或停用。重复点击当前词条时保留尚未保存的修改。
- 新增 LibreTranslate 服务，支持本机和自建地址、可选密钥、自动识别或指定原文语言。仅配置此服务时，一键翻译需要关闭 AI 复核。带标签的句子可能会分段翻译，语境有限。Ollama 继续通过已有的 `Custom_OpenAI` 接入。
- 设计范围见[参考字典与 LibreTranslate](../designs/v4-five-stage-independent-translation-workflow.md#2026-12-21-参考字典与-libretranslate)。

## 交付记录

- 对三个版本分别执行 `StageRimWorldModAssembly` 交付编译。编译警告与前一版本一致，均有已有字段未赋值警告 CS0649，1.7 另有两处网络 API 过时警告 SYSLIB0014。
- 静态读取主 DLL 元数据，三版构建号均为 `4.6.2612210433`，均包含字典删除、LibreTranslate 和日志导出代码。三版均将 Newtonsoft.Json 合并为内部类型，未引用外部 Newtonsoft.Json，发布目录不含独立的 Newtonsoft.Json.dll。
- 以 Git 工作区模组资源和上一版发布包的运行库准备独立目录。和上一版发布包逐文件比对后，仅三份主 DLL 有变化，且与各版编译输出的 SHA-256 一致。没有提交二进制文件到 Git。
- Steam 上传回执为 `result=1`、`needs_agreement=false`，返回条目 `3721659501`。Steam 公开接口的内容清单编号由 `2464548239495499125` 更新为 `2227638875521542967`，更新时间戳 `1797799032`，大小 32,222,445 字节。
- 本机 Steam 于 04:39:27 完成下载，已安装清单和最新清单均为 `2227638875521542967`。客户端状态为 5，已订阅且已安装。下载目录与发布包均有 65 个文件，相对路径和 SHA-256 逐一相同。
- 默认配置的启用列表中包含 `auto.aitranslation.core_steam` 与 `brrainz.harmony`。未修改启用列表。
- 临时发布目录为 `%TEMP%/atc-workshop-4.6.2612210433/AI_TranslationCore`，上一级保存三版编译日志、静态文件清单、上传和下载回执。

| RimWorld | DLL 字节数 | SHA-256 |
|---|---:|---|
| 1.5 | 2753536 | `FDB604CEFDA3C9F69BD9AD22AF230DF3FC1124AC75A79FD6A3D91FA71E0D139F` |
| 1.6 | 2753536 | `B86AD8F57349F9DA3E66DEFE8028CC7FDF1517321F5E7D752316066DD0733827` |
| 1.7 | 2771456 | `592C038F130878F9491FD5A6C35B37FFA0AB785112ABCA4862BB733AA23ED98F` |

功能结论仅来自静态审查。未运行自动测试，未启动 RimWorld，未调用 LibreTranslate 或 Ollama。实际界面、删除行为、服务连接和译文质量未经运行验证。
