// Plugin.cs —— SFMOnlineTask 联机任务模组入口
// 玩法代码见 TaskQuestBehaviour.cs；v2 任务项目（v2task/）已嵌入 DLL，
// 加载时自动安装到 游戏根 CustomMissions2\SFMOnlineTask\（内容有变化才写）。
// 编译：SFM_GAME_DIR 环境变量指向游戏目录，然后 dotnet build（或 my_mods/build.ps1）。

using System;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;

namespace SFMOnlineTask
{
    [BepInPlugin("com.example.sfmonlinetask", "示例-联机任务", "1.3.0")]
    public class Plugin : BasePlugin
    {
        internal static ManualLogSource Log;

        public override void Load()
        {
            Log = base.Log;
            // SFMOnline 主模组加载时会自动初始化 Ext 前置框架（后台线程），
            // 玩法模组无需（也无法，InitNow 为 internal）再次调用 SfmExt.InitNow()。
            InstallV2Task();
            AddComponent<TaskQuestBehaviour>();
        }

        // 把嵌入的 v2 任务文件（main.code/meta.json）安装到 CustomMissions2\SFMOnlineTask\。
        // 场景：经 SFMOnlineMods 房间同步拿到 DLL 的玩家自动获得 v2 文件，无需手动传。
        // 内容与磁盘一致则跳过写入；有更新时提示（v2 引擎只在启动时扫描目录，
        // ModLoader 的加载/同步晚于扫描，故本次可能需要重启游戏或 Alt+F9 才生效）。
        private void InstallV2Task()
        {
            try
            {
                var asm = typeof(Plugin).Assembly;
                const string prefix = "SFMOnlineTask.v2task.";
                var names = asm.GetManifestResourceNames()
                    .Where(n => n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (names.Count == 0)
                {
                    Log.LogWarning("未找到嵌入的 v2 任务资源（v2task/ 应包含 main.code 与 meta.json）");
                    return;
                }

                var destDir = Path.Combine(Paths.GameRootPath, "CustomMissions2", "SFMOnlineTask");
                Directory.CreateDirectory(destDir);

                bool changed = false;
                foreach (var name in names)
                {
                    var fileName = name.Substring(prefix.Length);
                    var dest = Path.Combine(destDir, fileName);
                    using var rs = asm.GetManifestResourceStream(name);
                    using var ms = new MemoryStream();
                    rs.CopyTo(ms);
                    var bytes = ms.ToArray();

                    var write = true;
                    if (File.Exists(dest))
                    {
                        try { write = !File.ReadAllBytes(dest).SequenceEqual(bytes); } catch { }
                    }
                    if (!write) continue;

                    File.WriteAllBytes(dest, bytes);
                    changed = true;
                    Log.LogInfo("v2 任务文件已安装: " + fileName + " (" + bytes.Length + " B)");
                }
                if (changed)
                    Log.LogWarning("v2 任务有更新：若本局未生效，请重启游戏（或 Alt+F9 重载任务）");
                else
                    Log.LogInfo("v2 任务文件已是最新（CustomMissions2/SFMOnlineTask/）");
            }
            catch (Exception e)
            {
                Log.LogWarning("v2 任务文件安装失败: " + e.Message);
            }
        }
    }
}
