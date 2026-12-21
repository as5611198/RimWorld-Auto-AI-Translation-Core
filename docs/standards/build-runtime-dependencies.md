# 编译与运行依赖

恢复项目声明的 NuGet 包后，可取得 `Mono.Cecil 0.11.6` 的 `Mono.Cecil.dll`。各游戏版本的项目需引用适用的程序集，并将其随安装包提供。1.5、1.6 项目引用包中的 `lib/net40/Mono.Cecil.dll`，新增 RW17 项目引用 `lib/netstandard2.0/Mono.Cecil.dll`，均设置为复制到构建输出；无需按 RimWorld 版本单独编译 Cecil。

RW17 工程面向 .NET 10，共用现有源码，引用 1.7 游戏根目录的程序集及 Harmony 的 1.7 程序集。System.Data.SQLite 使用包内 `netstandard2.0`。输出和中间文件与 1.5/1.6 分开。2026-11-04 已针对 1.7.4995 生成本机测试包并部署，未经运行验证。构建记录见[1.7 测试交付](../reports/rw17-test-delivery-2026-11-04.md)。

三个工程在 `Build` 中用 ILRepack 将 Newtonsoft.Json 13.0.4 合并为主 DLL 内部的类型。1.5 和 1.6 使用 `net45`，1.7 使用 `net6.0`。首次构建前从仓库根目录恢复构建依赖。

```powershell
nuget restore RimWorld-Auto-AI-Translation_Core/packages.config -PackagesDirectory packages
```

生成测试包或工坊包时，使用对应工程的 `StageRimWorldModAssembly` 目标，`/p:AtcModPackageRoot=<Mod目录>` 指向包含 `About/About.xml` 的包根目录。该目标将合并后的主 DLL 与 Newtonsoft.Json 的 MIT 许可复制到当前版本的 `Assemblies`，并清除其中旧的 `Newtonsoft.Json.dll`。其余运行依赖和资源按各版本的打包清单复制。

SQLite 配套库通过仓库根目录下的 `tools/prepare-sqlite-runtime.ps1` 整理，安装包需包含对应平台的运行库及校验文件。脚本从已恢复的 `System.Data.SQLite 2.0.4` 和 `SourceGear.sqlite3 3.53.4` 包中复制文件，同时准备 `1.6`（net471 提供器）和 `1.7`（netstandard2.0 提供器）两个版本目录的 `Assemblies` 与 `Native/sqlite`。SQLite 启动加载按编译常量选择版本目录：`RIMWORLD_1_7` 读取 `1.7`，其余（1.5/1.6）读取 `1.6`。

RimWorld 1.7 在 macOS 上按游戏进程架构选取 `osx-arm64` 或 `osx-x64`。程序核对哈希后从本地运行库缓存按绝对路径加载 `libe_sqlite3.dylib`，再把该文件绑定给 `System.Data.SQLite` 的 `e_sqlite3` 调用。仅做过静态核对，仍待 Mac 实机验收。

用户数据库由 Mod 首次使用时创建；已有数据库继续使用，并按需升级表结构，无需预置到安装包。

主 DLL 采用选定源码提交的构建结果，连同所需运行依赖和 Mod 资源组成发布包。
