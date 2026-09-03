// StealGui.cs —— SFMOnlineSteal IMGUI 界面（partial StealBehaviour）
//
// 固定布局（GUI.Box/Label/Button，同 SFMOnline 的画法，避开 GUILayout.Window 的
// interop delegate 问题）；中文字体 = Font.CreateDynamicFontFromOSFont（SFMOnline 同款）。
// 布局：
//   - F8 开关主窗口（左上，可看玩法提示/选目标/选物品/战绩 + 滚动日志）
//   - 被偷警报：顶部居中覆盖层，无论窗口是否打开都显示（红色底 + 倒计时 + 大按钮
//     【抓住小偷】），防御窗口只有几秒，不能要求玩家先开窗

using UnityEngine;
using Il2CppInterop.Runtime.InteropTypes.Arrays;

namespace SFMOnlineSteal
{
    public partial class StealBehaviour
    {
        private Rect _winRect = new Rect(30f, 150f, 430f, 420f);
        private Font _font;
        private bool _skinApplied;
        private int _guardFrame = -1;   // 防同帧多按钮

        private static Texture2D _whiteTex;
        private static Texture2D _redTex;

        private static Texture2D WhiteTex()
        {
            if (_whiteTex == null)
            {
                _whiteTex = new Texture2D(1, 1);
                _whiteTex.SetPixel(0, 0, Color.white);
                _whiteTex.Apply();
            }
            return _whiteTex;
        }

        private static Texture2D RedTex()
        {
            if (_redTex == null)
            {
                _redTex = new Texture2D(1, 1);
                _redTex.SetPixel(0, 0, new Color(0.75f, 0.12f, 0.12f, 0.92f));
                _redTex.Apply();
            }
            return _redTex;
        }

        private void OnGUI()
        {
            EnsureSkin();
            if (ShowWindow)
                DrawMainWindow();
            if (VictimActive)
                DrawVictimAlert();
        }

        // ---------- 中文字体（系统字体，一次初始化） ----------
        private void EnsureSkin()
        {
            if (_skinApplied) return;
            _skinApplied = true;
            try
            {
                var names = new Il2CppStringArray(new[]
                {
                    "Microsoft YaHei UI", "Microsoft YaHei", "SimHei", "DengXian",
                    "Noto Sans CJK SC", "Arial Unicode MS", "Arial"
                });
                _font = Font.CreateDynamicFontFromOSFont(names, 16);
            }
            catch { }
            if (_font == null) { try { _font = Font.CreateDynamicFontFromOSFont("Arial", 16); } catch { } }
            try
            {
                if (_font != null && GUI.skin != null)
                {
                    GUI.skin.font = _font;
                    GUI.skin.label.fontSize = 15;
                    GUI.skin.button.fontSize = 15;
                }
            }
            catch { }
        }

        // ---------- 主窗口 ----------
        private void DrawMainWindow()
        {
            var r = _winRect;
            GUI.Box(r, "");
            float x = r.x + 12f;
            float y = r.y + 10f;
            float w = r.width - 24f;

            // 标题行
            string conn = IsConnected ? "联机中" : "未联机";
            GUI.Label(new Rect(x, y, w, 22f), "怪盗行会（" + conn + "）· F8 开关");
            y += 26f;

            // 内容区
            switch (Menu)
            {
                case MenuState.Main: y = DrawMain(x, y, w); break;
                case MenuState.Target: y = DrawTarget(x, y, w); break;
                case MenuState.Item: y = DrawItem(x, y, w); break;
                case MenuState.Wait: y = DrawWait(x, y, w); break;
                case MenuState.Stats: y = DrawStats(x, y, w); break;
            }

            // 日志区（固定在窗口底部）
            float logH = 132f;
            float logY = r.y + r.height - logH - 10f;
            GUI.Box(new Rect(x, logY, w, logH), "日志");
            var lines = GetLogSnapshot();
            int show = Mathf.Min(7, lines.Length);
            float ly = logY + 24f;
            for (int i = lines.Length - show; i < lines.Length; i++)
            {
                string t = lines[i];
                if (t.Length > 40) t = t.Substring(0, 40) + "...";
                GUI.Label(new Rect(x + 8f, ly, w - 16f, 17f), t);
                ly += 17f;
            }
        }

        private bool ClickGuard()
        {
            return _guardFrame != Time.frameCount;
        }

        private void MarkClick()
        {
            _guardFrame = Time.frameCount;
        }

        // 主菜单
        private float DrawMain(float x, float y, float w)
        {
            bool busy = WaitDeadline > 0f || VictimActive;
            string hint = VictimActive
                ? "有贼正在偷你！先点警报里的【抓住小偷】"
                : (WaitDeadline > 0f ? "行窃等待中..." : (IsConnected
                    ? "靠近其他玩家（" + Plugin.CfgRange.Value.ToString("0") + " 米内）即可伸手"
                    : "联机后靠近其他玩家行窃"));
            GUI.Label(new Rect(x, y, w, 20f), hint);
            y += 26f;

            GUI.enabled = !busy;
            if (GUI.Button(new Rect(x, y, w * 0.5f - 6f, 34f), "行窃") && ClickGuard())
            {
                MarkClick();
                Menu = MenuState.Target;
            }
            if (GUI.Button(new Rect(x + w * 0.5f + 6f, y, w * 0.5f - 6f, 34f), "战绩") && ClickGuard())
            {
                MarkClick();
                Menu = MenuState.Stats;
            }
            GUI.enabled = true;
            y += 46f;
            return y;
        }

        // 目标选择
        private float DrawTarget(float x, float y, float w)
        {
            GUI.Label(new Rect(x, y, w, 20f), "对谁下手？（需靠近到 " + Plugin.CfgRange.Value.ToString("0") + " 米内）");
            y += 26f;

            var players = GetPlayers();
            if (players.Count == 0)
            {
                GUI.Label(new Rect(x, y, w, 20f), "房间里没有其他玩家~先拉个受害者进房");
                y += 26f;
            }
            else
            {
                foreach (var p in players)
                {
                    float d = GetDistance(p.Uid);
                    string dist = d < 0f ? "距离?" : (d.ToString("0") + "米" + (d <= Plugin.CfgRange.Value ? " ✔" : " ✘"));
                    string btn = p.Caption + "（" + dist + "）";
                    if (GUI.Button(new Rect(x, y, w, 28f), btn) && ClickGuard())
                    {
                        MarkClick();
                        Target = p.Uid;
                        Menu = MenuState.Item;
                    }
                    y += 32f;
                }
            }
            if (GUI.Button(new Rect(x, y, 100f, 26f), "返回") && ClickGuard())
            {
                MarkClick();
                Menu = MenuState.Main;
            }
            y += 32f;
            return y;
        }

        // 物品选择（3 列 + 随机）
        private float DrawItem(float x, float y, float w)
        {
            GUI.Label(new Rect(x, y, w, 20f), "偷 " + NameOf(Target) + " 的什么？");
            y += 26f;

            float bw = (w - 12f) / 3f;
            int row = 0, col = 0;
            bool busy = WaitDeadline > 0f || VictimActive;
            GUI.enabled = !busy;
            foreach (var (id, name) in ItemPool)
            {
                float bx = x + col * (bw + 6f);
                if (GUI.Button(new Rect(bx, y, bw, 28f), name) && ClickGuard())
                {
                    MarkClick();
                    TrySteal(id);
                }
                col++;
                if (col >= 3) { col = 0; row++; y += 32f; }
            }
            if (col > 0) y += 32f; // 余下不足一行的补齐
            if (GUI.Button(new Rect(x, y, w, 30f), "随机碰运气") && ClickGuard())
            {
                MarkClick();
                TrySteal("random");
            }
            y += 36f;
            GUI.enabled = true;
            if (GUI.Button(new Rect(x, y, 100f, 26f), "返回") && ClickGuard())
            {
                MarkClick();
                Menu = MenuState.Target;
            }
            y += 32f;
            return y;
        }

        // 行窃等待
        private float DrawWait(float x, float y, float w)
        {
            float remain = WaitDeadline - Time.time;
            if (remain <= 0f) return y;

            GUI.Label(new Rect(x, y, w, 20f), "行窃中...目标：" + NameOf(Target));
            y += 24f;
            GUI.Label(new Rect(x, y, w, 20f), "物品：" + ItemName(WaitItem) + "  剩余 " + remain.ToString("0") + " 秒");
            y += 28f;

            float pct = Mathf.Clamp01(1f - remain / Plugin.CfgWait.Value);
            var bar = new Rect(x, y, w, 14f);
            GUI.Box(bar, "");
            GUI.DrawTexture(new Rect(bar.x, bar.y, bar.width * pct, bar.height), WhiteTex());
            y += 26f;

            if (GUI.Button(new Rect(x, y, 120f, 26f), "放弃等待") && ClickGuard())
            {
                MarkClick();
                AbortWait();
            }
            y += 34f;
            return y;
        }

        // 战绩
        private float DrawStats(float x, float y, float w)
        {
            var s = Stats;
            string text =
                "出手：" + s.Total + " 次\n" +
                "得手：" + s.Ok + " 次（赃物 " + s.Loot + " 件）\n" +
                "被抓：" + s.Caught + " 次\n" +
                "扑空：" + s.Empty + " 次\n" +
                "被偷：" + s.Robbed + " 次（损失 " + s.RobbedLoot + " 件）\n" +
                "抓住小偷：" + s.Defend + " 次";
            GUI.Label(new Rect(x, y, w, 130f), text);
            y += 140f;
            if (GUI.Button(new Rect(x, y, 100f, 26f), "返回") && ClickGuard())
            {
                MarkClick();
                Menu = MenuState.Main;
            }
            y += 34f;
            return y;
        }

        // ---------- 被偷警报（顶部居中，始终可见） ----------
        private void DrawVictimAlert()
        {
            float w = 480f, h = 96f;
            float x = (Screen.width - w) / 2f;
            float y = 64f;

            // 红色底
            GUI.DrawTexture(new Rect(x, y, w, h), RedTex());
            GUI.Box(new Rect(x, y, w, h), "");

            float remain = Mathf.Max(0f, VictimDeadline - Time.time);
            GUI.Label(new Rect(x + 14f, y + 10f, w - 28f, 22f),
                "⚠ 有贼！" + NameOf(VictimFrom) + " 正在偷你的 " + ItemName(VictimItem) + " x" + VictimCount);
            GUI.Label(new Rect(x + 14f, y + 34f, w - 28f, 20f), "剩余反应时间 " + remain.ToString("0.0") + " 秒");

            // 倒计时进度条
            var bar = new Rect(x + 14f, y + 58f, w - 28f, 12f);
            GUI.Box(bar, "");
            float pct = Mathf.Clamp01(1f - remain / Mathf.Max(0.01f, Plugin.CfgDefend.Value));
            GUI.DrawTexture(new Rect(bar.x, bar.y, bar.width * pct, bar.height), WhiteTex());

            if (GUI.Button(new Rect(x + w - 150f, y + 30f, 136f, 30f), "抓住小偷") && ClickGuard())
            {
                MarkClick();
                VictimCaught();
            }
        }
    }
}
