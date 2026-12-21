# RevoPilot

**Revolution Idle 的 Windows 中文巡航工具与 BepInEx 6 插件。**

[下载 v0.3.5](https://github.com/xiaochuan358/RevoPilot/releases/tag/v0.3.5) · [安装与排错](#安装) · [编译源码](#编译) · [上游组件](THIRD-PARTY.md)

RevoPilot 根据当前进度选择下一步操作。你可以只开动态调速，也可以让巡航管理永恒、挑战、动物和膨胀。星座编辑器独立于巡航，适合在下次统一前比较不同搭配。

> **先备份存档。** 这是玩家制作的非官方工具。加速、重置和编辑可能永久改变进度，触发异常标记或影响排行榜资格。建议只用独立的本地测试存档，并遵守游戏规则。首次运行先检查自动化选项，尤其是自动统一和膨胀树重置。

## 可以做什么

| 功能 | 用法 |
| --- | --- |
| 智能变速 | 根据帧率和插件响应时间调整倍率。输入框设定上限，实际倍率会随负载变化。 |
| 分阶段巡航 | 处理无限、永恒、打破永恒、超新星和膨胀。按已解锁机制调整挑战与资源分配。 |
| 动物与实验室 | 根据 AP、动物里程碑和当前瓶颈安排购买。可选插件支持一次性整理 81 只动物的购买顺序。 |
| 星座定制 | 覆盖火、风、土、水共 12 个星座。按游戏返回的词条池选择属性，预览、确认和撤销最近一次替换。 |
| 游戏工具 | 查看候选、调整时间流量、领取每日奖励、请求存档。灵魂试算只在本地计算差额。 |

## 安装

适用于 **Windows x64**、Steam 版 Revolution Idle 和 Unity IL2CPP。需要 [.NET 8 桌面运行时 x64](https://dotnet.microsoft.com/download/dotnet/8.0)。游戏更新后，插件可能需要重新编译。

1. 退出游戏并备份存档。在 Steam 中打开游戏的本地文件目录，确认能看到 `Revolution Idle.exe`。
2. 如果还没装 BepInEx，从 [发布页](https://github.com/xiaochuan358/RevoPilot/releases/tag/v0.3.5) 下载 `BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.793+dbc82f0.zip`，解压到游戏根目录。已使用匹配版本时可跳过。避免混装 Mono、x86 和 IL2CPP 版本。
3. 启动一次游戏，等待 BepInEx 生成互操作文件，再正常退出。首次启动可能较慢。
4. 解压 `RevoPilot-v0.3.5-win-x64.zip`。将包内 `GameRoot` 的内容合并到游戏根目录。把 `RevoPilot` 文件夹放到一个可写目录，保留其中的所有文件。
5. 先启动游戏，再打开 `RevoPilot.exe`。看到实时进度后再启用所需功能。升级时请配套更换控制器与 RevoBridge，避免同时加载两份插件。

```text
Revolution Idle/
├─ Revolution Idle.exe
├─ winhttp.dll
├─ doorstop_config.ini
└─ BepInEx/
   └─ plugins/
      └─ RevoBridge/
         └─ RevoBridge.dll
```

**快捷键**　`Ctrl + Alt + F8` 切换巡航，`Ctrl + Alt + F9` 停止巡航并请求恢复 1×。游戏无响应时，恢复请求可能延迟。请核对实际倍率。

### 定制下次统一的星座

关闭游戏中的星座选择窗口，暂停巡航，打开「游戏工具 → 定制星座候选」。先选需要替换的格子，原等级和品质会显示出来。切换星座时，四个可选词条会同步更新。

| 稀有度 | 可选词条数 |
| --- | --- |
| 垃圾至史诗 | 2 |
| 传说至神级 | 3 |
| 神圣及以上 | 4 |

例如，选择「风系 · 水瓶座」和「史诗」，勾选「免费实验室等级」与「超新星需求降低」。预览数值由游戏计算。确认只会替换这一格，保留其品质，仍需在统一时选取。重新生成候选、统一或退出游戏后，撤销记录可能失效。

### 可选的一次性动物排序

仅在已解锁自动购买动物、已选中全部 81 只且想更换顺序时使用。请先备份存档并关闭游戏。

- 把发布包内 `Optional/AnimalPriorityOnce` 文件夹复制到 `BepInEx/plugins/`。
- 在插件目录中创建纯文本文件 `priority.pending`。若目标是内部存档编号 0，唯一一行填写 `order-once-slot=0`。只在确定编号时启用，否则留空或不要创建文件。
- 下次加载对应存档后，插件保存 `order-before.csv`，核对新顺序并生成 `order-after.csv` 和 `priority.done`。没有任务文件时不会执行。该插件只改变顺序，游戏自带的自动购买仍会消耗 AP。
- 此预设前 4 只为猫、狗、鹦鹉、豚鼠，前 20 只共 56 AP。试炼可能需要不同的顺序，请按需调整。

## 排错与卸载

- **连接失败**　查看 `BepInEx/LogOutput.log` 中是否有 RevoBridge 0.3.5。检查端口 47800 是否被占用，控制器和插件是否配套。不要把端口转发到外网。
- **候选无法预览**　确认已生成四格候选，关闭游戏内选择面板，然后刷新。预览有效期为两分钟。
- **卸载**　先停止巡航、确认已恢复 1×，正常退出两个程序，再移走对应插件目录。保留其他模组依赖的 BepInEx。卸载不会还原已保存的进度。

## 编译

安装 .NET 8 SDK 和 .NET 6 目标框架包。用已启动过一次的本地游戏目录作为 `GameDir`。在仓库根目录用 PowerShell 运行以下命令。

```powershell
$game = Read-Host '请输入 Revolution Idle 游戏目录'
dotnet build RevoBridge/RevoBridge.csproj -c Release "-p:GameDir=$game"
dotnet build AnimalPriorityOnce/AnimalPriorityOnce.csproj -c Release "-p:GameDir=$game"
dotnet publish RevoPilot/RevoPilot.csproj -c Release -r win-x64 --self-contained false
```

编译输出在各项目的 `bin/Release` 下。需要游戏自行生成的互操作库，仓库不包含游戏本体、个人存档、配置、日志或互操作库。可用 PowerShell 7 运行 `./AnimalPriorityOnce/test.ps1` 离线检查价格、顺序、重复执行保护和回滚。

## 本机接口与反馈

RevoBridge 仅监听 `127.0.0.1:47800`。公开版限制了可读写的字段，拒绝带网页来源信息的请求，并要求控制器请求头。同一台电脑上的程序仍可能调用接口，请只在可信电脑上运行。提交问题时请附上游戏版本、插件版本和复现步骤，先移除日志中的账号标识与本机路径。

本项目与 Revolution Idle 开发商和 BepInEx 团队没有官方关联。攻略参考 [Revolution Idle Wiki](https://revolutionidle.wiki.gg/wiki/Revolution_Idle_Wiki)。
