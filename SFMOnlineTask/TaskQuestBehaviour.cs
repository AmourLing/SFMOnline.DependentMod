// TaskQuestBehaviour.cs —— SFMOnlineTask 联机桥接插件 v1.3.0（供 v2 任务脚本调用，桥接 SFMOnline）
//
// 架构：
//   - 任务本体 = v2 任务项目：游戏根 CustomMissions2/SFMOnlineTask/（main.code + meta.json，
//     仓库内源文件在本项目 v2task/ 下，用 copy.bat 一键部署）。
//   - 本插件 = 联机桥接：Engine.RegisterFunction 注册 sfmtask_* 脚本函数，
//     内部走 SFMOnline.Ext（SfmExtBridge 玩家/uid、SfmExtMsg 点对点/房间消息、gameplay/hud Ext）。
//   - 派单协议（点对点 ext_sfmtask 消息）：request → response(同意/拒绝) → progress(进度) → report(结果)。
//     注意：v1.3.0 起通道名从 ext_exampletask 改为 ext_sfmtask，联机双方需运行同版本模组。
//     自派（target==自己）不联网：直接进本地队列，走同样的同意/拒绝/回报流程。
//     HandleMsg 丢弃网络层来源是自己的消息（防回环）。
//
// v1.3.0 变更：
//   - 脚本函数统一更名 exampletask_* → sfmtask_*（与模组名一致）。
//   - 内部队列从 "from|type|text" 管道字符串改为结构化 TaskMsg（修复 text 含 '|' 时解析错位）。
//   - 所有队列加锁（SfmExtMsg 回调可能来自 TCP 后台线程）+ 容量上限 64（防脚本未取时无限堆积）。
//   - uid→昵称缓存（RemoteName 走 OnlineCore 查询较重，昵称会话内不变）。
//   - 新增 sfmtask_progress/progress_recv（任务进度回报）与 sfmtask_nudge（催促，直接 toast）。
//   - 公告改走 SFMOnline 官方 gameplay.announce（房间广播 + 发送者本地 toast）。
//
// 已注册脚本函数（仅联机桥接；游戏效果一律用 v2 引擎原生函数，见 main.code）：
//   sfmtask_players()  -> List        {captions,ids}——按钮文字与 uid。captions 优先房间昵称
//                                     （自己固定"自己"，查不到回退 uid）；离线至少返回"自己"
//   sfmtask_name(uid)  -> String      uid→昵称（带缓存；自己/查不到有兜底）
//   sfmtask_connected() -> Number     1=已联机（拿到 PeerId），0=未联机
//   sfmtask_announce(text) -> null    全房公告（gameplay.announce：房间广播 + 本地 toast）；离线跳过
//   sfmtask_send_request(target, type, text) -> null  发派单；target==自己时本地回环
//   sfmtask_send_response(target, type, ok) -> null   回复 1=同意 0=拒绝；自己同样回环
//   sfmtask_pending()  -> List/null   待处理请求 {from,type,text}，无则 null
//   sfmtask_result()   -> List/null   收到的回复/上报 {type,ok,from}，无则 null
//   sfmtask_report(target, type, ok) -> null   执行方上报结果；自己同样回环
//   sfmtask_progress(target, type, pct) -> null  执行方回报进度(0-100)；自己回环
//   sfmtask_progress_recv() -> List/null  收到的进度 {from,type,pct}，无则 null
//   sfmtask_nudge(target) -> null     催促：对方直接弹 hud.toast（无队列）
//
// 注意：奖励/惩罚不要走本插件（SfmExtScore.Add 只写 SFMOnline 内存积分表，游戏内无效）；
// RP 用 v2 原生 AddCurrentEarnRP，惩罚用 v2 原生道具/服装/手铐函数（MC v0.2 同款）。

using System;
using System.Collections.Generic;
using UnityEngine;
using SFMOnline.Ext;
using SFM_custom_mission_v2.Script;

namespace SFMOnlineTask
{
    public class TaskQuestBehaviour : MonoBehaviour
    {
        // 结构化桥接消息（progress 的 Type/Pct 有值，其余 Pct=-1）
        private sealed class TaskMsg
        {
            public string From = "";
            public string Type = "";
            public string Text = "";
            public int Pct = -1;
        }

        // 队列上限：脚本长时间不取（任务禁用/未进地图）时丢弃最旧的，防止无限堆积
        private const int QueueCap = 64;

        // SfmExtMsg 回调可能来自 TCP 后台线程，队列统一加锁
        private readonly object _lock = new object();
        private readonly Queue<TaskMsg> _pending = new Queue<TaskMsg>();
        private readonly Queue<TaskMsg> _results = new Queue<TaskMsg>();
        private readonly Queue<TaskMsg> _progress = new Queue<TaskMsg>();

        // uid→昵称缓存（空串=查询失败，负缓存避免反复打 OnlineCore）
        private static readonly Dictionary<string, string> _nameCache = new Dictionary<string, string>();

        private void Start()
        {
            try
            {
                // 注册脚本可调用函数（重复注册会告警，用 HasFunction 防重）
                Register("sfmtask_players", FnPlayers);
                Register("sfmtask_name", FnName);
                Register("sfmtask_connected", FnConnected);
                Register("sfmtask_announce", FnAnnounce);
                Register("sfmtask_send_request", FnSendRequest);
                Register("sfmtask_send_response", FnSendResponse);
                Register("sfmtask_pending", FnPending);
                Register("sfmtask_result", FnResult);
                Register("sfmtask_report", FnReport);
                Register("sfmtask_progress", FnProgress);
                Register("sfmtask_progress_recv", FnProgressRecv);
                Register("sfmtask_nudge", FnNudge);

                // 监听自定义消息通道
                SfmExtMsg.On("ext_sfmtask", (msg, from) => HandleMsg(msg, from));

                Debug.Log("[SFMOnlineTask] v1.3.0 联机桥接函数已注册 (sfmtask_*)");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[SFMOnlineTask] 注册 v2 桥接函数失败: " + e.Message);
            }
        }

        private static void Register(string name, Func<ProgramVariables, ProgramThreadBase, ProgramValue> fn)
        {
            if (!Engine.HasFunction(name)) Engine.RegisterFunction(name, fn);
        }

        // ---------- 联机消息入口 ----------
        private void HandleMsg(Dictionary<string, object> msg, string from)
        {
            try
            {
                string op = msg.TryGetValue("op", out var o) ? o.ToString() : "";
                string fromUid = from;
                if (string.IsNullOrEmpty(fromUid) && msg.TryGetValue("from", out var f)) fromUid = f?.ToString();
                // 无来源或来源是自己（自己发出的消息被回环）→ 一律忽略
                string me = SfmExtBridge.GetLocalUid?.Invoke() ?? "";
                if (string.IsNullOrEmpty(fromUid) || fromUid == me) return;

                string type = msg.TryGetValue("type", out var ty) ? ty.ToString() : "";
                string text = msg.TryGetValue("text", out var tx) ? tx.ToString() : "";
                string ok = msg.TryGetValue("ok", out var k) ? k.ToString() : "0";

                switch (op)
                {
                    case "request":
                        // 别人发来的派单（自动弹本地 toast 提醒）
                        Enqueue(_pending, new TaskMsg { From = fromUid, Type = type, Text = text });
                        Toast("收到派单：" + NameOf(fromUid));
                        break;
                    case "response":
                    case "report":
                        // 对我派单的回应 / 执行完成上报
                        Enqueue(_results, new TaskMsg { From = fromUid, Type = type, Text = ok });
                        break;
                    case "progress":
                        // 执行方进度回报
                        int pct = -1;
                        try { if (msg.TryGetValue("pct", out var pc)) pct = (int)Convert.ToDouble(pc); } catch { }
                        Enqueue(_progress, new TaskMsg { From = fromUid, Type = type, Pct = pct });
                        break;
                    case "nudge":
                        // 催促：直接 toast，不进队列
                        Toast(NameOf(fromUid) + " 在催你完成任务！");
                        break;
                }
            }
            catch { }
        }

        // ---------- 队列工具（线程安全 + 容量上限） ----------
        private void Enqueue(Queue<TaskMsg> q, TaskMsg m)
        {
            lock (_lock)
            {
                while (q.Count >= QueueCap) q.Dequeue();
                q.Enqueue(m);
            }
        }

        private static ProgramValue MsgToList(TaskMsg m, bool withText, bool withPct)
        {
            var list = new ProgramValue(ProgramValue.Type.List)
            {
                ["from"] = new ProgramValue(m.From),
                ["type"] = new ProgramValue(m.Type),
            };
            if (withText) list["text"] = new ProgramValue(m.Text);
            if (withPct) list["pct"] = new ProgramValue((double)m.Pct);
            return list;
        }

        // ---------- 脚本函数：玩家 / 昵称 / 状态 ----------
        // 房间玩家列表（含自己）：{captions, ids}。captions 优先房间昵称（自己固定"自己"，
        // 查不到回退 uid），ids 为 uid。离线时 uid 兜底 "me"，保证至少有"自己"一项
        // （空串按钮会渲染成看不见的空白）。
        private static ProgramValue FnPlayers(ProgramVariables p, ProgramThreadBase t)
        {
            var captions = new ProgramValueList();
            var ids = new ProgramValueList();
            try
            {
                int i = 0;
                string me = LocalUid();
                captions[i] = new ProgramValue("自己");
                ids[i] = new ProgramValue(me);
                i++;
                var ghosts = SfmExtBridge.GetGhostUids?.Invoke();
                if (ghosts != null)
                {
                    foreach (var g in ghosts)
                    {
                        string uid = g?.ToString();
                        if (string.IsNullOrEmpty(uid) || uid == me) continue;
                        string name = NameOf(uid);
                        captions[i] = new ProgramValue(string.IsNullOrEmpty(name) || name == uid ? uid : name);
                        ids[i] = new ProgramValue(uid);
                        i++;
                    }
                }
                Debug.Log("[SFMOnlineTask] players: " + i + " 人（含自己）");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[SFMOnlineTask] players 获取失败: " + e.Message);
            }
            return new ProgramValue(ProgramValue.Type.List)
            {
                ["captions"] = new ProgramValue(captions),
                ["ids"] = new ProgramValue(ids),
            };
        }

        // uid -> 昵称（带缓存；自己/空=本地昵称兜底"自己"；别人查不到回退 uid）
        private static ProgramValue FnName(ProgramVariables p, ProgramThreadBase t)
        {
            string uid = "";
            try { uid = p.GetVariable("_args")[0].ToString(); } catch { }
            return new ProgramValue(NameOf(uid));
        }

        // 是否已联机（拿到 PeerId）
        private static ProgramValue FnConnected(ProgramVariables p, ProgramThreadBase t)
        {
            return new ProgramValue(string.IsNullOrEmpty(SfmExtBridge.GetLocalUid?.Invoke()) ? 0 : 1);
        }

        // ---------- 脚本函数：公告 ----------
        // 全房公告：走 SFMOnline 自带 gameplay.announce（SendToRoom ext_announce + 本地 toast，
        // 远端收到自动弹 6 秒 toast）；离线时 SendToRoom 无效果，跳过避免无意义本地弹窗
        private static ProgramValue FnAnnounce(ProgramVariables p, ProgramThreadBase t)
        {
            try
            {
                string text = "";
                try { text = p.GetVariable("_args")[0].ToString(); } catch { }
                if (string.IsNullOrEmpty(text)) return ProgramValue.Null;
                if (string.IsNullOrEmpty(SfmExtBridge.GetLocalUid?.Invoke()))
                {
                    Debug.Log("[SFMOnlineTask] 未联机，跳过公告: " + text);
                    return ProgramValue.Null;
                }
                SfmExt.CallFunction("gameplay.announce", new SfmExtParams().Set("text", NameOf("") + "：" + text));
            }
            catch (Exception e) { Debug.LogWarning("[SFMOnlineTask] announce 失败: " + e.Message); }
            return ProgramValue.Null;
        }

        // ---------- 脚本函数：派单协议 ----------
        // 发派单请求；target 是自己时不联网，直接进本地待处理队列（同样走同意/拒绝流程）
        private ProgramValue FnSendRequest(ProgramVariables p, ProgramThreadBase t)
        {
            try
            {
                string target = Arg(p, 0);
                string type = Arg(p, 1);
                string text = Arg(p, 2);
                string me = LocalUid();
                if (string.IsNullOrEmpty(target)) return ProgramValue.Null;
                if (target == me || target == "me")
                {
                    Debug.Log("[SFMOnlineTask] 派单→自己（本地回环）: " + type);
                    Enqueue(_pending, new TaskMsg { From = me, Type = type, Text = text });
                    return ProgramValue.Null;
                }
                Debug.Log("[SFMOnlineTask] 派单→" + target + ": " + type);
                SfmExtMsg.SendToPlayer(target, new Dictionary<string, object>
                {
                    ["t"] = "ext_sfmtask",
                    ["op"] = "request",
                    ["type"] = type,
                    ["text"] = text,
                    ["target"] = target,
                    ["from"] = me,
                });
            }
            catch { }
            return ProgramValue.Null;
        }

        // 回复同意/拒绝（给发起者；target 是自己时本地回环）
        private ProgramValue FnSendResponse(ProgramVariables p, ProgramThreadBase t)
        {
            try
            {
                string target = Arg(p, 0);
                string type = Arg(p, 1);
                string ok = Arg(p, 2);
                string me = LocalUid();
                if (target == me || target == "me")
                {
                    Debug.Log("[SFMOnlineTask] 回复→自己（本地回环）: " + type + " ok=" + ok);
                    Enqueue(_results, new TaskMsg { From = "me", Type = type, Text = ok });
                    return ProgramValue.Null;
                }
                Debug.Log("[SFMOnlineTask] 回复→" + target + " ok=" + ok);
                SfmExtMsg.SendToPlayer(target, new Dictionary<string, object>
                {
                    ["t"] = "ext_sfmtask",
                    ["op"] = "response",
                    ["type"] = type,
                    ["ok"] = ok,
                    ["target"] = target,
                });
            }
            catch { }
            return ProgramValue.Null;
        }

        // 待处理请求：{from,type,text}，无则 null
        private ProgramValue FnPending(ProgramVariables p, ProgramThreadBase t)
        {
            var m = Dequeue(_pending);
            return m != null ? MsgToList(m, withText: true, withPct: false) : ProgramValue.Null;
        }

        // 收到的结果：{type,ok,from}，无则 null（ok 放在 Text 字段）
        private ProgramValue FnResult(ProgramVariables p, ProgramThreadBase t)
        {
            var m = Dequeue(_results);
            return m != null ? MsgToList(m, withText: true, withPct: false) : ProgramValue.Null;
        }

        // 被派者上报结果：完成(1)/失败(0)；target 是自己时本地回环（自派任务的回报）
        private ProgramValue FnReport(ProgramVariables p, ProgramThreadBase t)
        {
            try
            {
                string target = Arg(p, 0);
                string type = Arg(p, 1);
                string ok = Arg(p, 2);
                string me = LocalUid();
                if (target == me || target == "me")
                {
                    Debug.Log("[SFMOnlineTask] 回报→自己（本地回环）: " + type + " ok=" + ok);
                    Enqueue(_results, new TaskMsg { From = "me", Type = type, Text = ok });
                    return ProgramValue.Null;
                }
                Debug.Log("[SFMOnlineTask] 回报→" + target + " ok=" + ok);
                SfmExtMsg.SendToPlayer(target, new Dictionary<string, object>
                {
                    ["t"] = "ext_sfmtask",
                    ["op"] = "report",
                    ["type"] = type,
                    ["ok"] = ok,
                    ["target"] = target,
                });
            }
            catch { }
            return ProgramValue.Null;
        }

        // ---------- 脚本函数：进度 / 催促 ----------
        // 执行方回报进度(0-100)；target 是自己时本地回环（自派任务自己看，无意义但无害）
        private ProgramValue FnProgress(ProgramVariables p, ProgramThreadBase t)
        {
            try
            {
                string target = Arg(p, 0);
                string type = Arg(p, 1);
                int pct = 0;
                try { pct = (int)p.GetVariable("_args")[2].ToFloat(); } catch { }
                string me = LocalUid();
                if (target == me || target == "me") return ProgramValue.Null;
                SfmExtMsg.SendToPlayer(target, new Dictionary<string, object>
                {
                    ["t"] = "ext_sfmtask",
                    ["op"] = "progress",
                    ["type"] = type,
                    ["pct"] = pct,
                    ["target"] = target,
                });
            }
            catch { }
            return ProgramValue.Null;
        }

        // 收到的进度：{from,type,pct}，无则 null
        private ProgramValue FnProgressRecv(ProgramVariables p, ProgramThreadBase t)
        {
            var m = Dequeue(_progress);
            return m != null ? MsgToList(m, withText: false, withPct: true) : ProgramValue.Null;
        }

        // 催促：对方直接弹 hud.toast（fire-and-forget）
        private ProgramValue FnNudge(ProgramVariables p, ProgramThreadBase t)
        {
            try
            {
                string target = Arg(p, 0);
                string me = LocalUid();
                if (string.IsNullOrEmpty(target) || target == me || target == "me") return ProgramValue.Null;
                SfmExtMsg.SendToPlayer(target, new Dictionary<string, object>
                {
                    ["t"] = "ext_sfmtask",
                    ["op"] = "nudge",
                    ["target"] = target,
                });
                Debug.Log("[SFMOnlineTask] 催促→" + target);
            }
            catch { }
            return ProgramValue.Null;
        }

        // ---------- 工具 ----------
        private static string Arg(ProgramVariables p, int i)
        {
            try { return p.GetVariable("_args")[i].ToString() ?? ""; }
            catch { return ""; }
        }

        private TaskMsg Dequeue(Queue<TaskMsg> q)
        {
            lock (_lock) { return q.Count > 0 ? q.Dequeue() : null; }
        }

        private static string LocalUid()
        {
            string me = SfmExtBridge.GetLocalUid?.Invoke();
            return string.IsNullOrEmpty(me) ? "me" : me;
        }

        private static string NameOf(string uid)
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

        private static void Toast(string text, float seconds = 5f)
        {
            try { SfmExt.CallFunction("hud.toast", new SfmExtParams().Set("text", text).Set("seconds", seconds)); }
            catch { }
        }
    }
}
