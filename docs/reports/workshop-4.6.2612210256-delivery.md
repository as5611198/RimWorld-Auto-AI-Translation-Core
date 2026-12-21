# 工坊更新 4.6.2612210256

日期：2026-12-21。按用户要求更新原条目 [3721659501](https://steamcommunity.com/sharedfiles/filedetails/?id=3721659501)，包 ID 保持 `Auto.AITranslation.Core`。

## 本次变化

所有标签页上方新增固定“导出日志”入口，收集当前运行环境的游戏、ATC 和已有模型失败响应日志，附带构建号、已加载模组及相关程序集定位信息，遮盖配置凭据，打包至桌面并在文件管理器显示文件。设计范围见 [ATC-DES-005](../designs/diagnostic-log-export.md)。

交付编译修正了两处跨版本差异：已加载 `ModContentPack.RootDir` 直接为字符串；`CompressionLevel` 显式采用 `System.IO.Compression`，避免与 Unity 同名类型冲突。

## 交付依据

- 三版通过各自工程的 `StageRimWorldModAssembly` 目标生成主 DLL，并复制入独立临时发布目录。没有提交或推送二进制到 Git。
- 静态程序集元数据检查：三版构建号均为 `4.6.2612210256`；均含诊断导出代码；`JToken` 为内部类型，所需单参数方法存在，四处相关序列化调用均指向主 DLL 内部定义，无外部 Newtonsoft.Json 引用，包中无独立 Newtonsoft.Json.dll。
- Steam 更新回执 `result=1`、`needs_agreement=false`。
- 公共接口报告 manifest `2464548239495499125`，更新时间戳 `1797793262`，包大小 `32134381` 字节。
- 刷新本机订阅下载后，文件总数 65，与发布目录逐个 SHA-256 一致；Steam 状态为 5（已订阅且已安装），无待更新或下载标志。
- 当前默认存档配置中 `auto.aitranslation.core_steam` 和 `brrainz.harmony` 均已启用；未修改启用列表。
- 发布目录为 `%TEMP%/atc-workshop-4.6.2612210256-r3/AI_TranslationCore`。各版编译日志及完整静态包清单在其父目录。

| 游戏版本 | DLL 字节数 | SHA-256 |
|---|---:|---|
| 1.5 | 2724352 | `A011F76A497F3190A1288B91403EF5EA1317E5AF3279D5D8226166DDAE28575D` |
| 1.6 | 2724352 | `8384417C81BA011EA2CFE2CA74FBE3833B9C35F1F77386E685F0CE3C7452B0B8` |
| 1.7 | 2741760 | `45AA64CF7E89EDA18E8FE8C3535C1D1907158CD5B499C7C559F9EACFF872930C` |

仅进行交付所需编译、静态程序集读取和文件哈希比对。未执行自动测试、未启动游戏，也未实际点击导出按钮；布局、日志收集和文件管理器选中文件行为未经运行验证。原始日志中未记录的信息无法通过导出补采。
