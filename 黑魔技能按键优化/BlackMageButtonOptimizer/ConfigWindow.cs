using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using System.Numerics;

namespace BlackMageButtonOptimizer
{
    internal sealed class ConfigWindow : Window
    {
        private readonly Configuration _config;

        public ConfigWindow(Configuration config)
            : base("黑魔技能按键优化###BlackMageButtonOptimizerConfig")
        {
            _config = config;
            Size = new Vector2(680f, 600f);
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
            ImGui.TextWrapped("关闭总开关后，炽炎立即恢复为游戏原生行为，设置会保留；绝望本来就不参与替换。只对黑魔法师 PvE 生效，PvP 不处理。");

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.TextUnformatted("规则开关（首次安装时默认全部开启）");
            ImGui.Spacing();

            bool lowMana = _config.LowManaParadox;
            if (ImGui.Checkbox("低魔力时改为悖论（规则 1）", ref lowMana))
            {
                _config.LowManaParadox = lowMana;
                _config.Save();
            }

            ImGui.TextWrapped("自身魔力大于等于 800、小于 3200，且悖论水晶点亮时，只把炽炎替换为悖论。魔力刚好等于 3200 时不替换。绝望键本身始终保持原技能。");

            ImGui.Spacing();

            bool fiveSoul = _config.FiveSoulProtection;
            if (ImGui.Checkbox("5 星极魂时停止规则 1 和规则 3（规则 2）", ref fiveSoul))
            {
                _config.FiveSoulProtection = fiveSoul;
                _config.Save();
            }

            ImGui.TextWrapped("自身魔力在 800–3199 之间、悖论水晶点亮，且星极魂恰好为 5 档时，规则 1 和规则 3 都不执行，炽炎保持原技能。条件不满足时规则 3 照常判断。规则 4 本来就不在 5 星极魂时触发。");

            ImGui.Spacing();

            bool fireIII = _config.LowElementToFireIII;
            if (ImGui.Checkbox("无档位、冰与低档火时改为爆炎（规则 3）", ref fireIII))
            {
                _config.LowElementToFireIII = fireIII;
                _config.Save();
            }

            ImGui.TextWrapped("自身不处于任何星极火/冰档位，或处于任意档位星极冰、星极火 1/2 档时，只把炽炎替换为爆炎。星极火 3 档不按此规则替换。与低魔力悖论条件同时满足时，爆炎优先；但满足规则 4 时由绝望优先。");

            ImGui.Spacing();

            bool lowManaDespair = _config.LowManaDespair;
            if (ImGui.Checkbox("星极火低魔力时改为绝望（规则 4，优先级最高）", ref lowManaDespair))
            {
                _config.LowManaDespair = lowManaDespair;
                _config.Save();
            }

            ImGui.TextWrapped("自身处于任意档位星极火，魔力大于等于 800、小于 2400，且星极魂数量不等于 5 时，把炽炎替换为绝望。优先级高于规则 1 和规则 3；星极冰或无星极档位时不会改成绝望，仍按规则 3 改为爆炎。");

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.TextDisabled("每次按键仍然只执行一个技能，不会自动连按。");
            ImGui.TextWrapped("如果同时使用其他会替换炽炎的插件，请先只保留一个，避免争抢同一个按键。绝望键本身始终不替换。");
            ImGui.Spacing();
            ImGui.TextDisabled("命令：/blmbtn（打开窗口）、/blmbtn on / off（总开关）、/blmbtn status、/blmbtn dump（状态日志）、/blmbtn debug（动作诊断日志）。");
        }
    }
}
