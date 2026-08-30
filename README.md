# my_mods —— 可编译模组

三个开箱即用的联机玩法模组，全部可编译：

| 模组 | 模式 | 工程文件 | 产物 |
|---|---|---|---|
| [SFMOnlineTask](SFMOnlineTask/) | v2 GUI + 联机（任务池+真实RP奖励+连击惩罚+派单） | `SFMOnlineTask/SFMOnlineTask.csproj` | `SFMOnlineTask.dll`（+ v2 任务 `v2task/`） |
| [ExampleHideSeek](ExampleHideSeek/) | 房主权威 | `ExampleHideSeek/ExampleHideSeek.csproj` | `ExampleHideSeek.dll` |
| [ExampleQuiz](ExampleQuiz/Mod/) | 服务器权威 | `ExampleQuiz/Mod/ExampleQuiz.csproj` | `ExampleQuiz.dll`（+ 服务器插件 `ExampleQuiz/Plugin/quiz.py`） |

> **SFMOnlineTask 依赖**：任务本体是 v2 任务项目（仓库内 `SFMOnlineTask/v2task/`，部署到游戏根
> `CustomMissions2/SFMOnlineTask/`）；C# 插件只做联机桥接（`SFMOnline.Ext` API），因此**必须同时安装
> v2 插件 + SFMOnline v1.0.8+**。SFMOnlineTask 按 `net6.0` 编译，其余为 `netstandard2.1`。
> 一键部署 DLL + v2 任务：`SFMOnlineTask/copy.bat`。

玩法说明见 [docs/示例模组详解.md](../docs/示例模组详解.md)

---

## 环境要求

- 游戏目录（含 `BepInEx/`，本仓库位于游戏目录下时无需配置）
- .NET SDK 8 或更高（本项目按 `netstandard2.1` 编译）
- 游戏 `BepInEx/plugins/SFMOnline.dll` 必须是 **v1.0.8 及以上**（内置 `SFMOnline.Ext` 前置框架，314+ API）
  - 检查方法：`BepInEx/plugins/` 下是否存在 `SFMOnline.dll`；旧版（无 `Ext` 命名空间）编译示例会报 `CS0234`。

## 快速开始

```powershell
# 在 examples 目录下
.\build.ps1            # Debug
.\build.ps1 -c Release # Release
```

编译产物在 `bin\<Configuration>\netstandard2.1\`（ExampleTask 为 `net6.0`）下，复制到 `游戏目录/BepInEx/plugins/` 即可加载。

## 手动编译（不使用 build.ps1）

```powershell
$env:SFM_GAME_DIR = "D:\Days\SecretFlasherManaka"   # 指向游戏目录（可选，有默认值）
dotnet build SFMOnline.Examples.sln -m:1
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

1. 编译示例（见上）
2. 把 `ExampleTask.dll` / `ExampleHideSeek.dll` 复制到 `游戏目录/BepInEx/plugins/`
3. ExampleQuiz 还需把 `ExampleQuiz/Plugin/quiz.py` 上传到联机服务器 `plugins/` 目录并重启服务器
4. 重启游戏，按各示例说明操作（一般按 `F8` 呼出玩法窗口/开局）

## 常见问题

- **CS0234: 命名空间 SFMOnline 中不存在类型或命名空间名 Ext**：`BepInEx/plugins/SFMOnline.dll` 版本过旧，请更新到 v1.0.8+。
- **CS0012: Object 在 Il2Cppmscorlib 中定义**：csproj 缺少 `Il2Cppmscorlib.dll` 引用（本仓库已补齐）。
- **找不到 SFMOnline.dll**：确认 `SFM_GAME_DIR` 指向正确的游戏目录，且该目录下确实有 `BepInEx/plugins/SFMOnline.dll`。