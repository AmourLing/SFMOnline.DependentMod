// StealBehaviour.cs —— SFMOnlineSteal 联机物品盗取 v2026.9.3（无 v2 依赖版）
//
// 架构（不依赖 SFM_custom_mission_v2）：
//   - 物品操作：直接读写 GameState.GameStateData.ItemDict（与 v2 引擎 AddItemCount 同源）。
//   - 界面：Unity IMGUI 自绘窗口（StealGui.cs，partial），中文字体走系统字体。
//   - 设置：BepInEx Config（Plugin.cs 绑定）。
//   - 战绩：本地文件 BepInEx/config/SFMOnlineSteal.stats.txt。
//   - 联机：SfmExtMsg 点对点消息（SFMOnline.Ext，房间自动同步本 DLL，对方无需 v2 插件）。
//
// 盗窃协议（点对点 ext_steal 消息）：
//   request  {item, count, from}   A→B 发起行窃（A 已确认距离足够）
//   defend   {ok, item}            B→A 抓住小偷（ok=1 物品保住；A 收到后行窃失败+公示）
//   confirm  {item, count}         B 端超时未防御：已扣物品，A 收到后加物品+公告
//   empty    {item}                B→A 目标没有该物品
//   物品不经过网络传输：A/B 各自在本地修改 ItemDict（B 扣、A 加），协议只同步结果。
//   HandleMsg 丢弃来源为空/自己的消息（防回环）；回调可能来自 TCP 后台线程，队列加锁。
//
// 时序（与 v2 版玩法一致）：
//   行窃方：选目标（距离 ≤ CfgRange）→ 选物品 → 伸手等待 → confirm/defend/empty/超时
//   被偷方：收到 request → 弹警报 → CfgDefend 秒内点【抓住小偷】→ 保住物品；
//           超时自动被偷（本地扣物品并 confirm；没有该物品则报扑空）

using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using UnityEngine;
using ExposureUnnoticed2.Master.Item;
using ExposureUnnoticed2.Scripts.InGame;
using SFMOnline.Ext;

namespace SFMOnlineSteal
{
    public partial class StealBehaviour : MonoBehaviour
    {
        // ---------- 协议消息 ----------
        private sealed class StealMsg
        {
            public string Op = "";     // defend/confirm/empty
            public string From = "";
            public string Item = "";
            public int Count = 1;
            public int Ok = 0;         // defend 用：1=抓住小偷
        }

        private const int QueueCap = 64;

        // 网络回调可能来自 TCP 后台线程，队列统一加锁
        private readonly object _lock = new object();
        private readonly Queue<StealMsg> _pending = new Queue<StealMsg>();  // 我是受害者：收到的行窃
        private readonly Queue<StealMsg> _results = new Queue<StealMsg>();  // 我是小偷：收到的结果
        private readonly Queue<string> _log = new Queue<string>();          // 界面日志（最近 30 条）

        // ---------- 菜单状态 ----------
        internal enum MenuState { Main, Target, Item, Wait, Stats }
        internal MenuState Menu = MenuState.Main;
        internal bool ShowWindow = false;   // F8 切换

        // ---------- 行窃状态（我是小偷） ----------
        internal string Target = "";
        internal string WaitItem = "";
        internal float WaitDeadline = 0f;   // 0=无等待

        // ---------- 被偷状态（我是受害者） ----------
        internal bool VictimActive = false;
        internal string VictimFrom = "";
        internal string VictimItem = "";
        internal int VictimCount = 1;
        internal float VictimDeadline = 0f;

        // ---------- 玩家列表 / 距离缓存（GUI 每帧绘制，别直接打 OnlineCore） ----------
        internal sealed class PlayerEntry { public string Uid; public string Caption; }
        private List<PlayerEntry> _players = new List<PlayerEntry>();
        private float _playersAt = -999f;
        private readonly Dictionary<string, float> _distCache = new Dictionary<string, float>();
        private readonly Dictionary<string, float> _distAt = new Dictionary<string, float>();

        // ---------- 战绩（存档持久化） ----------
        internal sealed class StatsData
        {
            public int Total, Ok, Loot, Caught, Empty, Robbed, RobbedLoot, Defend;
        }
        internal readonly StatsData Stats = new StatsData();

        // ---------- 物品池（id=ItemType 枚举名；随机碰运气从中抽） ----------
        internal static readonly (string id, string name)[] ItemPool =
        {
            ("Water", "矿泉水"), ("Dildo", "按摩棒"), ("InvisiblePotion", "隐形药水"),
            ("HandcuffKey", "手铐钥匙"), ("VibeRemocon", "跳蛋遥控器"), ("EyeMask", "眼罩"),
            ("InvisiblePotionReusable", "隐形药水(可重复)"), ("BodyPaintWasher", "彩绘清洗剂"),
            ("DroneController", "无人机遥控器"),
        };

        // uid→昵称缓存（空串=查询失败，负缓存）
        private static readonly Dictionary<string, string> _nameCache = new Dictionary<string, string>();

        // ---------- 生命周期 ----------
        private void Start()
        {
            LoadStats();
            SfmExtMsg.On("ext_steal", (msg, from) => HandleMsg(msg, from));
            Debug.Log("[SFMOnlineSteal] v2026.9.3 已加载（无 v2 依赖版，F8 开关窗口）");
        }

        private void Update()
        {
            try
            {
                // 窗口热键
                if (Input.GetKeyDown(Plugin.CfgWindowKey.Value))
                    ShowWindow = !ShowWindow;

                PollNetwork();

                // 被偷防御倒计时 → 超时自动结算
                if (VictimActive && Time.time > VictimDeadline)
                    VictimResolve();

                // 行窃等待超时（对方无回应/未装本模组）
                if (WaitDeadline > 0f && Time.time > WaitDeadline)
                    WaitTimeout();
            }
            catch { }
        }

        // ---------- 网络消息入口（TCP 线程回调） ----------
        private void HandleMsg(Dictionary<string, object> msg, string from)
        {
            try
            {
                string op = msg.TryGetValue("op", out var o) ? o.ToString() : "";
                string fromUid = from;
                if (string.IsNullOrEmpty(fromUid) && msg.TryGetValue("from", out var f)) fromUid = f?.ToString();
                // 无来源或来源是自己（回环）→ 忽略
                string me = SfmExtBridge.GetLocalUid?.Invoke() ?? "";
                if (string.IsNullOrEmpty(fromUid) || fromUid == me) return;

                string item = msg.TryGetValue("item", out var it) ? it.ToString() : "";
                int count = 1;
                try { if (msg.TryGetValue("count", out var c)) count = (int)Convert.ToDouble(c); } catch { }
                int ok = 0;
                try { if (msg.TryGetValue("ok", out var k)) ok = Convert.ToInt32(Convert.ToDouble(k)); } catch { }

                switch (op)
                {
                    case "request":
                        lock (_lock)
                        {
                            while (_pending.Count >= QueueCap) _pending.Dequeue();
                            _pending.Enqueue(new StealMsg { From = fromUid, Item = item, Count = count });
                        }
                        Toast("有贼！" + NameOf(fromUid) + " 正在偷你的东西！");
                        break;
                    case "defend":
                        lock (_lock)
                        {
                            while (_results.Count >= QueueCap) _results.Dequeue();
                            _results.Enqueue(new StealMsg { Op = "defend", From = fromUid, Item = item, Count = count, Ok = ok });
                        }
                        break;
                    case "confirm":
                        lock (_lock)
                        {
                            while (_results.Count >= QueueCap) _results.Dequeue();
                            _results.Enqueue(new StealMsg { Op = "confirm", From = fromUid, Item = item, Count = count });
                        }
                        break;
                    case "empty":
                        lock (_lock)
                        {
                            while (_results.Count >= QueueCap) _results.Dequeue();
                            _results.Enqueue(new StealMsg { Op = "empty", From = fromUid, Item = item, Count = count });
                        }
                        break;
                }
            }
            catch { }
        }

        // ---------- 主线程消费网络队列 ----------
        private void PollNetwork()
        {
            while (true)
            {
                StealMsg m;
                lock (_lock) { m = _pending.Count > 0 ? _pending.Dequeue() : null; }
                if (m == null) break;
                VictimStart(m);
            }
            while (true)
            {
                StealMsg m;
                lock (_lock) { m = _results.Count > 0 ? _results.Dequeue() : null; }
                if (m == null) break;
                HandleResult(m);
            }
        }

        // ---------- 游戏逻辑：行窃（我是小偷） ----------
        // GUI 按钮触发；距离检查通过后发送 request 并进入等待
        internal void TrySteal(string itemId)
        {
            if (WaitDeadline > 0f || VictimActive) return;
            if (string.IsNullOrEmpty(Target)) return;

            float d = GetDistance(Target);
            if (d < 0f)
            {
                AddLog("拿不到与 " + NameOf(Target) + " 的距离（对方可能不在场）");
                return;
            }
            if (d > Plugin.CfgRange.Value)
            {
                AddLog("离 " + NameOf(Target) + " 太远（" + d.ToString("0") + " 米），凑到 " + Plugin.CfgRange.Value.ToString("0") + " 米内再动手");
                return;
            }
            if (itemId == "random")
            {
                var pick = ItemPool[UnityEngine.Random.Range(0, ItemPool.Length)];
                itemId = pick.id;
            }

            SendStealRequest(Target, itemId, 1);
            WaitItem = itemId;
            WaitDeadline = Time.time + Plugin.CfgWait.Value;
            Stats.Total++;
            SaveStats();
            AddLog("已向 " + NameOf(Target) + " 伸手（目标：" + ItemName(itemId) + "）...");
            Menu = MenuState.Wait;
        }

        internal void AbortWait()
        {
            if (WaitDeadline <= 0f) return;
            WaitDeadline = 0f;
            AddLog("收手了~这次不算");
            Menu = MenuState.Main;
        }

        // 行窃结果（我是小偷）：confirm/defend/empty
        private void HandleResult(StealMsg m)
        {
            if (WaitDeadline <= 0f) return; // 已放弃/超时，忽略迟到结果
            WaitDeadline = 0f;

            if (m.Op == "confirm")
            {
                AddItemCount(m.Item, m.Count);
                Stats.Ok++;
                Stats.Loot += m.Count;
                SaveStats();
                AddLog("得手！从 " + NameOf(m.From) + " 身上偷到了 " + ItemName(m.Item) + " x" + m.Count);
                AnnounceResult("从 " + NameOf(m.From) + " 身上偷走了 " + ItemName(m.Item) + "！");
            }
            else if (m.Op == "defend")
            {
                Stats.Caught++;
                SaveStats();
                if (m.Ok == 1)
                {
                    AddLog("被 " + NameOf(m.From) + " 当场抓住！空手而归");
                    AnnounceResult("行窃被 " + NameOf(m.From) + " 当场抓住，人赃并获！");
                }
                else
                {
                    AddLog(NameOf(m.From) + " 逃过一劫（你什么也没捞到）");
                }
            }
            else if (m.Op == "empty")
            {
                Stats.Empty++;
                SaveStats();
                AddLog("扑空~" + NameOf(m.From) + " 身上没有 " + ItemName(m.Item));
            }
            Menu = MenuState.Main;
        }

        private void WaitTimeout()
        {
            WaitDeadline = 0f;
            Stats.Empty++;
            SaveStats();
            AddLog("对方没有反应（离线/未装本模组）~白伸手了");
            Menu = MenuState.Main;
        }

        // ---------- 游戏逻辑：被偷（我是受害者） ----------
        private void VictimStart(StealMsg m)
        {
            if (VictimActive)
            {
                // 正在应付另一个贼：自动挡下（防御成功，物品保住）
                SendDefend(m.From, 1, m.Item);
                AddLog("已自动挡下 " + NameOf(m.From) + " 的行窃（正忙着应付另一个贼）");
                return;
            }
            VictimActive = true;
            VictimFrom = m.From;
            VictimItem = m.Item;
            VictimCount = m.Count;
            VictimDeadline = Time.time + Plugin.CfgDefend.Value;
            AddLog(NameOf(m.From) + " 正在偷你的 " + ItemName(m.Item) + "！");
        }

        // GUI 警报按钮触发
        internal void VictimCaught()
        {
            if (!VictimActive) return;
            SendDefend(VictimFrom, 1, VictimItem);
            Stats.Defend++;
            SaveStats();
            AddLog("你当场抓住了 " + NameOf(VictimFrom) + "！东西保住了");
            AnnounceResult("当场抓住了行窃的 " + NameOf(VictimFrom) + "！");
            VictimActive = false;
        }

        // 超时没点【抓住小偷】= 被偷走（本地扣物品，通知对方入账；没有则报扑空）
        private void VictimResolve()
        {
            VictimActive = false;
            int have = GetItemCount(VictimItem);
            if (have >= VictimCount)
            {
                AddItemCount(VictimItem, -VictimCount);
                SendConfirm(VictimFrom, VictimItem, VictimCount);
                Stats.Robbed++;
                Stats.RobbedLoot += VictimCount;
                SaveStats();
                AddLog("慢了一步！" + NameOf(VictimFrom) + " 偷走了你的 " + ItemName(VictimItem) + " x" + VictimCount);
            }
            else
            {
                SendReportEmpty(VictimFrom, VictimItem);
                AddLog("小偷扑了个空~（你没有 " + ItemName(VictimItem) + "）");
            }
        }

        // ---------- 协议发送 ----------
        private static void SendStealRequest(string target, string item, int count)
        {
            try
            {
                SfmExtMsg.SendToPlayer(target, new Dictionary<string, object>
                {
                    ["t"] = "ext_steal",
                    ["op"] = "request",
                    ["item"] = item,
                    ["count"] = count,
                    ["from"] = SfmExtBridge.GetLocalUid?.Invoke() ?? "",
                });
            }
            catch { }
        }

        private static void SendDefend(string target, int ok, string item)
        {
            try
            {
                SfmExtMsg.SendToPlayer(target, new Dictionary<string, object>
                {
                    ["t"] = "ext_steal",
                    ["op"] = "defend",
                    ["ok"] = ok,
                    ["item"] = item,
                });
            }
            catch { }
        }

        private static void SendConfirm(string target, string item, int count)
        {
            try
            {
                SfmExtMsg.SendToPlayer(target, new Dictionary<string, object>
                {
                    ["t"] = "ext_steal",
                    ["op"] = "confirm",
                    ["item"] = item,
                    ["count"] = count,
                });
            }
            catch { }
        }

        private static void SendReportEmpty(string target, string item)
        {
            try
            {
                SfmExtMsg.SendToPlayer(target, new Dictionary<string, object>
                {
                    ["t"] = "ext_steal",
                    ["op"] = "empty",
                    ["item"] = item,
                });
            }
            catch { }
        }

        // ---------- 物品操作（与 v2 引擎 AddItemCount/GetItemCount 同源：GameStateData.ItemDict） ----------
        private static GameStateData _gsd;

        private static GameStateData GetGsd()
        {
            try
            {
                if (_gsd == null) _gsd = GameState.GameStateData;
                return _gsd;
            }
            catch { return null; }
        }

        internal static int GetItemCount(string itemId)
        {
            try
            {
                var gsd = GetGsd();
                if (gsd == null) return 0;
                var dict = gsd.ItemDict;
                var type = Enum.Parse<ItemType>(itemId);
                return dict.ContainsKey(type) ? dict[type] : 0;
            }
            catch { return 0; }
        }

        internal static bool AddItemCount(string itemId, int delta)
        {
            try
            {
                var gsd = GetGsd();
                if (gsd == null) return false;
                var dict = gsd.ItemDict;
                var type = Enum.Parse<ItemType>(itemId);
                int cur = dict.ContainsKey(type) ? dict[type] : 0;
                dict[type] = cur + delta;
                return true;
            }
            catch { return false; }
        }

        internal static string ItemName(string itemId)
        {
            foreach (var (id, name) in ItemPool)
                if (id == itemId) return name;
            return itemId;
        }

        // ---------- 战绩存档（BepInEx/config/SFMOnlineSteal.stats.txt，key=value 行） ----------
        private static string StatsFile => Path.Combine(Paths.BepInExConfigPath, "SFMOnlineSteal.stats.txt");

        private void LoadStats()
        {
            try
            {
                if (!File.Exists(StatsFile)) return;
                foreach (var line in File.ReadAllLines(StatsFile))
                {
                    var kv = line.Split(new[] { '=' }, 2);
                    if (kv.Length != 2) continue;
                    if (!int.TryParse(kv[1], out var v)) continue;
                    switch (kv[0])
                    {
                        case "total": Stats.Total = v; break;
                        case "ok": Stats.Ok = v; break;
                        case "loot": Stats.Loot = v; break;
                        case "caught": Stats.Caught = v; break;
                        case "empty": Stats.Empty = v; break;
                        case "robbed": Stats.Robbed = v; break;
                        case "robbed_loot": Stats.RobbedLoot = v; break;
                        case "defend": Stats.Defend = v; break;
                    }
                }
            }
            catch { }
        }

        private void SaveStats()
        {
            try
            {
                File.WriteAllLines(StatsFile, new[]
                {
                    "total=" + Stats.Total,
                    "ok=" + Stats.Ok,
                    "loot=" + Stats.Loot,
                    "caught=" + Stats.Caught,
                    "empty=" + Stats.Empty,
                    "robbed=" + Stats.Robbed,
                    "robbed_loot=" + Stats.RobbedLoot,
                    "defend=" + Stats.Defend,
                });
            }
            catch { }
        }

        // ---------- 玩家 / 距离 / 昵称（带缓存，供 GUI 用） ----------
        internal bool IsConnected => !string.IsNullOrEmpty(SfmExtBridge.GetLocalUid?.Invoke());

        internal List<PlayerEntry> GetPlayers()
        {
            if (Time.time - _playersAt < 2f) return _players;   // 2 秒缓存
            _playersAt = Time.time;
            var list = new List<PlayerEntry>();
            try
            {
                string me = SfmExtBridge.GetLocalUid?.Invoke() ?? "";
                var ghosts = SfmExtBridge.GetGhostUids?.Invoke();
                if (ghosts != null)
                    foreach (var g in ghosts)
                    {
                        string uid = g?.ToString();
                        if (string.IsNullOrEmpty(uid) || uid == me) continue;
                        string name = NameOf(uid);
                        list.Add(new PlayerEntry { Uid = uid, Caption = string.IsNullOrEmpty(name) || name == uid ? uid : name });
                    }
            }
            catch { }
            _players = list;
            return list;
        }

        // 距离（米）；拿不到返回 -1。0.5 秒缓存防 GUI 每帧打 Ext。
        internal float GetDistance(string uid)
        {
            if (string.IsNullOrEmpty(uid) || uid == "me") return -1f;
            if (_distCache.TryGetValue(uid, out var d) && Time.time - _distAt[uid] < 0.5f)
                return d;
            d = -1f;
            try
            {
                var v = SfmExt.CallFunction("net.get_player_distance", new SfmExtParams().Set("uid", uid));
                if (v != null) d = (float)v.ToFloat();
            }
            catch { }
            _distCache[uid] = d;
            _distAt[uid] = Time.time;
            return d;
        }

        internal static string LocalUid()
        {
            string me = SfmExtBridge.GetLocalUid?.Invoke();
            return string.IsNullOrEmpty(me) ? "me" : me;
        }

        internal static string NameOf(string uid)
        {
            try
            {
                if (string.IsNullOrEmpty(uid) || uid == "me" || uid == "self" || uid == SfmExtBridge.GetLocalUid?.Invoke())
                {
                    string local = SfmExtBridge.GetLocalName?.Invoke();
                    return string.IsNullOrEmpty(local) ? "自己" : local;
                }
                if (_nameCache.TryGetValue(uid, out var cached))
                    return string.IsNullOrEmpty(cached) ? uid : cached;
                string name = RemoteName(uid);
                _nameCache[uid] = name ?? "";
                return string.IsNullOrEmpty(name) ? uid : name;
            }
            catch { return string.IsNullOrEmpty(uid) ? "自己" : uid; }
        }

        private static string RemoteName(string uid)
        {
            try
            {
                var v = SfmExt.CallFunction("net.get_player_name", new SfmExtParams().Set("uid", uid));
                return v != null ? v.ToString() : "";
            }
            catch { return ""; }
        }

        // ---------- 反馈（toast / 公告 / 日志） ----------
        internal static void Toast(string text, float seconds = 5f)
        {
            try { SfmExt.CallFunction("hud.toast", new SfmExtParams().Set("text", text).Set("seconds", seconds)); }
            catch { }
        }

        // 全房公告（gameplay.announce：房间广播 + 远端自动弹 toast）；离线跳过
        internal static void Announce(string text)
        {
            try
            {
                if (string.IsNullOrEmpty(SfmExtBridge.GetLocalUid?.Invoke())) return;
                SfmExt.CallFunction("gameplay.announce", new SfmExtParams().Set("text", NameOf("") + "：" + text));
            }
            catch { }
        }

        // 受 CfgAnnounce 控制的结果公告
        private static void AnnounceResult(string text)
        {
            if (Plugin.CfgAnnounce.Value) Announce(text);
        }

        internal void AddLog(string text)
        {
            lock (_lock)
            {
                while (_log.Count >= 30) _log.Dequeue();
                _log.Enqueue(Time.time.ToString("0") + "s " + text);
            }
        }

        internal string[] GetLogSnapshot()
        {
            lock (_lock) { return _log.ToArray(); }
        }
    }
}
