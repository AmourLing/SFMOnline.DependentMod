# SFMOnlineTask —— 联机任务模组（v2 GUI + SFMOnline 联机，参考 Manaka's Challenge v0.2）

参考 v2 任务系统与 **Manaka's Challenge v0.2** 的任务框架重写的**联机任务玩法模组**：
任务池 + **真实 RP 奖励** + **连击真实惩罚** + Messenger 派单。

## 目录结构

```
SFMOnlineTask/
├── SFMOnlineTask.csproj    C# 联机桥接插件（net6.0）
├── Plugin.cs               BepInEx 插件入口
├── TaskQuestBehaviour.cs   联机桥接逻辑（exampletask_* 脚本函数）
├── copy.bat                一键部署：DLL + v2 任务 + 生成发布压缩包
├── copy.py                 发布包打包脚本（copy.bat 自动调用，也可手动运行）
├── publish/                生成的发布压缩包 SFMOnline_<发布时间>.zip
└── v2task/                 v2 任务项目（main.code + meta.json，部署到游戏根 CustomMissions2/SFMOnlineTask/）
```

## 架构

- **任务本体 = v2 任务项目**：仓库内 `v2task/`，部署后位于游戏根 `CustomMissions2/SFMOnlineTask/`（`main.code` + `meta.json`）。
  v2 引擎启动时扫描 `CustomMissions2/` 目录创建任务 Program。**注意：新建/修改任务目录后需重启游戏**才会被 v2 加载。
- **游戏效果全用 v2 引擎原生函数**（与 MC v0.2 相同，**不要**走 SfmExtScore）：
  - 奖励：`AddCurrentEarnRP(r)` —— 写游戏本体 `GameStateData.CurrentEarnThisTimeRp`，真实到账。
    （此前用 `SfmExtScore.Add("RP",...)` 只写 SFMOnline 内存积分表，游戏内毫无效果——这就是
    "任务完成没有作用"的原因。）
  - 兴奋度：`GetEcstasy()` —— 读游戏本体 `PlayerEcstasy`。
  - 惩罚：`SetVibrator` / `EquipAdultToy`(眼罩/手铐/跳蛋) / `UnequipCosplay`(剥衣) /
    `LockHandcuffs` / `SetPlayerPosition`(传送) / `ShowBlackscreen`。
- **任务 UI 全用 v2 的 GUI**：Messenger 接取/派单（`CreateMessengerChat`），
  任务面板 + 惩罚面板（`CreateMissionPanel`），字幕（`CreateText`）。
- **联机 = ExampleTask C# 插件做桥接**（仅联机消息，不做游戏效果）：
  注册 `exampletask_players / send_request / send_response / pending / result / self / report`，
  内部走 `SfmExtMsg` 点对点消息与 `SfmExtBridge` 玩家列表。

## 玩法（联机：派单对象任意玩家，含自己）

1. 启动游戏（需 v2 插件 + SFMOnline 已装；确认 `CustomMissions2/SFMOnlineTask/` 存在），进入联机房间。
2. 打开 v2 主菜单 → 手机 Messenger → 点开「神秘委托」。主菜单三个按钮：**派任务 / 随机派人 / 战绩**
   （任务进行中变为「放弃任务」），面板显示联机状态。
3. **派任务**：点「派任务」→ 选目标玩家（**按钮显示房间昵称**，列表含自己，选自己 = 自派）→
   选任务类型 → 发送派单。任务类型：手遮胸/土下座/扭屁股/扭腰/丁丁/I字平衡（T1 简单），
   玩弄阴蒂/玩弄乳头/爬行 60s/铐墙上 60s/保持兴奋度/自慰到高潮（T2 进阶）。
4. **随机派人**：「随机派人」直接从房间玩家（含自己）抽一个"天选之人"，再选任务类型发出。
5. **接取任务**（被派方）：收到派单（**含自己派给自己的**，自派不联网、走同一流程）时
   **本地弹 toast 提醒**，聊天里出现派单 → 「同意」/「拒绝」。同意后在本地执行：
   - 开始窗口 20 秒（开始后倒计时暂停），进度条显示在任务面板。
   - **完成**：`AddCurrentEarnRP` 发 300~450 **真实 RP** + **全房公告**（所有人屏幕弹 toast）；
     **失败/放弃**：按连击吃**真实惩罚**——
     1 连击 = 剥一件衣服 + 眼罩/强档震动/限时高潮 随机；
     2 连击 = 剥衣 + 黑屏传送到随机位置 + 眼罩 + 手铐 60s；
     3 连击 = 黑屏 + 全脱换兔女郎装 + 铐原地 120s + 强档震动 150s。
   - 执行方的 T2 类型需先解锁（完成 3 次 T1 或失败 1 次），未解锁的派单会被自动拒回。
   - 惩罚计时/震动级别/自己摘眼罩检测在后台每帧结算（MC v0.2 同款 on_house 模式）。
6. **战绩**：查看累计完成/失败次数、累计 RP、当前连击、进阶解锁状态（随 v2 存档持久化）。
7. 执行方完成/失败通过 `exampletask_report` 回报发起者（自派时本地回环）；正忙时收到派单自动拒绝。

## C# 桥接函数（v1.2.0）

| 函数 | 说明 |
|---|---|
| `exampletask_players()` | `{captions,ids}` 玩家列表（昵称按钮，含自己，离线兜底"自己"） |
| `exampletask_name(uid)` | uid → 房间昵称（自己/查不到有兜底） |
| `exampletask_connected()` | 1=已联机 / 0=未联机 |
| `exampletask_announce(text)` | 全房公告（`t=ext_announce`，远端自动弹 6 秒 toast；离线跳过） |
| `exampletask_send_request/response/pending/result/report` | 派单协议（同前，自派本地回环） |

另有：收到联机派单自动 `hud.toast` 本地提醒。公告/昵称/toast 均为 SFMOnline v1.0.8+ 自带 Ext 能力，
在 origcode 与 API 手册（升级后的 `docs/API参考手册.md`）中核实过。

## v2 脚本注意事项（踩坑记录）

- **奖励/惩罚必须用 v2 原生函数**；`SfmExtScore.Add` 只是 SFMOnline 插件内存表，游戏内无效。
- 事件全走"顶层变量 + 监听器 + 标签函数"模式（MC v0.2 即此）：对顶层已存在变量赋值会写回
  根作用域，监听器之间靠它共享状态；新变量才困在监听器本地作用域。
- 点击统一在 `do_click` 分发（用 `et_menu` 区分菜单层），多个消费者各自轮询 `chat.Clicked()`
  会互相抢事件。
- 线程对象**没有 `Stop()`**，停止监听器用 `Destroy()`；`if` 分支会**穿透**，互斥分支写 `else`。
- 新建/修改任务目录后需重启游戏才会被 v2 重新扫描。

## 编译与部署

```powershell
# my_mods 目录下
.\build.ps1            # 或 .\build.ps1 -c Release
```

一键部署（DLL + v2 任务 + 发布压缩包）：

```bat
rem SFMOnlineTask 目录下（双击亦可）
copy.bat
```

`copy.bat` 做三件事：
1. `bin/Release/net6.0/SFMOnlineTask.dll` → `游戏目录/BepInEx/plugins/`（并清理旧版 ExampleTask.dll）
2. `v2task/`（main.code + meta.json）→ `游戏根/CustomMissions2/SFMOnlineTask/`
3. 调用 `copy.py` 生成 `publish/SFMOnline_<发布时间>.zip`

发布压缩包结构（**解压到游戏根目录即可完成安装**）：

```
SFMOnline_20260829_115358.zip
├── BepInEx/
│   └── plugins/
│       └── SFMOnlineTask.dll
└── CustomMissions2/
    └── SFMOnlineTask/
        ├── main.code
        └── meta.json
```

- `publish/` 里的历史发布包按时间戳保留，发给别人的就是最新那个 zip。
- `copy.py` 也可手动运行：`python copy.py [游戏根目录] [项目目录]`（参数缺省按脚本位置推断）。
- `copy.bat` 本体只写 ASCII：cmd 在某些代码页下解析 UTF-8 中文注释会失步（`::`/`rem` 都可能
  被拆行执行），中文提示统一放在 `copy.py` 里（Python 走 Unicode 控制台 API，不受代码页影响）。

DLL 变动需重启游戏；仅 v2 任务内容变动需重启游戏（或 Alt+F9 重载）生效。

## 逆向参考

SFMOnline 与 v2 插件的逆向源码永久保存在 `../../origcode/`（仓库根 `manaka-sfm-mod/origcode/` 下的
`SFMOnline/` 与 `SFM_custom_mission_v2/`），供后续参考 API 而不必重新反编译 DLL。
