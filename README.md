# my\_mods —— 可编译模组

两个开箱即用的联机玩法模组，全部可编译：

| 模组                                | 模式                                             | 工程文件                                   | 产物                     |
| --------------------------------- | ---------------------------------------------- | ---------------------------------------- | ---------------------- |
| [SFMOnlineTask](SFMOnlineTask/)   | v2 GUI + 联机（任务池+真实RP奖励+连击惩罚+派单）            | `SFMOnlineTask/SFMOnlineTask.csproj`     | `SFMOnlineTask.dll`    |
| [SFMOnlineSteal](SFMOnlineSteal/) | IMGUI + 联机（靠近玩家互偷物品+抓小偷+战绩，无需 v2 插件） | `SFMOnlineSteal/SFMOnlineSteal.csproj`   | `SFMOnlineSteal.dll`   |

> **SFMOnlineTask 依赖**：任务本体是 v2 任务项目（仓库内 `SFMOnlineTask/v2task/`，部署到游戏根
> `CustomMissions2/SFMOnlineTask/`）；C# 插件只做联机桥接（`SFMOnline.Ext` API），因此**必须同时安装
> v2 插件 + SFMOnline v1.0.8+**。SFMOnlineTask 按 `net6.0` 编译，其余为 `netstandard2.1`。
> 一键部署 DLL + v2 任务：`SFMOnlineTask/copy.bat`。

> **SFMOnlineSteal 依赖**：仅 SFMOnline v1.0.8+（推荐 v1.0.10+ 房间模组自动同步），**无需 v2 插件**；
> 物品直接操作 `GameStateData.ItemDict`，UI 自绘 IMGUI，按 `net6.0` 编译。
> 一键部署：`SFMOnlineSteal/copy.bat`。

## ⚠ 重要约束：SFMOnline 只读

> **SFMOnline 是只读的第三方项目，不允许修改其任何代码**（含 `SFMOnline.Client/` 源码与
> `BepInEx/plugins/SFMOnline.dll`）。本仓库所有模组只通过其公开 Ext API 扩展：
> `SfmExtMsg.On/SendToPlayer/SendToRoom`、`SfmExt.CallFunction`（`hud.toast` / `gameplay.announce` /
> `net.get_player_distance` 等）、`SfmExtBridge`。基座对无人监听的 `ext_*` 消息静默丢弃，
> 因此模组无法对未安装同款模组的玩家强制生效——这是设计行为，不得通过改基座绕过。
> 详见各模组 README 的「解决方法注意事项」。

玩法说明见 [docs/示例模组详解.md](../docs/示例模组详解.md)（本地工作区，SFMOnline 官方文档）。
v2 任务脚本官方 API 文档（`docs/v2-script-api.html`）属 v2 插件原作者，仅存于本地工作区，不入本仓库。

***

## 环境要求

- 游戏目录（含 `BepInEx/`，本仓库位于游戏目录下时无需配置）

- .NET SDK 6 或更高（本仓库两个模组均按 `net6.0` 编译）

- 游戏 `BepInEx/plugins/SFMOnline.dll` 必须是 **v1.0.8 及以上**（内置 `SFMOnline.Ext` 前置框架，314+ API）

  - 检查方法：`BepInEx/plugins/` 下是否存在 `SFMOnline.dll`；旧版（无 `Ext` 命名空间）编译会报 `CS0234`。

## 快速开始

```powershell
# 在 my_mods 目录下
.\build.ps1            # Debug
.\build.ps1 -c Release # Release
```

编译产物在各项目 `bin\<Configuration>\net6.0\` 下。部署到 `游戏目录/SFMOnlineMods/<模组名>/`
（SFMOnline v1.0.10+ 自动加载 + 房间同步），或用各项目 `copy.bat` 一键构建+部署+发布。

## 手动编译（不使用 build.ps1）

```powershell
$env:SFM_GAME_DIR = "D:\Days\SecretFlasherManaka"   # 指向游戏目录（可选，有默认值）
dotnet build SFMOnline.DependentMod.sln -m:1
```

> `-m:1`（单节点）：默认 SDK 并行 restore 在安装了 Android 等工作负载的机器上会误报
> `MSB4276`（workload resolver 噪音），单节点可绕开。Visual Studio 内直接构建/还原不受影响。

## 工程配置说明

- `Directory.Build.props`：定义 `SFM_GAME_DIR`（默认 = 本目录上一级两级，即游戏目录），
  优先级：环境变量 `SFM_GAME_DIR` > 默认值；并屏蔽 `MSB3277` 版本冲突噪音。

- 各 csproj 引用（`$(SFM_GAME_DIR)` 展开）：

  - `BepInEx/core/BepInEx.Core.dll`、`BepInEx.Unity.IL2CPP.dll`、`Il2CppInterop.Runtime.dll`

  - `BepInEx/interop/Assembly-CSharp.dll`、`Il2Cppmscorlib.dll`、`UnityEngine.*`

  - `BepInEx/plugins/SFMOnline.dll`

## 安装到游戏

1. 编译（见上）
2. 复制 DLL 到 `游戏目录/SFMOnlineMods/<模组名>/`（SFMOnline v1.0.10+ 自动加载并同步给进房玩家）
3. 重启游戏：SFMOnlineTask 在 v2 任务菜单启用；SFMOnlineSteal 按 `F8` 呼出窗口

## 常见问题

- **CS0234: 命名空间 SFMOnline 中不存在类型或命名空间名 Ext**：`BepInEx/plugins/SFMOnline.dll` 版本过旧，请更新到 v1.0.8+。

- **CS0012: Object 在 Il2Cppmscorlib 中定义**：csproj 缺少 `Il2Cppmscorlib.dll` 引用（本仓库已补齐）。

- **找不到 SFMOnline.dll**：确认 `SFM_GAME_DIR` 指向正确的游戏目录，且该目录下确实有 `BepInEx/plugins/SFMOnline.dll`。
