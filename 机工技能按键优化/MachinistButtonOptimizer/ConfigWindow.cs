using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using System.Numerics;

namespace MachinistButtonOptimizer
{
    internal sealed class ConfigWindow : Window
    {
        private readonly Configuration _config;
        private readonly HotbarDragManager _hotbarDrag;

        public ConfigWindow(Configuration config, HotbarDragManager hotbarDrag)
            : base("机工技能按键优化###MachinistButtonOptimizerConfig")
        {
            _config = config;
            _hotbarDrag = hotbarDrag;
            Size = new Vector2(660f, 620f);
            SizeCondition = ImGuiCond.FirstUseEver;
        }

        public override void Draw()
        {
            bool enabled = _config.Enabled;
            if (ImGui.Checkbox("总开关", ref enabled))
            {
                _config.Enabled = enabled;
                _config.Save();
            }

            ImGui.SameLine();
            ImGui.TextDisabled(_config.Enabled ? "已开启" : "已暂停");
            ImGui.TextWrapped("关闭总开关后，所有技能键立即恢复为游戏原生行为，设置会保留。只对机工士 PvE 生效。");

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.TextUnformatted("功能开关（首次安装时全部关闭）");
            ImGui.Spacing();

            bool basicCombo = _config.BasicCombo;
            if (ImGui.Checkbox("基础连击（Wrath #8117）", ref basicCombo))
            {
                _config.BasicCombo = basicCombo;
                _config.Save();
            }

            ImGui.TextWrapped("让原来放“狙击弹”的键按连击进度显示并执行：第一段 → 第二段 → 第三段，结束或超时后回到第一段。只处理单目标连击，自动适配技能升级。");

            ImGui.Spacing();

            bool heatBlastWeave = _config.HeatBlastWeave;
            if (ImGui.Checkbox("热冲击能力技（仅 Wrath 子项 #8016）", ref heatBlastWeave))
            {
                _config.HeatBlastWeave = heatBlastWeave;
                _config.Save();
            }

            ImGui.TextWrapped("只在过热期间生效：按下热冲击/烈焰弹后、处于可插入能力技的窗口且本轮还没用过能力技时，键会切到虹吸弹或弹射（高等级自动为双将或将死），剩余充能更多的一组优先，相同优先虹吸弹/双将。用掉一次或窗口过去后切回热冲击/烈焰弹。");
            ImGui.TextWrapped("不包含 #8006：未过热时这个键不会自动变成“超荷”，超荷继续用你原来的单独按键。每次按键仍然只执行一个技能。");

            ImGui.Spacing();

            bool bigHitter = _config.BigHitter;
            if (ImGui.Checkbox("大威力技能（Wrath #8004，专用热弹入口）", ref bigHitter))
            {
                _config.BigHitter = bigHitter;
                _config.Save();
            }

            ImGui.TextWrapped("只让下面这个由插件提供的专用“热弹”图标触发大威力整合：按冷却时间和充能情况，在钻头、空气锚、回转飞锯、掘地飞轮之间替换，自动按等级加入已学会的技能；触发“掘地飞轮可用”后才把掘地飞轮加入候选。原版空气锚、钻头、回转飞锯键不会被这个功能替换。");
            ImGui.TextWrapped("钻头只剩 1 层且下一层在一个实际 GCD 内转不好时，如果空气锚或回转飞锯能在下一个 GCD 前转好，会优先显示并等待其中更快转好的那个，不先打钻头；两者同时转好仍优先空气锚。");
            ImGui.TextWrapped("掘地飞轮可用（回转飞锯派生）时：若它的状态剩余不足两个实际 GCD，优先打掘地飞轮避免过期；否则默认先打掘地飞轮，只有钻头已满 2 层、钻头剩 1 层且下一层会在一个实际 GCD 内转好、或空气锚能在下一个 GCD 前转好时，才让它们排在掘地飞轮前面；钻头和空气锚都要先打时先打钻头。回转飞锯不参与这一轮比较。");
            ImGui.Spacing();
            _hotbarDrag.DrawSource();

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.TextColored(new Vector4(1f, 0.62f, 0.25f, 1f), "与 Wrath Combo 的冲突提醒");
            ImGui.TextWrapped("如果两边的同一按键功能同时启用，两个插件会争抢同一个键，表现可能错乱。请先在 Wrath Combo 里关闭机工士 PvE 的 #8117、#8004，以及 #8006 和它的子项 #8016。");
            ImGui.TextWrapped("本插件不会修改 Wrath Combo 的任何设置，安装后也不会自动开启上面三个功能。");

            ImGui.Spacing();
            ImGui.TextDisabled("命令：/mchbtn（打开窗口）、/mchbtn on / off（总开关）、/mchbtn status、/mchbtn dump（状态日志）、/mchbtn debug（动作诊断日志）。");
        }
    }
}
