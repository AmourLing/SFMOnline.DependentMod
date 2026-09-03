// Plugin.cs —— SFMOnlineSteal 联机物品盗取模组入口
// 玩法代码见 StealBehaviour.cs（网络协议 + 游戏状态机）与 StealGui.cs（IMGUI 界面）。
// 本模组不依赖 SFM_custom_mission_v2：物品直接操作 GameStateData.ItemDict，
// UI 用 Unity IMGUI 自绘（中文字体走系统字体），存档走本地文件，设置走 BepInEx Config。
// 对方玩家只需 SFMOnline + 本 DLL（房间自动同步）。
// 编译：SFM_GAME_DIR 环境变量指向游戏目录，然后 dotnet build（或 my_mods/build.ps1）。

using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using UnityEngine;

namespace SFMOnlineSteal
{
    [BepInPlugin("com.example.sfmsteal", "联机物品盗取", "2026.9.3")]
    public class Plugin : BasePlugin
    {
        // 玩法设置（BepInEx Config，F1 配置管理器可视化）
        internal static ConfigEntry<float> CfgRange;      // 行窃距离（米）
        internal static ConfigEntry<float> CfgDefend;    // 被偷方反应窗口（秒）
        internal static ConfigEntry<float> CfgWait;      // 行窃方等待超时（秒）
        internal static ConfigEntry<bool> CfgAnnounce;   // 行窃结果全房公告
        internal static ConfigEntry<KeyCode> CfgWindowKey; // 开关窗口按键

        public override void Load()
        {
            var cfg = Config;
            CfgRange = cfg.Bind("玩法", "行窃距离(米)", 8f,
                "发起行窃时与目标的最大距离");
            CfgDefend = cfg.Bind("玩法", "防御窗口(秒)", 6f,
                new ConfigDescription("被偷方点击「抓住小偷」的反应时间", new AcceptableValueRange<float>(2f, 15f)));
            CfgWait = cfg.Bind("玩法", "行窃等待超时(秒)", 30f,
                new ConfigDescription("对方无回应时自动放弃的等待时间", new AcceptableValueRange<float>(5f, 120f)));
            CfgAnnounce = cfg.Bind("玩法", "全房公告", true,
                "得手/被抓等结果是否向全房间广播");
            CfgWindowKey = cfg.Bind("界面", "窗口按键", KeyCode.F8,
                "打开/关闭怪盗行会窗口的按键");

            AddComponent<StealBehaviour>();
        }
    }
}
