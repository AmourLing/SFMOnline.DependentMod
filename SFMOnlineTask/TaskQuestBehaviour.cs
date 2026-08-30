// TaskQuestBehaviour.cs —— SFMOnlineTask 联机桥接插件（供 v2 任务脚本调用，桥接 SFMOnline）
//
// 架构（用户确认方案）：
//   - 任务本体 = v2 任务项目：游戏根 CustomMissions2/SFMOnlineTask/（main.code + meta.json，
//     仓库内源文件在本项目 v2task/ 下，用 copy.bat 一键部署）。
//     任务 UI 全用 v2 的 GUI（Messenger 派单/接取 / 面板）。
//   - 本插件 = 联机桥接：Engine.RegisterFunction 注册 v2 脚本可调用函数，
//     内部走 SFMOnline.Ext（SfmExtBridge 玩家列表/uid、SfmExtMsg 点对点消息）。
//   - 派单对象任意（含自己），接取任何来源（含自己派给自己的）；
//     派单都需"被派方"同意，执行方完成/失败回报发起者。奖励/惩罚都在执行方本地
//     用 v2 原生函数生效（真实 RP / 真实道具惩罚）。
//
// 依赖：SFMOnline.dll(v1.0.8+) + v2 插件。目标框架 net6.0。
//
// 已注册脚本函数（仅联机桥接；游戏效果一律用 v2 引擎原生函数，见 main.code）：
//   exampletask_players()  -> List           {captions,ids}——按钮文字与 uid。captions 优先用
//                                            房间昵称（自己固定"自己"），取不到回退 uid；
//                                            离线也至少返回"自己"（uid 兜底 "me"），可自派
//   exampletask_name(uid)  -> String         uid→昵称（自己/空=本地昵称，兜底"自己"；查不到回退 uid）
//   exampletask_connected() -> Number        1=已联机（拿到 PeerId），0=未联机
//   exampletask_announce(text) -> null       全房公告（t=ext_announce，远端自动弹 6 秒 toast，
//                                            自动带发送者昵称前缀）；离线跳过
//   exampletask_send_request(target, type, text) -> null  发派单；target==自己时本地回环
//   exampletask_send_response(target, type, ok) -> null   回复 1=同意 0=拒绝；自己同样回环
//   exampletask_pending()  -> List/null      待处理请求 {from,type,text}，无则 null
//   exampletask_result()   -> List/null      收到的回复/上报 {type,ok,from}，无则 null
//   exampletask_report(target, type, ok)     -> null       执行方上报结果；自己同样回环
// 另外：收到联机派单时自动弹本地 hud.toast 提醒（比 Messenger 红点醒目）。
//
// 实现说明：采用"轮询"方案——C# 收到联机消息存入队列，v2 脚本每帧调用
// exampletask_pending()/exampletask_result() 取走（空时返回 null，
// 脚本用 != null 判断，与 chat.Clicked() 的惯例一致），避免依赖 v2 事件机制。
// 派单对象任意（含自己）：发给自己不联网，直接进本地待处理队列，走同样的
// 同意/拒绝 → 执行 → 回报 流程；HandleMsg 丢弃网络层来源是自己的消息，防回环。
//
// 注意：奖励/惩罚不要走本插件（此前 SfmExtScore.Add("RP",...) 只写 SFMOnline 内存积分表，
// 游戏内无效）；RP 用 v2 原生 AddCurrentEarnRP，惩罚用 v2 原生道具/服装/手铐函数（MC v0.2 同款）。

using System;
using System.Collections.Generic;
using UnityEngine;
using SFMOnline.Ext;
using SFM_custom_mission_v2.Script;

namespace SFMOnlineTask
{
    public class TaskQuestBehaviour : MonoBehaviour
    {
        // 收到的待处理派单请求队列（"fromUid|type|text"）
        private readonly Queue<string> _pending = new Queue<string>();

        // 收到的结果队列（"type|ok|fromUid"）
        private readonly Queue<string> _results = new Queue<string>();

        void Start()
        {
            try
            {
                // 注册脚本可调用函数（重复注册会告警，用 HasFunction 防重）
                if (!Engine.HasFunction("exampletask_players")) Engine.RegisterFunction("exampletask_players", FnPlayers);
                if (!Engine.HasFunction("exampletask_name")) Engine.RegisterFunction("exampletask_name", FnName);
                if (!Engine.HasFunction("exampletask_connected")) Engine.RegisterFunction("exampletask_connected", FnConnected);
                if (!Engine.HasFunction("exampletask_announce")) Engine.RegisterFunction("exampletask_announce", FnAnnounce);
                if (!Engine.HasFunction("exampletask_send_request")) Engine.RegisterFunction("exampletask_send_request", FnSendRequest);
                if (!Engine.HasFunction("exampletask_send_response")) Engine.RegisterFunction("exampletask_send_response", FnSendResponse);
                if (!Engine.HasFunction("exampletask_pending")) Engine.RegisterFunction("exampletask_pending", FnPending);
                if (!Engine.HasFunction("exampletask_result")) Engine.RegisterFunction("exampletask_result", FnResult);
                if (!Engine.HasFunction("exampletask_report")) Engine.RegisterFunction("exampletask_report", FnReport);

                // 监听自定义消息通道（HandleExtMessage 末尾 Dispatch 任意 t）
                SfmExtMsg.On("ext_exampletask", (msg, from) => HandleMsg(msg, from));

                Debug.Log("ExampleTask: v2 联机桥接函数已注册 (含派单)");
            }
            catch (Exception e)
            {
                Debug.LogWarning("ExampleTask: 注册 v2 桥接函数失败: " + e.Message);
            }
        }

        // ---------- 消息处理 ----------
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
                Debug.Log("[SFMOnlineTask] 收到联机消息 op=" + op + " from=" + fromUid);

                if (op == "request")
                {
                    // 别人发来的派单：fromUid | type | text（自动弹本地 toast 提醒）
                    string type = msg.TryGetValue("type", out var ty) ? ty.ToString() : "";
                    string text = msg.TryGetValue("text", out var tx) ? tx.ToString() : "";
                    _pending.Enqueue(fromUid + "|" + type + "|" + text);
                    Toast("收到派单：" + NameOf(fromUid));
                }
                else if (op == "response")
                {
                    // 别人对我派单的回应：type | ok | fromUid
                    string type = msg.TryGetValue("type", out var ty) ? ty.ToString() : "";
                    string ok = msg.TryGetValue("ok", out var k) ? k.ToString() : "0";
                    _results.Enqueue(type + "|" + ok + "|" + fromUid);
                }
                else if (op == "report")
                {
                    // 别人执行我派的任务后上报：type | ok | fromUid
                    string type = msg.TryGetValue("type", out var ty) ? ty.ToString() : "";
                    string ok = msg.TryGetValue("ok", out var k) ? k.ToString() : "0";
                    _results.Enqueue(type + "|" + ok + "|" + fromUid);
                }
            }
            catch { }
        }

        // ---------- 脚本函数 ----------
        // 房间玩家列表（含自己）：{captions, ids}——captions 是按钮文字（优先房间昵称，
        // 自己固定"自己"，取不到昵称回退 uid），ids 是对应 uid。离线时 uid 兜底 "me"，
        // 保证菜单永远至少有"自己"一项（空串按钮会渲染成看不见的空白）。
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
                        string name = RemoteName(uid);
                        captions[i] = new ProgramValue(string.IsNullOrEmpty(name) ? uid : name);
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

        // uid -> 昵称（自己/空=本地昵称兜底"自己"；别人查不到回退 uid）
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

        // 全房公告：t=ext_announce 由 SFMOnline 在远端自动弹 6 秒 toast（自动带发送者昵称前缀）；离线跳过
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
                SfmExtMsg.SendToRoom(new Dictionary<string, object>
                {
                    ["t"] = "ext_announce",
                    ["text"] = NameOf("") + "：" + text,
                });
            }
            catch (Exception e) { Debug.LogWarning("[SFMOnlineTask] announce 失败: " + e.Message); }
            return ProgramValue.Null;
        }

        // ---------- 工具 ----------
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
                string name = RemoteName(uid);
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

        // 发派单请求；target 是自己时不联网，直接进本地待处理队列（同样走同意/拒绝流程）
        private ProgramValue FnSendRequest(ProgramVariables p, ProgramThreadBase t)
        {
            try
            {
                string target = p.GetVariable("_args")[0].ToString();
                string type = p.GetVariable("_args")[1].ToString();
                string text = p.GetVariable("_args")[2].ToString();
                string me = SfmExtBridge.GetLocalUid?.Invoke() ?? "me";
                if (string.IsNullOrEmpty(me)) me = "me";
                if (string.IsNullOrEmpty(target)) return ProgramValue.Null;
                if (target == me || target == "me")
                {
                    Debug.Log("[SFMOnlineTask] 派单→自己（本地回环）: " + type);
                    _pending.Enqueue(me + "|" + type + "|" + text);
                    return ProgramValue.Null;
                }
                Debug.Log("[SFMOnlineTask] 派单→" + target + ": " + type);
                SfmExtMsg.SendToPlayer(target, new Dictionary<string, object>
                {
                    ["t"] = "ext_exampletask",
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
                string target = p.GetVariable("_args")[0].ToString();
                string type = p.GetVariable("_args")[1].ToString();
                string ok = p.GetVariable("_args")[2].ToString();
                string me = SfmExtBridge.GetLocalUid?.Invoke() ?? "me";
                if (string.IsNullOrEmpty(me)) me = "me";
                if (target == me || target == "me")
                {
                    Debug.Log("[SFMOnlineTask] 回复→自己（本地回环）: " + type + " ok=" + ok);
                    _results.Enqueue(type + "|" + ok + "|me");
                    return ProgramValue.Null;
                }
                Debug.Log("[SFMOnlineTask] 回复→" + target + " ok=" + ok);
                SfmExtMsg.SendToPlayer(target, new Dictionary<string, object>
                {
                    ["t"] = "ext_exampletask",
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
            try
            {
                if (_pending.Count > 0)
                {
                    string[] parts = _pending.Dequeue().Split('|');
                    return new ProgramValue(ProgramValue.Type.List)
                    {
                        ["from"] = new ProgramValue(parts.Length > 0 ? parts[0] : ""),
                        ["type"] = new ProgramValue(parts.Length > 1 ? parts[1] : ""),
                        ["text"] = new ProgramValue(parts.Length > 2 ? parts[2] : ""),
                    };
                }
            }
            catch { }
            return ProgramValue.Null;
        }

        // 收到的结果：{type,ok,from}，无则 null
        private ProgramValue FnResult(ProgramVariables p, ProgramThreadBase t)
        {
            try
            {
                if (_results.Count > 0)
                {
                    string[] parts = _results.Dequeue().Split('|');
                    return new ProgramValue(ProgramValue.Type.List)
                    {
                        ["type"] = new ProgramValue(parts.Length > 0 ? parts[0] : ""),
                        ["ok"] = new ProgramValue(parts.Length > 1 ? parts[1] : "0"),
                        ["from"] = new ProgramValue(parts.Length > 2 ? parts[2] : ""),
                    };
                }
            }
            catch { }
            return ProgramValue.Null;
        }

        // 被派者上报结果：完成(1)/失败(0)；target 是自己时本地回环（自派任务的回报）
        private ProgramValue FnReport(ProgramVariables p, ProgramThreadBase t)
        {
            try
            {
                string target = p.GetVariable("_args")[0].ToString();
                string type = p.GetVariable("_args")[1].ToString();
                string ok = p.GetVariable("_args")[2].ToString();
                string me = SfmExtBridge.GetLocalUid?.Invoke() ?? "me";
                if (string.IsNullOrEmpty(me)) me = "me";
                if (target == me || target == "me")
                {
                    Debug.Log("[SFMOnlineTask] 回报→自己（本地回环）: " + type + " ok=" + ok);
                    _results.Enqueue(type + "|" + ok + "|me");
                    return ProgramValue.Null;
                }
                Debug.Log("[SFMOnlineTask] 回报→" + target + " ok=" + ok);
                SfmExtMsg.SendToPlayer(target, new Dictionary<string, object>
                {
                    ["t"] = "ext_exampletask",
                    ["op"] = "report",
                    ["type"] = type,
                    ["ok"] = ok,
                    ["target"] = target,
                });
            }
            catch { }
            return ProgramValue.Null;
        }
    }
}