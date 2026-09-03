# SFMOnlineSteal —— 怪盗行会（联机物品盗取）

基于 SFMOnline 的联机玩法模组：靠近其他玩家伸手偷物品。被偷者有短暂反应时间点
【抓住小偷】，得手 / 被抓 / 扑空结果全房公告，战绩本地持久化。

**不依赖 SFM_custom_mission_v2**：物品直接操作 `GameStateData.ItemDict`，UI 用
Unity IMGUI 自绘（中文字体走系统字体），设置走 BepInEx Config，存档走本地文件。
对方玩家只需 SFMOnline + 本 DLL（房间自动同步）。

## 玩法

- **F8** 打开 / 关闭「怪盗行会」窗口
- **行窃**：选目标 → 需靠近到设定距离内（默认 8 米，列表实时显示距离 ✔/✘）→
  选物品（矿泉水 / 按摩棒 / 隐形药水 / 手铐钥匙 / 跳蛋遥控器 / 眼罩 / 随机碰运气）→ 伸手等待结果
- **得手** = 对方超时没抓 → 对方扣 1 件、我加 1 件（各改各的本地库存，协议只同步结果）
- **被抓** = 对方在防御窗口（默认 6 秒）内点【抓住小偷】→ 我空手 + 全房公示
- **扑空** = 对方身上没有该物品
- **被偷** = 收到红色警报覆盖层（无需开窗）→ 倒计时内点【抓住小偷】保住物品，超时自动被偷
- **战绩**：出手 / 得手 / 赃物 / 被抓 / 扑空 / 被偷 / 抓住小偷（`BepInEx/config/SFMOnlineSteal.stats.txt` 持久化）

## 架构

```
Plugin.cs            BepInEx 入口 + Config 设置（距离/防御窗口/等待超时/公告/热键）
StealBehaviour.cs    网络协议（ext_steal 点对点消息）+ 游戏状态机 + ItemDict 直操作 + 战绩存档
StealGui.cs          IMGUI 主窗口 + 被偷警报覆盖层（partial StealBehaviour）
```

盗窃协议（`ext_steal` 点对点消息，4 个 op）：

| op | 方向 | 含义 |
|---|---|---|
| `request` | 小偷→受害者 | 发起行窃（距离已在发起方校验） |
| `defend` | 受害者→小偷 | 抓住小偷（ok=1 物品保住，小偷空手 + 公示） |
| `confirm` | 受害者→小偷 | 超时未防御：受害者已本地扣物品，小偷收到后入账 + 公告 |
| `empty` | 受害者→小偷 | 受害者没有该物品，小偷扑空 |

物品不经过网络传输：双方各自在本地修改 `GameStateData.ItemDict`，协议只同步结果判定。

## ⚠ 解决方法注意事项

> **SFMOnline 是只读的第三方项目，不允许修改其任何代码。**
> 1. 所有联机能力只能通过其公开的 Ext API 扩展：`SfmExtMsg.On/SendToPlayer/SendToRoom`
>    （点对点 / 房间自定义消息）、`SfmExt.CallFunction`（`hud.toast` / `gameplay.announce` /
>    `net.get_player_distance` 等内置函数）、`SfmExtBridge`（uid / 昵称 / 幽灵玩家列表）。
> 2. 基座对**无人监听的 `ext_*` 消息直接静默丢弃**（`SfmExtMsg.Dispatch` 无 handler 即返回），
>    因此**无法对未安装本模组的玩家强制行窃**——行窃请求送达对方 SFMOnline 后被丢弃，
>    对方无感知、无风险；行窃方 30 秒后超时提示“对方没有反应”。这是基座的设计，不是缺陷，
>    不应通过改基座绕过。
> 3. 房主把 DLL 放在 `SFMOnlineMods\SFMOnlineSteal\` 时，SFMOnline v1.0.10+ 会向进房玩家
>    自动下发安装提示，点【确定安装】即可互偷——多数场景下已接近全员覆盖。
> 4. 若未来 SFMOnline 官方提供物品同步 / 远程改写类 API，可在本模组内接入，仍无需改基座。

## 编译与安装

```powershell
# 编译（SFM_GAME_DIR 指向游戏目录，本仓库位于游戏目录下时无需设置）
$env:SFM_GAME_DIR = "D:\Days\SecretFlasherManaka"
dotnet build SFMOnlineSteal.csproj -c Release

# 部署：复制 bin\Release\net6.0\SFMOnlineSteal.dll 到 游戏根\SFMOnlineMods\SFMOnlineSteal\
# （SFMOnline v1.0.10+ 自动加载 + 房间同步；或直接用 copy.bat 一键构建+部署+发布）
```

发布包：`publish\SFMOnlineSteal_*.zip`（单文件 DLL，解压到游戏根目录即可）。

## 依赖

- SFMOnline v1.0.8+（`SFMOnline.Ext` 前置框架；推荐 v1.0.10+ 以获得房间模组自动同步）
- BepInEx 6 (Unity IL2CPP)
- .NET SDK 6+（按 `net6.0` 编译）

## 常见问题

- **偷不了某个玩家？** 对方没装本模组且拒绝了房间同步安装 → 消息被对方基座丢弃，
  30 秒超时属预期行为（见上方注意事项）。
- **窗口按钮点不动？** 行窃等待中 / 正被偷时按钮锁定，先处理当前事件。
- **距离显示 `?`** 对方位置未同步（不在场 / 同步延迟）。
