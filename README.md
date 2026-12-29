# UE 引擎索引修复（UnrealEngineRelinker）

把装有 Unreal Engine 的移动硬盘接到另一台电脑，Epic Games Launcher 却提示重新安装？只要硬盘上的安装清单完整，这个工具就能帮你把符合条件的引擎版本登记到当前电脑，省去挪动文件和重新下载的步骤。

**[下载 Windows x64 单文件版](https://github.com/dreamstring/UnrealEngineRelinker/releases/download/v1.0.2/UnrealEngineRelinker.exe)**

![扫描示例，已勾选 UE 5.8 和 5.7，点击右下角的一键修复即可批量登记](docs/scan.png)

图中 UE 5.8 和 5.7 的「可修复」状态为批量操作示例。

## 第一次使用

1. 在新电脑上打开 Epic Games Launcher 并登录。工具需要启动器已经生成 V2 索引文件 `installations.jsonl`。
2. 接入移动硬盘，确认安装目录完整。复制引擎时请连同 `.egstore` 文件夹一起保留。
3. 运行 `UnrealEngineRelinker.exe`。例如引擎在 `E:\Epic Games\UE_5.7` 和 `E:\Epic Games\UE_5.8`，选择上级目录 `E:\Epic Games`，点击「扫描目录」。也可单独选择一个版本文件夹。
4. 切到「可修复」，核对版本和路径，勾选需要登记的版本。等下载、更新结束，从系统托盘退出 Epic，再点击「一键修复」。
5. 重新打开 Epic，确认对应版本出现「启动」按钮。下次换到另一台电脑，在那台电脑上重复以上步骤。

**随盘携带**　工具会在每台电脑上分别记住上次扫到引擎的目录，下次启动自动扫描。硬盘没接时会保留原路径，接入后点击「扫描目录」即可。首次使用时，把程序放在移动盘根目录会优先寻找同盘的 `Epic Games` 文件夹。每台电脑可以使用不同盘符，建议同一台电脑保持盘符固定。使用期间不要拔盘。

## 为什么有些版本不能修复？

| 扫描结果 | 处理方法 |
| --- | --- |
| 已登记 | 无需重复修复。点行尾「…」→「查看索引信息」核对路径。 |
| 已登记其他路径 | 当前电脑已有同版本记录。先检查盘符是否变化，必要时恢复原盘符。工具不会覆盖旧路径。 |
| 安装未完成、正在下载或已排队 | 在 Epic 中完成安装或更新，再扫描。 |
| 文件不完整、缺少 .egstore | 从原电脑恢复完整安装目录，包括隐藏文件。 |
| 多份清单冲突、清单格式不支持 | 无法可靠判断该登记哪份清单，工具会跳过。请保留原文件，回原电脑检查安装状态。 |
| 找不到索引或索引版本不支持 | 确认当前 Windows 用户已运行新版 Epic 并生成 V2 索引。旧版启动器不适用，请勿手工创建空文件。 |

面向 Windows x64 上由 Epic 安装的 UE 5.0 至 5.9，实际能否登记取决于清单格式和文件完整性。源码编译版、游戏和插件不在修复范围内。扫描检查关键文件，不能代替完整性验证。请只启动来自可信来源的引擎。

## 备份与撤销

写入前会重新扫描并检查索引是否变化。替换文件时在同目录保留原索引，文件名类似 `installations.jsonl.20261229-153000-123.bak`。

1. 从「查看索引信息」找到实际索引路径，默认目录为 `%LOCALAPPDATA%\com.epicgames.eglv2`。
2. 完全退出 Epic，把当前 `installations.jsonl` 改名留存。
3. 复制修复前对应的备份，将副本命名为 `installations.jsonl`，再启动 Epic。

恢复会回退整个索引，包括备份之后新增的其他安装记录。

## 开发与许可

在 Windows 上安装 .NET 9 SDK，在仓库根目录运行 `dotnet publish -c Release -o publish`。

核心代码位于 [EpicLauncherIndexRepair.cs](EpicLauncherIndexRepair.cs)。`ScanInstallations` 扫描目录，`ReadEngineManifest` 解析安装清单，`ReadInstallationIndex` 读取现有记录，`RepairInstallationIndex` 补登记、备份并校验写入结果。

本项目采用 [MIT 许可证](LICENSE)，允许使用、修改和分发，分发时请保留版权及许可声明。第三方商标和图标归各自权利人所有。本工具为独立社区项目，与 Epic Games 无官方关联。

