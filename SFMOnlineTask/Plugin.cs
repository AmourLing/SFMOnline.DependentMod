// Plugin.cs —— SFMOnlineTask 联机任务模组入口
// 玩法代码见 TaskQuestBehaviour.cs；v2 任务项目见 v2task/（部署到游戏根 CustomMissions2/SFMOnlineTask/）。
// 编译：SFM_GAME_DIR 环境变量指向游戏目录，然后 dotnet build（或 my_mods/build.ps1）。

using BepInEx;
using BepInEx.Unity.IL2CPP;
using UnityEngine;

namespace SFMOnlineTask
{
    [BepInPlugin("com.example.sfmonlinetask", "示例-联机任务", "1.2.0")]
    public class Plugin : BasePlugin
    {
        public override void Load()
        {
            // SFMOnline 主模组加载时会自动初始化 Ext 前置框架（后台线程），
            // 玩法模组无需（也无法，InitNow 为 internal）再次调用 SfmExt.InitNow()。
            // 直接挂载联机桥接 MonoBehaviour 即可。
            AddComponent<TaskQuestBehaviour>();
        }
    }
}